using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text.Json;
using MailKit;
using MailKit.Net.Imap;
using MailKit.Search;
using MailMcp.Accounts;
using MailMcp.Policy;
using MimeKit;

namespace MailMcp.Mail;

public sealed record SearchRequest
{
    public required IReadOnlyList<string> Accounts { get; init; }
    public IReadOnlyList<string>? Folders { get; init; }
    public string? From { get; init; }
    public string? To { get; init; }
    public string? Subject { get; init; }
    public string? Text { get; init; }
    public string? MessageId { get; init; }
    public DateOnly? Since { get; init; }
    public DateOnly? Before { get; init; }
    public bool? Unread { get; init; }
    public bool? Flagged { get; init; }
    public bool? HasAttachments { get; init; }
    public int Limit { get; init; } = 20;
}

public sealed record FoundMessage(
    MessageRef Ref, DateTimeOffset Received, bool Unread, bool Flagged, bool Answered, long Size, int AttachmentCount, int EmbeddedImageCount,
    string From, string Subject, string? MessageId);

/// <param name="MatchCount">Only on the first page.</param>
public sealed record SearchedFolder(string Account, string Folder, int? MatchCount, bool IsEstimate);

public sealed record FolderFailure(string Account, string? Folder, string Code, string NextStep);

public sealed record SearchPage(
    IReadOnlyList<FoundMessage> Messages, IReadOnlyList<SearchedFolder> Folders, IReadOnlyList<FolderFailure> Failures,
    DateOnly? AssumedSince, string? NextCursor);

/// <summary>Searches on the mail server. Nothing is stored; the cursor carries the position (ADR-0012).</summary>
public sealed class Search(Gate gate, Connections connections)
{
    private const int MaxFolders = 10;
    private const int ChunkSize = 50;

    /// <summary>A hostile server can claim billions of matches in a few bytes.</summary>
    private const int MaxMatches = 1_000_000;

    private const int MaxExaminedForAttachments = 500;
    private const int TextSearchDays = 90;

    /// <summary>
    /// Header fields instead of ENVELOPE, because the sender controls the subject and MailKit ends the connection when
    /// an envelope value is very long.
    /// </summary>
    private static readonly FetchRequest ListFields = new(
        MessageSummaryItems.UniqueId | MessageSummaryItems.Flags | MessageSummaryItems.InternalDate | MessageSummaryItems.Size | MessageSummaryItems.BodyStructure,
        [HeaderId.From, HeaderId.Subject, HeaderId.MessageId]);

    /// <param name="fits">Decides whether one more message fits in the answer.</param>
    public async Task<SearchPage> RunAsync(SearchRequest request, string? cursorText, Func<FoundMessage, bool> fits, CancellationToken ct)
    {
        // Every permission is checked before any network contact.
        var grants = request.Accounts.Select(a => gate.Demand(a, Capability.Read)).ToList();
        if (request.Folders is { Count: > MaxFolders })
        {
            throw MailError.InvalidArgument($"Name at most {MaxFolders} folders.");
        }

        var cursor = cursorText is null ? null : Cursor.Parse(cursorText, request);
        if (cursor?.Positions.Any(p => !grants.Any(g => g.Account.Alias == p.Account && g.Account.Tag == p.Tag)) == true)
        {
            throw new MailError("stale_reference", "An account was set up again since the last page. Start the search again without a cursor.");
        }

        var assumedSince = cursor is not null
            ? cursor.Since
            : request is { Text: not null, Since: null, MessageId: null }
                ? DateOnly.FromDateTime(DateTime.Now).AddDays(-TextSearchDays)
                : (DateOnly?)null;
        var effective = request with { Since = request.Since ?? assumedSince };

        var scans = (await Task.WhenAll(grants.Select(g => ScanAccountAsync(g, effective, cursor, ct)))).SelectMany(s => s).ToList();
        var good = scans.Where(s => s.Failure is null).ToList();
        if (scans.Count > 0 && good.Count == 0)
        {
            throw scans[0].Failure!;
        }

        var messages = Merge(good, request.Limit, fits);
        var positions = good.Select(s => s.Position()).ToList();
        var next = request.Limit > 0 && positions.Any(p => p.Below > 1)
            ? new Cursor(Cursor.HashOf(request), assumedSince, positions).ToString()
            : null;
        var isEstimate = effective.Since is not null || effective.Before is not null;
        return new SearchPage(
            messages,
            [.. good.Select(s => new SearchedFolder(s.Account.Alias, s.Folder!, s.MatchCount, isEstimate))],
            [.. scans.Where(s => s.Failure is not null).Select(s => new FolderFailure(s.Account.Alias, s.Folder, s.Failure!.Code, s.Failure.NextStep))],
            assumedSince,
            next);
    }

    /// <summary>Takes the newest of the next entries of all folders, so the order across folders is approximate.</summary>
    private static List<FoundMessage> Merge(List<FolderScan> scans, int limit, Func<FoundMessage, bool> fits)
    {
        var result = new List<FoundMessage>();
        while (result.Count < limit)
        {
            var next = scans.Where(s => s.Taken < s.Found.Count).MaxBy(s => s.Found[s.Taken].Received);
            if (next is null || !fits(next.Found[next.Taken]))
            {
                break;
            }

            result.Add(next.Found[next.Taken++]);
        }

        return result;
    }

    private async Task<IReadOnlyList<FolderScan>> ScanAccountAsync(Grant grant, SearchRequest request, Cursor? cursor, CancellationToken ct)
    {
        try
        {
            return await connections.RunAsync(grant, async (client, token) =>
            {
                var scans = new List<FolderScan>();
                var targets = cursor is null
                    ? await ResolveAsync(client, request, token)
                    : [.. cursor.Positions.Where(p => p.Account == grant.Account.Alias).Select(p => (p.Folder, (FolderPosition?)p))];
                foreach (var (folder, position) in targets)
                {
                    var scan = new FolderScan(grant.Account, folder);
                    scans.Add(scan);
                    try
                    {
                        await ScanFolderAsync(client, scan, request, position, token);
                    }
                    catch (MailError e)
                    {
                        scan.Failure = e;
                    }
                    catch (ImapCommandException e)
                    {
                        scan.Failure = new MailError("unsupported_by_server",
                            "The mail server refused this search. Try plain English letters or fewer filters.", e);
                    }
                }

                return scans;
            }, ct);
        }
        catch (MailError e)
        {
            return [new FolderScan(grant.Account, null) { Failure = e }];
        }
    }

    private static async Task<List<(string Folder, FolderPosition? Position)>> ResolveAsync(
        ImapClient client, SearchRequest request, CancellationToken ct)
    {
        if (request is { Folders: null or { Count: 0 }, MessageId: null })
        {
            return [("INBOX", null)];
        }

        var known = await Folders.ListAsync(client, ct);
        var wanted = request.Folders is { Count: > 0 } named
            ? named.Select(name => known.FirstOrDefault(k => k.Path == name)?.Path
                ?? known.FirstOrDefault(k => k.Role == name.ToLowerInvariant())?.Path
                ?? name)
            : known.Where(k => k.CanOpen && k.Role is "inbox" or "archive" or "sent" or "all").Select(k => k.Path);
        return [.. wanted.Distinct().Select(f => (f, (FolderPosition?)null))];
    }

    private static async Task ScanFolderAsync(
        ImapClient client, FolderScan scan, SearchRequest request, FolderPosition? position, CancellationToken ct)
    {
        if (position is { Below: <= 1 })
        {
            scan.UidValidity = position.UidValidity;
            return;
        }

        var folder = await Folders.OpenReadOnlyAsync(client, scan.Folder!, ct);
        scan.UidValidity = folder.UidValidity;
        if (position is not null && position.UidValidity != folder.UidValidity)
        {
            throw new MailError("stale_reference", "The folder changed since the last page. Start the search again without a cursor.");
        }

        scan.StartedBelow = position?.Below;
        var query = QueryFor(request);
        var matches = position is null
            ? await folder.SearchAsync(query, ct)
            : await folder.SearchAsync(new UniqueIdRange(UniqueId.MinValue, new UniqueId(position.Below - 1)), query, ct);

        if (HasMoreThan(matches, MaxMatches))
        {
            throw new MailError("too_large", "The folder has too many matches. Use a shorter period or more filters.");
        }

        // Mail that arrives later stays out of the following pages, also when this folder gives nothing to this one.
        scan.StartedBelow ??= Math.Max(folder.UidNext?.Id ?? 1, matches.Count == 0 ? 1 : matches.Max(u => u.Id) + 1);

        // These two are checked below, so the server's number would be too high.
        scan.MatchCount = position is null && request.MessageId is null && request.HasAttachments is null ? matches.Count : null;
        if (request.Limit == 0)
        {
            return;
        }

        var examined = 0;
        foreach (var chunk in matches.OrderByDescending(u => u.Id).Chunk(ChunkSize))
        {
            var summaries = await folder.FetchAsync(chunk, ListFields, ct);

            // Servers may also report other messages here, for example when a flag changes.
            var asked = chunk.Select(u => u.Id).ToHashSet();
            foreach (var summary in summaries.Where(s => asked.Contains(s.UniqueId.Id)).OrderByDescending(s => s.UniqueId.Id))
            {
                scan.ScannedTo = summary.UniqueId.Id;
                examined++;
                var message = Describe(scan, summary);
                if (summary.Flags?.HasFlag(MessageFlags.Deleted) != true && Matches(message, request))
                {
                    scan.Found.Add(message);
                }

                if (scan.Found.Count == request.Limit || (request.HasAttachments is not null && examined == MaxExaminedForAttachments))
                {
                    return;
                }
            }
        }

        scan.ScannedTo = 1;
    }

    /// <summary>A plain loop, because the library's Count, also used by Skip and Take, goes through every match.</summary>
    private static bool HasMoreThan(IEnumerable<UniqueId> matches, int limit)
    {
        var count = 0;
        foreach (var _ in matches)
        {
            if (++count > limit)
            {
                return true;
            }
        }

        return false;
    }

    private static FoundMessage Describe(FolderScan scan, IMessageSummary summary)
    {
        var flags = summary.Flags ?? MessageFlags.None;
        return new FoundMessage(
            new MessageRef(scan.Account.Alias, scan.Account.Tag, scan.Folder!, scan.UidValidity, summary.UniqueId.Id),
            summary.InternalDate ?? DateTimeOffset.MinValue,
            !flags.HasFlag(MessageFlags.Seen), flags.HasFlag(MessageFlags.Flagged), flags.HasFlag(MessageFlags.Answered),
            summary.Size ?? 0,
            Parts.Attachments(summary).Count(a => !a.Inline),
            Parts.Attachments(summary).Count(a => a.Inline),
            summary.Headers?[HeaderId.From] ?? "",
            summary.Headers?[HeaderId.Subject] ?? "",
            summary.Headers?[HeaderId.MessageId]?.Trim());
    }

    private static bool Matches(FoundMessage message, SearchRequest request) =>
        (request.Since is not { } since || message.Received >= LocalMidnight(since))
        && (request.Before is not { } before || message.Received < LocalMidnight(before))
        && (request.HasAttachments is not { } has || has == message.AttachmentCount > 0)
        && (request.MessageId is not { } id || message.MessageId?.Trim('<', '>') == BareId(id));

    private static string BareId(string messageId) => messageId.Trim().Trim('<', '>');

    private static DateTimeOffset LocalMidnight(DateOnly day) => new(day.ToDateTime(TimeOnly.MinValue, DateTimeKind.Local));

    private static SearchQuery QueryFor(SearchRequest request)
    {
        SearchQuery query = SearchQuery.NotDeleted;
        void And(SearchQuery? part) => query = part is null ? query : query.And(part);

        And(request.From is { } from ? SearchQuery.FromContains(from) : null);
        And(request.To is { } to ? SearchQuery.ToContains(to) : null);
        And(request.Subject is { } subject ? SearchQuery.SubjectContains(subject) : null);
        And(request.Text is { } text ? SearchQuery.MessageContains(text) : null);
        And(request.MessageId is { } id ? SearchQuery.HeaderContains("Message-ID", BareId(id)) : null);
        And(request.Unread is { } unread ? (unread ? SearchQuery.NotSeen : SearchQuery.Seen) : null);
        And(request.Flagged is { } flagged ? (flagged ? SearchQuery.Flagged : SearchQuery.NotFlagged) : null);

        // Servers compare whole days in an unknown time zone, so one day extra is asked for and filtered here.
        And(request.Since is { } since ? SearchQuery.DeliveredAfter(since.AddDays(-1).ToDateTime(TimeOnly.MinValue)) : null);
        And(request.Before is { } before ? SearchQuery.DeliveredBefore(before.AddDays(1).ToDateTime(TimeOnly.MinValue)) : null);
        return query;
    }

    private sealed class FolderScan(Account account, string? folder)
    {
        public Account Account { get; } = account;
        public string? Folder { get; } = folder;
        public uint UidValidity { get; set; }
        public int? MatchCount { get; set; }
        public MailError? Failure { get; set; }
        public List<FoundMessage> Found { get; } = [];
        public int Taken { get; set; }
        public uint? StartedBelow { get; set; }
        public uint ScannedTo { get; set; } = 1;

        /// <summary>The next page continues below the last message that was returned or ruled out.</summary>
        public FolderPosition Position() => new(Account.Alias, Account.Tag, Folder!, UidValidity,
            Taken == Found.Count ? ScannedTo : Taken > 0 ? Found[Taken - 1].Ref.Uid : StartedBelow ?? uint.MaxValue);
    }

    /// <param name="Below">Messages with a lower UID are still to be examined; 1 means finished.</param>
    internal sealed record FolderPosition(string Account, string Tag, string Folder, uint UidValidity, uint Below);

    internal sealed record Cursor(string Filters, DateOnly? Since, IReadOnlyList<FolderPosition> Positions)
    {
        public override string ToString() => Base64Url.EncodeToString(JsonSerializer.SerializeToUtf8Bytes(this));

        public static Cursor Parse(string text, SearchRequest request)
        {
            Cursor? cursor = null;
            try
            {
                cursor = JsonSerializer.Deserialize<Cursor>(Base64Url.DecodeFromChars(text));
            }
            catch (Exception e) when (e is FormatException or JsonException)
            {
            }

            return cursor is { Positions.Count: > 0 and <= 100 } && cursor.Filters == HashOf(request)
                && cursor.Positions.All(p => p is { Account: not null, Folder: not null })
                ? cursor
                : throw MailError.InvalidArgument("Use a cursor unchanged and with the same filters as the search that returned it.");
        }

        /// <summary>The page size may change between pages; the filters may not.</summary>
        public static string HashOf(SearchRequest request) =>
            Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(request with { Limit = 0 })))[..16];
    }
}
