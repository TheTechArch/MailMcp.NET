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

    /// <summary>Not sent, because the outgoing server refused the password. Trying again at once can lock the account.</summary>
    SignInRefused,
}

/// <summary>Holds no addresses, subject or text.</summary>
/// <param name="Content">The content hash, so that the same email is known again under another draft ID. Missing in older entries.</param>
/// <param name="Question">Which question it belongs to, across processes. Missing in older entries.</param>
public sealed record SendEntry(string AccountTag, string DraftId, SendState State, DateTimeOffset At, string? Content = null, string? Question = null)
{
    /// <summary>The email may have gone out, so it is never sent again.</summary>
    public bool MayHaveGone => State is SendState.Sending or SendState.Accepted or SendState.Unknown;
}

/// <param name="NotBefore">Set when the list was lost. Older drafts may have been sent already.</param>
/// <param name="Refused">IDs and content hashes of the drafts that existed then. Unlike the time, this does not depend on the clock.</param>
public sealed record SendLogData(long Generation, DateTimeOffset NotBefore, IReadOnlyList<SendEntry> Entries, IReadOnlyList<string>? Refused = null);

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

    private static readonly TimeSpan SignInPause = TimeSpan.FromMinutes(5);

    private static readonly byte[] Purpose = "MailMcp send log v1"u8.ToArray();

    private readonly TimeProvider _time = time ?? TimeProvider.System;
    private readonly string _path = Path.Combine(folder, "sends.bin");

    public static SendLog ForCurrentUser() => new(UserFolder.Path, new RegistryGenerationStore(valueName: "SendLogGeneration"));

    public IReadOnlyList<SendEntry> Entries() => Read().Entries;

    /// <summary>The newest entry that says the draft may have gone out.</summary>
    public SendEntry? Earlier(string accountTag, string draftId, string? content) => Earlier(Read().Entries, accountTag, draftId, content);

    /// <summary>Notes that the user is asked. Questions count, so an assistant cannot wear the user down.</summary>
    /// <returns>The question. Only the newest one for a draft can be answered with yes, in whichever process it was asked.</returns>
    public string Ask(string accountTag, string draftId, string? content, DateTimeOffset created)
    {
        var question = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(8));
        Change(data => Ask(data, accountTag, draftId, content, created, question));
        return question;
    }

    private IReadOnlyList<SendEntry> Ask(SendLogData data, string accountTag, string draftId, string? content, DateTimeOffset created, string question)
    {
        Demand(data, accountTag, draftId, content, created);
        var now = _time.GetUtcNow();
        var recent = data.Entries.Where(e => now - e.At < TimeSpan.FromHours(1)).ToList();
        if (recent.Any(e => Same(e, accountTag, draftId, content) && e.State == SendState.Declined))
        {
            throw new MailError("approval_declined", "The user said no to sending this draft less than an hour ago. Do not ask again. Ask the user in the conversation what they want changed.");
        }

        return recent.Count(e => e.AccountTag == accountTag && e.State == SendState.Asked) >= MaxQuestionsPerHour
            ? throw new MailError("approval_limit", $"The user has been asked {MaxQuestionsPerHour} times within an hour. The drafts are kept. Try again later, or the user can send them in their mail program.")
            : [.. data.Entries, new(accountTag, draftId, SendState.Asked, now, content, question)];
    }

    /// <summary>A no also ends the questions about this draft in other processes.</summary>
    /// <returns>An attempt that came first. Then the no was too late.</returns>
    public SendEntry? Decline(string accountTag, string draftId, string? content)
    {
        SendEntry? earlier = null;
        Change(data =>
        {
            earlier = Earlier(data.Entries, accountTag, draftId, content);
            return [.. data.Entries, new(accountTag, draftId, SendState.Declined, _time.GetUtcNow(), content)];
        });
        return earlier;
    }

    /// <summary>Must succeed before the mail server is contacted. From then on the draft counts as possibly sent.</summary>
    public void Begin(string accountTag, string draftId, string? content, DateTimeOffset created, string question) => Change(data =>
    {
        DemandCurrent(data, accountTag, draftId, content, created, question);
        return [.. data.Entries, new(accountTag, draftId, SendState.Sending, _time.GetUtcNow(), content, question)];
    });

    /// <summary>The same checks as <see cref="Begin"/>, without noting anything. For what must happen just before.</summary>
    public void DemandCurrent(string accountTag, string draftId, string? content, DateTimeOffset created, string question) =>
        DemandCurrent(Read(), accountTag, draftId, content, created, question);

    private void DemandCurrent(SendLogData data, string accountTag, string draftId, string? content, DateTimeOffset created, string question)
    {
        Demand(data, accountTag, draftId, content, created);

        // By order and not by time, so that a changed clock makes no difference.
        var last = data.Entries.LastOrDefault(e => Same(e, accountTag, draftId, content) && e.State is SendState.Asked or SendState.Declined);
        if (last?.State == SendState.Declined)
        {
            throw new MailError("approval_declined", "The user said no to sending this draft in another session, so it was not sent. Do not ask again. Ask the user in the conversation what they want changed.");
        }

        if (last?.Question != question)
        {
            throw new MailError("approval_expired", "The user has been asked about this draft again in another session, so this answer does not count and nothing was sent because of it.");
        }
    }

    public void Finish(string accountTag, string draftId, SendState state) => Change(data =>
        [.. data.Entries.Select(e => e.AccountTag != accountTag || e.DraftId != draftId || e.State != SendState.Sending ? e

            // The pause counts from the refusal, and connecting may have taken a while.
            : e with { State = state, At = state == SendState.SignInRefused ? _time.GetUtcNow() : e.At })]);

    /// <summary>
    /// Held from before the attempt is noted until its outcome is. Otherwise two emails at once could both try a wrong
    /// password before either has noted that it was refused.
    /// </summary>
    public IDisposable OneAtATime(string accountTag)
    {
        try
        {
            Directory.CreateDirectory(folder);
            return UserFolder.Lock(Path.Combine(folder, $"sending-{accountTag}.lock"),
                () => new MailError("busy", "Another email is being sent from this account, so this one was not sent. Call the tool again in a moment to ask the user once more."));
        }
        catch (UnauthorizedAccessException e)
        {
            throw Unusable(e);
        }
    }

    /// <summary>The user has just signed in with the settings in a terminal.</summary>
    public void SignInWorks(string accountTag) => Change(data =>
        [.. data.Entries.Select(e => e.AccountTag == accountTag && e.State == SendState.SignInRefused ? e with { State = SendState.NotSent } : e)]);

    /// <summary>Only for a person at the terminal. Drafts from before this moment cannot be sent any more.</summary>
    /// <param name="drafts">Every draft there is now.</param>
    public void Reset(IEnumerable<JournalEntry> drafts)
    {
        Directory.CreateDirectory(folder);
        using var held = Lock();

        // Also what the old list still tells, because the list of drafts may have lost some.
        SendLogData? old = null;
        try
        {
            old = ReadFile();
        }
        catch (MailError)
        {
        }

        var sent = (old?.Entries ?? []).Where(e => e.MayHaveGone).SelectMany(e => new[] { e.DraftId, e.Content });
        Save(new(0, _time.GetUtcNow(), [],
            [.. drafts.SelectMany(d => new[] { d.DraftId, d.ContentHash }).Concat(sent).Concat(old?.Refused ?? []).OfType<string>().Distinct()]));
    }

    private void Demand(SendLogData data, string accountTag, string draftId, string? content, DateTimeOffset created)
    {
        if (Earlier(data.Entries, accountTag, draftId, content) is not null)
        {
            throw new MailError("already_sent", "This draft was sent, or may have been sent. It is never sent twice.");
        }

        if (created <= data.NotBefore || data.Refused?.Any(r => r == draftId || r == content) == true)
        {
            throw new MailError("draft_not_ours", "This draft is older than the list of sent emails, so it may have been sent already. The user can send it in their mail program.");
        }

        var now = _time.GetUtcNow();
        if (data.Entries.Any(e => e.AccountTag == accountTag && e.State == SendState.SignInRefused && now - e.At < SignInPause))
        {
            throw new MailError("auth_required", "The outgoing mail server refused the sign-in less than 5 minutes ago. It is not tried again yet, so that the account is not locked. The draft is kept. The user can check the settings in a terminal with: mailmcp account allow <name> send");
        }

        int Since(TimeSpan period) => data.Entries.Count(e => e.AccountTag == accountTag && e.MayHaveGone && now - e.At < period);
        if (Since(TimeSpan.FromHours(1)) >= MaxPerHour || Since(TimeSpan.FromDays(1)) >= MaxPerDay)
        {
            throw new MailError("quota_reached", $"The limit of {MaxPerHour} emails per hour or {MaxPerDay} per day is reached. The draft is kept. Try again later, or the user can send it in their mail program.");
        }
    }

    private static SendEntry? Earlier(IReadOnlyList<SendEntry> entries, string accountTag, string draftId, string? content) =>
        entries.LastOrDefault(e => Same(e, accountTag, draftId, content) && e.MayHaveGone);

    /// <summary>The list of drafts is a plain file, so another draft ID alone does not show that it is another email.</summary>
    private static bool Same(SendEntry entry, string accountTag, string draftId, string? content) =>
        (entry.AccountTag == accountTag && entry.DraftId == draftId) || (content is not null && entry.Content == content);

    /// <summary>With the lock, because a list read while another process saves looks older than it should be.</summary>
    private SendLogData Read()
    {
        try
        {
            Directory.CreateDirectory(folder);
            using var held = Lock();
            return Load();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            throw Unusable(e);
        }
    }

    private void Change(Func<SendLogData, IReadOnlyList<SendEntry>> change)
    {
        try
        {
            Directory.CreateDirectory(folder);
            using var held = Lock();
            var data = Load();
            var old = _time.GetUtcNow() - TimeSpan.FromDays(2);
            var entries = change(data);

            // What may have gone out is kept for good. The rest goes only when everything about the draft is old, because
            // the newest question decides, and after a change of the clock it need not have the latest time.
            var recent = entries.Where(e => e.At > old).Select(e => (e.AccountTag, e.DraftId)).ToHashSet();
            Save(data with { Entries = [.. entries.Where(e => e.MayHaveGone || recent.Contains((e.AccountTag, e.DraftId)))] });
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or CryptographicException)
        {
            throw Unusable(e);
        }
    }

    private FileStream Lock() => UserFolder.Lock(Path.Combine(folder, "sends.lock"),
        () => new MailError("busy", "Another mailmcp process is sending. Try again."));

    private SendLogData Load() => ReadFile() is var data && data.Generation < generations.Get() ? throw Unusable(null) : data;

    private SendLogData ReadFile()
    {
        try
        {
            return JsonSerializer.Deserialize<SendLogData>(ProtectedData.Unprotect(File.ReadAllBytes(_path), Purpose, DataProtectionScope.CurrentUser)) ?? throw new JsonException();
        }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException)
        {
            return new(0, DateTimeOffset.MinValue, []);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or CryptographicException or JsonException)
        {
            throw Unusable(e);
        }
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
