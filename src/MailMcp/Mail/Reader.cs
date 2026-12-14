using MailKit;
using MailKit.Net.Imap;
using MailMcp.Accounts;
using MailMcp.Content;
using MailMcp.Policy;
using MimeKit;
using MimeKit.Utils;

namespace MailMcp.Mail;

/// <summary>
/// Read from the raw headers. Decoding first would let a sender's display name turn into extra addresses.
/// </summary>
public sealed record People(
    IReadOnlyList<MailboxAddress> From, IReadOnlyList<MailboxAddress> ReplyTo, IReadOnlyList<MailboxAddress> To, IReadOnlyList<MailboxAddress> Cc);

/// <param name="ReplyTo">Only when it differs from the sender.</param>
public sealed record MessageText(
    MessageRef Ref, DateTimeOffset Received, string From, string To, string Cc, string? ReplyTo, string Subject,
    ExtractedText Text, IReadOnlyList<AttachmentInfo> Attachments, IReadOnlyDictionary<string, string> Headers, People People, bool InSent, bool TooManyParts, DateTimeOffset? Sent);

/// <summary>Reads one message without marking it as read.</summary>
public sealed class Reader(Gate gate, Connections connections)
{
    /// <summary>The most of a text part that is downloaded and cleaned, counted as transferred.</summary>
    internal const int MaxTextBytes = 1024 * 1024;

    private static readonly HeaderId[] OnRequest =
        [HeaderId.MessageId, HeaderId.InReplyTo, HeaderId.References, HeaderId.ListUnsubscribe, HeaderId.ReplyTo];

    private static readonly FetchRequest Fields = new(
        MessageSummaryItems.UniqueId | MessageSummaryItems.Flags | MessageSummaryItems.InternalDate | MessageSummaryItems.BodyStructure,
        [HeaderId.From, HeaderId.To, HeaderId.Cc, HeaderId.Subject, HeaderId.Date, .. OnRequest]);

    /// <summary>Checks every account before anything is read.</summary>
    public IReadOnlyList<(MessageRef Ref, Grant Grant)> Demand(IEnumerable<MessageRef> refs) =>
        [.. refs.Select(r => (r, gate.Demand(r, Capability.Read)))];

    public Task<MessageText> ReadAsync(MessageRef reference, Grant grant, bool includeQuoted, CancellationToken ct) =>
        connections.RunAsync(grant, async (client, token) =>
        {
            var (folder, summary) = await Folders.OpenMessageAsync(client, reference, Fields, token);
            var uid = new UniqueId(reference.UidValidity, reference.Uid);

            var text = ExtractedText.Empty;
            if (Parts.Text(summary) is { } part)
            {
                // One byte more than allowed shows whether something was left out.
                using var raw = new MemoryStream();
                await using (var stream = await folder.GetStreamAsync(uid, Parts.Section(part), 0, MaxTextBytes + 1, token))
                {
                    await stream.CopyToAsync(raw, token);
                }

                var cut = raw.Length > MaxTextBytes || raw.Length < Math.Min(part.Octets, MaxTextBytes);
                raw.SetLength(Math.Min(raw.Length, MaxTextBytes));
                text = TextExtractor.Extract(raw, part.ContentTransferEncoding, part.ContentType.Charset, part.IsHtml, cut, includeQuoted);
            }

            string Header(HeaderId id) => summary.Headers?[id] ?? "";
            var people = new People(Addresses(summary, HeaderId.From), Addresses(summary, HeaderId.ReplyTo), Addresses(summary, HeaderId.To), Addresses(summary, HeaderId.Cc));
            return new MessageText(
                reference, summary.InternalDate ?? DateTimeOffset.MinValue,
                Header(HeaderId.From), Header(HeaderId.To), Header(HeaderId.Cc),
                IsDifferent(people) ? Header(HeaderId.ReplyTo) : null,
                Header(HeaderId.Subject), text, [.. Parts.Attachments(summary)],
                OnRequest.Where(id => Header(id).Length > 0).ToDictionary(id => id.ToHeaderName(), id => Header(id).Trim()), people,
                InSent: await IsSentFolderAsync(client, reference.Folder, people, grant.Account, token),
                TooManyParts: summary.BodyParts.Skip(Parts.Max).Any(),
                Sent: DateUtils.TryParse(Header(HeaderId.Date), out var sent) ? sent : null);
        }, ct);

    private static List<MailboxAddress> Addresses(IMessageSummary summary, HeaderId id) =>
        summary.Headers?.FirstOrDefault(h => h.Id == id) is { } header && InternetAddressList.TryParse(header.RawValue, out var list)
            ? [.. list.Mailboxes.Where(m => m.Address.Contains('@')).Take(200)]
            : [];

    /// <summary>Only looked up when it matters: for a message that claims to come from the user.</summary>
    private static async Task<bool> IsSentFolderAsync(ImapClient client, string path, People people, Account account, CancellationToken ct) =>
        people.From.Any(a => a.Address.Equals(account.Address, StringComparison.OrdinalIgnoreCase))
        && (await Folders.ListAsync(client, ct)).Any(f => f.Path == path && f.Role == "sent");

    private static bool IsDifferent(People people) =>
        people.ReplyTo.Count > 0
        && !people.ReplyTo.Select(a => a.Address.ToLowerInvariant()).ToHashSet().SetEquals(people.From.Select(a => a.Address.ToLowerInvariant()));
}
