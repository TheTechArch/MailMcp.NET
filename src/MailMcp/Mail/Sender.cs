using System.Collections.Concurrent;
using System.Globalization;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
using MailKit;
using MailMcp.Accounts;
using MailMcp.Content;
using MailMcp.Policy;
using MimeKit;

namespace MailMcp.Mail;

/// <param name="SentCopy">saved, not_saved_here (the user chose that), failed or unknown.</param>
/// <param name="Draft">moved_to_trash, still_in_drafts or unknown.</param>
/// <param name="Refused">Recipients who are not on the list of allowed ones.</param>
/// <param name="Added">The new recipient the user typed, now on the list, also when the email was not sent after all.</param>
internal sealed record SendOutcome(
    string Account, string DraftId, SendState State, MailError? Reason, string? MessageId = null, string? SentCopy = null, string? Draft = null,
    bool Repeated = false, IReadOnlyList<string>? Refused = null, string? Added = null);

/// <param name="Key">Handed to the client and back. It means nothing outside this process.</param>
/// <param name="Hash">Of the exact message the user is asked about. For the tests; it is not handed out.</param>
/// <param name="NewRecipient">Not on the list yet. The user allows it by typing it in the question.</param>
internal sealed record Question(string Key, string Text, string Hash, string? NewRecipient = null);

/// <summary>
/// Sends a draft that this program made and nobody has changed, after the client has reported that the user approved
/// exactly this email (ADR-0009). An approval can come from a script, so the allowlist and the limits are what holds.
/// </summary>
[SupportedOSPlatform("windows")]
internal sealed class Sender(Gate gate, Connections connections, Journal journal, SendLog log, Organizer organizer, TimeProvider? time = null)
{
    public const string Approve = "Send this email";
    public const string Refuse = "Do not send";

    internal const int MaxTextShown = 6000;
    private static readonly TimeSpan ApprovalTime = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan AfterSending = TimeSpan.FromSeconds(60);

    private readonly TimeProvider _time = time ?? TimeProvider.System;

    /// <summary>What was asked. Kept here and not in the client, so that a changed or repeated answer finds nothing.</summary>
    private readonly ConcurrentDictionary<string, Pending> _pending = new();

    private sealed record Pending(string AccountTag, string DraftId, string Hash, string ContentHash, DateTimeOffset Date, string Boundary, long AskedAt, string Question, string? NewRecipient);

    /// <summary>Checks everything that can be checked before disturbing the user.</summary>
    public async Task<(SendOutcome? Outcome, Question? Question)> AskAsync(string draftId, CancellationToken ct)
    {
        var (grant, entry) = Own(draftId);
        if (Earlier(grant.Account, entry) is { } earlier)
        {
            return (earlier, null);
        }

        Submission.SenderAddress(grant.Account);

        var outgoing = await LoadAsync(grant, entry, ct);
        var newRecipient = NewRecipient(grant.Account, outgoing);
        if (Problem(grant.Account, entry, outgoing, newRecipient) is { } problem)
        {
            return (problem, null);
        }

        // The text, links and pictures of a formatted email must all be in the question, or the user approves something unseen.
        if (outgoing.Html is { } html && TextExtractor.ShowInvisible(HtmlMail.ToText(html, question: true), out _).Length > MaxTextShown)
        {
            throw new MailError("too_long_to_show", "This formatted email is too long to show in full in the question, so it cannot be sent from here. The draft is kept, and the user can send it in their mail program, or you can make a shorter one.");
        }

        // Only now is it certain that the draft has this content.
        if (Earlier(grant.Account, entry, outgoing.ContentHash) is { } same)
        {
            return (same, null);
        }

        var date = DateTimeOffset.FromUnixTimeSeconds(_time.GetUtcNow().ToUnixTimeSeconds()).ToLocalTime();
        var boundary = "=-" + RandomNumberGenerator.GetString("ABCDEFGHJKLMNPQRSTUVWXYZabcdefghijkmnpqrstuvwxyz23456789", 24);
        var (_, hash, _) = outgoing.Build(date, boundary);

        var question = log.Ask(grant.Account.Tag, draftId, outgoing.ContentHash, entry.Created);

        // Earlier questions stay for as long as the program runs, so that a no to one of them always counts. A yes does
        // not: it is too late, or the list refuses it. The limit on questions keeps this small.
        var key = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(24));
        _pending[key] = new(grant.Account.Tag, draftId, hash, outgoing.ContentHash, date, boundary, _time.GetTimestamp(), question, newRecipient);
        return (null, new(key, Describe(grant.Account, outgoing, entry.Warnings ?? [], newRecipient), hash, newRecipient));
    }

    /// <summary>Not by the time of day, which can be changed.</summary>
    private bool IsLate(Pending pending) => _time.GetElapsedTime(pending.AskedAt) > ApprovalTime;

    /// <param name="approved">True: the user chose to send. False: said no. Null: closed the question, or it is unclear.</param>
    /// <param name="typed">What the user typed to allow a new recipient.</param>
    public async Task<SendOutcome> AnswerAsync(string draftId, string key, bool? approved, CancellationToken ct, string? typed = null)
    {
        // Taken out first, so that one answer works once, also when two arrive together.
        if (!_pending.TryRemove(key, out var pending) || pending.DraftId != draftId || (approved != false && IsLate(pending)))
        {
            throw new MailError("approval_expired", "The approval is too old, was used already, or belongs to another draft, so nothing was sent because of it. Call the tool again to ask the user once more.");
        }

        var (grant, entry) = Own(draftId);
        var account = grant.Account;
        if (approved == false)
        {
            // Another session may have sent it before the user said no here.
            SendEntry? earlierSend;
            try
            {
                earlierSend = log.Decline(account.Tag, draftId, pending.ContentHash);
            }
            catch
            {
                // The no was not saved, so the same answer may be given again.
                _pending.TryAdd(key, pending);
                throw;
            }

            return earlierSend is { } tooLate ? Repeated(account, entry, tooLate) : new(account.Alias, draftId, SendState.NotSent,
                new("approval_declined", "The user said no. The draft is kept. Do not ask again. Ask the user in the conversation what they want changed."));
        }

        if (Earlier(account, entry, pending.ContentHash) is { } earlier)
        {
            return earlier;
        }

        if (approved is null)
        {
            return new(account.Alias, draftId, SendState.NotSent,
                new("approval_cancelled", "The question was closed without an answer, or could not be shown. The draft is kept. The user can also send it in their mail program."));
        }

        // A setting or a script can accept a question for the user, but it does not type the address. The question says
        // that nothing is sent without it, so that holds also when the address was allowed elsewhere meanwhile.
        if (pending.NewRecipient is { } asked && !IsTyped(typed, asked))
        {
            return new(account.Alias, draftId, SendState.NotSent, new("recipient_not_confirmed",
                "The user did not type the new recipient's address, or typed another one. Nothing was sent, and nobody was added to the list. The draft is kept. Ask the user whether to try again."));
        }

        // Read again: it may have been changed or deleted while the user was reading the question.
        var outgoing = await LoadAsync(grant, entry, ct);
        if (Problem(account, entry, outgoing, pending.NewRecipient) is { } problem)
        {
            return problem;
        }

        var (message, hash, size) = outgoing.Build(pending.Date, pending.Boundary);
        if (hash != pending.Hash || account.Tag != pending.AccountTag)
        {
            throw Changed(null);
        }

        SubmissionResult result;
        string? added = null;
        using (log.OneAtATime(account.Tag))
        {
            if (pending.NewRecipient is { } adding && account.AllowedRecipients?.Allows(adding) != true)
            {
                // Only for the question that still counts: not after a no or a newer question in another session.
                log.DemandCurrent(account.Tag, draftId, outgoing.ContentHash, entry.Created, pending.Question);
                var others = outgoing.Recipients.Select(r => r.Address).Where(a => !SameAddress(a, adding)).ToList();
                var allowed = gate.AllowRecipient(account, adding, others);

                // Read again, so that the checks below see the change, and those made elsewhere meanwhile.
                (grant, entry) = Own(draftId);
                account = grant.Account;
                if (!allowed && Problem(account, entry, outgoing, adding) is { } removed)
                {
                    return removed;
                }

                added = allowed ? adding.ToLowerInvariant() : null;
                if (account.Tag != pending.AccountTag || Problem(account, entry, outgoing) is { } after)
                {
                    throw Changed(null);
                }
            }

            // A process that ends from here on leaves the draft as possibly sent.
            log.Begin(account.Tag, draftId, outgoing.ContentHash, entry.Created, pending.Question);
            result = await Submission.SendAsync(account, message, size, outgoing.Recipients, grant.Recheck, connections.CertificateCheckForTests, ct);
            FinishQuietly(account, draftId, result.PasswordRefused ? SendState.SignInRefused : result.State);
        }

        if (result.State != SendState.Accepted)
        {
            return new(account.Alias, draftId, result.State, result.Reason, message.MessageId, Added: added);
        }

        // The email is gone. Nothing below may make that look like a failure, and the caller giving up must not stop it.
        using var limited = new CancellationTokenSource(AfterSending);
        var copy = account.Outgoing!.SaveCopy ? await SaveCopyAsync(grant, message, limited.Token) : "not_saved_here";
        var draft = await ClearDraftAsync(account, entry, limited.Token);
        return new(account.Alias, draftId, SendState.Accepted, null, message.MessageId, copy, draft, Added: added);
    }

    /// <summary>When this fails, the list still says that the draft may have been sent, which is the safe side.</summary>
    private void FinishQuietly(Account account, string draftId, SendState state)
    {
        try
        {
            log.Finish(account.Tag, draftId, state);
        }
        catch (Exception)
        {
            // Whatever went wrong with the list, the user must hear what the mail server said.
        }
    }

    private (Grant Grant, JournalEntry Entry) Own(string draftId)
    {
        if (journal.FindDraft(draftId) is not { Saved: true, Ref: not null, ContentHash: not null } entry
            || gate.Accounts().FirstOrDefault(a => a.Tag == entry.AccountTag) is not { } account)
        {
            throw new MailError("draft_not_ours", "This is not a draft that can be sent from here. Only drafts made with mail_create_draft can be sent, and not those made with an older version of this program. The user can send it in their mail program.");
        }

        return (gate.Demand(account.Alias, Capability.Send), entry);
    }

    /// <param name="content">Only when the draft was read and has it. What the list of drafts says about it proves nothing.</param>
    private SendOutcome? Earlier(Account account, JournalEntry entry, string? content = null) =>
        log.Earlier(account.Tag, entry.DraftId, content) is { } earlier ? Repeated(account, entry, earlier) : null;

    private static SendOutcome Repeated(Account account, JournalEntry entry, SendEntry earlier) =>
        earlier.State == SendState.Accepted
            ? new(account.Alias, entry.DraftId, SendState.Accepted, null, entry.MessageId, Repeated: true)
            : new(account.Alias, entry.DraftId, SendState.Unknown, new("unknown_outcome",
                "An earlier attempt may have sent this email. It is not sent again. Ask the user to look in Sent, or to ask the recipient."), entry.MessageId, Repeated: true);

    private static bool IsTyped(string? typed, string address)
    {
        try
        {
            return typed is not null && DraftText.IsUsable(typed.Trim()) && SameAddress(typed.Trim(), address);
        }
        catch (Exception e) when (e is ParseException or ArgumentException)
        {
            return false;
        }
    }

    /// <summary>A domain with other letters than a-z comes back from a saved draft in its encoded form.</summary>
    private static bool SameAddress(string a, string b) =>
        new MailboxAddress("", a).GetAddress(idnEncode: true).Equals(new MailboxAddress("", b).GetAddress(idnEncode: true), StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// One recipient that is not on the list may be allowed in the question, and only as an exact address. More than one
    /// new address at once is more than a user checks carefully.
    /// </summary>
    internal static string? NewRecipient(Account account, Outgoing outgoing) =>
        outgoing.Recipients.Select(r => r.Address).Where(a => account.AllowedRecipients?.Allows(a) != true).Distinct(StringComparer.OrdinalIgnoreCase).ToList()
            is [var single] && !single.StartsWith('@') && Cli.AccountCommands.RecipientProblem(single) is null && single.All(c => c > ' ' && c < 127)
            ? single : null;

    /// <param name="alsoAllowed">The new recipient the user is asked about.</param>
    private static SendOutcome? Problem(Account account, JournalEntry entry, Outgoing outgoing, string? alsoAllowed = null)
    {
        if (outgoing.ContentHash != entry.ContentHash || !SameAddress(outgoing.From.Address, account.Address))
        {
            throw Changed(null);
        }

        var recipients = outgoing.Recipients;
        if (recipients.Count is 0 or > SendLog.MaxRecipients || recipients.Any(r => !DraftText.IsUsable(r)))
        {
            throw new MailError("too_many_recipients", $"An email can be sent to at most {SendLog.MaxRecipients} recipients from here. The draft is kept, and the user can send it in their mail program.");
        }

        var refused = recipients.Select(r => r.Address)
            .Where(a => account.AllowedRecipients?.Allows(a) != true && !(alsoAllowed is not null && SameAddress(a, alsoAllowed))).ToList();
        return refused.Count == 0 ? null : new(account.Alias, entry.DraftId, SendState.NotSent, new("recipient_not_allowed",
            $"The user has not allowed sending to these recipients, and only one new recipient at a time can be allowed when sending. Show the user the addresses and let them check them. The user can send a draft with one new recipient and allow it in the question, or allow them in a terminal with: {Command(account)} <address>. They can also send the draft in their mail program."),
            Refused: refused);
    }

    /// <summary>With the whole path, because the program is seldom on the PATH.</summary>
    private static string Command(Account account) =>
        Environment.ProcessPath is { } path && Path.GetFileName(path).Equals("mailmcp.exe", StringComparison.OrdinalIgnoreCase)
            ? $"& \"{path}\" recipients add {account.Alias}"
            : $"mailmcp recipients add {account.Alias}";

    private async Task<Outgoing> LoadAsync(Grant grant, JournalEntry entry, CancellationToken ct)
    {
        try
        {
            // The list of drafts is a plain file. It must not point at another account or at mail outside the drafts folder.
            var reference = MessageRef.Parse(entry.Ref!);
            if (reference.Tag != grant.Account.Tag || reference.Folder != grant.Account.DraftsFolder)
            {
                throw Changed(null);
            }

            return await connections.RunAsync(grant, async (client, token) =>
            {
                var (folder, summary) = await Folders.OpenMessageAsync(client, reference, new(MessageSummaryItems.UniqueId | MessageSummaryItems.Flags), token);
                using var message = await folder.GetMessageAsync(summary.UniqueId, token);
                return Outgoing.Read(message) ?? throw Changed(null);
            }, ct, files: true);
        }
        catch (Exception e) when (e is MailError { Code: "stale_reference" or "folder_not_found" } or MessageNotFoundException or FormatException)
        {
            throw Changed(e);
        }
    }

    private async Task<string> SaveCopyAsync(Grant grant, MimeMessage message, CancellationToken ct)
    {
        if (grant.Account.SentFolder is not { } sent)
        {
            return "failed";
        }

        var begun = false;
        try
        {
            return await connections.RunAsync(grant, async (client, token) =>
            {
                // This runs again when the connection was lost, and must not save a second copy then.
                if (begun)
                {
                    return "unknown";
                }

                // A folder made later under the same name may have another purpose.
                var now = await Folders.ValidityAsync(client, [sent], token);
                if (!now.TryGetValue(sent, out var validity) || grant.Account.FolderValidity?.GetValueOrDefault(sent) != validity
                    || !Folders.IsUsableForSent(grant.Account, await Folders.ListAsync(client, token), sent))
                {
                    return "failed";
                }

                var folder = await Folders.FindAsync(client, sent, token);
                grant.Recheck();
                begun = true;
                await folder.AppendAsync(Outgoing.Format, new AppendRequest(message, MessageFlags.Seen), token);
                return "saved";
            }, ct, files: true);
        }
        catch (MailError e) when (e.Code == "server_refused")
        {
            return "failed";
        }
        catch (Exception)
        {
            return begun ? "unknown" : "failed";
        }
    }

    /// <summary>A draft that stays could be sent a second time by hand. Moving it needs the permission for Trash.</summary>
    private async Task<string> ClearDraftAsync(Account account, JournalEntry entry, CancellationToken ct)
    {
        const string Still = "still_in_drafts";
        if (!account.Capabilities.HasFlag(Capability.Trash))
        {
            return Still;
        }

        try
        {
            var reference = MessageRef.Parse(entry.Ref!);
            var (changes, _) = await organizer.TrashAsync(gate.Demand(reference, Capability.Trash), [reference], ct);
            return changes is [{ Outcome: var outcome }] ? outcome switch
            {
                "done" => "moved_to_trash",
                "unknown" => "unknown",

                // Gone, so somebody else has moved or deleted it.
                _ => changes[0].Reason?.Code == "stale_reference" ? "unknown" : Still,
            } : "unknown";
        }
        catch (MailError)
        {
            // Refused before anything was moved. What happens later is reported as an outcome.
            return Still;
        }
        catch (Exception)
        {
            return "unknown";
        }
    }

    /// <summary>
    /// Written here and not by the assistant (SEC-18). The address comes before the name, because a name can look like
    /// another address. Each line of the text is marked, so that it cannot pass for one of ours.
    /// </summary>
    internal static string Describe(Account account, Outgoing mail, IReadOnlyList<string> warnings, string? newRecipient = null)
    {
        var hidden = 0;
        var text = new StringBuilder();
        foreach (var to in mail.To)
        {
            text.Append("To: ").Append(Person(to)).Append(New(to)).Append('\n');
        }

        foreach (var cc in mail.Cc)
        {
            text.Append("Cc: ").Append(Person(cc)).Append(New(cc)).Append('\n');
        }

        text.Append("From: ").Append(Person(mail.From)).Append('\n');
        text.Append("Account: ").Append(account.Alias).Append('\n');
        text.Append("Subject: ").Append(Line(mail.Subject)).Append('\n');
        if (mail.Files.Count == 0)
        {
            text.Append("Attachments: none\n");
        }

        foreach (var file in mail.Files)
        {
            text.Append(CultureInfo.InvariantCulture, $"Attachment: {Line(file.Name)} ({Math.Max(1, file.Content.Length / 1024)} KB)\n");
        }

        foreach (var warning in DraftText.ForUser(warnings))
        {
            text.Append("Note: ").Append(warning).Append('\n');
        }

        if (mail.Html is { } html)
        {
            text.Append("Note: This email is formatted (HTML). All of its text is shown below, also text that may be styled to be hard to see, with the address of every link and picture.\n");
            if (HtmlMail.MisleadingLinks(html) is > 0 and var misleading)
            {
                text.Append(CultureInfo.InvariantCulture, $"Note: {misleading} links show an address that is not where they lead. Compare each with its [link: ...].\n");
            }

            if (HtmlMail.Images(html).Count is > 0 and var pictures)
            {
                text.Append(CultureInfo.InvariantCulture, $"Note: {pictures} pictures are loaded from the internet when the email is opened, so their owner can see when it is read.\n");
            }
        }

        var body = Show(mail.Html is null ? mail.Text : HtmlMail.ToText(mail.Html, question: true));
        if (hidden > 0)
        {
            text.Append("Note: This email has characters that cannot be seen and may change how the text reads. They are shown here as [U+...].\n");
        }

        var cut = body.Length > MaxTextShown;
        text.Append(cut
            ? $"\nONLY THE FIRST {MaxTextShown} OF {body.Length} CHARACTERS ARE SHOWN. Read the rest in your Drafts folder before you send.\n\n"
            : "\nText:\n\n");
        foreach (var line in (cut ? body[..MaxTextShown] : body).Split('\n'))
        {
            text.Append("> ").Append(line).Append('\n');
        }

        var first = newRecipient is null ? "" :
            $"NEW RECIPIENT: {Line(newRecipient)} is not on the list of recipients for {account.Alias}.\n"
            + "To allow this address from now on and send, choose \"Send this email\" and type the address in the field below. "
            + "If you do not know this address, or it only looks like one you know, choose \"Do not send\".\n\n";
        // Repeated at the end, next to the field, because the text of the email comes between.
        var last = newRecipient is null ? "" :
            $"\n\nTO SEND: choose \"Send this email\" AND type {Line(newRecipient)} in the field below. Without the address, nothing is sent.";
        return "Send this email? Check the recipients and the text.\n\n" + first + text.ToString().TrimEnd('\n') + last;

        string Show(string value)
        {
            var visible = TextExtractor.ShowInvisible(value, out var found);
            hidden += found;
            return visible;
        }

        // Never cut: the end of a file name says what kind of file it is.
        string Line(string value) => Show(value).ReplaceLineEndings(" ").Replace('\t', ' ').Trim();

        string New(MailboxAddress person) => newRecipient is not null && SameAddress(person.Address, newRecipient) ? " [NEW]" : "";

        string Person(MailboxAddress person) =>
            string.IsNullOrWhiteSpace(person.Name) ? person.Address : $"{person.Address} (named \"{Line(person.Name)}\")";
    }

    private static MailError Changed(Exception? cause) => new("draft_changed",
        "The draft has been changed, moved or deleted since it was made, so it was not sent. If the user changed it, they can send it in their mail program. Otherwise make a new draft.", cause);
}
