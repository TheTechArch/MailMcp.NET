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
    /// <summary>One at a time, because the files of a draft are held in memory until it is saved.</summary>
    internal SemaphoreSlim DraftWithFiles { get; } = new(1);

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
            await CopyPartAsync(folder, new UniqueId(reference.UidValidity, reference.Uid), part, data => file.Write(data.Span), token);
            return file.Finish(name, extension);
        }, ct, files: true);
    }

    private static async Task CopyPartAsync(
        IMailFolder folder, UniqueId uid, BodyPartBasic part, Action<ReadOnlyMemory<byte>> write, CancellationToken ct)
    {
        var decoder = DecoderFor(part.ContentTransferEncoding);
        for (var offset = 0L; ;)
        {
            using var chunk = new MemoryStream();
            await using (var stream = await folder.GetStreamAsync(uid, Parts.Section(part), offset, ChunkBytes, ct))
            {
                await stream.CopyToAsync(chunk, ct);
            }

            var length = (int)chunk.Length;
            var output = new byte[decoder.EstimateOutputLength(length)];
            write(output.AsMemory(0, decoder.Decode(chunk.GetBuffer(), 0, length, output)));
            offset += length;
            if (length == 0 && offset < part.Octets)
            {
                throw new MailError("incomplete", "The mail server delivered only a part of an attachment, so it was not used. Try again, or use the mail program.");
            }

            if (length == 0 || (length < ChunkBytes && offset >= part.Octets))
            {
                return;
            }
        }
    }

    /// <summary>
    /// Fetches the attachments of an email that is being forwarded. They go from the mailbox to a draft in the same
    /// mailbox and never to the disk.
    /// </summary>
    /// <param name="count">How many files the draft has room for.</param>
    /// <param name="room">How many bytes the draft has room for.</param>
    /// <returns>The files, and how many programs and embedded images were left out.</returns>
    public Task<(IReadOnlyList<DraftFile> Files, int Programs, int Embedded)> FetchAsync(
        MessageRef reference, Grant grant, int count, long room, CancellationToken ct) =>
        connections.RunAsync(grant, async (client, token) =>
        {
            var (folder, summary) = await Folders.OpenMessageAsync(client, reference, Structure, token);
            var all = Parts.Attachments(summary).ToList();
            var wanted = all.Where(a => !a.Inline).ToList();

            // Programs are left out first, so that they do not use up the room.
            var usable = wanted.Select(a => (Attachment: a, Extension: Extension(a))).Where(a => a.Extension is not null).ToList();
            if (usable.Count > count)
            {
                throw new MailError("too_large", $"A draft can have at most {Outbox.MaxFiles} files. Leave some out, or ask the user to forward the email from their mail program.");
            }

            if (usable.Sum(a => a.Attachment.Size) > room * 11 / 10)
            {
                throw Outbox.TooLarge();
            }

            var files = new List<DraftFile>();
            var left = room;
            foreach (var (attachment, extension) in usable)
            {
                using var content = new MemoryStream();
                var part = summary.BodyParts.First(p => Parts.Number(p) == attachment.Part);
                await CopyPartAsync(folder, new UniqueId(reference.UidValidity, reference.Uid), part, data =>
                {
                    if (content.Length + data.Length > left)
                    {
                        throw Outbox.TooLarge();
                    }

                    content.Write(data.Span);
                }, token);

                var bytes = content.ToArray();
                if (bytes.AsSpan().StartsWith("MZ"u8))
                {
                    continue;
                }

                left -= bytes.Length;

                // The type follows from the checked extension. The sender's own could call a document a script.
                files.Add(new DraftFile(
                    FileNames.ForRecipient(attachment.Name) ?? $"attachment-{attachment.Part}.{extension}",
                    MimeTypes.GetMimeType("x." + extension), bytes, FromOriginal: true, part.ContentType.Charset));
            }

            return ((IReadOnlyList<DraftFile>)files, wanted.Count - files.Count, all.Count - wanted.Count);
        }, ct, files: true);

    /// <summary>Null for programs and scripts.</summary>
    private static string? Extension(AttachmentInfo attachment)
    {
        try
        {
            return FileNames.SafeExtension(attachment.Name, attachment.Type);
        }
        catch (MailError)
        {
            return null;
        }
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
