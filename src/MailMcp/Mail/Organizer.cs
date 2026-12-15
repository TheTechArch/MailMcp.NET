using MailKit;
using MailKit.Net.Imap;
using MailMcp.Accounts;
using MailMcp.Content;
using MailMcp.Policy;
using MailMcp.Tools;

namespace MailMcp.Mail;

/// <param name="Outcome"><c>done</c>, <c>failed</c>, <c>copied_not_removed</c> or <c>unknown</c>.</param>
/// <param name="Reason">Why it is not done.</param>
/// <param name="Previous">Read and flagged before the change, for undoing it.</param>
public sealed record Change(MessageRef Ref, string Outcome, MailError? Reason = null, string? NewRef = null, (bool Read, bool Flagged)? Previous = null);

/// <summary>
/// The only code that changes existing mail: flags, moves and new folders (ADR-0007). Nothing here removes a message
/// before the server has confirmed that it is in another folder, and there is no way to delete for good (SEC-16).
/// </summary>
/// <remarks>
/// A move is never repeated by itself after a lost connection. What cannot be known is reported as unknown.
/// </remarks>
public sealed class Organizer(Connections connections, Journal journal)
{
    public const int MaxMessages = 50;

    /// <summary>
    /// Received mail put here could pose as the user's own, would be hidden from them, or could be sent by the server.
    /// </summary>
    private static readonly string[] NeverTarget = ["trash", "junk", "drafts", "sent", "all", "outbox"];

    private static readonly FetchRequest FlagFields = new(MessageSummaryItems.UniqueId | MessageSummaryItems.Flags);

    private enum Stage
    {
        Nothing,
        Moving,
        Copying,
        Removing,
    }

    public async Task<IReadOnlyList<Change>> SetFlagsAsync(Grant grant, IReadOnlyList<MessageRef> refs, bool? read, bool? flagged, CancellationToken ct) =>
        await InFoldersAsync(refs, ct, (path, group) => SetFlagsInAsync(grant, path, group, read, flagged, ct));

    private async Task<IReadOnlyList<Change>> SetFlagsInAsync(
        Grant grant, string path, IReadOnlyList<MessageRef> group, bool? read, bool? flagged, CancellationToken ct)
    {
        var add = (read == true ? MessageFlags.Seen : 0) | (flagged == true ? MessageFlags.Flagged : 0);
        var remove = (read == false ? MessageFlags.Seen : 0) | (flagged == false ? MessageFlags.Flagged : 0);

        // Kept outside the operation: after a lost connection it runs again, and must not report its own change.
        var before = new Dictionary<uint, MessageFlags>();
        var begun = false;
        MailError? problem = null;
        try
        {
            await connections.RunAsync(grant, async (client, token) =>
            {
                var (folder, found) = await OpenAsync(client, path, group, token);
                try
                {
                    if (!folder.PermanentFlags.HasFlag(add | remove))
                    {
                        // The library would leave them out without a word.
                        throw new MailError("unsupported_by_server", "The mail server does not keep these marks in this folder.");
                    }

                    found.ToList().ForEach(m => before.TryAdd(m.UniqueId.Id, m.Flags!.Value));
                    var uids = found.Select(m => m.UniqueId).ToList();
                    foreach (var (action, flags) in new[] { (StoreAction.Add, add), (StoreAction.Remove, remove) })
                    {
                        if (flags != 0 && uids.Count > 0)
                        {
                            grant.Recheck();
                            begun = true;
                            await folder.StoreAsync(uids, new StoreFlagsRequest(action, flags) { Silent = true }, token);
                        }
                    }
                }
                finally
                {
                    await LeaveAsync(client, folder, token);
                }

                return true;
            }, ct);
        }
        catch (MailError e) when (begun)
        {
            problem = e;
        }
        catch (Exception e) when (begun)
        {
            // Also anything unexpected: an error without details would hide that the change may have been made.
            problem = UnsureMarks(e);
        }

        // What the server says now counts, not what was asked for.
        var now = begun ? await FlagsNowAsync(grant, path, group, ct) : [];
        return [.. group.Select(r =>
        {
            if (!before.TryGetValue(r.Uid, out var old))
            {
                return Gone(r);
            }

            var previous = (old.HasFlag(MessageFlags.Seen), old.HasFlag(MessageFlags.Flagged));
            if (now is null)
            {
                // The server accepted it, but whether the email still exists and has the marks could not be checked.
                return new Change(r, "unknown", UnsureMarks(problem), Previous: previous);
            }

            return !now.TryGetValue(r.Uid, out var current) ? Gone(r)
                : current.HasFlag(add) && (current & remove) == 0 ? new Change(r, "done", Previous: previous)
                : (current & (add | remove)) == (old & (add | remove)) ? new Change(r, "failed", problem ?? UnsureMarks(null), Previous: previous)
                : new Change(r, "unknown", UnsureMarks(problem), Previous: previous);
        })];
    }

    /// <param name="to">A folder path, or the role <c>inbox</c> or <c>archive</c>.</param>
    public async Task<(IReadOnlyList<Change> Changes, string Target)> MoveAsync(Grant grant, IReadOnlyList<MessageRef> refs, string to, CancellationToken ct)
    {
        var places = await PlacesAsync(grant, ct);
        places.DemandConfirmed(["drafts", "sent", "junk", "trash"], "organize");
        var target = places.Resolve(to);
        if (NeverTarget.FirstOrDefault(r => places.Is(target, r)) is { } role)
        {
            throw MailError.InvalidArgument(role == "trash"
                ? "Use mail_trash to move emails to Trash."
                : "Emails cannot be moved to the folders for junk, drafts, sent, outgoing or all mail. The user can do that in their mail program.");
        }

        if (refs.Any(r => places.Is(r.Folder, "drafts") || places.Is(r.Folder, "sent")))
        {
            throw MailError.InvalidArgument("Emails cannot be moved out of the folders for drafts or sent mail. The user can do that in their mail program.");
        }

        return (await TransferAsync(grant, places, refs, target, ct), target);
    }

    public async Task<(IReadOnlyList<Change> Changes, string Target)> TrashAsync(Grant grant, IReadOnlyList<MessageRef> refs, CancellationToken ct)
    {
        var places = await PlacesAsync(grant, ct);
        var folders = places.All;
        if (grant.Account.TrashFolder is not { } trash || !folders.Any(f => f.Path == trash && f.CanOpen))
        {
            throw new MailError("no_trash_folder",
                $"The Trash folder is not set or no longer exists. The user can choose it in a terminal with: mailmcp account allow {grant.Account.Alias} trash");
        }

        if (folders.Any(f => f is { Role: "trash", Guessed: false } && f.Path != trash))
        {
            throw Places.Changed("Trash", grant.Account, "trash");
        }

        // Received mail must not end up among drafts or sent mail, also when the folder was given another purpose later.
        if (IsInbox(trash) || NeverTarget.Any(r => r != "trash" && places.Is(trash, r)))
        {
            throw Places.Changed("Trash", grant.Account, "trash");
        }

        places.DemandConfirmed(["drafts", "trash"], "trash");

        // An edited draft is a new message with a new reference, so a known reference means that nobody has changed it.
        if (refs.Any(r => places.Is(r.Folder, "drafts") && !journal.IsOwnDraft(r)))
        {
            throw NotOurs();
        }

        return (await TransferAsync(grant, places, refs, trash, ct), trash);
    }

    /// <returns>The path, and whether the folder is new.</returns>
    public Task<(string Path, bool Created)> CreateFolderAsync(Grant grant, string name, string? parent, CancellationToken ct)
    {
        TextExtractor.RemoveInvisible(name, out var invisible);
        if (name.Length is 0 or > 100 || name != name.Trim() || invisible > 0 || name.Any(c => char.IsControl(c) || c is '/' or '\\' or '*' or '%' or '"')
            || Folders.IsRoleName(name))
        {
            throw InvalidName();
        }

        var begun = false;
        return connections.RunAsync(grant, async (client, token) =>
        {
            var places = new Places(await Folders.ListAsync(client, token), grant.Account, new Dictionary<string, uint>());
            var above = parent is null ? null : places.Resolve(parent, mustOpen: false);
            if (above is not null && NeverTarget.Any(r => places.Is(above, r)))
            {
                throw MailError.InvalidArgument("Folders cannot be created inside the folders for trash, junk, drafts, sent or all mail.");
            }

            var home = above is not null ? await client.GetFolderAsync(above, token) : client.GetFolder(client.PersonalNamespaces[0]);
            var separator = home.DirectorySeparator;
            var path = home.FullName.Length == 0 ? name : home.FullName.TrimEnd(separator) + separator + name;
            if (name.Contains(separator) || path.Count(c => c == separator) >= 5)
            {
                throw InvalidName();
            }

            if (places.IsConfirmedPath(path))
            {
                // A special folder that was renamed must not get an ordinary successor under its old name.
                throw MailError.InvalidArgument("The user chose a folder of that name for Trash, drafts, sent mail or spam. Choose another name.");
            }

            if (places.Find(path) is { } existing)
            {
                if (begun)
                {
                    // Made just before the connection was lost.
                    await SubscribeAsync(await client.GetFolderAsync(existing, token), token);
                }

                return (existing, begun);
            }

            grant.Recheck();
            begun = true;
            if (await home.CreateAsync(name, isMessageFolder: true, token) is not { } folder)
            {
                // Created, because a refusal is an exception, but the server does not list it yet.
                return (path, true);
            }

            await SubscribeAsync(folder, token);
            return (folder.FullName, true);
        }, ct);

        static async Task SubscribeAsync(IMailFolder folder, CancellationToken token)
        {
            try
            {
                // Many mail programs show only subscribed folders.
                await folder.SubscribeAsync(token);
            }
            catch (ImapCommandException)
            {
                // The folder exists, which is what was asked for.
            }
        }

        static MailError InvalidName() => new("invalid_name",
            "Use a name of 1 to 100 ordinary characters, without / \\ * % or the server's separator, at most 5 levels deep, and not a name for special folders such as Trash or Sent.");
    }

    private Task<IReadOnlyList<Change>> TransferAsync(Grant grant, Places places, IReadOnlyList<MessageRef> refs, string target, CancellationToken ct)
    {
        // An answer that cannot be given must not be found out afterwards. The longest possible one is measured,
        // with room for explanations.
        var longest = refs.Select(r => new Change(r, "copied_not_removed", NotRemoved(null),
            new MessageRef(r.Alias, r.Tag, target, uint.MaxValue, uint.MaxValue).ToString())).ToList();
        if (Answer.SizeOf(ChangeReport.Build(longest, target)) > Answer.MaxBytes - 3000)
        {
            throw MailError.InvalidArgument("The folder's path is long. Give fewer emails per call.");
        }

        return InFoldersAsync(refs, ct, (path, group) => TransferGroupAsync(grant, places, path, group, target, ct));
    }

    private async Task<IReadOnlyList<Change>> TransferGroupAsync(
        Grant grant, Places places, string path, IReadOnlyList<MessageRef> group, string target, CancellationToken ct)
    {
        if (places.Find(path) is not { } source || (source != path && !IsInbox(path)))
        {
            // Such as a folder someone else shares. It is not known what it is for.
            throw new MailError("folder_not_found", "Emails can only be moved from folders listed by mail_list_folders.");
        }

        if (source == target)
        {
            return [.. group.Select(r => new Change(r, "failed", MailError.InvalidArgument("The email is already in that folder.")))];
        }

        var stage = Stage.Nothing;
        var present = new HashSet<uint>();
        var copies = new Dictionary<uint, string>();
        var drafts = new HashSet<uint>();
        HashSet<uint>? confirmed = null;
        MailError? problem = null;
        try
        {
            await connections.RunAsync(grant, async (client, token) =>
            {
                if (stage != Stage.Nothing)
                {
                    // The connection was lost after a change had begun. Starting over could make a second copy.
                    throw Interrupted(null);
                }

                DemandUidPlus(client);
                var destination = await Folders.FindAsync(client, target, token);
                var (folder, found) = await OpenAsync(client, path, group, token);
                try
                {
                    // A draft can also be in another folder, or show up in a folder that holds everything.
                    var byUid = group.ToDictionary(r => r.Uid);
                    drafts = [.. found.Where(m => m.Flags!.Value.HasFlag(MessageFlags.Draft) && !journal.IsOwnDraft(byUid[m.UniqueId.Id])).Select(m => m.UniqueId.Id)];
                    var uids = found.Select(m => m.UniqueId).Where(u => !drafts.Contains(u.Id)).ToList();
                    present = [.. uids.Select(u => u.Id)];
                    if (uids.Count == 0)
                    {
                        return true;
                    }

                    // The user may have withdrawn the permission while the connection was made.
                    grant.Recheck();
                    var canMove = client.Capabilities.Contains(ImapCapability.Move);
                    if (!canMove && !folder.PermanentFlags.HasFlag(MessageFlags.Deleted))
                    {
                        throw new MailError("unsupported_by_server", "Emails cannot be removed from this folder, so they were not copied either.");
                    }

                    DemandUidPlus(client);
                    stage = canMove ? Stage.Moving : Stage.Copying;
                    var map = canMove ? await folder.MoveToAsync(uids, destination, token) : await folder.CopyToAsync(uids, destination, token);

                    // Only what was asked for counts, even if the server names other messages.
                    foreach (var (old, copy) in map ?? UniqueIdMap.Empty)
                    {
                        if (present.Contains(old.Id))
                        {
                            copies[old.Id] = new MessageRef(grant.Account.Alias, grant.Account.Tag, target, copy.Validity, copy.Id).ToString();
                        }
                    }

                    if (!canMove)
                    {
                        stage = Stage.Removing;
                        var copied = await ConfirmedAsync(client, target, map, present, token);
                        confirmed = [.. copied.Select(u => u.Id)];
                        folder = await Folders.OpenForChangeAsync(client, path, token);
                        if (folder.UidValidity != group[0].UidValidity)
                        {
                            throw MailError.Stale();
                        }

                        // From here it is finished even if the permission is withdrawn. Stopping would leave doubles.
                        if (copied.Count > 0)
                        {
                            // Without it, the library would clear out everything marked as deleted.
                            DemandUidPlus(client);
                            await folder.StoreAsync(copied, new StoreFlagsRequest(StoreAction.Add, MessageFlags.Deleted) { Silent = true }, token);
                            await folder.ExpungeAsync(copied, token);
                        }
                    }

                    return true;
                }
                finally
                {
                    await LeaveAsync(client, folder, token);
                }
            }, ct);
        }
        catch (MailError e) when (stage != Stage.Nothing)
        {
            problem = e;
        }
        catch (Exception e) when (stage != Stage.Nothing)
        {
            // Also anything unexpected: "try once more" would be wrong after a change has begun.
            problem = Interrupted(e);
        }

        // When the server has named the new place of all of them, that is proof enough. Otherwise see what is still there.
        var proven = stage == Stage.Moving && problem is null && present.All(copies.ContainsKey);
        var left = present.Count == 0 || proven ? null : await StillThereAsync(grant, path, group, ct);
        return [.. group.Select(r => drafts.Contains(r.Uid) ? new Change(r, "failed", NotOurs())
            : !present.Contains(r.Uid) ? Gone(r)
            : confirmed is not null && copies.ContainsKey(r.Uid) && !confirmed.Contains(r.Uid) ? new Change(r, "unknown", NotConfirmed(problem))
            : Judge(r, stage, left?.Contains(r.Uid), copies.GetValueOrDefault(r.Uid), anyNamed: copies.Count > 0, problem))];
    }

    /// <summary>Checked again before each step: the server can change what it offers during a session.</summary>
    private static void DemandUidPlus(ImapClient client)
    {
        if (!client.Capabilities.Contains(ImapCapability.UidPlus))
        {
            // Without it, removing one message would also remove everything others have marked as deleted.
            throw new MailError("unsupported_by_server", "This mail server does not offer what is needed to move emails safely. The user can move them in their mail program.");
        }
    }

    /// <param name="stillThere">Whether the original is still in its folder. Null when that could not be found out.</param>
    /// <param name="anyNamed">The server named new places, so a message without one was probably gone before.</param>
    private static Change Judge(MessageRef reference, Stage stage, bool? stillThere, string? copy, bool anyNamed, MailError? problem) => (stage, stillThere) switch
    {
        (Stage.Moving, not true) when copy is not null => new(reference, "done", NewRef: copy),

        // The server said yes to the others and kept this one. A refused move may have left a copy, a refused copy not.
        (Stage.Moving, true) when problem is null && copy is null => new(reference, "failed", new MailError("server_refused", "The mail server did not move this email.")),
        (Stage.Copying, true) when problem is { Code: "server_refused" } => new(reference, "failed", problem),

        // Also a message that vanished without the server naming its new place: it may have been removed by someone else.
        (Stage.Moving or Stage.Copying, _) => new(reference, "unknown", Interrupted(problem)),
        (_, false) when copy is not null => new(reference, "done", NewRef: copy),
        (_, true) when copy is null && anyNamed => new(reference, "failed", new MailError("server_refused", "The mail server did not move this email.")),
        (_, false) when anyNamed => Gone(reference),
        (_, false) => new(reference, "unknown", Interrupted(problem)),
        (_, null) => new(reference, "unknown", Interrupted(problem), copy),
        _ => new(reference, "copied_not_removed", NotRemoved(problem), copy),
    };

    /// <summary>
    /// The originals whose copy really is in the target and not marked as deleted. Another program may have marked the
    /// original at the last moment, and then the copy would be cleared out later.
    /// </summary>
    private static async Task<List<UniqueId>> ConfirmedAsync(ImapClient client, string target, UniqueIdMap? map, HashSet<uint> asked, CancellationToken ct)
    {
        // A server that names messages that were not asked for, or one copy twice, is not believed at all.
        if (map is null || map.Count == 0 || map.Keys.Any(k => !asked.Contains(k.Id)) || map.Values.DistinctBy(v => v.Id).Count() != map.Count)
        {
            return [];
        }

        var folder = await Folders.OpenReadOnlyAsync(client, target, ct);
        var sound = (await folder.FetchAsync([.. map.Destination], FlagFields, ct))
            .Where(m => m.Flags is { } flags && !flags.HasFlag(MessageFlags.Deleted)).Select(m => m.UniqueId.Id).ToHashSet();
        return [.. map.Where(p => p.Value.Validity == folder.UidValidity && sound.Contains(p.Value.Id)).Select(p => p.Key)];
    }

    private async Task<HashSet<uint>?> StillThereAsync(Grant grant, string path, IReadOnlyList<MessageRef> group, CancellationToken ct) =>
        (await FlagsNowAsync(grant, path, group, ct))?.Keys.ToHashSet();

    /// <returns>Only messages that still exist. Null when it cannot be found out.</returns>
    private async Task<Dictionary<uint, MessageFlags>?> FlagsNowAsync(Grant grant, string path, IReadOnlyList<MessageRef> group, CancellationToken ct)
    {
        try
        {
            return await connections.RunAsync(grant, async (client, token) =>
            {
                var folder = await Folders.OpenReadOnlyAsync(client, path, token);
                return folder.UidValidity != group[0].UidValidity ? null
                    : (await folder.FetchAsync(Uids(group), FlagFields, token)).Where(m => m.Flags is not null)
                        .DistinctBy(m => m.UniqueId.Id).ToDictionary(m => m.UniqueId.Id, m => m.Flags!.Value);
            }, ct);
        }
        catch (Exception e) when (e is MailError or OperationCanceledException)
        {
            return null;
        }
    }

    /// <summary>
    /// Handles one folder at a time. What was done in earlier ones is always reported, also when a later one fails.
    /// </summary>
    private static async Task<IReadOnlyList<Change>> InFoldersAsync(
        IReadOnlyList<MessageRef> refs, CancellationToken ct, Func<string, IReadOnlyList<MessageRef>, Task<IReadOnlyList<Change>>> change)
    {
        var all = new Dictionary<MessageRef, Change>();
        foreach (var group in refs.GroupBy(r => (r.Folder, r.UidValidity)))
        {
            List<MessageRef> members = [.. group];
            try
            {
                ct.ThrowIfCancellationRequested();
                foreach (var result in await change(group.Key.Folder, members))
                {
                    all[result.Ref] = result;
                }
            }
            catch (MailError e)
            {
                members.ForEach(r => all[r] = new Change(r, "failed", e));
            }
            catch (OperationCanceledException) when (all.Count > 0)
            {
                members.ForEach(r => all[r] = new Change(r, "failed", new MailError("timeout", "There was no time left for this email. Try it again.")));
            }
            catch (Exception e) when (e is not OperationCanceledException && all.Count > 0)
            {
                members.ForEach(r => all[r] = new Change(r, "unknown", Interrupted(e)));
            }
        }

        return [.. refs.Select(r => all[r])];
    }

    private static async Task<(IMailFolder Folder, IReadOnlyList<IMessageSummary> Found)> OpenAsync(
        ImapClient client, string path, IReadOnlyList<MessageRef> group, CancellationToken ct)
    {
        var folder = await Folders.OpenForChangeAsync(client, path, ct);
        if (folder.UidValidity != group[0].UidValidity)
        {
            await LeaveAsync(client, folder, ct);
            throw MailError.Stale();
        }

        IList<IMessageSummary> found;
        try
        {
            found = await folder.FetchAsync(Uids(group), FlagFields, ct);
        }
        catch
        {
            await LeaveAsync(client, folder, ct);
            throw;
        }

        // Marked as deleted means that another program may remove it, and a copy could keep the mark.
        var wanted = group.Select(r => r.Uid).ToHashSet();
        return (folder, [.. found.Where(m => wanted.Contains(m.UniqueId.Id) && m.Flags is { } flags && !flags.HasFlag(MessageFlags.Deleted)).DistinctBy(m => m.UniqueId.Id)]);
    }

    /// <summary>
    /// Opens the folder read-only again, so that nothing later on this connection can change it or clear out what is
    /// marked as deleted.
    /// </summary>
    private static async Task LeaveAsync(ImapClient client, IMailFolder folder, CancellationToken ct)
    {
        if (!client.IsConnected || !folder.IsOpen)
        {
            return;
        }

        try
        {
            await folder.OpenAsync(FolderAccess.ReadOnly, ct);
        }
        catch (Exception e) when (e is ImapCommandException or ImapProtocolException or IOException or ServiceNotConnectedException or OperationCanceledException)
        {
            // The change has its own result. Without the connection the folder is no longer open.
            client.Dispose();
        }
    }

    /// <summary>The folders, and the identity of the confirmed ones, in one go.</summary>
    private async Task<Places> PlacesAsync(Grant grant, CancellationToken ct)
    {
        var account = grant.Account;
        var (folders, validity) = await connections.RunAsync(grant, async (client, token) =>
        {
            var list = await Folders.ListAsync(client, token);
            var paths = account.ConfirmedFolders().Where(p => list.Any(f => f.Path == p && f.CanOpen));
            return (list, await Folders.ValidityAsync(client, paths, token));
        }, ct);
        return new Places(folders, account, validity);
    }

    private static List<UniqueId> Uids(IReadOnlyList<MessageRef> group) => [.. group.Select(r => new UniqueId(r.UidValidity, r.Uid))];

    private static Change Gone(MessageRef reference) => new(reference, "failed", MailError.Stale());

    private static bool IsInbox(string path) => path.Equals("INBOX", StringComparison.OrdinalIgnoreCase);

    private static MailError NotOurs() => new("draft_not_ours",
        "Only drafts that you made with mail_create_draft, and that the user has not changed, can be moved, and only to Trash. The user can do it in their mail program.");

    private static MailError UnsureMarks(Exception? cause) => new("marks_uncertain",
        "Not all marks were changed, or that could not be checked. previous shows how the email was before. Search for it to see how it is now.", cause);

    private static MailError Interrupted(Exception? cause) => new("unknown_outcome",
        "The change was interrupted, or the mail server's answer was incomplete, so it is not certain where this email is. It may be in both folders. Search in both before trying again.", cause);

    private static MailError NotConfirmed(Exception? cause) => new("copy_not_confirmed",
        "The original was not removed, because its copy could not be found in the target folder afterwards. There may be a copy, or none. Search in both folders and tell the user before trying again.", cause);

    private static MailError NotRemoved(Exception? cause) => new("copied_not_removed",
        "The email was copied, but the original could not be removed, so it may be in both folders. Do not repeat the move: that would make another copy. Tell the user.", cause);

    /// <summary>
    /// Which folder is what: as the server says, as the user confirmed, or as the name suggests. For protecting a
    /// folder any of them is enough.
    /// </summary>
    /// <param name="validity">The UIDVALIDITY of the confirmed folders now.</param>
    private sealed class Places(IReadOnlyList<FolderInfo> folders, Account account, IReadOnlyDictionary<string, uint> validity)
    {
        public IReadOnlyList<FolderInfo> All => folders;

        /// <summary>
        /// A confirmed folder that is gone may have been renamed. Under its new name it would no longer be protected.
        /// One made again under the old name is not the same folder.
        /// </summary>
        public void DemandConfirmed(IEnumerable<string> roles, string permission)
        {
            if (roles.FirstOrDefault(r => Confirmed(r) is { } path && !(validity.TryGetValue(path, out var now)
                && account.FolderValidity?.TryGetValue(path, out var then) == true && now == then)) is { } changed)
            {
                throw Changed(changed, account, permission);
            }
        }

        public static MailError Changed(string role, Account account, string permission) => new("folders_changed",
            $"The folder the user chose for {role} has been renamed, removed or replaced, or was chosen with an earlier version, so nothing was moved. The user can confirm the folders again in a terminal with: mailmcp account allow {account.Alias} {permission}");

        public bool IsConfirmedPath(string path) => account.ConfirmedFolders().Any(p => p.Equals(path, StringComparison.OrdinalIgnoreCase));

        private IEnumerable<string> PathsOf(string role) =>
            folders.Where(f => f.MayBe.Contains(role)).Select(f => f.Path).Concat(Confirmed(role) is { } own ? [own] : []);

        private string? Confirmed(string role) => role switch
        {
            "drafts" => account.DraftsFolder,
            "sent" => account.SentFolder,
            "junk" => account.JunkFolder,
            "trash" => account.TrashFolder,
            "archive" => account.ArchiveFolder,
            _ => null,
        };

        /// <summary>Also true for folders inside it. Upper and lower case count as equal, to be on the safe side.</summary>
        public bool Is(string path, string role) => PathsOf(role).Any(p => path.Equals(p, StringComparison.OrdinalIgnoreCase)
            || folders.Any(f => f.Path == p && path.StartsWith(p + f.Separator, StringComparison.OrdinalIgnoreCase)));

        public string? Find(string path) =>
            (folders.FirstOrDefault(f => f.Path == path) ?? folders.FirstOrDefault(f => f.Path.Equals(path, StringComparison.OrdinalIgnoreCase)))?.Path;

        public string Resolve(string to, bool mustOpen = true)
        {
            var role = to is "inbox" or "archive"
                ? folders.FirstOrDefault(f => f.Role == to && !f.Guessed)?.Path ?? (Confirmed(to) is { } own ? Find(own) : null)
                : null;
            return (role ?? folders.FirstOrDefault(f => f.Path == to)?.Path) is { } path && folders.Any(f => f.Path == path && (f.CanOpen || !mustOpen)) ? path
                : throw new MailError("folder_not_found", "There is no such folder, or no archive folder is known. Use a path exactly as in mail_list_folders.");
        }
    }
}
