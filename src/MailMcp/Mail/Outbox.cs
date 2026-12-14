using System.Runtime.InteropServices;
using System.Text;
using MailMcp.Accounts;
using Microsoft.Win32.SafeHandles;
using MimeKit;

namespace MailMcp.Mail;

/// <param name="FromOriginal">Taken from the forwarded email, so the name was chosen by its sender.</param>
/// <param name="Charset">Only for text from an email. Without it the recipient may see wrong letters.</param>
public sealed record DraftFile(string Name, string Type, byte[] Content, bool FromOriginal, string? Charset = null);

/// <summary>
/// Files on this computer that may be attached: only those directly in the folder the user chose (SEC-12). Otherwise
/// a misled assistant could attach any file the user can read.
/// </summary>
internal static class Outbox
{
    public const int MaxFiles = 20;

    /// <summary>For all attachments of one draft. Their transfer encoding adds about a third.</summary>
    public const long MaxBytes = 25 * 1024 * 1024;

    /// <param name="all">Every account, because the outbox must be kept apart from the folders of all of them.</param>
    public static IReadOnlyList<DraftFile> Read(Account account, IReadOnlyList<Account> all, IReadOnlyList<string> names, CancellationToken ct)
    {
        // The real path was saved when the user chose the folder. It differs if a link has taken its place.
        // Compared exactly, because Windows can have folders that differ only in case.
        if (account.OutboxFolder is not { } folder || RealPath(folder) != folder
            || OverlapProblem(folder, account, all) is not null)
        {
            throw new MailError("outbox_unusable",
                $"The folder for files to attach is missing, has been moved, or overlaps another folder in use. The user can set it again in a terminal with: mailmcp account allow {account.Alias} attach");
        }

        var files = new List<DraftFile>();
        var room = MaxBytes;
        foreach (var name in names.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            ct.ThrowIfCancellationRequested();
            var file = ReadOne(folder, name, room);
            room -= file.Content.Length;
            files.Add(file);
        }

        return files;
    }

    private static DraftFile ReadOne(string folder, string name, long room)
    {
        try
        {
            // Taken from the list of the folder, so a path, a device name or a stream never reaches the disk.
            var path = Directory.EnumerateFiles(folder).FirstOrDefault(f => Path.GetFileName(f).Equals(name, StringComparison.OrdinalIgnoreCase))
                ?? throw NotThere(folder);

            // Opened once. What is checked below is what is read, and nobody can write to it meanwhile.
            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (!GetFileInformationByHandle(file.SafeFileHandle, out var info) || info.Links != 1
                || RealPath(file.SafeFileHandle) is not { } real || Path.GetDirectoryName(real) != folder)
            {
                throw new MailError("attachment_not_in_outbox", "This file is a link to a file that is also somewhere else, so it is not attached. The user can put a real copy in the folder.");
            }

            if (file.Length > room)
            {
                throw TooLarge();
            }

            var content = new byte[file.Length];
            file.ReadExactly(content);
            var shown = Path.GetFileName(real);
            return new DraftFile(shown, MimeTypes.GetMimeType(shown), content, FromOriginal: false);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            throw new MailError("attachment_unreadable", "The file could not be read. It may be open in another program. Ask the user to close it there.", e);
        }
    }

    /// <summary>
    /// An outbox that shares files with a download folder would let an assistant pass on what strangers sent, and one
    /// shared by two accounts would mix them.
    /// </summary>
    public static string? OverlapProblem(string outbox, Account own, IReadOnlyList<Account> all)
    {
        var others = all.Select(a => a.DownloadFolder).Concat(all.Where(a => a.Tag != own.Tag).Select(a => a.OutboxFolder));
        return Overlap(outbox, UserFolder.Path) ? "That folder is, or contains, the one that holds your saved accounts. Choose another one."
            : others.Any(f => f is not null && Overlap(outbox, f)) ? "That folder is inside, contains, or is the same as another folder that mailmcp uses. Choose another one."
            : null;
    }

    public static bool Overlap(string a, string b)
    {
        if (Place(a) is not { } first || Place(b) is not { } second)
        {
            // For example a network drive, which may lead to the same folder.
            return true;
        }

        return first.StartsWith(second, StringComparison.OrdinalIgnoreCase) || second.StartsWith(first, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Where a folder is or would be created, with a separator at the end. Null when that cannot be told although it,
    /// or a folder above it, exists.
    /// </summary>
    private static string? Place(string path)
    {
        var full = Path.GetFullPath(path);
        for (var existing = full; existing is not null; existing = Path.GetDirectoryName(existing))
        {
            if (Directory.Exists(existing))
            {
                return RealPath(existing) is { } real ? Path.Combine(real, Path.GetRelativePath(existing, full) is var rest and not "." ? rest : "").TrimEnd('\\') + "\\" : null;
            }
        }

        return full.TrimEnd('\\') + "\\";
    }

    /// <summary>Where a folder really is, after all links. Null when it does not exist or is not on this computer.</summary>
    public static string? RealPath(string folder)
    {
        using var handle = CreateFileW(folder, 0, FileShare.ReadWrite | FileShare.Delete, 0, FileMode.Open, BackupSemantics, 0);
        return handle.IsInvalid ? null : RealPath(handle);
    }

    private static string? RealPath(SafeFileHandle handle)
    {
        var buffer = new char[32768];
        var length = GetFinalPathNameByHandleW(handle, buffer, (uint)buffer.Length, 0);
        var path = length is 0 || length >= buffer.Length ? "" : new string(buffer, 0, (int)length);
        return path.StartsWith(@"\\?\", StringComparison.Ordinal) && path.Length > 6 && path[5] == ':' ? path[4..] : null;
    }

    public static MailError TooLarge() => new("too_large", "The attachments are larger than 25 MB together. Leave some out, and tell the user, who can add them in their mail program.");

    private static MailError NotThere(string folder) => new("attachment_not_in_outbox",
        $"Give only the name of a file that is directly in the folder {folder}. If it is not there, ask the user to put it there.");

    /// <summary>Needed to open a folder instead of a file.</summary>
    private const uint BackupSemantics = 0x02000000;

    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    private struct FileInformation
    {
        public uint Attributes;
        public long Created;
        public long Accessed;
        public long Written;
        public uint Volume;
        public uint SizeHigh;
        public uint SizeLow;
        public uint Links;
        public uint IndexHigh;
        public uint IndexLow;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern SafeFileHandle CreateFileW(string name, uint access, FileShare share, nint security, FileMode mode, uint flags, nint template);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern uint GetFinalPathNameByHandleW(SafeFileHandle file, [Out] char[] path, uint size, uint flags);

    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetFileInformationByHandle(SafeFileHandle file, out FileInformation information);
}
