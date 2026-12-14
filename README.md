# MailMcp.NET

Lets an AI assistant search and read your email, at any mail host with IMAP. It runs on your own computer.

**Status: early pilot for one user.** Windows and Claude Code only, read-only, not published. `MailMcp.NET` and `mailmcp` are working names.

## What it can do

- List accounts and folders, search, and read messages as plain text
- It has **no function** for changing, deleting, moving or sending email, and reading does not mark mail as read

## Set up

You need Windows, the [.NET 10 SDK](https://dotnet.microsoft.com/download) and [Claude Code](https://claude.com/claude-code). Run these in PowerShell, in this folder.

1. Build the program into `artifacts\mailmcp`:

   ```powershell
   dotnet publish src/MailMcp -c Release -o artifacts/mailmcp
   ```

2. Add your mailbox. It asks for the server name, user name and password. Nothing is saved unless the sign-in works.

   ```powershell
   .\artifacts\mailmcp\mailmcp.exe account add
   ```

3. Show the command that connects Claude Code, then run it:

   ```powershell
   .\artifacts\mailmcp\mailmcp.exe setup claude-code
   ```

4. Start a new Claude Code session and ask, for example, "Find unread email from this week".

Other commands: `account list`, `account test`, `account remove <name>`.

To build a new version, first close the Claude Code sessions that use it, because Windows locks a running program.

### If the connection fails

| Message | Likely cause |
|---|---|
| `network` | Wrong server name or port |
| `tls_failed` | The server's certificate is for another name. Many hosts want their own server name, such as `imap.yourhost.com`, instead of `mail.yourdomain.com` |
| `auth_required` | Wrong user name or password, or the host needs an app password. After a refusal, the server waits 5 minutes before trying again, so that the account is not locked |

## What you should know first

- **What the assistant reads is sent to the company behind it.**
- **Emails can contain text that tries to mislead the assistant.** Read-only access limits the damage here, but the assistant can have other tools, such as web access, through which it could pass on what it read.
- **Other programs running as you can read the saved password.** Windows encrypts it for your user, not for this program. Use an app password if your host offers one.

More in the [threat model](docs/architecture/threat-model.md).

## Develop

```powershell
dotnet run --project tests/MailMcp.Tests
```

The tests use a fake mail server on your own computer, never a real mailbox. Design and plans are in [docs](docs/README.md).

Licence: [Apache-2.0](LICENSE)
