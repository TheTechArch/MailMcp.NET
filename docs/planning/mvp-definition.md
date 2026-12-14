# MVP definition: v0.1

## In one sentence

Connect any mailbox that accepts a password or app password, let the assistant search, read, save attachments and write drafts, and make sure it can do nothing else.

## Why this cut

The brief suggested read-only first, with drafting in phase 5. We recommend **including drafts and leaving out organizing**:

1. The main use case ([UC-13](../discovery/personas-and-use-cases.md#uc-13-press-material-workflow)) needs drafts and no moves.
2. A draft is stored over IMAP. No SMTP and no approval channel are needed. Unusual servers that act on saved messages are covered in the [protocol analysis](../architecture/email-protocol-analysis.md#drafts).
3. Read-only servers are common. Read and draft with permissions enforced in the server is a more useful first impression.
4. Moving mail has the most awkward protocol variants and can wait.

## Pilot first

At the end of phase 2, the maintainer and a few of the people from MM-013 use search and reading with one provider and one AI client. Attachments and drafts are released in v0.1 if the conversations and the pilot confirm that they are needed. UC-13 suggests they are.

## Included

| Area | Content |
|---|---|
| Accounts | Several accounts, guided setup, presets, test, permissions, secrets in the system store |
| Tools | `mail_list_accounts`, `mail_list_folders`, `mail_search`, `mail_read`, `mail_get_thread`, `mail_save_attachments`, `mail_create_draft` |
| Providers | Generic hosts, Fastmail, iCloud, Yahoo, Zoho, Proton Bridge. Labelled *documented* until the provider checklist has been run |
| Clients | Claude Code, Claude Desktop, Codex, VS Code |
| Platforms | Windows, macOS, Linux |
| Distribution | NuGet, GitHub Releases, MCP registry entry |

## Not included

Sending, moving, flagging, trash, OAuth (therefore Outlook.com and Microsoft 365), Gmail support, local index, HTTP, `.mcpb`, code signing.

**Who cannot use v0.1:** anyone whose provider requires OAuth. Outlook.com is the largest such group. Say this on the first screen of the README.

**Who it suits first:** people comfortable with a terminal. Without .NET they can use the archive from GitHub, but it is unsigned and Windows may warn. If the conversations in MM-013 show that less technical users are the real audience, move the Claude Desktop bundle (MM-080) into phase 3.

## Release criteria

1. Every "Must" requirement has a passing test or a signed checklist entry.
2. The attacker client cannot exceed any permission.
3. Search, read, save and draft work in all four clients (NFR-COMP-02). UC-13 in full is demonstrated with at least two clients and two real providers, using test accounts.
4. Three new users complete setup, and the time is recorded.
5. An independent security review has no open finding rated high.
6. The limits of protection are stated in the README.
7. The owner approves.

## If time runs short

Cut in this order: forwarding drafts, outbox attachments, folder counts, registry entry. **Never cut:** permission enforcement, secret storage and safe saving, TLS rules, safe file names, honest errors.

## What we want to learn

| Question | Signal | Possible result |
|---|---|---|
| Is a draft enough? | Requests for sending | Move phase 6 forward |
| Is server search good enough? | Complaints, MM-030 results | Reconsider a local index |
| Which providers do people have? | Issue form | Move OAuth ahead of organizing |
| Do people grant every permission? | Interviews; there is no telemetry | Simplify the model |
