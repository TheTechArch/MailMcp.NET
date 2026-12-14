using System.Diagnostics;
using MailKit;
using MailMcp.Accounts;
using MailMcp.Policy;
using MimeKit;
using MimeKit.Encodings;
using MimeKit.Utils;

namespace MailMcp.Mail;

public sealed record AttachmentResult(MessageRef Ref, AttachmentInfo Attachment, SavedFile File);

public sealed record AttachmentFailure(MessageRef Ref, string? Part, string Code, string NextStep);

/// <param name="SkippedInline">Embedded images that were left out.</param>
/// <param name="Remaining">What was not tried, because the call reached one of its limits: how many of the message's attachments to skip next time.</param>
public sealed record SaveOutcome(
    IReadOnlyList<AttachmentResult> Saved, IReadOnlyList<AttachmentFailure> Failures,
    IReadOnlyList<(MessageRef Ref, int Skip)> Remaining, int SkippedInline);

/// <summary>Saves attachments to the account's download folder (FR-ATT-02, SEC-11).</summary>
public sealed class Attachments(Gate gate, Connections connections)
{
    internal const int MaxFiles = 30;
    private const long MaxCallBytes = 100 * 1024 * 1024;
    private const int ChunkBytes = 1024 * 1024;

    /// <summary>No new file is started after this.</summary>
    private static readonly TimeSpan StartLimit = TimeSpan.FromSeconds(20);

    private static readonly FetchRequest Structure =
        new(MessageSummaryItems.UniqueId | MessageSummaryItems.Flags | MessageSummaryItems.InternalDate | MessageSummaryItems.BodyStructure);

    public async Task<SaveOutcome> SaveAsync(
        IReadOnlyList<MessageRef> refs, IReadOnlyList<string>? parts, bool includeInline, int skip, CancellationToken ct)
    {
        var granted = refs.Select(r => (Ref: r, Grant: gate.Demand(r, Capability.Download))).ToList();
        var watch = Stopwatch.StartNew();
        var saved = new List<AttachmentResult>();
        var failures = new List<AttachmentFailure>();
        var remaining = new List<(MessageRef, int)>();
        var skippedInline = 0;
        long bytes = 0;

        bool Full(long next = 0) => watch.Elapsed > StartLimit || saved.Count + failures.Count >= MaxFiles || bytes + next > MaxCallBytes;

        foreach (var (reference, grant) in granted)
        {
            if (Full())
            {
                remaining.Add((reference, skip));
                continue;
            }

            IMessageSummary summary;
            List<AttachmentInfo> wanted;
            try
            {
                summary = await connections.RunAsync(grant, async (client, token) =>
                    (await Folders.OpenMessageAsync(client, reference, Structure, token)).Summary, ct, files: true);
                var all = Parts.Attachments(summary).ToList();
                wanted = parts is null ? [.. all.Where(a => includeInline || !a.Inline)] : [.. all.Where(a => parts.Contains(a.Part))];
                skippedInline += parts is null ? all.Count - wanted.Count : 0;
                foreach (var missing in parts?.Except(all.Select(a => a.Part)) ?? [])
                {
                    failures.Add(new(reference, null, "invalid_argument", "The message has no such attachment. Use the part numbers from mail_read."));
                }
            }
            catch (MailError e)
            {
                failures.Add(new(reference, null, e.Code, e.NextStep));
                continue;
            }

            foreach (var (attachment, index) in wanted.Select((a, i) => (a, i)).Skip(skip))
            {
                // A larger one is refused anyway. Waiting for room for it would never end.
                var expected = Math.Min(attachment.Size, DownloadFile.MaxBytes);
                if (Full(expected))
                {
                    remaining.Add((reference, index));
                    break;
                }

                try
                {
                    // Counted before the result is known, because a failed transfer costs time and traffic too.
                    bytes += expected;
                    var file = await SaveOneAsync(reference, grant, summary, attachment, ct);
                    saved.Add(new(reference, attachment, file));
                }
                catch (MailError e)
                {
                    failures.Add(new(reference, attachment.Part, e.Code, e.NextStep));
                }
            }
        }

        return new SaveOutcome(saved, failures, remaining, skippedInline);
    }

    private async Task<SavedFile> SaveOneAsync(
        MessageRef reference, Grant grant, IMessageSummary summary, AttachmentInfo attachment, CancellationToken ct)
    {
        var part = summary.BodyParts.First(p => Parts.Number(p) == attachment.Part);
        var extension = FileNames.SafeExtension(attachment.Name, attachment.Type);

        // Transfer encoding adds about a third, and line breaks a little more.
        if (part.Octets > DownloadFile.MaxBytes * 3 / 2)
        {
            throw DownloadFile.TooLarge();
        }

        var name = FileNames.For(reference, attachment.Part, summary.InternalDate ?? DateTimeOffset.UnixEpoch);
        return await connections.RunAsync(grant, async (client, token) =>
        {
            // A repeated attempt after a lost connection starts with a new file.
            await using var file = DownloadFile.Create(grant.Account.DownloadFolder);
            var folder = (await Folders.OpenMessageAsync(client, reference, Structure, token)).Folder;
            var uid = new UniqueId(reference.UidValidity, reference.Uid);
            var decoder = DecoderFor(part.ContentTransferEncoding);
            for (var offset = 0L; ;)
            {
                using var chunk = new MemoryStream();
                await using (var stream = await folder.GetStreamAsync(uid, Parts.Section(part), offset, ChunkBytes, token))
                {
                    await stream.CopyToAsync(chunk, token);
                }

                var length = (int)chunk.Length;
                var output = new byte[decoder.EstimateOutputLength(length)];
                file.Write(output.AsSpan(0, decoder.Decode(chunk.GetBuffer(), 0, length, output)));
                offset += length;
                if (length == 0 && offset < part.Octets)
                {
                    throw new MailError("incomplete", "The mail server delivered only a part of the attachment, so it was not saved. Try again, or save it from the mail program.");
                }

                if (length == 0 || (length < ChunkBytes && offset >= part.Octets))
                {
                    return file.Finish(name, extension);
                }
            }
        }, ct, files: true);
    }

    private static IMimeDecoder DecoderFor(string? transferEncoding)
    {
        MimeUtils.TryParse(transferEncoding ?? "", out ContentEncoding encoding);
        return encoding switch
        {
            ContentEncoding.Base64 => new Base64Decoder(),
            ContentEncoding.QuotedPrintable => new QuotedPrintableDecoder(),
            ContentEncoding.UUEncode => new UUDecoder(),
            _ => new PassThroughDecoder(encoding),
        };
    }
}
