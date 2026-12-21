using System.Security.Cryptography;
using System.Text.Json;
using MimeKit;

namespace MailMcp.Mail;

/// <summary>
/// Everything in a draft that a recipient gets. What is sent is built from this alone, so anything else a server or
/// program may have added to the draft is either noticed here or left behind.
/// </summary>
internal sealed record Outgoing
{
    public required MailboxAddress From { get; init; }
    public required IReadOnlyList<MailboxAddress> To { get; init; }
    public required IReadOnlyList<MailboxAddress> Cc { get; init; }
    public required string Subject { get; init; }
    public required string MessageId { get; init; }
    public required string? InReplyTo { get; init; }
    public required IReadOnlyList<string> References { get; init; }
    public required string Text { get; init; }

    /// <summary>The contents of the body of the HTML part, cleaned. Null for plain text. <see cref="Text"/> is made from it.</summary>
    public string? Html { get; init; }

    public required IReadOnlyList<DraftFile> Files { get; init; }

    public IReadOnlyList<MailboxAddress> Recipients => [.. To, .. Cc];

    /// <summary>Line ends as the receiving server gets them.</summary>
    public static FormatOptions Format { get; } = CreateFormat();

    /// <summary>The same for the draft as built and as read back, also when the server has rewritten its form.</summary>
    public string ContentHash { get => field ??= Hash(); }

    /// <summary>Null when the message has something that we never put in a draft.</summary>
    public static Outgoing? Read(MimeMessage message)
    {
        if (message.From.Count != 1 || message.From[0] is not MailboxAddress from || message.MessageId is null
            || message.To.Concat(message.Cc).Append(from).Any(a => a is not MailboxAddress { Route.Count: 0 })
            || message.Bcc.Count + message.ReplyTo.Count + message.ResentFrom.Count + message.ResentTo.Count + message.ResentCc.Count + message.ResentBcc.Count > 0
            || message.Sender is not null || message.ResentSender is not null)
        {
            return null;
        }

        var main = message.Body;
        List<DraftFile> files = [];
        if (message.Body is Multipart { ContentType.MediaSubtype: "mixed", Count: > 1 } all)
        {
            main = all[0];
            foreach (var entity in all.Skip(1))
            {
                if (entity is not MimePart { Content: { } content, IsAttachment: true } part)
                {
                    return null;
                }

                using var bytes = new MemoryStream();
                content.DecodeTo(bytes);
                files.Add(new DraftFile(part.FileName ?? "", part.ContentType.MimeType, bytes.ToArray(), false, part.ContentType.Charset));
            }
        }

        TextPart text;
        string? html = null;
        if (main is TextPart only)
        {
            text = only;
        }

        // Formatted: the HTML must be exactly as we clean it, and the text exactly what we make from it.
        else if (main is Multipart { ContentType.MediaSubtype: "alternative", Count: 2 } both && both[0] is TextPart plain
            && both[1] is TextPart { IsHtml: true, IsAttachment: false } formatted && HtmlMail.FromDocument(formatted.Text) is { } inner
            && inner.Length <= HtmlMail.MaxLength && HtmlMail.IsClean(inner)
            && plain.Text.ReplaceLineEndings("\n").TrimEnd('\n') == HtmlMail.ToText(inner, question: false))
        {
            text = plain;
            html = inner;
        }
        else
        {
            return null;
        }

        // We never mark text as flowed. With the mark, mail programs join its lines differently.
        return !text.IsPlain || text.IsAttachment || text.ContentType.Parameters.Contains("format") || text.ContentType.Parameters.Contains("delsp") ? null : new Outgoing
        {
            From = Plain(from), To = [.. message.To.Mailboxes.Select(Plain)], Cc = [.. message.Cc.Mailboxes.Select(Plain)], Subject = message.Subject ?? "",
            MessageId = message.MessageId, InReplyTo = message.InReplyTo, References = [.. message.References],
            Text = text.Text.ReplaceLineEndings("\n").TrimEnd('\n'), Html = html, Files = files,
        };
    }

    /// <summary>Only what is compared and shown.</summary>
    private static MailboxAddress Plain(MailboxAddress address) => new(address.Name ?? "", address.Address);

    /// <summary>Of a message that is not saved yet, in the form in which it can be read back.</summary>
    public static string? HashOf(MimeMessage message)
    {
        using var stream = new MemoryStream();
        message.WriteTo(Format, stream);
        stream.Position = 0;
        return Read(MimeMessage.Load(stream))?.ContentHash;
    }

    /// <summary>
    /// The final message, already in a form that every server takes. With the same date and boundary it is the same to
    /// the last byte, so the approval can cover exactly what is sent (SEC-18).
    /// </summary>
    public (MimeMessage Message, string Hash, int Size) Build(DateTimeOffset date, string boundary)
    {
        var body = DraftText.BodyOf(Text + "\n", Html, Files, boundary);
        if (body is Multipart parts)
        {
            parts.Boundary = boundary;
        }

        var message = new MimeMessage { MessageId = MessageId, Date = date, Subject = Subject, Body = body };
        message.From.Add(From);
        message.To.AddRange(To);
        message.Cc.AddRange(Cc);
        message.References.AddRange(References);
        message.InReplyTo = InReplyTo;
        message.Prepare(EncodingConstraint.SevenBit);

        using var stream = new MemoryStream();
        message.WriteTo(Format, stream);
        var bytes = stream.GetBuffer().AsSpan(0, (int)stream.Length);
        return (message, Convert.ToHexStringLower(SHA256.HashData(bytes)), bytes.Length);
    }

    private string Hash()
    {
        static string[] People(IEnumerable<MailboxAddress> people) => [.. people.SelectMany(p => new[] { p.Name ?? "", p.Address })];
        var plain = Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new
        {
            From = People([From]), To = People(To), Cc = People(Cc), Subject, MessageId, InReplyTo, References, Text,
            Files = Files.Select(f => new { f.Name, f.Type, f.Charset, Content = Convert.ToHexStringLower(SHA256.HashData(f.Content)) }),
        })));

        // Drafts of plain text keep the hash they were saved with.
        return Html is null ? plain : Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new { plain, Html })));
    }

    private static FormatOptions CreateFormat()
    {
        var format = FormatOptions.Default.Clone();
        format.NewLineFormat = NewLineFormat.Dos;
        format.EnsureNewLine = true;
        return format;
    }
}
