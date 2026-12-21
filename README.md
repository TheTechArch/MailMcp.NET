# MailMcp.NET

Lets an AI assistant search and read your email, at any mail host with IMAP. It runs on your own computer.

**Status: early pilot for one user.** Windows and Claude Code only, not published. `MailMcp.NET` and `mailmcp` are working names.

## What it can do

- List accounts and folders, search, and read messages as plain text
- If you allow it: save attachments in one folder that you choose
- If you allow it: write drafts, replies and forwards, which you check and send in your own mail program
- If you allow it: attach files to drafts, but only from one folder that you choose
- If you allow it: mark emails as read or flagged, move them, create folders, and move emails to Trash
- If you allow it: send a draft it wrote, only to recipients on your list, and only after asking you about that email
- It has **no function** for deleting email for good, and reading does not mark mail as read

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

### Allow more

A new account can only be read. Allow more for each account, here one called `work`:

```powershell
.\artifacts\mailmcp\mailmcp.exe account allow work download
```

```powershell
.\artifacts\mailmcp\mailmcp.exe account allow work draft
```

```powershell
.\artifacts\mailmcp\mailmcp.exe account allow work attach
```

```powershell
.\artifacts\mailmcp\mailmcp.exe account allow work organize
```

```powershell
.\artifacts\mailmcp\mailmcp.exe account allow work trash
```

```powershell
.\artifacts\mailmcp\mailmcp.exe account allow work send
```

`attach` and `send` need `draft` first. Start a new Claude Code session afterwards. `account deny work draft` takes a permission away, also from sessions that are running.

- **Attachments:** at most 25 MB per file. Programs and scripts are refused. Files get a name made by the program, and file types it does not know end in `.bin`.
- **Drafts:** plain text, or formatted (HTML) when you ask for it. Check recipients, text and attachments before sending. An email the assistant read may have misled it.
- **Formatted email:** the assistant writes the HTML, and the program keeps only headings, paragraphs, bold, italics, lists, tables, links and pictures on an `https` address, with colors, common fonts, sizes and spacing from fixed lists. Everything else is removed, such as scripts, style blocks, struck-out text and styles that hide or move text. A formatted email too long to show in full in the question cannot be sent from here. The question about sending shows all the text, also text styled to be hard to see, with the address of every link and picture, and warns about links that show another address than where they lead. Pictures are loaded from the internet when the recipient opens the email, so their owner can see that it was read. A plain-text version is made from the HTML for mail programs that do not show it.
- **Files to attach:** only files directly in the folder you chose, not in folders below it, at most 20 files and 25 MB together. Put in only what you want to send. An assistant that can write files on your computer can also put files there.
- **Forwarding:** needs `read` and `draft`, but not `attach`. The attachments of the original can be sent on without being saved on your computer. Programs and embedded images are left out. The result is plain text unless the assistant writes HTML.
- **Organizing:** mark as read or flagged, move, and create folders, for at most 50 emails per call. The answer says how each email was before and where it is now, which is usually enough to undo it. It cannot put emails back into spam, drafts or sent mail; do that in your mail program. Emails can be moved out of spam and Trash, but never into the folders for spam, drafts, sent mail or a folder called Outbox, because some mail servers send what is put there.
- **Trash:** a permission of its own. The program cannot empty Trash, but your mail host may do so after some time. In the folder for drafts, only drafts the program made and you have not changed can be moved to Trash. This needs a mail server that confirms each saved draft by number, and does not work for drafts made by earlier versions.
- **If you rename Trash, drafts, sent mail or spam:** moving stops until you run `account allow` for `organize` or `trash` again, because the program no longer knows which folders to protect. This also happens when a new folder gets the old name, and once after updating from a version before this one.
- **Lost connection during a move:** the program does not try again by itself. It reports each email as moved, not moved, copied, or uncertain. An email is only reported as moved or marked when the server's answer shows it. If you withdraw the permission during a move, emails that are already copied are still finished, so that you do not get doubles.

### Sending

`account allow work send` asks for the outgoing (SMTP) server, whether a copy should be saved in Sent, and who may be written to. Start with your own address only.

When an email goes to one address that is not on the list yet, the question about sending says so and has a field for it. Type the address there to allow it from now on and send. Only one new address per email, and only exact addresses. You can also change the list in a terminal, without starting a new session:

```powershell
.\artifacts\mailmcp\mailmcp.exe recipients add work kari@example.com
```

`recipients list work` and `recipients remove work kari@example.com` show and shorten it. `@example.com` allows everyone at that domain, but not at its subdomains. Upper and lower case count as equal, also before the `@`.

- **Your AI client shows you each email** with recipients, subject, attachments and text. Nothing is sent unless you choose "Send this email". Characters that cannot be seen are shown as `[U+...]`, because they can change how a text reads. After a no, the same draft is not asked about again for an hour, and a question about it in another session no longer counts. A client that cannot show questions cannot send.
- **The question is not a guarantee.** A script or a setting in the AI client can answer it for you. The list of recipients and the limits hold anyway.
- **Only drafts the program made and nobody has changed** can be sent. Send the others in your mail program. The draft is compared again after you have answered, and exactly what you approved is sent.
- **Limits per account:** 10 recipients per email, 10 emails per hour, 50 per day, and 20 questions per hour.
- **Never twice.** If the connection is lost while an email is handed over, the result is `unknown`: look in your Sent folder. The program does not try that draft again, not even after a restart. `sends list` shows what was sent.
- **Afterwards** the draft is moved to Trash if you allow `trash`. Otherwise it stays in Drafts, so take care not to send it a second time.
- **Wrong password:** after a refused sign-in, the outgoing server is not tried again for 5 minutes, so that the account is not locked. Running `account allow work send` again ends the pause.
- **Accepted is not delivered.** It means that your mail host took the email.

To build a new version, first close the Claude Code sessions that use it, because Windows locks a running program.

### If the connection fails

| Message | Likely cause |
|---|---|
| `network` | Wrong server name or port |
| `tls_failed` | The server's certificate is for another name. Many hosts want their own server name, such as `imap.yourhost.com`, instead of `mail.yourdomain.com` |
| `auth_required` | Wrong user name or password, or the host needs an app password. After a refusal, the server waits 5 minutes before trying again, so that the account is not locked |

## What you should know first

- **What the assistant reads is sent to the company behind it.**
- **Emails can contain text that tries to mislead the assistant.** Drafts can contain wrong recipients or text, so read the question before you approve sending, emails can be moved or marked as read without you noticing, and the assistant can have other tools, such as web access, through which it could pass on what it read.
- **Other programs running as you can read the saved password.** Windows encrypts it for your user, not for this program. Use an app password if your host offers one.

More in the [threat model](docs/architecture/threat-model.md).

## Develop

```powershell
dotnet run --project tests/MailMcp.Tests
```

The tests use fake mail servers on your own computer, never a real mailbox. Design and plans are in [docs](docs/README.md).

Licence: [Apache-2.0](LICENSE)
