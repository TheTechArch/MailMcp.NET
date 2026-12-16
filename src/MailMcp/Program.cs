using MailMcp;
using MailMcp.Accounts;
using MailMcp.Cli;
using MailMcp.Mail;
using MailMcp.Policy;
using MailMcp.Tools;
using ModelContextProtocol.Server;

const string Help = """
    mailmcp: lets an AI assistant search and read your email. It sends
    only if you allow it, and then only to the recipients you choose.

      mailmcp account add            add a mailbox (asks for server and password)
      mailmcp account list           show saved accounts, without passwords
      mailmcp account test [name]    check connection and sign-in
      mailmcp account allow <name> <permission>
                                     allow more: read, download (save attachments), draft,
                                     attach (files to drafts), organize (flag and move), trash,
                                     send (drafts, after you approve each one)
      mailmcp account deny <name> <permission>
                                     take a permission away
      mailmcp account remove <name>  remove an account and its saved password
      mailmcp recipients list <name>
      mailmcp recipients add <name> <address or @domain>
      mailmcp recipients remove <name> <address or @domain>
                                     who may be written to when sending
      mailmcp sends list             show what was sent, without addresses or text
      mailmcp sends reset            start a new list if the old one is lost
      mailmcp setup claude-code      show the command that connects Claude Code
      mailmcp serve [--account <name>]
                                     run as MCP server; your AI client starts this
      mailmcp vault trust-current    use saved accounts you restored from a backup
    """;

if (!OperatingSystem.IsWindows())
{
    Console.Error.WriteLine("This pilot runs on Windows only.");
    return 1;
}

using var stop = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) =>
{
    e.Cancel = true;
    stop.Cancel();
};

try
{
    var vault = DpapiVault.ForCurrentUser();
    var accounts = new AccountCommands(vault);
    switch (args)
    {
        case ["account", "add"]:
            return await accounts.AddAsync(stop.Token);
        case ["account", "list"]:
            return accounts.List();
        case ["account", "test"]:
            return await accounts.TestAsync(null, stop.Token);
        case ["account", "test", var name]:
            return await accounts.TestAsync(name, stop.Token);
        case ["account", "allow", var name, var what]:
            return await accounts.AllowAsync(name, what, stop.Token);
        case ["account", "deny", var name, var what]:
            return accounts.Deny(name, what);
        case ["account", "remove", var name]:
            return accounts.Remove(name);
        case ["recipients", "list", var name]:
            return accounts.ListRecipients(name);
        case ["recipients", "add", var name, var entry]:
            return accounts.AddRecipient(name, entry);
        case ["recipients", "remove", var name, var entry]:
            return accounts.RemoveRecipient(name, entry);
        case ["sends", "list"]:
            return accounts.ListSends(SendLog.ForCurrentUser());
        case ["sends", "reset"]:
            return AccountCommands.ResetSends(SendLog.ForCurrentUser(), Journal.ForCurrentUser());
        case ["vault", "trust-current"]:
            vault.TrustCurrent();
            Console.WriteLine("The saved accounts are used again. Check them with: mailmcp account list");
            return 0;
        case ["setup", "claude-code"]:
            Console.WriteLine($"claude mcp add --scope user mail -- \"{Environment.ProcessPath}\" serve");
            return 0;
        case ["serve"]:
            return await ServeAsync(vault, null, stop.Token);
        case ["serve", "--account", var name]:
            return await ServeAsync(vault, name, stop.Token);
        default:
            // Standard output belongs to MCP, so a wrong launch command must not write help to it.
            (args is [] or ["help"] or ["--help"] ? Console.Out : Console.Error).WriteLine(Help);
            return args is [] or ["help"] or ["--help"] ? 0 : 2;
    }
}
catch (MailError e)
{
    Console.Error.WriteLine($"{e.Code}: {e.NextStep}");
    return 1;
}
catch (OperationCanceledException)
{
    return 130;
}
catch (Exception e)
{
    // Only the type: the text could hold something a mail server wrote.
    Console.Error.WriteLine($"internal_error: {e.GetType().Name}");
    return 1;
}

[System.Runtime.Versioning.SupportedOSPlatform("windows")]
static async Task<int> ServeAsync(IVault vault, string? onlyAccount, CancellationToken ct)
{
    var gate = new Gate(vault, onlyAccount);
    await using var connections = new Connections(gate);
    await Server.RunAsync(new StdioServerTransport("mailmcp"), gate, connections, Journal.ForCurrentUser(), SendLog.ForCurrentUser(), Console.Error, ct);
    return 0;
}
