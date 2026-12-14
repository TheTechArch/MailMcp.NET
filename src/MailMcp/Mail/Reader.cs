using MailKit;
using MailMcp.Accounts;
using MailMcp.Content;
using MailMcp.Policy;
using MimeKit;

namespace MailMcp.Mail;

/// <param name="ReplyTo">Only when it differs from the sender.</param>
public sealed record MessageText(
    MessageRef Ref, DateTimeOffset Received, string From, string To, string Cc, string? ReplyTo, string Subject,
    ExtractedText Text, IReadOnlyList<AttachmentInfo> Attachments, IReadOnlyDictionary<string, string> Headers);

/// <summary>Reads one message without marking it as read.</summary>
public sealed class Reader(Gate gate, Connections connections)
{
    /// <summary>The most of a text part that is downloaded and cleaned, counted as transferred.</summary>
    internal const int MaxTextBytes = 1024 * 1024;

    private static readonly HeaderId[] OnRequest =
        [HeaderId.MessageId, HeaderId.InReplyTo, HeaderId.References, HeaderId.ListUnsubscribe, HeaderId.ReplyTo];

    private static readonly FetchRequest Fields = new(
        MessageSummaryItems.UniqueId | MessageSummaryItems.Flags | MessageSummaryItems.InternalDate | MessageSummaryItems.BodyStructure,
        [HeaderId.From, HeaderId.To, HeaderId.Cc, HeaderId.Subject, .. OnRequest]);

    /// <summary>Checks every account before anything is read.</summary>
    public IReadOnlyList<(MessageRef Ref, Grant Grant)> Demand(IEnumerable<MessageRef> refs) =>
        [.. refs.Select(r =>
        {
            var grant = gate.Demand(r.Alias, Capability.Read);
            return grant.Account.Tag == r.Tag ? (r, grant) : throw MailError.Stale();
        })];

    public Task<MessageText> ReadAsync(MessageRef reference, Grant grant, bool includeQuoted, CancellationToken ct) =>
        connections.ReadAsync(grant, async (client, token) =>
        {
            var folder = await Folders.OpenReadOnlyAsync(client, reference.Folder, token);
            if (folder.UidValidity != reference.UidValidity)
            {
                throw MailError.Stale();
            }

            var uid = new UniqueId(reference.UidValidity, reference.Uid);
            var summary = (await folder.FetchAsync([uid], Fields, token)).FirstOrDefault(s => s.UniqueId.Id == uid.Id);
            if (summary is null || summary.Flags?.HasFlag(MessageFlags.Deleted) == true)
            {
                throw MailError.Stale();
            }

            var text = ExtractedText.Empty;
            if (Parts.Text(summary) is { } part)
            {
                // One byte more than allowed shows whether something was left out.
                using var raw = new MemoryStream();
                await using (var stream = await folder.GetStreamAsync(uid, part, 0, MaxTextBytes + 1, token))
                {
                    await stream.CopyToAsync(raw, token);
                }

                var cut = raw.Length > MaxTextBytes;
                raw.SetLength(Math.Min(raw.Length, MaxTextBytes));
                text = TextExtractor.Extract(raw, part.ContentTransferEncoding, part.ContentType.Charset, part.IsHtml, cut, includeQuoted);
            }

            string Header(HeaderId id) => summary.Headers?[id] ?? "";
            return new MessageText(
                reference, summary.InternalDate ?? DateTimeOffset.MinValue,
                Header(HeaderId.From), Header(HeaderId.To), Header(HeaderId.Cc),
                DifferentReplyTo(Header(HeaderId.From), Header(HeaderId.ReplyTo)),
                Header(HeaderId.Subject), text, [.. Parts.Attachments(summary)],
                OnRequest.Where(id => Header(id).Length > 0).ToDictionary(id => id.ToHeaderName(), id => Header(id).Trim()));
        }, ct);

    private static string? DifferentReplyTo(string from, string replyTo)
    {
        static HashSet<string> Addresses(string header) => InternetAddressList.TryParse(header, out var list)
            ? list.Mailboxes.Select(m => m.Address.ToLowerInvariant()).ToHashSet()
            : [];
        return replyTo.Length > 0 && !Addresses(replyTo).SetEquals(Addresses(from)) ? replyTo : null;
    }
}
