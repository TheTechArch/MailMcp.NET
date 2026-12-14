using MailKit;
using MailKit.Net.Imap;
using MailMcp.Accounts;
using MailMcp.Content;
using MailMcp.Policy;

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

    /// <summary>Received mail put here could pose as the user's own, or would be hidden from them.</summary>
    private static readonly string[] NeverTarget = ["trash", "junk", "drafts", "sent", "all"];

    private static readonly FetchRequest FlagFields = new(MessageSummaryItems.UniqueId | MessageSummaryItems.Flags);

    private enum Stage
    {
        Nothing,
        Moving,
        Copying,
        Removing,
    }

    public Task<IReadOnlyList<Change>> SetFlagsAsync(Grant grant, IReadOnlyList<MessageRef> refs, bool? read, bool? flagged, CancellationToken ct) =>
        InFoldersAsync(refs, ct, async (path, group) =>
        {
            // Kept outside the operation: after a lost connection it runs again, and must not report its own change.
            var before = new Dictionary<uint, (bool Read, bool Flagged)>();
            await connections.RunAsync(grant, async (client, token) =>
            {
                var (folder, found) = await OpenAsync(client, path, group, token);
                try
                {
                    foreach (var message in found)
                    {
                        before.TryAdd(message.UniqueId.Id, (message.Flags!.Value.HasFlag(MessageFlags.Seen), message.Flags.Value.HasFlag(MessageFlags.Flagged)));
                    }

                    var uids = found.Select(m => m.UniqueId).ToList();
                    grant.Recheck();
                    foreach (var (wanted, flag) in new[] { (read, MessageFlags.Seen), (flagged, MessageFlags.Flagged) })
                    {
                        if (wanted is { } set && uids.Count > 0)
                        {
                            await folder.StoreAsync(uids, new StoreFlagsRequest(set ? StoreAction.Add : StoreAction.Remove, flag) { Silent = true }, token);
                        }
                    }
                }
                finally
                {
                    await LeaveAsync(client, folder, token);
                }

                return true;
            }, ct);
            return [.. group.Select(r => before.TryGetValue(r.Uid, out var old) ? new Change(r, "done", Previous: old) : Gone(r))];
        });

    /// <param name="to">A folder path, or the role <c>inbox</c> or <c>archive</c>.</param>
    public async Task<(IReadOnlyList<Change> Changes, string Target)> MoveAsync(Grant grant, IReadOnlyList<MessageRef> refs, string to, CancellationToken ct)
    {
        var folders = await connections.RunAsync(grant, Folders.ListAsync, ct);
        var places = new Places(folders, grant.Account);
        var target = places.Resolve(to);
        if (NeverTarget.FirstOrDefault(r => places.Is(target, r)) is { } role)
        {
            throw MailError.InvalidArgument(role == "trash"
                ? "Use mail_trash to move emails to Trash."
                : "Emails cannot be moved to the folders for junk, drafts, sent or all mail. The user can do that in their mail program.");
        }

        if (refs.Any(r => places.Is(r.Folder, "drafts") || places.Is(r.Folder, "sent")))
        {
            throw MailError.InvalidArgument("Emails cannot be moved out of the folders for drafts or sent mail. The user can do that in their mail program.");
        }

        return (await TransferAsync(grant, refs, target, ct), target);
    }

    public async Task<(IReadOnlyList<Change> Changes, string Target)> TrashAsync(Grant grant, IReadOnlyList<MessageRef> refs, CancellationToken ct)
    {
        var folders = await connections.RunAsync(grant, Folders.ListAsync, ct);
        var places = new Places(folders, grant.Account);
        if (grant.Account.TrashFolder is not { } trash || !folders.Any(f => f.Path == trash && f.CanOpen))
        {
            throw new MailError("no_trash_folder",
                $"The Trash folder is not set or no longer exists. The user can choose it in a terminal with: mailmcp account allow {grant.Account.Alias} trash");
        }

        // An edited draft is a new message with a new reference, so a known reference means that nobody has changed it.
        if (refs.Any(r => places.Is(r.Folder, "drafts") && !journal.IsOwnDraft(r)))
        {
            throw new MailError("draft_not_ours", "Only drafts that you made with mail_create_draft, and that the user has not changed, can be moved to Trash. Nothing was moved.");
        }

        return (await TransferAsync(grant, refs, trash, ct), trash);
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

        return connections.RunAsync(grant, async (client, token) =>
        {
            var places = new Places(await Folders.ListAsync(client, token), grant.Account);
            var above = parent is null ? null : places.Resolve(parent);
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

            if (places.Find(path) is { } existing)
            {
                return (existing, false);
            }

            grant.Recheck();
            if (await home.CreateAsync(name, isMessageFolder: true, token) is not { } folder)
            {
                // Created, because a refusal is an exception, but the server does not list it yet.
                return (path, true);
            }

            try
            {
                // Many mail programs show only subscribed folders.
                await folder.SubscribeAsync(token);
            }
            catch (ImapCommandException)
            {
                // The folder exists, which is what was asked for.
            }

            return (folder.FullName, true);
        }, ct);

        static MailError InvalidName() => new("invalid_name",
            "Use a name of 1 to 100 ordinary characters, without / \\ * % or the server's separator, at most 5 levels deep, and not a name for special folders such as Trash or Sent.");
    }

    private Task<IReadOnlyList<Change>> TransferAsync(Grant grant, IReadOnlyList<MessageRef> refs, string target, CancellationToken ct)
    {
        if (refs.Count * target.Length > 5000)
        {
            throw MailError.InvalidArgument("The folder's path is long. Give fewer emails per call.");
        }

        return InFoldersAsync(refs, ct, (path, group) => TransferGroupAsync(grant, path, group, target, ct));
    }

    private async Task<IReadOnlyList<Change>> TransferGroupAsync(Grant grant, string path, IReadOnlyList<MessageRef> group, string target, CancellationToken ct)
    {
        if (path == target)
        {
            return [.. group.Select(r => new Change(r, "failed", MailError.InvalidArgument("The email is already in that folder.")))];
        }

        var stage = Stage.Nothing;
        var present = new HashSet<uint>();
        var copies = new Dictionary<uint, string>();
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

                if (!client.Capabilities.Contains(ImapCapability.UidPlus))
                {
                    // Without it, removing one message would also remove everything others have marked as deleted.
                    throw new MailError("unsupported_by_server", "This mail server does not offer what is needed to move emails safely. The user can move them in their mail program.");
                }

                var destination = await client.GetFolderAsync(target, token);
                var (folder, found) = await OpenAsync(client, path, group, token);
                try
                {
                    var uids = found.Select(m => m.UniqueId).ToList();
                    present = [.. uids.Select(u => u.Id)];
                    if (uids.Count == 0)
                    {
                        return true;
                    }

                    // The user may have withdrawn the permission while the connection was made.
                    grant.Recheck();
                    var canMove = client.Capabilities.Contains(ImapCapability.Move);
                    stage = canMove ? Stage.Moving : Stage.Copying;
                    var map = canMove ? await folder.MoveToAsync(uids, destination, token) : await folder.CopyToAsync(uids, destination, token);
                    foreach (var (old, copy) in map ?? UniqueIdMap.Empty)
                    {
                        copies[old.Id] = new MessageRef(grant.Account.Alias, grant.Account.Tag, target, copy.Validity, copy.Id).ToString();
                    }

                    if (!canMove)
                    {
                        // Only those whose copy the server has named.
                        var copied = uids.Where(u => copies.ContainsKey(u.Id)).ToList();
                        stage = Stage.Removing;
                        if (copied.Count > 0)
                        {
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
        catch (OperationCanceledException e) when (stage != Stage.Nothing)
        {
            problem = Interrupted(e);
        }

        if (problem is null && stage == Stage.Moving)
        {
            return [.. group.Select(r => present.Contains(r.Uid) ? new Change(r, "done", NewRef: copies.GetValueOrDefault(r.Uid)) : Gone(r))];
        }

        // Something may have gone wrong, or the messages were removed one by one. See what is still there.
        var left = present.Count == 0 ? null : await StillThereAsync(grant, path, group, ct);
        return [.. group.Select(r => present.Contains(r.Uid) ? Judge(r, stage, left?.Contains(r.Uid), copies.GetValueOrDefault(r.Uid), problem) : Gone(r))];
    }

    /// <param name="stillThere">Whether the original is still in its folder. Null when that could not be found out.</param>
    private static Change Judge(MessageRef reference, Stage stage, bool? stillThere, string? copy, MailError? problem) => (stage, stillThere) switch
    {
        (Stage.Moving, true) => new(reference, "failed", problem is { Code: "server_refused" } ? problem
            : new MailError("network", "The email was not moved, because the connection was lost. Try again.", problem)),
        (Stage.Copying, true) when problem is { Code: "server_refused" } => new(reference, "failed", problem),
        (Stage.Moving or Stage.Copying, _) => new(reference, "unknown", Interrupted(problem)),
        (_, false) when copy is not null => new(reference, "done", NewRef: copy),
        _ => new(reference, "copied_not_removed", NotRemoved(problem), copy),
    };

    /// <returns>Null when it cannot be found out.</returns>
    private async Task<HashSet<uint>?> StillThereAsync(Grant grant, string path, IReadOnlyList<MessageRef> group, CancellationToken ct)
    {
        try
        {
            return await connections.RunAsync(grant, async (client, token) =>
            {
                var folder = await Folders.OpenReadOnlyAsync(client, path, token);
                return folder.UidValidity != group[0].UidValidity ? null
                    : (await folder.FetchAsync(Uids(group), FlagFields, token)).Select(s => s.UniqueId.Id).ToHashSet();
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

        // Marked as deleted means that another program may remove it, and a copy could keep the mark.
        var wanted = group.Select(r => r.Uid).ToHashSet();
        var found = await folder.FetchAsync(Uids(group), FlagFields, ct);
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

    private static List<UniqueId> Uids(IReadOnlyList<MessageRef> group) => [.. group.Select(r => new UniqueId(r.UidValidity, r.Uid))];

    private static Change Gone(MessageRef reference) => new(reference, "failed", MailError.Stale());

    private static MailError Interrupted(Exception? cause) => new("unknown_outcome",
        "The connection was lost or the time ran out during the change, so it is not certain where this email is. Search for it in both folders before trying again.", cause);

    private static MailError NotRemoved(Exception? cause) => new("copied_not_removed",
        "The email was copied, but the original could not be removed, so it may be in both folders. Do not repeat the move: that would make another copy. Tell the user.", cause);

    /// <summary>
    /// Which folder is what: as the server says, as the user confirmed, or as the name suggests. For protecting a
    /// folder any of them is enough.
    /// </summary>
    private sealed class Places(IReadOnlyList<FolderInfo> folders, Account account)
    {
        private IEnumerable<string> PathsOf(string role) =>
            folders.Where(f => f.Role == role).Select(f => f.Path).Concat(Confirmed(role) is { } own ? [own] : []);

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

        public string Resolve(string to)
        {
            var role = to is "inbox" or "archive"
                ? folders.FirstOrDefault(f => f.Role == to && !f.Guessed)?.Path ?? (Confirmed(to) is { } own ? Find(own) : null)
                : null;
            return (role ?? folders.FirstOrDefault(f => f.Path == to)?.Path) is { } path && folders.Any(f => f.Path == path && f.CanOpen) ? path
                : throw new MailError("folder_not_found", "There is no such folder, or no archive folder is known. Use a path exactly as in mail_list_folders.");
        }
    }
}
