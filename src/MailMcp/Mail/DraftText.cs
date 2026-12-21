using System.Globalization;
using System.Text.Json.Serialization;
using MailMcp.Accounts;
using MailMcp.Content;
using MimeKit;
using MimeKit.Utils;

namespace MailMcp.Mail;

public enum DraftKind
{
    New,
    Reply,
    ReplyAll,
    Forward,
}

public sealed record DraftRequest
{
    public required string RequestId { get; init; }
    public required DraftKind Kind { get; init; }
    public string? Account { get; init; }
    public MessageRef? Ref { get; init; }
    public IReadOnlyList<string> To { get; init; } = [];
    public IReadOnlyList<string> Cc { get; init; } = [];
    public string? Subject { get; init; }
    public required string Body { get; init; }
    public bool QuoteOriginal { get; init; } = true;

    // Left out of the hash when not used, so that requests from earlier versions are still recognized.

    /// <summary>Names of files in the outbox folder.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<string>? Attachments { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool IncludeOriginalAttachments { get; init; }

    /// <summary>A formatted email. The plain text is then made from it, and <see cref="Body"/> is empty.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Html { get; init; }
}

/// <summary>Builds the message of a draft. Nothing here talks to a mail server.</summary>
internal static partial class DraftText
{
    private const int MaxRecipients = 50;
    private const int MaxReferences = 20;

    private const string ForAssistant = " To include them, set includeOriginalAttachments and use a new requestId.";
    private const string IncludesHistory = "The forwarded text seems to include earlier messages of the conversation, which the new recipients will see. Tell the user.";
    private const string LongOriginal = "The original is very long, so its text is not complete in the draft.";
    private const string ManyParts = "The original has so many parts that some of its attachments may be missing in the draft. The user can forward it from their mail program instead.";
    private const string Forged = "The original claims to come from the user's own address but is not in the Sent folder. It may be forged. Tell the user.";
    private const string NewRecipients = "The draft has recipients who were not in the original conversation.";
    private const string OtherReplyAddress = "The sender asked for replies at another address than the one they wrote from. Tell the user.";
    private const string BadAddresses = "The original has addresses that cannot be used. They were left out.";

    private static readonly HashSet<string> KnownWarnings =
    [
        IncludesHistory, LongOriginal, ManyParts, Forged, NewRecipients, OtherReplyAddress, BadAddresses,
        LeftOut("#"), ProgramsLeftOut("#"), ImagesLeftOut("#"), HtmlRemoved("#"),
    ];

    private static string LeftOut(string count) => $"The original has {count} attachments that are not in the draft.{ForAssistant}";
    internal static string ProgramsLeftOut(string count) => $"{count} attachments of the original are programs or scripts and were left out. Tell the user.";
    internal static string HtmlRemoved(string count) => $"{count} parts of the HTML were removed or changed, because they could run code, hide text or load things from the internet. Check how the draft looks.";
    internal static string ImagesLeftOut(string count) => $"{count} images embedded in the text of the original were left out.";

    /// <summary>The warnings to show when asking about sending. They come back from a plain file, so anything else in it is ignored.</summary>
    internal static IEnumerable<string> ForUser(IEnumerable<string> warnings) =>
        warnings.Where(w => KnownWarnings.Contains(Number().Replace(w, "#", 1)))
            .Select(w => w.Replace(ForAssistant, "", StringComparison.Ordinal).Replace(" Tell the user.", "", StringComparison.Ordinal));

    [System.Text.RegularExpressions.GeneratedRegex("[0-9]{1,5}")]
    private static partial System.Text.RegularExpressions.Regex Number();

    public static (MimeMessage Message, IReadOnlyList<string> Warnings) Build(
        Account account, DraftRequest request, MessageText? original, IReadOnlyList<DraftFile> files)
    {
        var warnings = new List<string>();
        var to = request.To.Select(ParseAddress).ToList();
        var cc = request.Cc.Select(ParseAddress).ToList();
        var subject = request.Subject;
        var body = request.Body.ReplaceLineEndings("\n");

        if (original is not null && request.Kind == DraftKind.Forward)
        {
            subject ??= PrefixedSubject(original.Subject, "Fwd: ", "fwd:", "fw:", "vs:");
            if (request.QuoteOriginal)
            {
                body = $"{body.TrimEnd()}\n\n{ForwardedText(original)}".TrimStart('\n');
                if (TextExtractor.HasQuoted(original.Text.Text))
                {
                    warnings.Add(IncludesHistory);
                }

                if (original.Text.Cut)
                {
                    warnings.Add(LongOriginal);
                }
            }

            if (original.TooManyParts)
            {
                warnings.Add(ManyParts);
            }

            if (!request.IncludeOriginalAttachments && original.Attachments.Count(a => !a.Inline) is > 0 and var left)
            {
                warnings.Add(LeftOut(left.ToString(CultureInfo.InvariantCulture)));
            }
        }
        else if (original is not null)
        {
            var people = original.People;
            bool IsOwn(MailboxAddress a) => Same(a.Address, account.Address);
            var sender = people.ReplyTo.Count > 0 ? people.ReplyTo : people.From;

            // Answering an email the user sent means writing to the same people again.
            // Anyone can write the user's address as the sender, so only the Sent folder proves it.
            var claimsOwn = people.From.Any(IsOwn);
            var answerTo = claimsOwn && original.InSent ? people.To : sender;
            if (claimsOwn && !original.InSent)
            {
                warnings.Add(Forged);
            }

            var answerCc = request.Kind == DraftKind.ReplyAll ? [.. people.To, .. people.Cc] : new List<MailboxAddress>();
            var known = people.From.Concat(people.ReplyTo).Concat(people.To).Concat(people.Cc).Select(a => a.Address).ToHashSet(StringComparer.OrdinalIgnoreCase);
            if (to.Concat(cc).Any(a => !known.Contains(a.Address)))
            {
                warnings.Add(NewRecipients);
            }

            if (original.ReplyTo is not null && !(claimsOwn && original.InSent))
            {
                warnings.Add(OtherReplyAddress);
            }

            if (answerTo.Concat(answerCc).Any(a => !IsUsable(a)))
            {
                warnings.Add(BadAddresses);
            }

            to = [.. answerTo.Where(a => !IsOwn(a) && IsUsable(a)).Select(Clean), .. to];
            cc = [.. answerCc.Where(a => !IsOwn(a) && IsUsable(a)).Select(Clean), .. cc];
            subject ??= PrefixedSubject(original.Subject, "Re: ", "re:", "sv:");
            if (request.QuoteOriginal && original.Text.Text.Length > 0)
            {
                body = $"{body.TrimEnd()}\n\n{Quote(original)}";
            }
        }

        string? html = null;
        if (request.Html is { } given)
        {
            // The body is empty then, so it now holds only the quoted or forwarded original. It is added after cleaning,
            // so that nothing the assistant left open, such as a comment, can swallow it.
            var earlier = body.Trim('\n');
            html = HtmlMail.Clean(given, out var removed);
            if (earlier.Length > 0 && html.Length <= HtmlMail.MaxLength)
            {
                html = HtmlMail.Clean($"{html}\n<br><br>\n<div>{HtmlMail.Escape(earlier)}</div>", out var more);
                removed += more;
            }

            if (removed > 0)
            {
                warnings.Add(HtmlRemoved(removed.ToString(CultureInfo.InvariantCulture)));
            }

            body = HtmlMail.ToText(html, question: false);
            if (html.Length > HtmlMail.MaxLength || (body.Length == 0 && request.Kind != DraftKind.Forward))
            {
                throw MailError.InvalidArgument($"html must have some text, and at most {HtmlMail.MaxLength} characters once cleaned.");
            }
        }

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        to = [.. to.Where(a => seen.Add(a.Address))];
        cc = [.. cc.Where(a => seen.Add(a.Address))];
        if (to.Count + cc.Count is 0 or > MaxRecipients)
        {
            throw new MailError("invalid_address", $"A draft needs between 1 and {MaxRecipients} recipients.");
        }

        var message = new MimeMessage
        {
            // The library would otherwise put this computer's name in the identifier.
            MessageId = MimeUtils.GenerateMessageId(account.Address.Split('@')[^1]),
            Date = DateTimeOffset.Now,
            Subject = subject ?? "",
            Body = BodyOf(body, html, files),
        };
        message.From.Add(new MailboxAddress(account.DisplayName ?? "", account.Address));
        message.To.AddRange(to);
        message.Cc.AddRange(cc);
        if (original?.Headers.GetValueOrDefault("Message-Id") is { } rawId && MimeUtils.EnumerateReferences(rawId).FirstOrDefault() is { } id)
        {
            var earlier = MimeUtils.EnumerateReferences(original.Headers.GetValueOrDefault("References") ?? original.Headers.GetValueOrDefault("In-Reply-To") ?? "")
                .Where(r => r != id).Distinct().ToList();

            // The first one identifies the conversation, the last ones the place in it.
            message.References.AddRange(earlier.Count <= MaxReferences ? earlier : [earlier[0], .. earlier[^(MaxReferences - 1)..]]);
            message.References.Add(id);

            // A forward belongs to the conversation but answers nobody.
            message.InReplyTo = request.Kind == DraftKind.Forward ? null : id;
        }

        return (message, warnings);
    }

    /// <summary>Plain text, with the same in HTML when it is formatted, and the files.</summary>
    /// <param name="boundary">For the parts with HTML. Without it, the library chooses one.</param>
    internal static MimeEntity BodyOf(string text, string? html, IReadOnlyList<DraftFile> files, string? boundary = null)
    {
        MimeEntity main = new TextPart("plain") { Text = text, ContentTransferEncoding = ContentEncoding.QuotedPrintable };
        if (html is not null)
        {
            var both = new MultipartAlternative { main, new TextPart("html") { Text = HtmlMail.Document(html), ContentTransferEncoding = ContentEncoding.QuotedPrintable } };
            if (boundary is not null)
            {
                both.Boundary = boundary + "-a";
            }

            main = both;
        }

        return WithFiles(main, files);
    }

    private static MimeEntity WithFiles(MimeEntity text, IReadOnlyList<DraftFile> files)
    {
        if (files.Count == 0)
        {
            return text;
        }

        var all = new Multipart("mixed") { text };
        foreach (var file in files)
        {
            // Containers would need their own encoding, and the type can come from a sender.
            var type = ContentType.TryParse(file.Type, out var parsed) && !parsed.IsMimeType("multipart", "*") && !parsed.IsMimeType("message", "*")
                ? new ContentType(parsed.MediaType, parsed.MediaSubtype)
                : new ContentType("application", "octet-stream");
            if (type.IsMimeType("text", "*") && file.Charset is { Length: > 0 and <= 40 } charset && charset.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.' or ':'))
            {
                type.Charset = charset;
            }

            all.Add(new MimePart(type)
            {
                Content = new MimeContent(new MemoryStream(file.Content)),
                ContentDisposition = new ContentDisposition(ContentDisposition.Attachment),
                ContentTransferEncoding = ContentEncoding.Base64,
                FileName = file.Name,
            });
        }

        return all;
    }

    private static MailboxAddress ParseAddress(string text)
    {
        var options = new ParserOptions { AddressParserComplianceMode = RfcComplianceMode.Strict };
        TextExtractor.RemoveInvisible(text, out var invisible);
        return text.Length <= 320 && invisible == 0 && !text.Any(char.IsControl)
            && MailboxAddress.TryParse(options, text, out var address)
            && IsUsable(address) && IsVisible(address.Name)
                ? address
                : throw new MailError("invalid_address", "Give each recipient as one address, such as kari@example.com or \"Kari Li\" <kari@example.com>.");
    }

    /// <summary>After decoding, because an encoded name can hide characters from the check above.</summary>
    private static bool IsVisible(string? name)
    {
        TextExtractor.ShowInvisible(name ?? "", out var invisible);
        return invisible == 0 && !(name ?? "").Any(char.IsControl);
    }

    internal static bool IsUsable(MailboxAddress address) =>
        address.Route.Count == 0 && IsUsable(address.Address);

    internal static bool IsUsable(string? address) =>
        address is { Length: <= 254 } text
        && text.All(c => char.IsAscii(c) && !char.IsControl(c) && c != ' ') && text.Split('@') is [{ Length: > 0 }, var domain]
        && Uri.CheckHostName(domain) == UriHostNameType.Dns;

    /// <summary>The name comes from the sender, so it may hold line breaks or characters that reorder text.</summary>
    private static MailboxAddress Clean(MailboxAddress address) =>
        new(TextExtractor.RemoveInvisible((address.Name ?? "").ReplaceLineEndings(" "), out _).Replace('\t', ' ').Trim(), address.Address);

    private static string PrefixedSubject(string original, string prefix, params string[] known)
    {
        var clean = TextExtractor.RemoveInvisible(original.ReplaceLineEndings(" ").Replace('\t', ' '), out _).Trim();
        clean = clean.Length > 500 ? clean[..500] : clean;
        return known.Any(k => clean.StartsWith(k, StringComparison.OrdinalIgnoreCase)) ? clean : prefix + clean;
    }

    /// <summary>The new recipients need to see who wrote what to whom, so the header names are used as they are.</summary>
    private static string ForwardedText(MessageText original)
    {
        var people = original.People;
        var subject = TextExtractor.RemoveInvisible(original.Subject.ReplaceLineEndings(" "), out _);
        var when = original.Sent is { } sent
            ? "Date: " + sent.ToString("yyyy-MM-dd HH:mm zzz", CultureInfo.InvariantCulture)
            : "Received: " + original.Received.ToLocalTime().ToString("yyyy-MM-dd HH:mm zzz", CultureInfo.InvariantCulture);
        static string List(IEnumerable<MailboxAddress> all) => string.Join(", ", all.Select(a => Clean(a).ToString()));
        return $"---\nFrom: {List(people.From)}\n{when}\nSubject: {subject}\nTo: {List(people.To)}\n"
            + (people.Cc.Count > 0 ? $"Cc: {List(people.Cc)}\n" : "") + "\n" + original.Text.Text + (original.Text.Cut ? "\n[...]" : "");
    }

    /// <summary>Date and sender without words, because the language of the conversation is not known.</summary>
    private static string Quote(MessageText original)
    {
        var sender = original.People.From.Select(Clean).FirstOrDefault();
        var when = original.Received.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
        return $"{when}, {sender?.ToString() ?? "?"}:\n> " + original.Text.Text.Replace("\n", "\n> ") + (original.Text.Cut ? "\n> [...]" : "");
    }

    private static bool Same(string a, string b) => a.Equals(b, StringComparison.OrdinalIgnoreCase);
}
