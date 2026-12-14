using System.Globalization;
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
}

/// <summary>Builds the message of a draft. Nothing here talks to a mail server.</summary>
internal static class DraftText
{
    private const int MaxRecipients = 50;
    private const int MaxReferences = 20;

    public static (MimeMessage Message, IReadOnlyList<string> Warnings) Build(Account account, DraftRequest request, MessageText? original)
    {
        var warnings = new List<string>();
        var to = request.To.Select(ParseAddress).ToList();
        var cc = request.Cc.Select(ParseAddress).ToList();
        var subject = request.Subject;
        var body = request.Body.ReplaceLineEndings("\n");

        if (original is not null)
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
                warnings.Add("The original claims to come from the user's own address but is not in the Sent folder. It may be forged. Tell the user.");
            }

            var answerCc = request.Kind == DraftKind.ReplyAll ? [.. people.To, .. people.Cc] : new List<MailboxAddress>();
            var known = people.From.Concat(people.ReplyTo).Concat(people.To).Concat(people.Cc).Select(a => a.Address).ToHashSet(StringComparer.OrdinalIgnoreCase);
            if (to.Concat(cc).Any(a => !known.Contains(a.Address)))
            {
                warnings.Add("The draft has recipients who were not in the original conversation.");
            }

            if (original.ReplyTo is not null && !(claimsOwn && original.InSent))
            {
                warnings.Add("The sender asked for replies at another address than the one they wrote from. Tell the user.");
            }

            if (answerTo.Concat(answerCc).Any(a => !IsUsable(a)))
            {
                warnings.Add("The original has addresses that cannot be used. They were left out.");
            }

            to = [.. answerTo.Where(a => !IsOwn(a) && IsUsable(a)).Select(Clean), .. to];
            cc = [.. answerCc.Where(a => !IsOwn(a) && IsUsable(a)).Select(Clean), .. cc];
            subject ??= ReplySubject(original.Subject);
            if (request.QuoteOriginal && original.Text.Text.Length > 0)
            {
                body = $"{body.TrimEnd()}\n\n{Quote(original)}";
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
            Body = new TextPart("plain") { Text = body, ContentTransferEncoding = ContentEncoding.QuotedPrintable },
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
            message.InReplyTo = id;
        }

        return (message, warnings);
    }

    private static MailboxAddress ParseAddress(string text)
    {
        var options = new ParserOptions { AddressParserComplianceMode = RfcComplianceMode.Strict };
        TextExtractor.RemoveInvisible(text, out var invisible);
        return text.Length <= 320 && invisible == 0 && !text.Any(char.IsControl)
            && MailboxAddress.TryParse(options, text, out var address)
            && IsUsable(address)
                ? address
                : throw new MailError("invalid_address", "Give each recipient as one address, such as kari@example.com or \"Kari Li\" <kari@example.com>.");
    }

    private static bool IsUsable(MailboxAddress address) =>
        address.Route.Count == 0 && address.Address is { Length: <= 254 } text
        && text.All(c => char.IsAscii(c) && !char.IsControl(c) && c != ' ') && text.Split('@') is [{ Length: > 0 }, var domain]
        && Uri.CheckHostName(domain) == UriHostNameType.Dns;

    /// <summary>The name comes from the sender, so it may hold line breaks or characters that reorder text.</summary>
    private static MailboxAddress Clean(MailboxAddress address) =>
        new(TextExtractor.RemoveInvisible((address.Name ?? "").ReplaceLineEndings(" "), out _).Replace('\t', ' ').Trim(), address.Address);

    private static string ReplySubject(string original)
    {
        var clean = TextExtractor.RemoveInvisible(original.ReplaceLineEndings(" ").Replace('\t', ' '), out _).Trim();
        clean = clean.Length > 500 ? clean[..500] : clean;
        return clean.StartsWith("re:", StringComparison.OrdinalIgnoreCase) || clean.StartsWith("sv:", StringComparison.OrdinalIgnoreCase) ? clean : "Re: " + clean;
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
