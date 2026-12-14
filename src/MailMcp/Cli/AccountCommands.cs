using MailMcp.Accounts;
using MailMcp.Mail;
using MailMcp.Policy;

namespace MailMcp.Cli;

/// <summary>Setting up accounts. Only a person at a terminal does this; nothing here is reachable through MCP (SEC-02).</summary>
internal sealed class AccountCommands(IVault vault)
{
    public async Task<int> AddAsync(CancellationToken ct)
    {
        if (Console.IsInputRedirected)
        {
            throw new MailError("terminal_needed", "Run this yourself in a terminal window, so that the password is typed there.");
        }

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

    public int Remove(string? alias)
    {
        var found = false;
        vault.Update(accounts =>
        {
            found = accounts.Any(a => a.Alias == alias);
            return found ? [.. accounts.Where(a => a.Alias != alias)] : throw MailError.InvalidArgument("No such account. See: mailmcp account list");
        });
        Console.WriteLine($"Removed '{alias}' and its saved password from this computer. Nothing changed in the mailbox.");
        return 0;
    }

    private static async Task<bool> CheckAsync(Account account, CancellationToken ct)
    {
        Console.WriteLine($"  Connecting to {account.Host}:{account.Port} ...");
        await using var connections = new Connections();
        using var limited = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limited.CancelAfter(TimeSpan.FromSeconds(30));
        try
        {
            var folders = await connections.ReadAsync(Gate.ForConnectionTest(account), Folders.ListAsync, limited.Token);
            Console.WriteLine($"  OK: encrypted connection, signed in, {folders.Count} folders found.");
            foreach (var f in folders.Where(f => f.Role is not null))
            {
                Console.WriteLine($"    {f.Role}: {f.Path}{(f.Guessed ? " (guessed from the name)" : "")}");
            }

            return true;
        }
        catch (MailError e)
        {
            Console.WriteLine($"  Failed ({e.Code}): {e.NextStep}");
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            Console.WriteLine("  Failed (timeout): the server did not answer. Check the server name and port.");
        }

        return false;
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
