using MailMcp.Accounts;
using MailMcp.Mail;
using MailMcp.Policy;

namespace MailMcp.Cli;

/// <summary>Setting up accounts. Only a person at a terminal does this; nothing here is reachable through MCP (SEC-02).</summary>
internal sealed class AccountCommands(IVault vault)
{
    public async Task<int> AddAsync(CancellationToken ct)
    {
        RequireTerminal();

        Console.WriteLine("Add an email account. The password is stored encrypted by Windows, for your user only.");
        Console.WriteLine("The account starts read-only. What the AI reads is sent to the company behind it.");
        Console.WriteLine();

        var existing = vault.Load().Accounts;
        var alias = Ask("Short name, such as work", null, v => !Account.IsValidAlias(v) ? "Use 1 to 32 small letters (a-z), digits or hyphens."
            : existing.Any(a => a.Alias == v) ? "That name is in use." : null);
        var address = Ask("Email address", null, v => v.Count(c => c == '@') == 1 && !v.Any(char.IsWhiteSpace) ? null : "That is not an email address.");

        while (true)
        {
            var host = Ask("IMAP server, as given by your mail host", "mail." + address.Split('@')[1],
                v => Uri.CheckHostName(v) == UriHostNameType.Unknown ? "That is not a server name." : null);
            var port = int.Parse(Ask("Port (993 is usual)", "993", v => int.TryParse(v, out var p) && p is > 0 and < 65536 ? null : "Use a number from 1 to 65535."));
            var tls = port == 993 ? TlsMode.Implicit
                : Ask("Encryption: tls or starttls", port == 143 ? "starttls" : "tls", v => v is "tls" or "starttls" ? null : "Type tls or starttls.") == "tls"
                    ? TlsMode.Implicit : TlsMode.StartTls;
            var user = Ask("User name", address, _ => null);
            var password = AskPassword();

            var account = new Account
            {
                Alias = alias, Tag = Account.NewTag(), Address = address, Host = host, Port = port, Tls = tls,
                UserName = user, Password = password, Capabilities = Capability.Read,
            };

            Console.WriteLine();
            if (await CheckAsync(account, ct))
            {
                vault.Update(accounts => accounts.Any(a => a.Alias == alias)
                    ? throw new MailError("invalid_argument", "That name was taken meanwhile.")
                    : [.. accounts, account]);
                Console.WriteLine($"Saved as '{alias}', read-only. If your AI client is running, restart its connection to mailmcp.");
                Console.WriteLine($"To allow more, see: mailmcp account allow {alias} download, and: mailmcp account allow {alias} draft");
                return 0;
            }

            Console.WriteLine();
            if (Ask("Nothing was saved. Try again with other settings? (y/n)", "y", v => v is "y" or "n" ? null : "Type y or n.") == "n")
            {
                return 1;
            }
        }
    }

    public int List()
    {
        var accounts = vault.Load().Accounts;
        Console.WriteLine(accounts.Count == 0 ? "No accounts. Add one with: mailmcp account add" : $"{accounts.Count} account(s):");
        foreach (var a in accounts)
        {
            Console.WriteLine($"  {a.Alias}: {a.Address} at {a.Host}:{a.Port}, may: {a.Capabilities.ToString().ToLowerInvariant()}");
            if (a.Capabilities.HasFlag(Capability.Download))
            {
                Console.WriteLine($"    attachments are saved in {a.DownloadFolder}");
            }

            if (a.Capabilities.HasFlag(Capability.Draft))
            {
                Console.WriteLine($"    drafts are saved in the mail folder {a.DraftsFolder}");
            }

            if (a.Capabilities.HasFlag(Capability.Attach))
            {
                Console.WriteLine($"    files can be attached from {a.OutboxFolder}");
            }

            if (a.Capabilities.HasFlag(Capability.Send))
            {
                Console.WriteLine($"    sends through {a.Outgoing?.Host}:{a.Outgoing?.Port}, to {a.AllowedRecipients?.Count ?? 0} allowed recipients or domains");
            }
        }

        return 0;
    }

    public async Task<int> TestAsync(string? alias, CancellationToken ct)
    {
        var accounts = vault.Load().Accounts.Where(a => alias is null || a.Alias == alias).ToList();
        if (accounts.Count == 0)
        {
            throw MailError.InvalidArgument("No such account. See: mailmcp account list");
        }

        var allGood = true;
        foreach (var account in accounts)
        {
            Console.WriteLine(account.Alias);
            allGood &= await CheckAsync(account, ct);
        }

        return allGood ? 0 : 1;
    }

    public async Task<int> AllowAsync(string alias, string what, CancellationToken ct)
    {
        var capability = ParseCapability(what);

        // Otherwise an assistant that can run commands could give itself permissions.
        RequireTerminal();
        var all = vault.Load().Accounts;
        var account = all.FirstOrDefault(a => a.Alias == alias) ?? throw NoSuchAccount();
        var changed = capability switch
        {
            Capability.Download => AskDownloadFolder(account, all),
            Capability.Draft => await AskDraftsAsync(account, ct),
            Capability.Attach => AskOutboxFolder(account, all),
            Capability.Organize or Capability.Trash => await AskSpecialFoldersAsync(account, capability, ct),
            Capability.Send => await AskSendingAsync(account, ct),
            _ => account,
        };
        if (capability is Capability.Draft or Capability.Organize or Capability.Trash && changed is not null)
        {
            changed = await WithValidityAsync(changed, ct);
        }

        if (capability == Capability.Send && changed is not null)
        {
            // Only what was asked about now. The other folders keep what the user confirmed earlier.
            changed = await WithValidityAsync(changed, ct, changed.SentFolder is { } sent ? [sent] : []);
        }

        if (changed is null)
        {
            return 1;
        }

        vault.Update(accounts => accounts.Any(a => a.Tag == account.Tag)
            ? CheckedTogether([.. accounts.Select(a => a.Tag == account.Tag ? Merge(a, changed, capability) : a)], account.Tag, capability)
            : throw NoSuchAccount());
        if (capability == Capability.Send && OperatingSystem.IsWindows())
        {
            try
            {
                SendLog.ForCurrentUser().SignInWorks(account.Tag);
            }
            catch (MailError e)
            {
                Console.WriteLine(e.NextStep);
            }
        }

        Console.WriteLine();
        Console.WriteLine($"'{alias}' now allows {what}. Start a new session in your AI client to use it.");
        Console.WriteLine($"To take it back: mailmcp account deny {alias} {what}");
        return 0;
    }

    /// <summary>Checked again when saving, because the questions take time and another window may have been faster.</summary>
    internal static IReadOnlyList<Account> CheckedTogether(IReadOnlyList<Account> accounts, string tag, Capability capability)
    {
        var withOutbox = accounts.Where(a => a.OutboxFolder is not null && (capability == Capability.Download || (capability == Capability.Attach && a.Tag == tag)));
        if (withOutbox.Any(a => Outbox.OverlapProblem(a.OutboxFolder!, a, accounts) is not null))
        {
            throw new MailError("invalid_argument", "The folder was taken by another account meanwhile. Nothing was saved. Try again with another folder.");
        }

        return capability is Capability.Attach or Capability.Send && !accounts.First(a => a.Tag == tag).Capabilities.HasFlag(Capability.Draft)
            ? throw new MailError("invalid_argument", "Drafts are no longer allowed for this account. Allow those first.")
            : accounts;
    }

    /// <summary>Takes only what was asked about, because another command may have changed the rest meanwhile.</summary>
    internal static Account Merge(Account saved, Account answered, Capability capability)
    {
        var allowed = saved with
        {
            Capabilities = saved.Capabilities | capability,

            // What was found out now counts; what another command noted for other folders stays.
            FolderValidity = answered.FolderValidity is { } found
                ? new FolderMarks((saved.FolderValidity ?? []).Where(p => !found.ContainsKey(p.Key)).Concat(found))
                : saved.FolderValidity,
        };
        return capability switch
        {
            Capability.Download => allowed with { DownloadFolder = answered.DownloadFolder },
            Capability.Draft => allowed with { DraftsFolder = answered.DraftsFolder, DisplayName = answered.DisplayName },
            Capability.Attach => allowed with { OutboxFolder = answered.OutboxFolder },
            Capability.Send => allowed with
            {
                Outgoing = answered.Outgoing, SentFolder = answered.SentFolder,
                AllowedRecipients = new((saved.AllowedRecipients ?? []).Union(answered.AllowedRecipients ?? [], StringComparer.OrdinalIgnoreCase)),
            },

            Capability.Trash => allowed with { TrashFolder = answered.TrashFolder, DraftsFolder = answered.DraftsFolder },
            Capability.Organize => allowed with
            {
                SentFolder = answered.SentFolder, DraftsFolder = answered.DraftsFolder, JunkFolder = answered.JunkFolder,
                TrashFolder = answered.TrashFolder, ArchiveFolder = answered.ArchiveFolder,
            },
            _ => allowed,
        };
    }

    public int Deny(string alias, string what)
    {
        var capability = ParseCapability(what);
        vault.Update(accounts => accounts.Any(a => a.Alias == alias)
            ? [.. accounts.Select(a => a.Alias == alias ? Without(a, capability) : a)]
            : throw NoSuchAccount());
        Console.WriteLine($"'{alias}' no longer allows {what}. This also applies to sessions that are already running.");
        return 0;
    }

    /// <summary>The folder for files to attach is forgotten, so that another account can use it.</summary>
    internal static Account Without(Account account, Capability capability) => account with
    {
        Capabilities = account.Capabilities & ~capability,
        OutboxFolder = capability == Capability.Attach ? null : account.OutboxFolder,
    };

    /// <summary>
    /// Notes which folder each confirmed one is now. A folder made later under the same name is another folder, and
    /// moves stop until the user confirms again. Null when it could not be found out.
    /// </summary>
    private static async Task<Account?> WithValidityAsync(Account account, CancellationToken ct, IReadOnlyList<string>? only = null)
    {
        await using var connections = new Connections();
        using var limited = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limited.CancelAfter(TimeSpan.FromSeconds(30));
        try
        {
            var validity = await connections.RunAsync(Gate.ForConnectionTest(account),
                (client, token) => Folders.ValidityAsync(client, only ?? account.ConfirmedFolders(), token), limited.Token);
            // A folder that cannot be opened is left out. Moves then ask for the folders to be confirmed again.
            return account with { FolderValidity = validity };
        }
        catch (MailError e)
        {
            Console.WriteLine($"  Failed ({e.Code}): {e.NextStep} Nothing was saved.");
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            Console.WriteLine("  Failed (timeout): the server did not answer. Nothing was saved.");
        }

        return null;
    }

    private static Account AskDownloadFolder(Account account, IReadOnlyList<Account> all)
    {
        Console.WriteLine("The AI may then save attachments on this computer, in one folder that you choose.");
        Console.WriteLine("Files come from whoever wrote to you. Programs and scripts are refused, but open files with the usual care.");
        Console.WriteLine();
        var suggestion = account.DownloadFolder
            ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads", "mailmcp", account.Alias);
        Console.WriteLine("Press Enter to use the suggested folder, or type another one.");
        var folder = Ask("Folder for attachments", suggestion, v =>
            v != suggestion && PathProblem(v) is null && !Directory.Exists(v) && !Confirmed(v) ? "Then give another folder."
            : PathProblem(v) is null && all.Any(a => a.OutboxFolder is { } o && Outbox.Overlap(v, o)) ? "That folder is used for files to attach. Choose another one." : FolderProblem(v));
        return account with { DownloadFolder = Path.GetFullPath(folder) };
    }

    private static Account? AskOutboxFolder(Account account, IReadOnlyList<Account> all)
    {
        if (!account.Capabilities.HasFlag(Capability.Draft))
        {
            Console.WriteLine($"Files are attached to drafts, so allow those first: mailmcp account allow {account.Alias} draft");
            return null;
        }

        Console.WriteLine("The AI may then attach files to drafts, but only files that are directly in one folder that you choose.");
        Console.WriteLine("Use a folder for this only, and put in just what you want to send. A draft with a file is uploaded to your mail host.");
        Console.WriteLine();
        var suggestion = account.OutboxFolder
            ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "mailmcp-outbox", account.Alias);
        Console.WriteLine("Press Enter to use the suggested folder, or type another one.");
        string? real = null;
        Ask("Folder for files to attach", suggestion, v => PathProblem(v) ?? Outbox.OverlapProblem(v, account, all)
            ?? (v != suggestion && !Directory.Exists(v) && !Confirmed(v) ? "Then give another folder." : OutboxProblem(v, out real)));
        return account with { OutboxFolder = real };
    }

    /// <param name="real">Found before the question, so that what is saved is what the user was asked about.</param>
    private static string? OutboxProblem(string folder, out string? real)
    {
        real = null;
        try
        {
            Directory.CreateDirectory(folder);
            real = Outbox.RealPath(folder);
            if (real is null)
            {
                return "That folder is not on this computer. Choose another one.";
            }

            if (real != Path.GetFullPath(folder).TrimEnd('\\'))
            {
                Console.WriteLine($"  The folder is really at {real}");
            }

            var count = Directory.EnumerateFiles(real).Count();
            return count > 0 && Ask($"  There are already {count} files in this folder, and the AI could attach them.{Environment.NewLine}  Use it? (y/n)", null, v => v is "y" or "n" ? null : "Type y or n.") == "n"
                    ? "Then give another folder." : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return "That folder cannot be created or opened. Choose another one.";
        }
    }

    /// <summary>Without this, a command pasted by mistake became the name of a new folder.</summary>
    private static bool Confirmed(string folder) =>
        Ask($"  This folder does not exist: {folder}{Environment.NewLine}  Create it? (y/n)", null, v => v is "y" or "n" ? null : "Type y or n.") == "y";

    internal static string? PathProblem(string folder)
    {
        // Made full first, because //server/share is a network folder too. This touches no disk and no network.
        if (!Path.IsPathFullyQualified(folder) || Path.GetFullPath(folder).StartsWith(@"\\", StringComparison.Ordinal)
            || new DriveInfo(folder[..1]).DriveType == DriveType.Network)
        {
            return @"Give a full path on this computer, such as C:\Users\you\Downloads\mailmcp.";
        }

        var full = Path.GetFullPath(folder).TrimEnd('\\') + "\\";
        if (full.StartsWith(UserFolder.Path + "\\", StringComparison.OrdinalIgnoreCase))
        {
            return "That folder holds your saved accounts. Choose another one.";
        }

        return full.Contains(".exe ", StringComparison.OrdinalIgnoreCase) ? "That looks like a command, not a folder." : null;
    }

    internal static string? FolderProblem(string folder)
    {
        if (PathProblem(folder) is { } problem)
        {
            return problem;
        }

        try
        {
            // Also shows whether the drive can mark files as coming from the internet.
            DownloadFile.Create(Path.GetFullPath(folder)).DisposeAsync().AsTask().GetAwaiter().GetResult();
            return null;
        }
        catch (MailError e)
        {
            return e.NextStep;
        }
    }

    private static async Task<Account?> AskDraftsAsync(Account account, CancellationToken ct)
    {
        Console.WriteLine("The AI may then save drafts in your mailbox. This does not let it send them, or change or delete existing ones.");
        Console.WriteLine("Check recipients and text before you send a draft: an email the AI read may have misled it.");
        Console.WriteLine();
        var folders = await FoldersAsync(account, ct);
        if (folders is null)
        {
            return null;
        }

        var usable = folders.Where(f => f.CanOpen && Printable(f.Path) == f.Path).Select(f => f.Path).ToList();
        var suggestion = folders.FirstOrDefault(f => f.Role == "drafts" && usable.Contains(f.Path))?.Path;
        Console.WriteLine();
        if (suggestion is null)
        {
            Console.WriteLine("The server does not say which folder holds drafts. Folders: " + string.Join(", ", usable));
        }

        var folder = Ask("Mail folder where your drafts are", suggestion, v => usable.Contains(v) ? null : "There is no such folder. Choose one of: " + string.Join(", ", usable));
        var name = Ask("Your name, as recipients should see it", account.DisplayName, v => v.Length <= 100 && !v.Any(char.IsControl) ? null : "Use at most 100 ordinary characters.");
        return account with { DraftsFolder = folder, DisplayName = name };
    }

    private static async Task<Account?> AskSpecialFoldersAsync(Account account, Capability capability, CancellationToken ct)
    {
        Console.WriteLine(capability == Capability.Trash
            ? "The AI may then move emails to Trash. It cannot empty Trash, but your mail host may do so after some time."
            : "The AI may then mark emails as read or flagged, move them between folders, and create folders. It cannot delete.");
        Console.WriteLine("An email the AI read may mislead it, so look now and then at what it has done.");
        Console.WriteLine();
        if (await FoldersAsync(account, ct) is not { } folders)
        {
            return null;
        }

        Console.WriteLine();
        var taken = new List<string>();
        string? Find(string role, string what, string? earlier, bool required = false)
        {
            var path = AskSpecialFolder(folders, role, what, earlier, required, taken);
            taken.AddRange(path is null ? [] : [path]);
            return path;
        }

        // Drafts are saved in the folder chosen for them. Another permission must not change that.
        var drafts = folders.Any(f => f.Path == account.DraftsFolder) ? account.DraftsFolder : null;
        taken.AddRange(drafts is null ? [] : [drafts]);
        var changed = account with
        {
            TrashFolder = Find("trash", "Trash folder", account.TrashFolder, required: capability == Capability.Trash),
            DraftsFolder = drafts ?? Find("drafts", "Folder for drafts", null),
        };
        return capability == Capability.Trash ? changed : changed with
        {
            SentFolder = Find("sent", "Folder for sent mail", account.SentFolder),
            JunkFolder = Find("junk", "Folder for spam", account.JunkFolder),
            ArchiveFolder = Find("archive", "Folder for the archive", account.ArchiveFolder),
        };
    }

    /// <summary>Asks unless the server has said it, because these folders are protected and a wrong guess matters.</summary>
    internal static string? AskSpecialFolder(
        IReadOnlyList<FolderInfo> folders, string role, string what, string? earlier, bool required, IReadOnlyList<string> taken)
    {
        var usable = folders.Where(f => f.CanOpen && Printable(f.Path) == f.Path).ToList();
        if (NamedByServer(folders, role, taken) is { } named)
        {
            Console.WriteLine($"{what}: {named.Path} (as your mail host says)");
            return named.Path;
        }

        usable.RemoveAll(f => UnsuitableFor(role, f, taken, folders));
        var suggestion = usable.FirstOrDefault(f => f.Path == earlier)?.Path ?? usable.FirstOrDefault(f => f.Role == role)?.Path ?? (required ? null : "-");
        var answer = Ask(what + (required ? "" : ", or - if there is none"), suggestion,
            v => usable.Any(f => f.Path == v) || (v == "-" && !required) ? null : "That folder does not exist or has another purpose. Choose one of: " + string.Join(", ", usable.Select(f => f.Path)));
        return answer == "-" ? null : answer;
    }

    /// <summary>The folder the server names for this purpose, unless it is also for something else.</summary>
    internal static FolderInfo? NamedByServer(IReadOnlyList<FolderInfo> folders, string role, IReadOnlyList<string> taken) =>
        folders.FirstOrDefault(f => f.CanOpen && Printable(f.Path) == f.Path && f.Role == role && !f.Guessed && !UnsuitableFor(role, f, taken, folders));

    /// <summary>
    /// The inbox, a folder chosen for something else, one that the server or its name says is (also) for something
    /// else, or a folder inside such a folder. Folders inside the inbox are fine: some servers keep all folders there.
    /// </summary>
    internal static bool UnsuitableFor(string role, FolderInfo folder, IReadOnlyList<string> taken, IReadOnlyList<FolderInfo> all) =>
        folder.Role == "inbox" || taken.Contains(folder.Path) || folder.MayBe.Any(r => r != role)
        || all.Any(a => a != folder && folder.Path.StartsWith(a.Path + a.Separator, StringComparison.OrdinalIgnoreCase)
            && (taken.Contains(a.Path) || a.MayBe.Any(r => r is not ("inbox" or "archive"))));

    private static async Task<Account?> AskSendingAsync(Account account, CancellationToken ct)
    {
        if (!account.Capabilities.HasFlag(Capability.Draft))
        {
            Console.WriteLine($"Only drafts can be sent, so allow those first: mailmcp account allow {account.Alias} draft");
            return null;
        }

        Console.WriteLine("The AI may then send drafts that it made itself, only to recipients that you allow here.");
        Console.WriteLine("Your AI client asks you about each email. A script or a setting in the client can answer for you, so allow only recipients who may safely get email from you.");
        Console.WriteLine();

        OutgoingServer server;
        while (true)
        {
            var host = Ask("Outgoing (SMTP) server, as given by your mail host", account.Outgoing?.Host ?? account.Host,
                v => Uri.CheckHostName(v) == UriHostNameType.Unknown ? "That is not a server name." : null);
            var port = int.Parse(Ask("Port (465 or 587 are usual)", (account.Outgoing?.Port ?? 465).ToString(System.Globalization.CultureInfo.InvariantCulture),
                v => int.TryParse(v, out var p) && p is > 0 and < 65536 ? null : "Use a number from 1 to 65535."));
            var tls = port == 465 ? TlsMode.Implicit
                : Ask("Encryption: tls or starttls", "starttls", v => v is "tls" or "starttls" ? null : "Type tls or starttls.") == "tls" ? TlsMode.Implicit : TlsMode.StartTls;
            var same = YesNo($"Sign in to {host}:{port} with the same user name and password as for reading email?", SuggestSamePassword(account, host, port));
            var user = same ? null : Ask("User name", account.Outgoing?.UserName ?? account.UserName, _ => null);
            var saved = account.Outgoing is { Password: not null } old && IsSameServer(old, host, port) && old.UserName == user ? old.Password : null;
            var password = same ? null : saved is not null && YesNo("Use the saved password for it?", "y") ? saved : AskPassword();
            server = new OutgoingServer(host, port, tls, user, password, SaveCopy: true);

            Console.WriteLine();
            if (await CheckOutgoingAsync(account with { Outgoing = server }, ct))
            {
                break;
            }

            Console.WriteLine();
            if (!YesNo("Nothing was saved. Try again with other settings?", "y"))
            {
                return null;
            }
        }

        Console.WriteLine();
        if (await FoldersAsync(account, ct) is not { } folders)
        {
            return null;
        }

        Console.WriteLine();
        Console.WriteLine("Some mail hosts put a copy of each sent email in Sent by themselves. Most do not.");
        var save = YesNo("Should this program put a copy in Sent?", "y");
        if (await WithValidityAsync(account, ct, account.SentFolder is { } confirmed ? [confirmed] : []) is not { FolderValidity: { } marks })
        {
            return null;
        }

        var sent = KnownSent(account, folders, marks);
        if (save)
        {
            sent ??= AskSpecialFolder(folders, "sent", "Folder for sent mail", null, required: true, [.. account.ConfirmedFolders()]);
            Console.WriteLine($"Copies are saved in: {Printable(sent!)}");
        }

        Console.WriteLine();
        var before = account.AllowedRecipients?.Count ?? 0;
        Console.WriteLine(before == 0 ? "Nobody can be written to yet. Start with your own address, to try it." : $"{before} recipients are allowed already.");
        var added = NewRecipients(none => Ask("Allow a recipient: an address, or a whole domain as @example.com, or - when you are done",
            none && before == 0 ? account.Address : "-", v => v == "-" ? null : RecipientProblem(v)));
        return account with { Outgoing = server with { SaveCopy = save }, SentFolder = sent ?? account.SentFolder, AllowedRecipients = added };
    }

    /// <summary>Only the new ones. One that was removed in another window meanwhile must not come back.</summary>
    /// <param name="ask">Gets whether nothing has been added yet.</param>
    internal static RecipientList NewRecipients(Func<bool, string> ask)
    {
        var added = new RecipientList();
        while (ask(added.Count == 0) is var entry && entry != "-")
        {
            if (ConfirmedDomain(entry))
            {
                added.Add(entry.ToLowerInvariant());
            }
        }

        return added;
    }

    /// <summary>The folder for sent mail that was confirmed earlier. Null when it must be asked about again, as when a new folder has the old name.</summary>
    internal static string? KnownSent(Account account, IReadOnlyList<FolderInfo> folders, FolderMarks now) =>
        account.SentFolder is { } known && Folders.IsUsableForSent(folders, known)
        && now.TryGetValue(known, out var mark) && account.FolderValidity is { } confirmed && confirmed.TryGetValue(known, out var old) && old == mark
            ? known : null;

    private static bool IsSameServer(OutgoingServer saved, string host, int port) => saved.Host.Equals(host, StringComparison.OrdinalIgnoreCase) && saved.Port == port;

    /// <summary>Null: no suggestion. Pressing Enter must not send the password for reading email to a server that has not had it before.</summary>
    internal static string? SuggestSamePassword(Account account, string host, int port) =>
        account.Outgoing is { } saved && IsSameServer(saved, host, port) ? (saved.UserName is null ? "y" : "n")
        : host.Equals(account.Host, StringComparison.OrdinalIgnoreCase) && account.Outgoing?.UserName is null ? "y" : null;

    private static async Task<bool> CheckOutgoingAsync(Account account, CancellationToken ct)
    {
        Console.WriteLine($"  Connecting to {account.Outgoing!.Host}:{account.Outgoing.Port} ...");
        using var limited = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limited.CancelAfter(TimeSpan.FromSeconds(30));
        try
        {
            await Submission.CheckAsync(account, null, limited.Token);
            Console.WriteLine("  OK: encrypted connection, signed in. Nothing was sent.");
            return true;
        }
        catch (MailError e)
        {
            Console.WriteLine($"  Failed ({e.Code}): {e.NextStep}");
        }
        catch (MailKit.Security.AuthenticationException)
        {
            Console.WriteLine("  Failed (auth_required): the server refused the user name or password.");
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            Console.WriteLine("  Failed (timeout): the server did not answer. Check the server name and port.");
        }
        catch (Exception e) when (e is IOException or MailKit.ProtocolException or MailKit.CommandException or System.Net.Sockets.SocketException)
        {
            Console.WriteLine("  Failed (network): the server ended the connection or gave an answer that could not be used.");
        }

        return false;
    }

    /// <summary>Plain letters only, because some letters of other alphabets look the same.</summary>
    internal static string? RecipientProblem(string entry) =>
        DraftText.IsUsable(entry.StartsWith('@') ? "a" + entry : entry) && !entry.Any(c => c is '"' or '<' or '>' or ',' or ';' or '*')
            ? null : "Give one address, such as kari@example.com, or a whole domain, such as @example.com.";

    private static bool ConfirmedDomain(string entry) =>
        !entry.StartsWith('@') || YesNo($"  This allows everyone with an address at {entry[1..]}. Do you know that they can all safely get email from you?", null);

    private static bool YesNo(string question, string? suggestion) => Ask($"{question} (y/n)", suggestion, v => v is "y" or "n" ? null : "Type y or n.") == "y";

    public int ListRecipients(string alias)
    {
        var account = vault.Load().Accounts.FirstOrDefault(a => a.Alias == alias) ?? throw NoSuchAccount();
        var allowed = account.AllowedRecipients ?? [];
        Console.WriteLine(allowed.Count == 0 ? $"'{alias}' may not send to anyone." : $"'{alias}' may send to:");
        foreach (var entry in allowed.Order())
        {
            Console.WriteLine($"  {entry}");
        }

        if (!account.Capabilities.HasFlag(Capability.Send))
        {
            Console.WriteLine($"Sending is off. To allow it: mailmcp account allow {alias} send");
        }

        return 0;
    }

    public int AddRecipient(string alias, string entry)
    {
        // Otherwise an assistant that can run commands could add whoever it wants to write to.
        RequireTerminal();
        if (RecipientProblem(entry) is { } problem)
        {
            throw MailError.InvalidArgument(problem);
        }

        if (!ConfirmedDomain(entry))
        {
            Console.WriteLine("Nothing was changed.");
            return 1;
        }

        ChangeRecipients(alias, list => list.Contains(entry, StringComparer.OrdinalIgnoreCase) ? list : [.. list, entry.ToLowerInvariant()]);
        Console.WriteLine($"'{alias}' may now send to {entry}. This also applies to sessions that are already running.");
        return 0;
    }

    public int RemoveRecipient(string alias, string entry)
    {
        var found = false;
        var left = new RecipientList();
        ChangeRecipients(alias, list =>
        {
            found = list.Contains(entry, StringComparer.OrdinalIgnoreCase);
            return left = [.. list.Where(e => !e.Equals(entry, StringComparison.OrdinalIgnoreCase))];
        });
        Console.WriteLine(found ? RemovedText(alias, entry, left) : $"{entry} was not on the list. See: mailmcp recipients list {alias}");
        return found ? 0 : 1;
    }

    internal static string RemovedText(string alias, string entry, RecipientList left) =>
        entry.StartsWith('@') && left.Where(e => e.EndsWith(entry, StringComparison.OrdinalIgnoreCase)).ToList() is { Count: > 0 } single
            ? $"'{alias}' may no longer send to everyone at {entry[1..]}, but still to: {string.Join(", ", single)}"
        : !entry.StartsWith('@') && left.Allows(entry)
            ? $"{entry} was removed from the list, but '{alias}' may STILL send to it, because the whole domain is allowed. To stop that: mailmcp recipients remove {alias} {entry[entry.LastIndexOf('@')..]}"
        : $"'{alias}' may no longer send to {entry}.";

    private void ChangeRecipients(string alias, Func<RecipientList, RecipientList> change) => vault.Update(accounts => accounts.Any(a => a.Alias == alias)
        ? [.. accounts.Select(a => a.Alias == alias ? a with { AllowedRecipients = change(a.AllowedRecipients ?? []) } : a)]
        : throw NoSuchAccount());

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    public int ListSends(SendLog log)
    {
        var accounts = vault.Load().Accounts;
        var sent = log.Entries().Where(e => e.MayHaveGone).ToList();
        Console.WriteLine(sent.Count == 0 ? "Nothing has been sent." : $"The last {Math.Min(sent.Count, 50)} of {sent.Count}:");
        foreach (var e in sent.TakeLast(50))
        {
            var what = e.State == SendState.Accepted ? "sent" : "uncertain, look in your Sent folder";
            Console.WriteLine($"  {e.At.ToLocalTime():yyyy-MM-dd HH:mm}  {accounts.FirstOrDefault(a => a.Tag == e.AccountTag)?.Alias ?? "(removed account)"}  {e.DraftId}  {what}");
        }

        return 0;
    }

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    public static int ResetSends(SendLog log, Journal journal)
    {
        RequireTerminal();
        Console.WriteLine("This starts a new list of sent emails. Drafts made until now can then only be sent in your mail program, because they may have been sent already.");
        if (!YesNo("Continue?", null))
        {
            return 1;
        }

        log.Reset(journal.All());
        Console.WriteLine("Done.");
        return 0;
    }

    private static Capability ParseCapability(string what) => what switch
    {
        "read" => Capability.Read,
        "download" => Capability.Download,
        "draft" => Capability.Draft,
        "attach" => Capability.Attach,
        "organize" => Capability.Organize,
        "trash" => Capability.Trash,
        "send" => Capability.Send,
        _ => throw MailError.InvalidArgument("The permission must be read, download, draft, attach, organize, trash or send."),
    };

    private static void RequireTerminal()
    {
        if (Console.IsInputRedirected)
        {
            throw new MailError("terminal_needed", "Run this yourself in a terminal window. An assistant cannot do it for you.");
        }
    }

    private static MailError NoSuchAccount() => MailError.InvalidArgument("No such account. See: mailmcp account list");

    public int Remove(string? alias)
    {
        var found = false;
        vault.Update(accounts =>
        {
            found = accounts.Any(a => a.Alias == alias);
            return found ? [.. accounts.Where(a => a.Alias != alias)] : throw NoSuchAccount();
        });
        Console.WriteLine($"Removed '{alias}' and its saved password from this computer. Nothing changed in the mailbox.");
        return 0;
    }

    private static async Task<bool> CheckAsync(Account account, CancellationToken ct) => await FoldersAsync(account, ct) is not null;

    /// <summary>Folder names come from the server and could otherwise control the terminal.</summary>
    private static string Printable(string text) => Content.TextExtractor.RemoveInvisible(text.ReplaceLineEndings(" "), out _);

    /// <summary>Connects and shows the result. Null when it failed.</summary>
    private static async Task<IReadOnlyList<FolderInfo>?> FoldersAsync(Account account, CancellationToken ct)
    {
        Console.WriteLine($"  Connecting to {account.Host}:{account.Port} ...");
        await using var connections = new Connections();
        using var limited = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limited.CancelAfter(TimeSpan.FromSeconds(30));
        try
        {
            var folders = await connections.RunAsync(Gate.ForConnectionTest(account), Folders.ListAsync, limited.Token);
            Console.WriteLine($"  OK: encrypted connection, signed in, {folders.Count} folders found.");
            foreach (var f in folders.Where(f => f.Role is not null))
            {
                Console.WriteLine($"    {f.Role}: {Printable(f.Path)}{(f.Guessed ? " (guessed from the name)" : "")}");
            }

            return folders;
        }
        catch (MailError e)
        {
            Console.WriteLine($"  Failed ({e.Code}): {e.NextStep}");
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            Console.WriteLine("  Failed (timeout): the server did not answer. Check the server name and port.");
        }

        return null;
    }

    private static string Ask(string question, string? suggestion, Func<string, string?> problem)
    {
        while (true)
        {
            Console.Write(suggestion is null ? $"{question}: " : $"{question} [{suggestion}]: ");
            var answer = (Console.ReadLine() ?? throw new OperationCanceledException()).Trim();
            answer = answer.Length == 0 && suggestion is not null ? suggestion : answer;
            var complaint = answer.Length == 0 ? "Please type something." : problem(answer);
            if (complaint is null)
            {
                return answer;
            }

            Console.WriteLine("  " + complaint);
        }
    }

    private static string AskPassword()
    {
        while (true)
        {
            Console.Write("Password (not shown while you type): ");
            var typed = new System.Text.StringBuilder();
            while (Console.ReadKey(intercept: true) is var key && key.Key != ConsoleKey.Enter)
            {
                if (key.Key == ConsoleKey.Backspace)
                {
                    typed.Length = Math.Max(0, typed.Length - 1);
                }
                else if (!char.IsControl(key.KeyChar))
                {
                    typed.Append(key.KeyChar);
                }
            }

            Console.WriteLine();
            if (typed.Length > 0)
            {
                return typed.ToString();
            }
        }
    }
}
