using System.ComponentModel;
using System.Globalization;
using System.Runtime.Versioning;
using System.Text.Json;
using MailMcp.Accounts;
using MailMcp.Content;
using MailMcp.Mail;
using MailMcp.Policy;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace MailMcp.Tools;

/// <summary>
/// The MCP tools. Contracts: docs/architecture/mcp-tool-catalog.md. Everything a sender wrote goes under
/// <c>untrusted</c> (SEC-08).
/// </summary>
[SupportedOSPlatform("windows")]
internal sealed class MailTools(Gate gate, Connections connections, Journal journal, SendLog sendLog)
{
    private const int MaxRefs = 10;
    private const int MaxAttachmentsListed = 30;
    private const int MaxRecipientsListed = 30;
    private const string ApprovalName = "approval";
    private const string DecisionName = "decision";
    private const string AllowName = "newRecipient";

    private readonly Search _search = new(gate, connections);
    private readonly Reader _reader = new(gate, connections);
    private readonly Attachments _attachments = new(gate, connections);
    private readonly Organizer _organizer = new(connections, journal);
    private readonly Sender _sender = new(gate, connections, journal, sendLog, new Organizer(connections, journal));

    [Description("List the configured email accounts and what you may do with each. Call this first if you do not know the account name.")]
    public CallToolResult ListAccounts() => Answer.Json(new
    {
        items = gate.Accounts().Select(a => new
        {
            account = a.Alias,
            address = a.Address,
            capabilities = Names(a, allowed: true),
            notAllowed = Names(a, allowed: false),
            attachFrom = a.Capabilities.HasFlag(Capability.Attach) ? a.OutboxFolder : null,
            sendTo = a.Capabilities.HasFlag(Capability.Send) ? (a.AllowedRecipients ?? []).Take(MaxRecipientsListed) : null,
            moreSendTo = a.Capabilities.HasFlag(Capability.Send) && a.AllowedRecipients?.Count > MaxRecipientsListed ? a.AllowedRecipients.Count - MaxRecipientsListed : (int?)null,
        }),
        howToAllow = "The user can allow more in a terminal with: mailmcp account allow <account> <capability>",
    });

    private static IEnumerable<string> Names(Account account, bool allowed) =>
        Enum.GetValues<Capability>().Where(c => c != Capability.None && account.Capabilities.HasFlag(c) == allowed).Select(c => c.ToString().ToLowerInvariant());

    [Description("List folders of one account with their role, such as inbox, sent, archive or junk.")]
    public async Task<CallToolResult> ListFolders(
        [Description("Account name")] string account,
        [Description("Only folders whose path contains this")] string? contains = null,
        CancellationToken ct = default)
    {
        var folders = await connections.RunAsync(gate.Demand(account, Capability.Read), Folders.ListAsync, ct);
        var budget = new Budget();
        var wanted = folders.Where(f => contains is null || f.Path.Contains(contains, StringComparison.OrdinalIgnoreCase)).ToList();
        var items = wanted.Select(f => new { folder = f.Path, role = f.Role, roleIsGuess = f.Guessed ? true : (bool?)null })
            .TakeWhile(budget.Fits).ToList();
        return Answer.Json(new { items, notShown = wanted.Count > items.Count ? wanted.Count - items.Count : (int?)null });
    }

    [Description("Find emails by sender, subject, text, date, Message-ID, or unread or flagged state, in one or more folders and accounts. Returns short entries, roughly newest first. Name only the accounts the user means: search words are sent to each one's mail provider. Use limit 0 to only count. Text matching is done by the mail server and can differ between providers.")]
    public async Task<CallToolResult> SearchMail(
        [Description("Account names. Required when several are set up")] string[]? accounts = null,
        [Description("Folder paths, or roles: inbox, sent, archive, drafts, junk, trash, all. Default inbox, at most 10")] string[]? folders = null,
        [Description("Part of the sender's name or address")] string? from = null,
        [Description("Part of a recipient's name or address")] string? to = null,
        [Description("Part of the subject")] string? subject = null,
        [Description("Words anywhere in the message. Covers the last 90 days unless since is given")] string? text = null,
        [Description("Exact Message-ID. Searches inbox, sent, archive and all mail unless folders is given")] string? messageId = null,
        [Description("First day, YYYY-MM-DD, in the user's time zone")] string? since = null,
        [Description("Day after the last one, YYYY-MM-DD")] string? before = null,
        bool? unread = null,
        bool? flagged = null,
        [Description("Attached files. Images embedded in the text do not count; entries show them as embeddedImageCount")] bool? hasAttachments = null,
        [Description("Entries per page, 0 to 50")] int limit = 20,
        [Description("nextCursor from the previous page, with the same filters")] string? cursor = null,
        CancellationToken ct = default)
    {
        if (limit is < 0 or > 50)
        {
            throw MailError.InvalidArgument("limit must be between 0 and 50.");
        }

        var request = new SearchRequest
        {
            Accounts = gate.Choose(accounts),
            Folders = folders,
            From = Term(from, nameof(from)),
            To = Term(to, nameof(to)),
            Subject = Term(subject, nameof(subject)),
            Text = Term(text, nameof(text)),
            MessageId = Term(messageId, nameof(messageId)),
            Since = Day(since, nameof(since)),
            Before = Day(before, nameof(before)),
            Unread = unread,
            Flagged = flagged,
            HasAttachments = hasAttachments,
            Limit = limit,
        };

        var budget = new Budget();
        var page = await _search.RunAsync(request, cursor, m => budget.Fits(Entry(m, null)), ct);

        var seen = new Dictionary<string, string>();
        var items = page.Messages.Select(m =>
        {
            var duplicateOf = m.MessageId is { Length: > 0 } id && !seen.TryAdd(id, m.Ref.ToString()) ? seen[id] : null;
            return Entry(m, duplicateOf);
        }).ToList();

        return Answer.Json(new
        {
            items,
            nextCursor = page.NextCursor,
            searched = page.Folders.Select(f => new { account = f.Account, folder = f.Folder, matchCount = f.MatchCount, isEstimate = f is { MatchCount: not null, IsEstimate: true } ? true : (bool?)null }),
            searchedSince = page.AssumedSince?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            errors = page.Failures.Count == 0 ? null : page.Failures.Select(f => new { account = f.Account, folder = f.Folder, code = f.Code, nextStep = f.NextStep }),
        });
    }

    [Description("Read the text of up to 10 emails by ref; usually about 4 long ones fit in one answer. Does not mark them as read. Long texts are cut; continue with offset.")]
    public async Task<CallToolResult> Read(
        [Description("1 to 10 refs, copied exactly from a search")] string[] refs,
        [Description("Characters of text per email, 200 to 10000")] int maxChars = 4000,
        [Description("Continue a long text here, from nextOffset. One ref only")] int offset = 0,
        [Description("Keep quoted earlier messages")] bool includeQuoted = false,
        [Description("Include Message-ID, In-Reply-To, References, List-Unsubscribe and Reply-To")] bool headers = false,
        CancellationToken ct = default)
    {
        if (refs is not { Length: >= 1 and <= MaxRefs })
        {
            throw MailError.InvalidArgument($"Give 1 to {MaxRefs} refs.");
        }

        if (maxChars is < 200 or > 10000 || offset < 0 || (offset > 0 && refs.Length > 1))
        {
            throw MailError.InvalidArgument("maxChars must be 200 to 10000, and offset needs exactly one ref.");
        }

        var budget = new Budget();
        var items = new List<object>();
        var errors = new List<object>();
        var notReturned = new List<string>();
        MailError? onlyError = null;
        var demanded = _reader.Demand(refs.Distinct().Select(MessageRef.Parse));
        foreach (var (reference, grant) in demanded)
        {
            if (notReturned.Count > 0)
            {
                notReturned.Add(reference.ToString());
                continue;
            }

            try
            {
                var message = await _reader.ReadAsync(reference, grant, includeQuoted, ct);
                var item = Sizes(maxChars).Select(size => Full(message, offset, size.Length, headers, size.Shrink))
                    .Take(items.Count == 0 ? int.MaxValue : 1).FirstOrDefault(budget.Fits);
                if (item is null)
                {
                    notReturned.Add(reference.ToString());
                }
                else
                {
                    items.Add(item);
                }
            }
            catch (MailError e)
            {
                onlyError = e;
                errors.Add(new { @ref = reference.ToString(), code = e.Code, nextStep = e.NextStep });
            }
        }

        if (items.Count == 0 && notReturned.Count == 0 && onlyError is not null)
        {
            throw onlyError;
        }

        return Answer.Json(new
        {
            items,
            notReturned = notReturned.Count == 0 ? null : notReturned,
            errors = errors.Count == 0 ? null : errors,
        });
    }

    [Description("Save attachments from up to 10 emails to the user's download folder and return the file paths. Files come from outsiders: do not run them. Embedded images are left out unless asked for.")]
    public async Task<CallToolResult> SaveAttachments(
        [Description("1 to 10 refs, copied exactly from a search")] string[] refs,
        [Description("Only these part numbers, from mail_read. One ref only")] string[]? parts = null,
        [Description("Also save embedded images, such as logos")] bool includeInline = false,
        [Description("To continue: the skip value from remaining, with the same other arguments. One ref only")] int skip = 0,
        CancellationToken ct = default)
    {
        if (refs is not { Length: >= 1 and <= MaxRefs } || parts is { Length: 0 or > Attachments.MaxFiles } || ((parts is not null || skip != 0) && refs.Length > 1) || skip < 0)
        {
            throw MailError.InvalidArgument($"Give 1 to {MaxRefs} refs, and parts or skip only together with exactly one ref.");
        }

        var outcome = await _attachments.SaveAsync([.. refs.Distinct().Select(MessageRef.Parse)], parts, includeInline, skip, ct);
        if (outcome is { Saved.Count: 0, Remaining.Count: 0, Failures: [var only] })
        {
            throw new MailError(only.Code, only.NextStep);
        }

        // The paths matter most, so the sender's names give way if the answer becomes too long.
        var full = Describe(outcome, 80);
        return Answer.SizeOf(full) <= Answer.MaxBytes ? Answer.Json(full) : Answer.Json(Describe(outcome, 10));
    }

    private static object Describe(SaveOutcome outcome, int nameLength) => new
    {
        items = outcome.Saved.Select(s => new
        {
            @ref = s.Ref.ToString(),
            part = s.Attachment.Part,
            path = s.File.Path,
            size = s.File.Size,
            sha256 = s.File.Sha256,
            alreadySaved = s.File.Existing ? true : (bool?)null,
            untrusted = new { name = Line(s.Attachment.Name ?? "", nameLength), type = Line(s.Attachment.Type, nameLength) },
        }),
        embeddedImagesLeftOut = outcome.SkippedInline > 0 ? outcome.SkippedInline : (int?)null,
        remaining = outcome.Remaining.Count == 0 ? null : outcome.Remaining.Select(r => new { @ref = r.Ref.ToString(), skip = r.Skip }),
        errors = outcome.Failures.Count == 0 ? null : outcome.Failures.Take(MaxRefs)
            .Select(f => new { @ref = f.Ref.ToString(), part = f.Part, code = f.Code, nextStep = f.NextStep }),
        moreErrors = outcome.Failures.Count > MaxRefs ? outcome.Failures.Count - MaxRefs : (int?)null,
    };

    [Description("Save a draft in the user's Drafts folder: a new email, a reply, a reply to all, or a forward. This does NOT send it; the user checks and sends it in their mail program, or you use mail_send_draft, if you have that tool. Use a new requestId for each new draft, and the same one when repeating a call. Tell the user which recipients and attachments the draft has. To correct a draft you made, create a new one and move the old one to Trash with mail_trash, if you have that tool.")]
    public async Task<CallToolResult> CreateDraft(
        [Description("Your own name for this draft: 8 to 64 letters, digits, - or _")] string requestId,
        [Description("new, reply, reply_all or forward")] string kind,
        [Description("Plain text. Leave empty when you give html. May be empty for forward. A signature is not added")] string body,
        [Description("Account name. For new only")] string? account = null,
        [Description("The email to answer or forward, copied exactly from a search. Not for new")] string? @ref = null,
        [Description("Recipients. In a reply, these are added to the ones it already has")] string[]? to = null,
        [Description("Copy recipients")] string[]? cc = null,
        [Description("Required for new. Otherwise the original subject is kept if you leave this out")] string? subject = null,
        [Description("Put the original text below, as mail programs do")] bool quoteOriginal = true,
        [Description("Names of files to attach, such as prices.pdf. They must be in the folder shown as attachFrom by mail_list_accounts")] string[]? attachments = null,
        [Description("For forward: also send on the attachments of the original")] bool includeOriginalAttachments = false,
        [Description("Only when the user wants a formatted email: its HTML, instead of body. Inline styles, tables and pictures from https addresses are kept; scripts, forms, style blocks, styles that hide or move text, and other addresses are removed. The plain-text version is made from it")] string? html = null,
        CancellationToken ct = default)
    {
        DraftKind? parsed = kind switch { "new" => DraftKind.New, "reply" => DraftKind.Reply, "reply_all" => DraftKind.ReplyAll, "forward" => DraftKind.Forward, _ => null };
        if (parsed is not { } draftKind)
        {
            throw MailError.InvalidArgument("kind must be new, reply, reply_all or forward.");
        }

        if (requestId is not { Length: >= 8 and <= 64 } || !requestId.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_'))
        {
            throw MailError.InvalidArgument("requestId must be 8 to 64 letters, digits, - or _.");
        }

        if (draftKind == DraftKind.New ? account is null || @ref is not null || subject is null : @ref is null || account is not null)
        {
            throw MailError.InvalidArgument("new needs account and subject. The others need ref, and no account.");
        }

        if (draftKind != DraftKind.Forward ? includeOriginalAttachments : !quoteOriginal && !includeOriginalAttachments)
        {
            throw MailError.InvalidArgument("includeOriginalAttachments is only for forward. A forward needs the original text, its attachments, or both.");
        }

        if (attachments is { Length: > Outbox.MaxFiles } || attachments?.Any(string.IsNullOrWhiteSpace) == true)
        {
            throw MailError.InvalidArgument($"attachments must be at most {Outbox.MaxFiles} file names.");
        }

        if (html is not null && (!string.IsNullOrEmpty(body) || html.Length > HtmlMail.MaxLength || html.Any(c => char.IsControl(c) && c is not ('\n' or '\r' or '\t'))))
        {
            throw MailError.InvalidArgument($"With html, leave body empty. html must have at most {HtmlMail.MaxLength} characters.");
        }

        if (body is null || (string.IsNullOrWhiteSpace(body) && draftKind != DraftKind.Forward && html is null) || body.Length > 100_000 || body.Any(c => char.IsControl(c) && c is not ('\n' or '\r' or '\t')))
        {
            throw MailError.InvalidArgument("body must be plain text of at most 100000 characters.");
        }

        var drafts = new Drafts(gate, connections, _reader, _attachments, journal);
        var outcome = await drafts.CreateAsync(new DraftRequest
        {
            RequestId = requestId, Kind = draftKind, Account = account, Ref = @ref is null ? null : MessageRef.Parse(@ref),
            To = to ?? [], Cc = cc ?? [], Subject = Term(subject, nameof(subject)), Body = body, QuoteOriginal = quoteOriginal,
            Attachments = attachments is { Length: > 0 } ? attachments : null, IncludeOriginalAttachments = includeOriginalAttachments, Html = html,
        }, ct);

        // Addresses are never shortened. Names give way, and in the end only the number of files is left.
        foreach (var (people, names) in new[] { (40, 150), (40, 40), (10, 20) })
        {
            var answer = Describe(outcome, people, names);
            if (Answer.SizeOf(answer) <= Answer.MaxBytes)
            {
                return Answer.Json(answer);
            }
        }

        return Answer.Json(Describe(outcome, 0, 0));
    }

    [Description("Ask the user to approve sending a draft you made with mail_create_draft, and send it if they do. Only when the user asked to send it. The question shows the recipients and the text. If one recipient is not on the list, the user can allow it there by typing the address; never type it for them. Outcome accepted means that the mail server took it, not that it has arrived. After unknown, never make a new draft of the same email unless the user says it was not sent.")]
    public async Task<CallToolResult> SendDraft(
        McpServer server, RequestContext<CallToolRequestParams> context,
        [Description("draftId from mail_create_draft")] string draftId,
        CancellationToken ct = default)
    {
        if (draftId is not { Length: > 0 and <= 40 })
        {
            throw MailError.InvalidArgument("draftId must be the one from mail_create_draft.");
        }

        if (context.Params?.RequestState is { } key)
        {
            var answer = context.Params.InputResponses?.TryGetValue(ApprovalName, out var given) == true
                ? given.Deserialize(InputResponse.ElicitResultJsonTypeInfo) : null;
            return Answer.Json(Describe(await _sender.AnswerAsync(draftId, key, Choice(answer), ct, Typed(answer))));
        }

        if (server.ClientCapabilities?.Elicitation?.Form is null)
        {
            throw new MailError("approval_unavailable", "This AI client cannot show the user a question, so nothing can be sent from here. The draft is kept, and the user can send it in their mail program.");
        }

        var (outcome, question) = await _sender.AskAsync(draftId, ct);
        if (question is null)
        {
            return Answer.Json(Describe(outcome!));
        }

        // A required choice without a default, because some clients accept a form without fields by themselves.
        var fields = new Dictionary<string, ElicitRequestParams.PrimitiveSchemaDefinition>
        {
            [DecisionName] = new ElicitRequestParams.UntitledSingleSelectEnumSchema { Title = "Decision", Enum = [Sender.Refuse, Sender.Approve] },
        };
        if (question.NewRecipient is not null)
        {
            // Not required, so that the user can say no without typing.
            fields[AllowName] = new ElicitRequestParams.StringSchema { Title = "New recipient: type the address here to allow it and send", MaxLength = 254 };
        }

        throw new InputRequiredException(new Dictionary<string, InputRequest>
        {
            [ApprovalName] = InputRequest.ForElicitation(new ElicitRequestParams
            {
                Message = question.Text,
                RequestedSchema = new() { Properties = fields, Required = [DecisionName] },
            }),
        }, question.Key);
    }

    /// <summary>Only the exact choice to send counts as yes. Everything unclear is an unanswered question.</summary>
    private static bool? Choice(ElicitResult? answer)
    {
        if (answer?.Action == "decline")
        {
            return false;
        }

        return answer?.Action == "accept" && answer.Content?.TryGetValue(DecisionName, out var choice) == true && choice.ValueKind == JsonValueKind.String
            ? choice.GetString() switch { Sender.Approve => true, Sender.Refuse => false, _ => null }
            : null;
    }

    private static string? Typed(ElicitResult? answer) =>
        answer?.Action == "accept" && answer.Content?.TryGetValue(AllowName, out var typed) == true && typed.ValueKind == JsonValueKind.String
            ? typed.GetString() : null;

    private static object Describe(SendOutcome outcome) => new
    {
        outcome = outcome.State switch { SendState.Accepted => "accepted", SendState.NotSent => "not_sent", _ => "unknown" },
        account = outcome.Account,
        draftId = outcome.DraftId,
        repeated = outcome.Repeated ? true : (bool?)null,
        reason = outcome.Reason?.Code,
        nextStep = outcome.Reason?.NextStep
            ?? outcome.Draft switch
            {
                "still_in_drafts" => "The draft is still in the Drafts folder. Tell the user, so that they do not send it a second time.",
                "unknown" => "The draft may still be in the Drafts folder. Tell the user, so that they do not send it a second time.",
                _ => null,
            },
        messageId = outcome.MessageId,
        sentCopy = outcome.SentCopy,
        draft = outcome.Draft,
        recipientAdded = outcome.Added,
        untrusted = outcome.Refused is null ? null : new { notAllowed = outcome.Refused },
    };

    [Description("Mark up to 50 emails as read or unread, or flag or unflag them. The answer gives the previous state, for undoing it.")]
    public async Task<CallToolResult> SetFlags(
        [Description("1 to 50 refs of one account, copied exactly from a search")] string[] refs,
        [Description("true marks as read, false as unread")] bool? read = null,
        [Description("true flags, false removes the flag")] bool? flagged = null,
        CancellationToken ct = default)
    {
        if (read is null && flagged is null)
        {
            throw MailError.InvalidArgument("Give read, flagged or both.");
        }

        var (grant, parsed) = ForChange(refs, Capability.Organize);
        return Changes(await _organizer.SetFlagsAsync(grant, parsed, read, flagged, ct), null);
    }

    [Description("Move up to 50 emails to another folder, such as the archive, or from junk or Trash back to the inbox. The old refs stop working; use newRef. A move can be undone with newRef, except back into junk, drafts or sent mail, which only the user can do in their mail program. Without newRef, search for the email. To remove emails, use mail_trash.")]
    public async Task<CallToolResult> Move(
        [Description("1 to 50 refs of one account, copied exactly from a search")] string[] refs,
        [Description("inbox, archive, or a folder path exactly as in mail_list_folders")] string to,
        CancellationToken ct = default)
    {
        var (grant, parsed) = ForChange(refs, Capability.Organize);
        var (changes, target) = await _organizer.MoveAsync(grant, parsed, Term(to, nameof(to)) ?? throw MailError.InvalidArgument("Give the folder in to."), ct);
        return Changes(changes, target);
    }

    [Description("Move up to 50 emails to Trash. The mail host may delete them for good after some time. Only for emails the user wants removed. In the Drafts folder it works only for drafts you made. A trashed draft cannot be put back into Drafts with these tools; the user can do that in their mail program.")]
    public async Task<CallToolResult> Trash(
        [Description("1 to 50 refs of one account, copied exactly from a search")] string[] refs,
        CancellationToken ct = default)
    {
        var (grant, parsed) = ForChange(refs, Capability.Trash);
        var (changes, target) = await _organizer.TrashAsync(grant, parsed, ct);
        return Changes(changes, target);
    }

    [Description("Create a mail folder. If it already exists, the answer says created: false.")]
    public async Task<CallToolResult> CreateFolder(
        [Description("Account name")] string account,
        [Description("Name of the new folder, without a path")] string name,
        [Description("Path of the folder to create it in. Left out: at the top")] string? parent = null,
        CancellationToken ct = default)
    {
        var (path, created) = await _organizer.CreateFolderAsync(gate.Demand(account, Capability.Organize), name ?? "", Term(parent, nameof(parent)), ct);
        return Answer.Json(new { account, folder = path, created });
    }

    private (Grant Grant, IReadOnlyList<MessageRef> Refs) ForChange(string[] refs, Capability capability)
    {
        if (refs is not { Length: >= 1 and <= Organizer.MaxMessages })
        {
            throw MailError.InvalidArgument($"Give 1 to {Organizer.MaxMessages} refs.");
        }

        // One message written two ways must not be changed twice.
        List<MessageRef> parsed = [.. refs.Select(MessageRef.Parse)
            .Select(r => r.Folder.Equals("INBOX", StringComparison.OrdinalIgnoreCase) ? r with { Folder = "INBOX" } : r).Distinct()];
        if (parsed.DistinctBy(r => (r.Alias, r.Tag)).Count() > 1 || Answer.SizeOf(refs) > 8000)
        {
            throw MailError.InvalidArgument("Give refs of one account only, and fewer of them if the folder names are long.");
        }

        return (gate.Demand(parsed[0], capability), parsed);
    }

    private static CallToolResult Changes(IReadOnlyList<Change> changes, string? target)
    {
        // When nothing at all was done for one reason, that is an error like any other.
        if (changes.All(c => c.Outcome == "failed") && changes.Select(c => c.Reason!.NextStep).Distinct().Count() == 1)
        {
            throw changes[0].Reason!;
        }

        return Answer.Json(ChangeReport.Build(changes, target));
    }

    private static object Describe(DraftOutcome outcome, int personLength, int fileLength)
    {
        var message = outcome.Message;
        return new
        {
            draftId = outcome.Entry.DraftId,
            @ref = outcome.Entry.Ref,
            account = outcome.Account,
            savedTo = outcome.Entry.Folder,
            repeated = message is null,
            attachmentCount = outcome.Entry.FileCount,
            warnings = outcome.Entry.Warnings ?? [],
            untrusted = message is null ? null : new
            {
                to = People(message.To, personLength),
                cc = People(message.Cc, personLength),
                subject = Line(message.Subject ?? "", 300),
                attachments = outcome.Files.Count == 0 || fileLength == 0 ? null
                    : outcome.Files.Select(f => new { name = Line(f.Name, fileLength), size = f.Content.Length, from = f.FromOriginal ? "original email" : "folder" }),
            },
        };
    }

    /// <summary>The address is never shortened, because the user relies on it. A long name must not push it out.</summary>
    private static IEnumerable<object> People(MimeKit.InternetAddressList list, int nameLength) =>
        list.Mailboxes.Select(a => new { address = a.Address, name = string.IsNullOrEmpty(a.Name) || nameLength == 0 ? null : Line(a.Name, nameLength) });

    private static object Entry(FoundMessage m, string? duplicateOf) => new
    {
        @ref = m.Ref.ToString(),
        received = m.Received.ToLocalTime().ToString("yyyy-MM-ddTHH:mmzzz", CultureInfo.InvariantCulture),
        unread = m.Unread,
        flagged = m.Flagged,
        answered = m.Answered,
        size = m.Size,
        attachmentCount = m.AttachmentCount,
        embeddedImageCount = m.EmbeddedImageCount > 0 ? m.EmbeddedImageCount : (int?)null,
        duplicateOf,
        untrusted = new { from = Line(m.From, 200), subject = Line(m.Subject, 300) },
    };

    /// <summary>
    /// What to try until a message fits. The text becomes shorter first, then everything the sender can make long, so
    /// that some text can always be read.
    /// </summary>
    private static IEnumerable<(int Length, int Shrink)> Sizes(int maxChars)
    {
        foreach (var shrink in new[] { 1, 3, 10 })
        {
            for (var length = maxChars; length >= Math.Min(maxChars, 1000); length = length * 3 / 4)
            {
                yield return (length, shrink);
            }
        }

        yield return (200, 20);
    }

    private static object Full(MessageText m, int offset, int length, bool headers, int shrink)
    {
        string Line(string value, int max) => MailTools.Line(value, Math.Max(max / shrink, 20));
        var listed = MaxAttachmentsListed / shrink;
        var text = m.Text.Text;
        var start = Boundary(text, Math.Min(offset, text.Length));
        var end = Boundary(text, (int)Math.Min((long)start + length, text.Length));
        return new
        {
            @ref = m.Ref.ToString(),
            received = m.Received.ToLocalTime().ToString("yyyy-MM-ddTHH:mmzzz", CultureInfo.InvariantCulture),
            textLength = m.Text.Cut ? (int?)null : text.Length,
            nextOffset = end < text.Length ? end : (int?)null,
            processingLimitReached = m.Text.Cut ? true : (bool?)null,
            quotedTextRemoved = m.Text.QuotedRemoved,
            notices = Notices(m),
            attachments = m.Attachments.Take(listed).Select(a => new
            {
                part = a.Part,
                approximateSize = a.Size,
                inline = a.Inline,
                untrusted = new { name = Line(a.Name ?? "", 150), type = Line(a.Type, 100) },
            }),
            attachmentTotal = m.Attachments.Count > listed ? m.Attachments.Count : (int?)null,
            untrusted = new
            {
                from = Line(m.From, 200),
                to = Line(m.To, 500),
                cc = m.Cc.Length == 0 ? null : Line(m.Cc, 500),
                replyTo = m.ReplyTo is null ? null : Line(m.ReplyTo, 200),
                subject = Line(m.Subject, 300),
                headers = headers ? m.Headers.ToDictionary(h => h.Key, h => Line(h.Value, 1000)) : null,
                body = text[start..end],
            },
        };
    }

    private static List<string> Notices(MessageText m)
    {
        var notices = new List<string>();
        if (m.ReplyTo is not null)
        {
            notices.Add("Replies go to another address than the sender's.");
        }

        if (m.TooManyParts)
        {
            notices.Add($"The email has more than {Parts.Max} parts. Only the first ones are shown.");
        }

        if (m.Text.HiddenRemoved > 0)
        {
            notices.Add($"Hidden text was removed in {m.Text.HiddenRemoved} places.");
        }

        if (m.Text.InvisibleRemoved > 0)
        {
            notices.Add($"{m.Text.InvisibleRemoved} invisible characters were removed.");
        }

        if (m.Text.UnknownCharset)
        {
            notices.Add("The character set is unknown, so some letters may be wrong.");
        }

        return notices;
    }

    /// <summary>Never splits a character that takes two positions.</summary>
    private static int Boundary(string text, int position) =>
        position > 0 && position < text.Length && char.IsLowSurrogate(text[position]) ? position - 1 : position;

    private static string Line(string value, int max)
    {
        var clean = TextExtractor.RemoveInvisible(value.ReplaceLineEndings(" ").Replace('\t', ' '), out _);
        return clean.Length <= max ? clean : clean[..Boundary(clean, max)] + "…";
    }

    private static string? Term(string? value, string name) =>
        string.IsNullOrWhiteSpace(value) ? null
        : value.Length <= 500 && !value.Any(char.IsControl) ? value
        : throw MailError.InvalidArgument($"{name} must be one line of at most 500 characters.");

    private static DateOnly? Day(string? value, string name) =>
        string.IsNullOrWhiteSpace(value) ? null
        : DateOnly.TryParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day) && day.Year is > 1970 and < 2200 ? day
        : throw MailError.InvalidArgument($"{name} must be a date such as 2026-12-31.");
}
