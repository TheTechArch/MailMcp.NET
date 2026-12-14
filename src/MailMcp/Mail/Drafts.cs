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
public sealed record DraftOutcome(JournalEntry Entry, string Account, MimeMessage? Message, IReadOnlyList<string> Warnings);

/// <summary>
/// Saves drafts in the folder the user confirmed. There is no code for sending, and none for changing or deleting an
/// existing draft (ADR-0009).
/// </summary>
/// <remarks>
/// A request is saved at most once. When the outcome is uncertain, a repeated call only looks for the draft. It never
/// saves again, because the user may have moved or sent the first one.
/// </remarks>
public sealed class Drafts(Gate gate, Connections connections, Reader reader, Journal journal)
{
    private static readonly FetchRequest IdFields =
        new(MessageSummaryItems.UniqueId | MessageSummaryItems.Flags, [HeaderId.MessageId]);

    public async Task<DraftOutcome> CreateAsync(DraftRequest request, CancellationToken ct)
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

        // Answering puts text from the original in the draft, so it needs permission to read as well.
        var original = request.Ref is { } answered
            ? await reader.ReadAsync(answered, gate.Demand(answered, Capability.Read), includeQuoted: false, ct)
            : null;
        var (message, warnings) = DraftText.Build(account, request, original);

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

                var entry = new JournalEntry(
                    account.Tag, request.RequestId, hash, "d-" + RandomNumberGenerator.GetString("abcdefghijkmnpqrstuvwxyz23456789", 10),
                    message.MessageId!, account.DraftsFolder, DateTimeOffset.UtcNow, Saved: false, Ref: null);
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
                    throw new MailError("draft_refused", "The mail server did not accept the draft. The mailbox may be full.", e);
                }

                entry = entry with { Saved = true, Ref = uid is { } reported ? RefFor(account, entry, reported) : null };
                journal.Replace(entry);
                if (entry.Ref is null)
                {
                    entry = await TryAddRefAsync(client, account, entry, token);
                }

                return new DraftOutcome(entry, account.Alias, message, warnings);
            }, ct);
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
