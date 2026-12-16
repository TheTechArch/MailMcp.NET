using MailKit;
using MailKit.Net.Imap;
using MailMcp.Accounts;

namespace MailMcp.Mail;

/// <param name="MayBe">Every role that the server or the name suggests, for protecting the folder.</param>
/// <param name="Guessed">The role comes from the folder's name, not from the server.</param>
public sealed record FolderInfo(string Path, string? Role, bool Guessed, bool CanOpen, char Separator, IReadOnlyList<string> MayBe);

/// <summary>Lists folders and finds out which one is Sent, Archive and so on.</summary>
internal static class Folders
{
    private static readonly (FolderAttributes Attribute, string Role)[] ByAttribute =
    [
        (FolderAttributes.Inbox, "inbox"), (FolderAttributes.Sent, "sent"), (FolderAttributes.Archive, "archive"),
        (FolderAttributes.Drafts, "drafts"), (FolderAttributes.Junk, "junk"), (FolderAttributes.Trash, "trash"),
        (FolderAttributes.All, "all"),
    ];

    private static readonly Dictionary<string, string> ByName = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Sent"] = "sent", ["Sent Items"] = "sent", ["Sent Messages"] = "sent", ["Sendt"] = "sent", ["Sendte elementer"] = "sent",
        ["Archive"] = "archive", ["Archives"] = "archive", ["Arkiv"] = "archive",
        ["Drafts"] = "drafts", ["Kladd"] = "drafts", ["Utkast"] = "drafts",
        ["Junk"] = "junk", ["Junk Email"] = "junk", ["Junk E-mail"] = "junk", ["Spam"] = "junk", ["Søppelpost"] = "junk",
        ["Trash"] = "trash", ["Deleted Items"] = "trash", ["Deleted Messages"] = "trash", ["Papirkurv"] = "trash",
        ["Slettede elementer"] = "trash", ["All Mail"] = "all",

        // Some servers send what is put in such a folder (Courier's XCOURIEROUTBOX).
        ["Outbox"] = "outbox", ["Utboks"] = "outbox", ["Utboksen"] = "outbox",
    };

    public static bool IsRoleName(string name) => ByName.ContainsKey(name) || name.Equals("INBOX", StringComparison.OrdinalIgnoreCase);

    public static async Task<IReadOnlyList<FolderInfo>> ListAsync(ImapClient client, CancellationToken ct)
    {
        var found = new List<IMailFolder>();
        foreach (var space in client.PersonalNamespaces)
        {
            found.AddRange(await client.GetFoldersAsync(space, StatusItems.None, subscribedOnly: false, ct));
        }

        if (client.Inbox is { } inbox && found.All(f => f.FullName != inbox.FullName))
        {
            found.Insert(0, inbox);
        }

        var known = found.Where(f => f.FullName.Length > 0).DistinctBy(f => f.FullName)
            .Select(f => (Folder: f, Role: RoleFromServer(f))).ToList();
        var assigned = known.Select(k => k.Role).OfType<string>().ToHashSet();

        return
        [
            .. known.Select(k =>
            {
                var guess = k.Role is null && ByName.TryGetValue(k.Folder.Name, out var role) && assigned.Add(role) ? role : null;
                var canOpen = (k.Folder.Attributes & (FolderAttributes.NoSelect | FolderAttributes.NonExistent)) == 0;
                var mayBe = ByAttribute.Where(a => k.Folder.Attributes.HasFlag(a.Attribute)).Select(a => a.Role)
                    .Concat(ByName.TryGetValue(k.Folder.Name, out var named) ? [named] : []).Distinct().ToList();
                return new FolderInfo(k.Folder.FullName, k.Role ?? guess, guess is not null, canOpen, k.Folder.DirectorySeparator, mayBe);
            }),
        ];
    }

    /// <summary>The UIDVALIDITY of each of these folders that can be opened. One that cannot is left out.</summary>
    public static async Task<FolderMarks> ValidityAsync(ImapClient client, IEnumerable<string> paths, CancellationToken ct)
    {
        var found = new FolderMarks();
        foreach (var path in paths.Distinct())
        {
            try
            {
                var folder = path.Equals("INBOX", StringComparison.OrdinalIgnoreCase) ? client.Inbox! : await client.GetFolderAsync(path, ct);
                await folder.StatusAsync(StatusItems.UidValidity, ct);
                found[path] = folder.UidValidity;
            }
            catch (Exception e) when (e is FolderNotFoundException or ImapCommandException)
            {
                // Gone, or a folder that only holds others.
            }
        }

        return found;
    }

    /// <summary>Whether copies of sent mail can go there. Not when it is now marked for something else, or the server names another folder for sent mail.</summary>
    public static bool IsUsableForSent(Account account, IReadOnlyList<FolderInfo> folders, string path) =>
        folders.FirstOrDefault(f => f.Path == path) is { CanOpen: true } folder
        && !UnsuitableFor("sent", folder, ForOtherThanSent(account), folders)
        && !folders.Any(f => f is { Role: "sent", Guessed: false } && f.Path != path);

    /// <summary>What the user confirmed for other purposes. The server may not mark these folders.</summary>
    public static IReadOnlyList<string> ForOtherThanSent(Account account) =>
        [.. new[] { account.DraftsFolder, account.JunkFolder, account.TrashFolder }.OfType<string>()];

    /// <summary>
    /// The inbox, a folder chosen for something else, one that the server or its name says is (also) for something
    /// else, or a folder inside such a folder. Folders inside the inbox are fine: some servers keep all folders there.
    /// </summary>
    internal static bool UnsuitableFor(string role, FolderInfo folder, IReadOnlyList<string> taken, IReadOnlyList<FolderInfo> all) =>
        folder.Role == "inbox" || taken.Contains(folder.Path) || folder.MayBe.Any(r => r != role)
        || all.Any(a => a != folder && folder.Path.StartsWith(a.Path + a.Separator, StringComparison.OrdinalIgnoreCase)
            && (taken.Contains(a.Path) || a.MayBe.Any(r => r is not ("inbox" or "archive"))));

    private static string? RoleFromServer(IMailFolder folder) =>
        folder.FullName.Equals("INBOX", StringComparison.OrdinalIgnoreCase)
            ? "inbox"
            : ByAttribute.Where(a => folder.Attributes.HasFlag(a.Attribute)).Select(a => a.Role).FirstOrDefault();

    /// <summary>Opens the folder and finds the message, or reports that the reference is no longer valid.</summary>
    public static async Task<(IMailFolder Folder, IMessageSummary Summary)> OpenMessageAsync(
        ImapClient client, MessageRef reference, FetchRequest fields, CancellationToken ct)
    {
        var folder = await OpenReadOnlyAsync(client, reference.Folder, ct);
        if (folder.UidValidity != reference.UidValidity)
        {
            throw MailError.Stale();
        }

        var uid = new UniqueId(reference.UidValidity, reference.Uid);
        var summary = (await folder.FetchAsync([uid], fields, ct)).FirstOrDefault(s => s.UniqueId.Id == uid.Id);
        return summary is null || summary.Flags?.HasFlag(MessageFlags.Deleted) == true ? throw MailError.Stale() : (folder, summary);
    }

    /// <summary>Opens with EXAMINE, so nothing done here can change the folder (FR-READ-10).</summary>
    public static Task<IMailFolder> OpenReadOnlyAsync(ImapClient client, string path, CancellationToken ct) =>
        OpenAsync(client, path, FolderAccess.ReadOnly, ct);

    public static async Task<IMailFolder> FindAsync(ImapClient client, string path, CancellationToken ct)
    {
        try
        {
            return await client.GetFolderAsync(path, ct);
        }
        catch (FolderNotFoundException e)
        {
            throw new MailError("folder_not_found", "The folder no longer exists. List the folders again.", e);
        }
    }

    /// <summary>For <see cref="Organizer"/> only.</summary>
    public static async Task<IMailFolder> OpenForChangeAsync(ImapClient client, string path, CancellationToken ct)
    {
        var folder = await OpenAsync(client, path, FolderAccess.ReadWrite, ct);
        return folder.Access == FolderAccess.ReadWrite ? folder
            : throw new MailError("read_only_folder", "The mail server does not allow changes in this folder.");
    }

    private static async Task<IMailFolder> OpenAsync(ImapClient client, string path, FolderAccess access, CancellationToken ct)
    {
        try
        {
            var folder = path.Equals("INBOX", StringComparison.OrdinalIgnoreCase) ? client.Inbox! : await client.GetFolderAsync(path, ct);

            // A folder left open shows the state of an earlier call, so it is opened again.
            if (folder.IsOpen)
            {
                await folder.CloseAsync(expunge: false, ct);
            }

            await folder.OpenAsync(access, ct);
            return folder;
        }
        catch (Exception e) when (e is FolderNotFoundException or ImapCommandException)
        {
            throw new MailError("folder_not_found", "The folder does not exist or cannot be opened. List the folders first.", e);
        }
    }
}
