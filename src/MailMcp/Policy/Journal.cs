using System.Text.Json;
using MailMcp.Accounts;

namespace MailMcp.Policy;

/// <summary>A draft we saved or were about to save. Holds no addresses, names, subject or text, only a hash of the request.</summary>
/// <param name="Saved">False from just before saving until the mail server has confirmed it.</param>
/// <param name="RefFromSaving">
/// The server named the message when it saved it. A reference found later by its Message-ID may be a version the user has edited.
/// </param>
/// <param name="ContentHash">What the recipients get. Sending compares it, to notice a changed draft. Missing in older entries.</param>
/// <param name="Warnings">Our own sentences, so that a repeated call can give them again. Missing in older entries.</param>
public sealed record JournalEntry(
    string AccountTag, string RequestId, string RequestHash, string DraftId, string MessageId, string Folder,
    DateTimeOffset Created, bool Saved, string? Ref, IReadOnlyList<string>? Warnings = null, int FileCount = 0, bool RefFromSaving = false, string? ContentHash = null);

/// <summary>
/// Remembers drafts across calls, processes and restarts, so repeating a request never gives a second one
/// (FR-COMP-14). Entries are kept for good; each takes about 300 bytes.
/// </summary>
public sealed class Journal(string folder)
{
    private readonly string _path = Path.Combine(folder, "drafts.json");

    public static Journal ForCurrentUser() => new(UserFolder.Path);

    public JournalEntry? Find(string accountTag, string requestId) =>
        Read().FirstOrDefault(e => e.AccountTag == accountTag && e.RequestId == requestId);

    public IReadOnlyList<JournalEntry> All() => Read();

    public JournalEntry? FindDraft(string draftId) => Read().FirstOrDefault(e => e.DraftId == draftId);

    /// <summary>True only for the very message we saved. Editing a draft gives it a new reference.</summary>
    public bool IsOwnDraft(Mail.MessageRef reference) =>
        reference.ToString() is var text && Read().Any(e => e.Saved && e.RefFromSaving && e.AccountTag == reference.Tag && e.Ref == text);

    /// <summary>Adds the entry, unless another process has just added one for the same request.</summary>
    public bool TryAdd(JournalEntry entry)
    {
        var added = false;
        Change(entries =>
        {
            added = !entries.Any(e => Same(e, entry));
            return added ? [.. entries, entry] : entries;
        });
        return added;
    }

    /// <summary>Changes only the very entry that was read or added, never one that replaced it.</summary>
    public void Replace(JournalEntry entry) => Change(entries => [.. entries.Select(e => e.DraftId == entry.DraftId ? entry : e)]);

    public void Remove(JournalEntry entry) => Change(entries => [.. entries.Where(e => e.DraftId != entry.DraftId)]);

    private static bool Same(JournalEntry a, JournalEntry b) => a.AccountTag == b.AccountTag && a.RequestId == b.RequestId;

    private void Change(Func<List<JournalEntry>, List<JournalEntry>> change)
    {
        try
        {
            Directory.CreateDirectory(folder);
            using var held = UserFolder.Lock(Path.Combine(folder, "drafts.lock"),
                () => new MailError("busy", "Another mailmcp process is saving a draft. Try again."));
            var entries = change(Read());
            var temporary = _path + ".new";
            using (var file = new FileStream(temporary, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(file, entries);
                file.Flush(flushToDisk: true);
            }

            File.Move(temporary, _path, overwrite: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            throw Unusable(e);
        }
    }

    private List<JournalEntry> Read()
    {
        try
        {
            return JsonSerializer.Deserialize<List<JournalEntry>>(File.ReadAllBytes(_path)) ?? throw new JsonException();
        }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException)
        {
            return [];
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            // Starting over silently could save drafts twice.
            throw Unusable(e);
        }
    }

    private static MailError Unusable(Exception cause) => new("journal_unusable",
        "The list of earlier drafts could not be read or written, so no draft was saved. The user can look at the file .mailmcp\\drafts.json in their profile folder.", cause);
}
