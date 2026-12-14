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
public sealed class Drafts(Gate gate, Connections connections, Reader reader, Journal journal)
{
    /// <summary>How long a message whose saving was interrupted may still turn up.</summary>
    internal static TimeSpan SettleTime { get; set; } = TimeSpan.FromMinutes(1);

    public async Task<DraftOutcome> CreateAsync(DraftRequest request, CancellationToken ct)
    {
        var grant = request.Ref is { } reference
            ? gate.Demand(reference, Capability.Draft)
            : gate.Demand(request.Account, Capability.Draft);
        var account = grant.Account;
        var hash = Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(request)));

        if (Earlier(account, request, hash) is { Saved: true } done)
        {
            return new(done, account.Alias, null, []);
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

                // Also reached when the connection was lost and this runs a second time.
                if (Earlier(account, request, hash) is { } earlier)
                {
                    if (earlier.Saved)
                    {
                        return new(earlier, account.Alias, null, []);
                    }

                    if (await FindAsync(client, account.DraftsFolder, earlier.MessageId, token) is { } found)
                    {
                        var recovered = earlier with { Saved = true, Ref = RefFor(account, found) };
                        journal.Replace(recovered);
                        return new(recovered, account.Alias, null, []);
                    }

                    if (DateTimeOffset.UtcNow - earlier.Created < SettleTime)
                    {
                        throw Unknown(null);
                    }

                    journal.Remove(earlier);
                }

                var entry = new JournalEntry(
                    account.Tag, request.RequestId, hash, "d-" + RandomNumberGenerator.GetString("abcdefghijkmnpqrstuvwxyz23456789", 10),
                    message.MessageId!, account.DraftsFolder, DateTimeOffset.UtcNow, Saved: false, Ref: null);
                if (!journal.TryAdd(entry))
                {
                    throw Unknown(null);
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

                // Saved from here on. Only the reference is still missing on servers that do not report it.
                entry = entry with { Saved = true, Ref = uid is { } known ? RefFor(account, known) : null };
                journal.Replace(entry);
                if (entry.Ref is null && await FindAsync(client, account.DraftsFolder, entry.MessageId, token) is { } lookedUp)
                {
                    entry = entry with { Ref = RefFor(account, lookedUp) };
                    journal.Replace(entry);
                }

                return new DraftOutcome(entry, account.Alias, message, warnings);
            }, ct);
        }
        catch (Exception e) when (appending && e is MailError { Code: "network" or "too_large" or "journal_unusable" or "busy" } or OperationCanceledException && appending)
        {
            throw Unknown(e);
        }
    }

    private JournalEntry? Earlier(Account account, DraftRequest request, string hash) =>
        journal.Find(account.Tag, request.RequestId) is not { } entry ? null
        : entry.RequestHash == hash ? entry
        : throw MailError.InvalidArgument("This requestId was used for another draft. Use a new one.");

    private static string RefFor(Account account, UniqueId uid) =>
        new MessageRef(account.Alias, account.Tag, account.DraftsFolder!, uid.Validity, uid.Id).ToString();

    private static async Task<UniqueId?> FindAsync(ImapClient client, string path, string messageId, CancellationToken ct)
    {
        var folder = await Folders.OpenReadOnlyAsync(client, path, ct);
        var found = await folder.SearchAsync(SearchQuery.HeaderContains("Message-Id", messageId), ct);
        return found.Count == 1 ? new UniqueId(folder.UidValidity, found[0].Id) : null;
    }

    private static MailError NoDraftsFolder(Exception? cause) => new("no_drafts_folder",
        "The folder for drafts is not set or no longer exists. The user can choose it in a terminal with: mailmcp account allow <name> draft", cause);

    private static MailError Unknown(Exception? cause) => new("unknown_outcome",
        "The connection was lost while saving, so the draft may or may not exist. Wait a minute and repeat the call with the same requestId; that never saves it twice.", cause);
}
