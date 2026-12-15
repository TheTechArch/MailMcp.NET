using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text.Json;
using MailMcp.Accounts;

namespace MailMcp.Policy;

public enum SendState
{
    Asked,
    Declined,

    /// <summary>Written before the mail server is contacted. Still there afterwards: the program ended on the way.</summary>
    Sending,
    Accepted,
    NotSent,
    Unknown,
}

/// <summary>Holds no addresses, subject or text.</summary>
public sealed record SendEntry(string AccountTag, string DraftId, SendState State, DateTimeOffset At)
{
    /// <summary>The email may have gone out, so it is never sent again.</summary>
    public bool MayHaveGone => State is SendState.Sending or SendState.Accepted or SendState.Unknown;
}

/// <param name="NotBefore">Set when the list was lost. Older drafts may have been sent already.</param>
public sealed record SendLogData(long Generation, DateTimeOffset NotBefore, IReadOnlyList<SendEntry> Entries);

/// <summary>
/// What was sent, and how often the user was asked, across processes and restarts (SEC-19, FR-COMP-10). Encrypted like
/// the vault and with the same protection against older copies, because an older list would allow sending twice.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class SendLog(string folder, IGenerationStore generations, TimeProvider? time = null)
{
    public const int MaxRecipients = 10;
    public const int MaxPerHour = 10;
    public const int MaxPerDay = 50;
    public const int MaxQuestionsPerHour = 20;

    private static readonly byte[] Purpose = "MailMcp send log v1"u8.ToArray();

    private readonly TimeProvider _time = time ?? TimeProvider.System;
    private readonly string _path = Path.Combine(folder, "sends.bin");

    public static SendLog ForCurrentUser() => new(UserFolder.Path, new RegistryGenerationStore(valueName: "SendLogGeneration"));

    public IReadOnlyList<SendEntry> Entries() => Load().Entries;

    /// <summary>The newest entry that says the draft may have gone out.</summary>
    public SendEntry? Earlier(string accountTag, string draftId) => Earlier(Load(), accountTag, draftId);

    /// <summary>Notes that the user is asked, or refuses. Both count, so an assistant cannot wear the user down.</summary>
    public void Ask(string accountTag, string draftId, DateTimeOffset created) => Change(data =>
    {
        Demand(data, accountTag, draftId, created);
        var now = _time.GetUtcNow();
        var recent = data.Entries.Where(e => e.AccountTag == accountTag && now - e.At < TimeSpan.FromHours(1)).ToList();
        if (recent.Any(e => e.DraftId == draftId && e.State == SendState.Declined))
        {
            throw new MailError("approval_declined", "The user said no to sending this draft less than an hour ago. Do not ask again. Ask the user in the conversation what they want changed.");
        }

        return recent.Count(e => e.State == SendState.Asked) >= MaxQuestionsPerHour
            ? throw new MailError("approval_limit", $"The user has been asked {MaxQuestionsPerHour} times within an hour. The drafts are kept. Try again later, or the user can send them in their mail program.")
            : [.. data.Entries, new(accountTag, draftId, SendState.Asked, now)];
    });

    public void Decline(string accountTag, string draftId) =>
        Change(data => [.. data.Entries, new(accountTag, draftId, SendState.Declined, _time.GetUtcNow())]);

    /// <summary>Must succeed before the mail server is contacted. From then on the draft counts as possibly sent.</summary>
    public void Begin(string accountTag, string draftId, DateTimeOffset created) => Change(data =>
    {
        Demand(data, accountTag, draftId, created);
        return [.. data.Entries, new(accountTag, draftId, SendState.Sending, _time.GetUtcNow())];
    });

    public void Finish(string accountTag, string draftId, SendState state) => Change(data =>
        [.. data.Entries.Select(e => e.AccountTag == accountTag && e.DraftId == draftId && e.State == SendState.Sending ? e with { State = state } : e)]);

    /// <summary>Only for a person at the terminal. Drafts from before this moment cannot be sent any more.</summary>
    public void Reset()
    {
        Directory.CreateDirectory(folder);
        using var held = Lock();
        Save(new(0, _time.GetUtcNow(), []));
    }

    private void Demand(SendLogData data, string accountTag, string draftId, DateTimeOffset created)
    {
        if (Earlier(data, accountTag, draftId) is not null)
        {
            throw new MailError("already_sent", "This draft was sent, or may have been sent. It is never sent twice.");
        }

        if (created <= data.NotBefore)
        {
            throw new MailError("draft_not_ours", "This draft is older than the list of sent emails, so it may have been sent already. The user can send it in their mail program.");
        }

        var now = _time.GetUtcNow();
        int Since(TimeSpan period) => data.Entries.Count(e => e.AccountTag == accountTag && e.MayHaveGone && now - e.At < period);
        if (Since(TimeSpan.FromHours(1)) >= MaxPerHour || Since(TimeSpan.FromDays(1)) >= MaxPerDay)
        {
            throw new MailError("quota_reached", $"The limit of {MaxPerHour} emails per hour or {MaxPerDay} per day is reached. The draft is kept. Try again later, or the user can send it in their mail program.");
        }
    }

    private static SendEntry? Earlier(SendLogData data, string accountTag, string draftId) =>
        data.Entries.LastOrDefault(e => e.AccountTag == accountTag && e.DraftId == draftId && e.MayHaveGone);

    private void Change(Func<SendLogData, IReadOnlyList<SendEntry>> change)
    {
        try
        {
            Directory.CreateDirectory(folder);
            using var held = Lock();
            var data = Load();
            var old = _time.GetUtcNow() - TimeSpan.FromDays(2);

            // What may have gone out is kept for good.
            Save(data with { Entries = [.. change(data).Where(e => e.MayHaveGone || e.At > old)] });
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            throw Unusable(e);
        }
    }

    private FileStream Lock() => UserFolder.Lock(Path.Combine(folder, "sends.lock"),
        () => new MailError("busy", "Another mailmcp process is sending. Try again."));

    private SendLogData Load()
    {
        SendLogData data;
        try
        {
            data = JsonSerializer.Deserialize<SendLogData>(ProtectedData.Unprotect(File.ReadAllBytes(_path), Purpose, DataProtectionScope.CurrentUser)) ?? throw new JsonException();
        }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException)
        {
            data = new(0, DateTimeOffset.MinValue, []);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or CryptographicException or JsonException)
        {
            throw Unusable(e);
        }

        return data.Generation < generations.Get() ? throw Unusable(null) : data;
    }

    private void Save(SendLogData data)
    {
        var saved = data with { Generation = Math.Max(data.Generation, generations.Get()) + 1 };
        var temporary = _path + ".new";
        using (var file = new FileStream(temporary, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            file.Write(ProtectedData.Protect(JsonSerializer.SerializeToUtf8Bytes(saved), Purpose, DataProtectionScope.CurrentUser));
            file.Flush(flushToDisk: true);
        }

        File.Move(temporary, _path, overwrite: true);
        generations.Set(saved.Generation);
    }

    private static MailError Unusable(Exception? cause) => new("send_log_unusable",
        "The list of sent emails is missing, older than expected or unreadable, so nothing is sent. The drafts are kept. The user can start a new list in a terminal with: mailmcp sends reset", cause);
}
