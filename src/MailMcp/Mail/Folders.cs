using MailKit;
using MailKit.Net.Imap;

namespace MailMcp.Mail;

/// <param name="Guessed">The role comes from the folder's name, not from the server.</param>
public sealed record FolderInfo(string Path, string? Role, bool Guessed, bool CanOpen);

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
        ["Slettede elementer"] = "trash",
    };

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
                return new FolderInfo(k.Folder.FullName, k.Role ?? guess, guess is not null, canOpen);
            }),
        ];
    }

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
    public static async Task<IMailFolder> OpenReadOnlyAsync(ImapClient client, string path, CancellationToken ct)
    {
        try
        {
            var folder = path.Equals("INBOX", StringComparison.OrdinalIgnoreCase) ? client.Inbox! : await client.GetFolderAsync(path, ct);

            // A folder left open shows the state of an earlier call, so it is opened again.
            if (folder.IsOpen)
            {
                await folder.CloseAsync(expunge: false, ct);
            }

            await folder.OpenAsync(FolderAccess.ReadOnly, ct);
            return folder;
        }
        catch (Exception e) when (e is FolderNotFoundException or ImapCommandException)
        {
            throw new MailError("folder_not_found", "The folder does not exist or cannot be opened. List the folders first.", e);
        }
    }
}
