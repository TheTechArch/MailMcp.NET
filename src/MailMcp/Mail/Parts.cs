using MailKit;

namespace MailMcp.Mail;

/// <param name="Size">Estimated, because the server only knows the size in transfer encoding.</param>
/// <param name="Inline">
/// An image meant to be shown in the text. Only images: some mail programs also give ordinary documents an embed ID.
/// </param>
public sealed record AttachmentInfo(string Part, string? Name, string Type, long Size, bool Inline);

/// <summary>Picks the readable text and the attachments from the structure the server describes.</summary>
internal static class Parts
{
    private const int Max = 500;

    public static IEnumerable<AttachmentInfo> Attachments(IMessageSummary summary) =>
        Leaves(summary)
            .Where(p => p.IsAttachment || !string.IsNullOrEmpty(p.FileName) || p is not BodyPartText)
            .Select(p => new AttachmentInfo(
                p.PartSpecifier, p.FileName, p.ContentType.MimeType, DecodedSize(p),
                Inline: !p.IsAttachment && !string.IsNullOrEmpty(p.ContentId) && p.ContentType.IsMimeType("image", "*")));

    /// <summary>Base64 turns 57 bytes into a line of 78.</summary>
    private static long DecodedSize(BodyPartBasic part) =>
        string.Equals(part.ContentTransferEncoding, "base64", StringComparison.OrdinalIgnoreCase) ? part.Octets * 57L / 78 : part.Octets;

    /// <summary>Plain text when it has content, otherwise HTML.</summary>
    public static BodyPartText? Text(IMessageSummary summary)
    {
        var texts = Leaves(summary).OfType<BodyPartText>().Where(p => !p.IsAttachment && string.IsNullOrEmpty(p.FileName)).ToList();
        var html = texts.FirstOrDefault(p => p.IsHtml);
        var plain = texts.FirstOrDefault(p => p.IsPlain);
        return plain is { Octets: > 20 } || html is null ? plain ?? texts.FirstOrDefault() : html;
    }

    private static IEnumerable<BodyPartBasic> Leaves(IMessageSummary summary) => summary.BodyParts.Take(Max);
}
