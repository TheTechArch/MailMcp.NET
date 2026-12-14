using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using MimeKit;

namespace MailMcp.Mail;

/// <param name="Existing">The same file was already there from an earlier call.</param>
public sealed record SavedFile(string Path, long Size, string Sha256, bool Existing);

/// <summary>File names made by us. Nothing a sender wrote ends up in a path (SEC-11).</summary>
internal static class FileNames
{
    /// <summary>Windows runs these, or they can carry something that loses its internet mark.</summary>
    private static readonly HashSet<string> Refused =
    [
        "ade", "adp", "appinstaller", "application", "appref-ms", "appx", "appxbundle", "bat", "cab", "chm", "cmd", "com", "cpl", "diagcab",
        "dll", "exe", "gadget", "hlp", "hta", "img", "inf", "ins", "iso", "isp", "jar", "jnlp", "js", "jse", "library-ms", "lnk", "mde",
        "msc", "msi", "msix", "msixbundle", "msp", "mst", "pif", "ps1", "psm1", "py", "pyw", "rdp", "reg", "scf", "scr", "search-ms",
        "settingcontent-ms", "sh", "sys", "theme", "url", "vb", "vbe", "vbs", "vhd", "vhdx", "website", "ws", "wsc", "wsf", "wsh", "xbap", "xll",
    ];

    private static readonly string[] RefusedTypeWords = ["script", "x-sh", "x-csh", "x-bat", "msdownload", "msdos", "executable", "java-archive", "x-msi", "x-ms-shortcut", "hta"];

    private static readonly HashSet<string> Known =
    [
        "7z", "aac", "ai", "avi", "bmp", "csv", "doc", "docx", "dwg", "dxf", "eml", "epub", "eps", "flac", "gif", "gz", "heic", "heif", "ics",
        "indd", "jpeg", "jpg", "json", "key", "log", "m4a", "m4v", "md", "mkv", "mov", "mp3", "mp4", "mpg", "numbers", "odp", "ods", "odt",
        "ogg", "pages", "pdf", "png", "pps", "ppsx", "ppt", "pptx", "psd", "rar", "raw", "rtf", "srt", "tar", "tif", "tiff", "tsv", "txt",
        "vcf", "wav", "webm", "webp", "wmv", "xls", "xlsx", "xml", "zip",
    ];

    /// <summary>A known extension is kept, an executable one refused, and any other becomes <c>bin</c>.</summary>
    public static string SafeExtension(string? name, string type)
    {
        // Windows ignores dots and spaces at the end, so "a.exe. " is "a.exe". A colon starts an alternate stream.
        // A character that shows nothing could hide the real ending from this check.
        var parts = Content.TextExtractor.RemoveInvisible(name ?? "", out _).Split(':').Select(p => p.Trim().TrimEnd('.', ' ')).ToList();
        var extensions = parts.Select(p => p.LastIndexOf('.') is var dot and >= 0 ? p[(dot + 1)..].Trim().ToLowerInvariant() : "").ToList();
        if (extensions.Any(Refused.Contains))
        {
            throw Program();
        }

        var extension = extensions[^1];
        if (extension.Length == 0 && type.Equals("message/rfc822", StringComparison.OrdinalIgnoreCase))
        {
            extension = "eml";
        }
        else if (extension.Length == 0 && MimeTypes.TryGetExtension(type, out var fromType))
        {
            extension = fromType.TrimStart('.').ToLowerInvariant();
        }

        if (Known.Contains(extension))
        {
            return extension;
        }

        // Only then, because some mail programs describe every file as a program.
        return Refused.Contains(extension) || (!type.EndsWith("/postscript", StringComparison.OrdinalIgnoreCase) && RefusedTypeWords.Any(w => type.Contains(w, StringComparison.OrdinalIgnoreCase)))
            ? throw Program()
            : "bin";
    }

    private static MailError Program() => new("type_refused", "Programs and scripts are not saved. The user can open the message in their mail program.");

    /// <summary>The sender's own name for a forwarded file, made harmless. Null when nothing is left of it.</summary>
    public static string? ForRecipient(string? name)
    {
        var clean = Content.TextExtractor.RemoveInvisible((name ?? "").ReplaceLineEndings(" "), out _);
        clean = new string([.. clean.Select(c => char.IsControl(c) || "\\/:*?\"<>|".Contains(c) ? '_' : c)]).Trim(' ', '.');
        if (clean.Length > 150)
        {
            // The end is kept, because it tells the type. Characters that take two positions are not split.
            clean = clean[..(char.IsHighSurrogate(clean[99]) ? 99 : 100)] + "_" + clean[(char.IsLowSurrogate(clean[^40]) ? ^39 : ^40)..];
        }

        return clean.Length == 0 ? null : clean;
    }

    /// <summary>The digest keeps equal numbers from different folders and accounts apart.</summary>
    public static string For(MessageRef reference, string part, DateTimeOffset received)
    {
        var digest = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes($"{reference}/{part}")))[..8];
        var safePart = new string([.. part.Select(c => char.IsAsciiDigit(c) ? c : '-')]);
        return string.Create(CultureInfo.InvariantCulture, $"{received.ToLocalTime():yyyy-MM-dd}_{reference.Uid}-{safePart}_{digest}");
    }
}

/// <summary>
/// One file being saved. It gets its final name only when complete, carries the Windows mark for files from the
/// internet, and never replaces another file.
/// </summary>
internal sealed class DownloadFile : IAsyncDisposable
{
    public const long MaxBytes = 25 * 1024 * 1024;

    private readonly string _folder;
    private readonly string _temporary;
    private readonly FileStream _stream;
    private readonly IncrementalHash _hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
    private long _size;
    private byte? _first;

    private DownloadFile(string folder, string temporary, FileStream stream) => (_folder, _temporary, _stream) = (folder, temporary, stream);

    public static DownloadFile Create(string? folder) => OnDisk(() =>
    {
        if (folder is null)
        {
            throw new MailError("disk", "No download folder is set. The user can set it in a terminal with: mailmcp account allow");
        }

        Directory.CreateDirectory(folder);
        if (new DirectoryInfo(folder).LinkTarget is not null)
        {
            throw new MailError("disk", "The download folder has been replaced by a link, so nothing is saved there. The user can set it again with: mailmcp account allow");
        }

        var temporary = Path.Combine(folder, $"{Guid.NewGuid():N}.part");
        var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.Read);
        try
        {
            File.WriteAllText(temporary + ":Zone.Identifier", "[ZoneTransfer]\r\nZoneId=3\r\n");
            return new DownloadFile(folder, temporary, stream);
        }
        catch
        {
            stream.Dispose();
            File.Delete(temporary);
            throw;
        }
    });

    public void Write(ReadOnlySpan<byte> data)
    {
        // Checked by content too, because a program can be called "report.pdf".
        // The two bytes may arrive in separate writes.
        if (data.Length > 0 && _size < 2 && (_size == 0 ? data.StartsWith("MZ"u8) : _first == (byte)'M' && data[0] == (byte)'Z'))
        {
            throw new MailError("type_refused", "This file is a program, so it is not saved. The user can open the message in their mail program.");
        }

        if (_size == 0 && data.Length > 0)
        {
            _first = data[0];
        }

        _size += data.Length;
        if (_size > MaxBytes)
        {
            throw TooLarge();
        }

        _hash.AppendData(data);
        try
        {
            _stream.Write(data);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            throw DiskError(e);
        }
    }

    public SavedFile Finish(string name, string extension) => OnDisk(() =>
    {
        _stream.Flush(flushToDisk: true);
        _stream.Dispose();
        var hash = Convert.ToHexStringLower(_hash.GetHashAndReset());
        for (var number = 1; number <= 100; number++)
        {
            var path = Path.Combine(_folder, number == 1 ? $"{name}.{extension}" : $"{name}_{number}.{extension}");
            if (!Path.Exists(path))
            {
                try
                {
                    File.Move(_temporary, path, overwrite: false);
                    return new SavedFile(path, _size, hash, Existing: false);
                }
                catch (IOException) when (Path.Exists(path))
                {
                    // Another call was faster. Compare with its file below.
                }
            }

            var existing = new FileInfo(path);
            if (existing is { Exists: true, LinkTarget: null } && existing.Length == _size)
            {
                using var other = existing.OpenRead();
                if (Convert.ToHexStringLower(SHA256.HashData(other)) == hash)
                {
                    return new SavedFile(path, _size, hash, Existing: true);
                }
            }
        }

        throw new MailError("disk", "Too many files with this name are in the download folder.");
    });

    /// <summary>Removes the temporary file if it did not get its final name.</summary>
    public async ValueTask DisposeAsync()
    {
        await _stream.DisposeAsync();
        _hash.Dispose();
        try
        {
            File.Delete(_temporary);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // An incomplete .part file stays behind. The real error matters more.
        }
    }

    public static MailError TooLarge() => new("too_large", "The attachment is larger than 25 MB. The user can save it from their mail program.");

    /// <summary>Keeps disk errors apart from network errors, which have the same exception type.</summary>
    private static T OnDisk<T>(Func<T> action)
    {
        try
        {
            return action();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            throw DiskError(e);
        }
    }

    private static MailError DiskError(Exception cause) => new("disk",
        "The file could not be written to the download folder. The disk may be full, the folder may be protected, or the drive may not support the Windows mark for files from the internet.", cause);
}
