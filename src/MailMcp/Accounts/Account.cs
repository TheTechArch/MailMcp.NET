using System.Text.RegularExpressions;

namespace MailMcp.Accounts;

/// <summary>What an account may be used for (ADR-0007). Saved as a number, so values never change.</summary>
[Flags]
public enum Capability
{
    None = 0,
    Read = 1,
    Download = 2,
    Draft = 4,
    Attach = 8,
    Organize = 16,
    Trash = 32,
    Send = 64,
}

/// <summary>Both modes are encrypted. There is deliberately no plaintext or "automatic" choice (SEC-07).</summary>
public enum TlsMode
{
    Implicit,
    StartTls,
}

/// <summary>
/// UIDVALIDITY by folder path. Equal when the content is equal: accounts are compared to notice changes, and every read
/// of the vault gives new objects.
/// </summary>
public sealed class FolderMarks : Dictionary<string, uint>, IEquatable<FolderMarks>
{
    public FolderMarks()
    {
    }

    public FolderMarks(IEnumerable<KeyValuePair<string, uint>> marks) : base(marks)
    {
    }

    public bool Equals(FolderMarks? other) =>
        other is not null && Count == other.Count && this.All(m => other.TryGetValue(m.Key, out var value) && value == m.Value);

    public override bool Equals(object? obj) => Equals(obj as FolderMarks);

    public override int GetHashCode() => this.Aggregate(Count, (hash, mark) => hash ^ HashCode.Combine(mark.Key, mark.Value));
}

/// <summary>The server for outgoing mail.</summary>
/// <param name="UserName">Null: the same as for reading, and so is the password.</param>
/// <param name="SaveCopy">False when the mail host puts a copy in Sent by itself.</param>
public sealed record OutgoingServer(string Host, int Port, TlsMode Tls, string? UserName, string? Password, bool SaveCopy)
{
    /// <summary>Keeps the password out of logs, exceptions and test output.</summary>
    public override string ToString() => $"Outgoing server {Host}";
}

/// <summary>
/// Who may be written to when sending: exact addresses, and domains as <c>@example.com</c>. Empty means nobody (SEC-17).
/// Equal when the content is equal, for the same reason as <see cref="FolderMarks"/>.
/// </summary>
public sealed class RecipientList : List<string>, IEquatable<RecipientList>
{
    public RecipientList()
    {
    }

    public RecipientList(IEnumerable<string> entries) : base(entries)
    {
    }

    /// <summary>A subdomain is another domain.</summary>
    public bool Allows(string address) =>
        this.Any(e => e.StartsWith('@')
            ? address.LastIndexOf('@') is > 0 and var at && address[at..].Equals(e, StringComparison.OrdinalIgnoreCase)
            : address.Equals(e, StringComparison.OrdinalIgnoreCase));

    public bool Equals(RecipientList? other) => other is not null && this.SequenceEqual(other, StringComparer.Ordinal);

    public override bool Equals(object? obj) => Equals(obj as RecipientList);

    public override int GetHashCode() => this.Aggregate(Count, HashCode.Combine);
}

/// <summary>
/// One mailbox: where the secret goes and what may be done with it, kept together with the secret (ADR-0008).
/// </summary>
public sealed partial record Account
{
    public required string Alias { get; init; }

    /// <summary>Random per registration, so a reused alias cannot revive old references (ADR-0006).</summary>
    public required string Tag { get; init; }

    public required string Address { get; init; }
    public required string Host { get; init; }
    public required int Port { get; init; }
    public required TlsMode Tls { get; init; }
    public required string UserName { get; init; }
    public required string Password { get; init; }
    public required Capability Capabilities { get; init; }

    // Not required: accounts saved by earlier versions do not have these.

    /// <summary>The name recipients see.</summary>
    public string? DisplayName { get; init; }

    /// <summary>Attachments are saved here and nowhere else.</summary>
    public string? DownloadFolder { get; init; }

    /// <summary>Confirmed by the user, because some servers act on messages saved in certain folders.</summary>
    public string? DraftsFolder { get; init; }

    // The special folders, as the server named them or the user confirmed them. Moves depend on them.

    public string? SentFolder { get; init; }
    public string? JunkFolder { get; init; }
    public string? TrashFolder { get; init; }
    public string? ArchiveFolder { get; init; }

    /// <summary>
    /// The UIDVALIDITY of each confirmed folder when the user confirmed it, by path. A folder made again under the same
    /// name gets a new one, so a renamed special folder cannot be replaced by an ordinary one without notice.
    /// </summary>
    public FolderMarks? FolderValidity { get; init; }

    /// <summary>Only files directly in here can be attached to drafts. The real path, after all links.</summary>
    public string? OutboxFolder { get; init; }

    public OutgoingServer? Outgoing { get; init; }

    public RecipientList? AllowedRecipients { get; init; }

    /// <summary>The folders whose purpose the user confirmed, and which are therefore protected.</summary>
    public IEnumerable<string> ConfirmedFolders() => new[] { DraftsFolder, SentFolder, JunkFolder, TrashFolder }.OfType<string>();

    public static bool IsValidAlias(string? value) => value is not null && AliasPattern().IsMatch(value);

    public static string NewTag() =>
        System.Security.Cryptography.RandomNumberGenerator.GetString("abcdefghijkmnpqrstuvwxyz23456789", 6);

    /// <summary>Keeps the password out of logs, exceptions and test output.</summary>
    public override string ToString() => $"Account {Alias}";

    [GeneratedRegex(@"\A[a-z0-9-]{1,32}\z")]
    private static partial Regex AliasPattern();
}
