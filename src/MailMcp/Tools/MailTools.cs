using System.ComponentModel;
using System.Globalization;
using MailMcp.Accounts;
using MailMcp.Content;
using MailMcp.Mail;
using MailMcp.Policy;
using ModelContextProtocol.Protocol;

namespace MailMcp.Tools;

/// <summary>
/// The MCP tools. Contracts: docs/architecture/mcp-tool-catalog.md. Everything a sender wrote goes under
/// <c>untrusted</c> (SEC-08).
/// </summary>
internal sealed class MailTools(Gate gate, Connections connections)
{
    private const int MaxRefs = 10;
    private const int MaxAttachmentsListed = 30;

    private readonly Search _search = new(gate, connections);
    private readonly Reader _reader = new(gate, connections);

    [Description("List the configured email accounts and what you may do with each. Call this first if you do not know the account name.")]
    public CallToolResult ListAccounts() => Answer.Json(new
    {
        items = gate.Accounts().Select(a => new
        {
            account = a.Alias,
            address = a.Address,
            capabilities = Enum.GetValues<Capability>().Where(c => c != Capability.None && a.Capabilities.HasFlag(c)).Select(c => c.ToString().ToLowerInvariant()),
        }),
    });

    [Description("List folders of one account with their role, such as inbox, sent, archive or junk.")]
    public async Task<CallToolResult> ListFolders(
        [Description("Account name")] string account,
        [Description("Only folders whose path contains this")] string? contains = null,
        CancellationToken ct = default)
    {
        var folders = await connections.ReadAsync(gate.Demand(account, Capability.Read), Folders.ListAsync, ct);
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
        bool? hasAttachments = null,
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
                var length = maxChars;
                var item = Full(message, offset, length, headers);
                while (!budget.Fits(item))
                {
                    if (items.Count > 0 || length < 100)
                    {
                        notReturned.Add(reference.ToString());
                        item = null;
                        break;
                    }

                    length = length * 3 / 4;
                    item = Full(message, offset, length, headers);
                }

                if (item is not null)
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

    private static object Entry(FoundMessage m, string? duplicateOf) => new
    {
        @ref = m.Ref.ToString(),
        received = m.Received.ToLocalTime().ToString("yyyy-MM-ddTHH:mmzzz", CultureInfo.InvariantCulture),
        unread = m.Unread,
        flagged = m.Flagged,
        answered = m.Answered,
        size = m.Size,
        attachmentCount = m.AttachmentCount,
        duplicateOf,
        untrusted = new { from = Line(m.From, 200), subject = Line(m.Subject, 300) },
    };

    private static object Full(MessageText m, int offset, int length, bool headers)
    {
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
            attachments = m.Attachments.Take(MaxAttachmentsListed).Select(a => new
            {
                part = a.Part,
                size = a.Size,
                inline = a.Inline,
                untrusted = new { name = Line(a.Name ?? "", 150), type = Line(a.Type, 100) },
            }),
            attachmentTotal = m.Attachments.Count > MaxAttachmentsListed ? m.Attachments.Count : (int?)null,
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
