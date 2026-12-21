using System.Security.Cryptography;
using System.Text.Json;
using MailKit;
using MailKit.Net.Imap;
using MailKit.Search;
using MailMcp.Accounts;
using MailMcp.Policy;
using MimeKit;

namespace MailMcp.Mail;

/// <param name="Message">Null when the request was repeated, because the journal keeps no content.</param>
public sealed record DraftOutcome(JournalEntry Entry, string Account, MimeMessage? Message, IReadOnlyList<DraftFile> Files);

/// <summary>
/// Saves drafts in the folder the user confirmed. There is no code here for changing or deleting an existing draft.
/// Sending one is in <see cref="Sender"/> (ADR-0009).
/// </summary>
/// <remarks>
/// A request is saved at most once. When the outcome is uncertain, a repeated call only looks for the draft. It never
/// saves again, because the user may have moved or sent the first one.
/// </remarks>
public sealed class Drafts(Gate gate, Connections connections, Reader reader, Attachments attachments, Journal journal)
{
    private static readonly FetchRequest IdFields =
        new(MessageSummaryItems.UniqueId | MessageSummaryItems.Flags, [HeaderId.MessageId]);

    public async Task<DraftOutcome> CreateAsync(DraftRequest request, CancellationToken ct)
    {
        if (request.Attachments is not { Count: > 0 } && !request.IncludeOriginalAttachments)
        {
            return await CreateOneAsync(request, ct);
        }

        await attachments.DraftWithFiles.WaitAsync(ct);
        try
        {
            return await CreateOneAsync(request, ct);
        }
        finally
        {
            attachments.DraftWithFiles.Release();
        }
    }

    private async Task<DraftOutcome> CreateOneAsync(DraftRequest request, CancellationToken ct)
    {
        var grant = request.Ref is { } reference
            ? gate.Demand(reference, Capability.Draft)
            : gate.Demand(request.Account, Capability.Draft);
        var account = grant.Account;
        var hash = Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(request)));

        // Before the original is read, because that may have been moved in the meantime.
        if (Earlier(account, request, hash) is { } known)
        {
            return known.Saved
                ? new(known, account.Alias, null, [])
                : await connections.RunAsync(grant, (client, token) => RecoverAsync(client, account, known, token), ct);
        }

        if (account.DraftsFolder is null)
        {
            throw NoDraftsFolder(null);
        }

        // Files on this computer need their own permission (SEC-12). They are read first, as that costs no traffic.
        var attach = request.Attachments is { Count: > 0 } ? gate.Demand(account.Alias, Capability.Attach) : null;
        List<DraftFile> files = attach is null ? [] : [.. Outbox.Read(attach.Account, gate.AllAccounts(), request.Attachments!, ct)];

        // Answering puts text from the original in the draft, so it needs permission to read as well.
        var read = request.Ref is { } answered ? gate.Demand(answered, Capability.Read) : null;
        var original = read is not null
            ? await reader.ReadAsync(request.Ref!, read, includeQuoted: request.Kind == DraftKind.Forward, ct)
            : null;
        var leftOut = new List<string>();
        if (request.IncludeOriginalAttachments && read is not null)
        {
            var (originals, programs, embedded) = await attachments.FetchAsync(
                request.Ref!, read, Outbox.MaxFiles - files.Count, Outbox.MaxBytes - files.Sum(f => (long)f.Content.Length), ct);
            files.AddRange(originals);
            if (originals.Count == 0 && !request.QuoteOriginal)
            {
                throw MailError.InvalidArgument("The email has no attachments that can be forwarded, so without its text there is nothing to forward. Programs and embedded images are left out.");
            }

            if (programs > 0)
            {
                leftOut.Add(DraftText.ProgramsLeftOut(programs.ToString(System.Globalization.CultureInfo.InvariantCulture)));
            }

            if (embedded > 0)
            {
                leftOut.Add(DraftText.ImagesLeftOut(embedded.ToString(System.Globalization.CultureInfo.InvariantCulture)));
            }
        }

        var (message, built) = DraftText.Build(account, request, original, files);
        IReadOnlyList<string> warnings = [.. built, .. leftOut];
        // A draft that could not be read back as ours could never be sent from here.
        var contentHash = Outgoing.HashOf(message)
            ?? throw MailError.InvalidArgument("This draft cannot be saved in a form that can be sent later. Write the HTML more simply, or use plain text.");

        var appending = false;
        try
        {
            return await connections.RunAsync(grant, async (client, token) =>
            {
                IMailFolder folder;
                try
                {
                    folder = await client.GetFolderAsync(account.DraftsFolder, token);
                }
                catch (FolderNotFoundException e)
                {
                    throw NoDraftsFolder(e);
                }

                // The user may have withdrawn a permission while the original was read. Nothing is awaited from here
                // until the upload begins.
                grant.Recheck();
                attach?.Recheck();
                read?.Recheck();
                var entry = new JournalEntry(
                    account.Tag, request.RequestId, hash, "d-" + RandomNumberGenerator.GetString("abcdefghijkmnpqrstuvwxyz23456789", 10),
                    message.MessageId!, account.DraftsFolder, DateTimeOffset.UtcNow, Saved: false, Ref: null,
                    warnings.Count > 0 ? warnings : null, files.Count, ContentHash: contentHash);
                if (!journal.TryAdd(entry))
                {
                    // Another call was faster, or the connection was lost and this runs a second time.
                    var earlier = Earlier(account, request, hash) ?? throw Unknown(null);
                    return earlier.Saved
                        ? new(earlier, account.Alias, null, [])
                        : await RecoverAsync(client, account, earlier, token);
                }

                UniqueId? uid;
                try
                {
                    appending = true;
                    uid = await folder.AppendAsync(new AppendRequest(message, MessageFlags.Draft | MessageFlags.Seen), token);
                }
                catch (ImapCommandException e)
                {
                    appending = false;
                    journal.Remove(entry);
                    throw new MailError("draft_refused", "The mail server did not accept the draft. The mailbox may be full, or the attachments may be too large for it.", e);
                }

                entry = entry with { Saved = true, Ref = uid is { } reported ? RefFor(account, entry, reported) : null, RefFromSaving = uid is not null };
                journal.Replace(entry);
                if (entry.Ref is null)
                {
                    entry = await TryAddRefAsync(client, account, entry, token);
                }

                return new DraftOutcome(entry, account.Alias, message, files);
            }, ct, files: files.Count > 0);
        }
        catch (Exception e) when (appending && e is MailError { Code: not "unknown_outcome" } or OperationCanceledException && appending)
        {
            throw Unknown(e);
        }
    }

    private async Task<DraftOutcome> RecoverAsync(ImapClient client, Account account, JournalEntry entry, CancellationToken ct)
    {
        UniqueId? found;
        try
        {
            found = await FindAsync(client, entry, ct);
        }
        catch (MailError e)
        {
            throw Unknown(e);
        }

        if (found is not { } uid)
        {
            throw Unknown(null);
        }

        var recovered = entry with { Saved = true, Ref = RefFor(account, entry, uid) };
        journal.Replace(recovered);
        return new(recovered, account.Alias, null, []);
    }

    /// <summary>The draft is saved, so failing to find its number must not look like a failure to save.</summary>
    private async Task<JournalEntry> TryAddRefAsync(ImapClient client, Account account, JournalEntry entry, CancellationToken ct)
    {
        try
        {
            if (await FindAsync(client, entry, ct) is { } uid)
            {
                var complete = entry with { Ref = RefFor(account, entry, uid) };
                journal.Replace(complete);
                return complete;
            }
        }
        catch (Exception e) when (e is MailError or CommandException or ProtocolException or IOException or ServiceNotConnectedException or OperationCanceledException)
        {
            // The connection layer notices a broken connection at the next call.
        }

        return entry;
    }

    private JournalEntry? Earlier(Account account, DraftRequest request, string hash) =>
        journal.Find(account.Tag, request.RequestId) is not { } entry ? null
        : entry.RequestHash == hash ? entry
        : throw MailError.InvalidArgument("This requestId was used for another draft. Use a new one.");

    private static string RefFor(Account account, JournalEntry entry, UniqueId uid) =>
        new MessageRef(account.Alias, account.Tag, entry.Folder, uid.Validity, uid.Id).ToString();

    /// <summary>Looks in the folder used at the time. The server also returns longer IDs that contain this one.</summary>
    private static async Task<UniqueId?> FindAsync(ImapClient client, JournalEntry entry, CancellationToken ct)
    {
        var folder = await Folders.OpenReadOnlyAsync(client, entry.Folder, ct);
        var candidates = await folder.SearchAsync(SearchQuery.NotDeleted.And(SearchQuery.HeaderContains("Message-Id", entry.MessageId)), ct);
        if (candidates.Count is 0 or > 20)
        {
            return null;
        }

        var exact = (await folder.FetchAsync(candidates, IdFields, ct))
            .Where(s => s.Headers?[HeaderId.MessageId]?.Trim().Trim('<', '>') == entry.MessageId).ToList();
        return exact.Count == 1 ? new UniqueId(folder.UidValidity, exact[0].UniqueId.Id) : null;
    }

    private static MailError NoDraftsFolder(Exception? cause) => new("no_drafts_folder",
        "The folder for drafts is not set or no longer exists. The user can choose it in a terminal with: mailmcp account allow <name> draft", cause);

    private static MailError Unknown(Exception? cause) => new("unknown_outcome",
        "It is not certain that the draft was saved. Repeat the call with the same requestId after a minute: that only looks for the draft and never saves it twice. If it is still not found, ask the user to look in their mail program, and use a new requestId only if they say there is no draft.", cause);
}
