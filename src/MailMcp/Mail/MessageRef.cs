using System.Globalization;

namespace MailMcp.Mail;

/// <summary>
/// Names one message: <c>alias.tag:folder:uidvalidity:uid</c> (ADR-0006). Only the folder may contain a colon, so the
/// text is read from both ends.
/// </summary>
public sealed record MessageRef(string Alias, string Tag, string Folder, uint UidValidity, uint Uid)
{
    public override string ToString() =>
        string.Create(CultureInfo.InvariantCulture, $"{Alias}.{Tag}:{Folder}:{UidValidity}:{Uid}");

    public static MessageRef Parse(string? text)
    {
        var parts = (text ?? "").Split(':');
        if (parts.Length >= 4
            && parts[0].Split('.') is [var alias, var tag]
            && Accounts.Account.IsValidAlias(alias)
            && tag.Length > 0
            && uint.TryParse(parts[^2], NumberStyles.None, CultureInfo.InvariantCulture, out var validity)
            && uint.TryParse(parts[^1], NumberStyles.None, CultureInfo.InvariantCulture, out var uid)
            && uid > 0
            && string.Join(':', parts[1..^2]) is { Length: > 0 } folder)
        {
            return new MessageRef(alias, tag, folder, validity, uid);
        }

        throw MailError.InvalidArgument("A ref must be copied exactly as a search returned it.");
    }
}
