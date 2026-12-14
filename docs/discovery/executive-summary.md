# Executive summary

Date: 2026-12-14. Status: awaiting the owner's decisions. Nothing has been implemented, and no claim here has been tested against a live mailbox.

## 1. What it should become

A small program on your own computer that lets an AI assistant work with any IMAP mailbox, starts read-only, and keeps its limits in the server instead of trusting the assistant or the AI client. More in the [product vision](product-vision.md).

## 2. Why choose it

The field is crowded, and several .NET servers already exist. These points together set it apart:

- **Read-only until you allow more**, with six separate permissions per account. Several well-known servers start with writing enabled.
- **Passwords in the system's credential store on Windows, macOS and Linux.** The most popular open-source IMAP server stores them in plaintext on two of the three.
- **Drafts instead of sending.** You review and send in your own mail program.
- **One command to install** from NuGet and no files to edit.

Most of these exist in some project; we found none with all of them. For mail passwords in the system store on all three platforms we found no documented example.

It is **not** aimed at people who use only Gmail or Outlook with Claude, or only Fastmail, which has its own MCP server. The case is strongest for own hosts, the remaining providers, and several mailboxes at once. Details: [market analysis](market-analysis.md).

## 3. Recommended MVP

Seven tools: list accounts, list folders, search, read, show conversation, save attachments, create draft. Providers with a password or app password: Fastmail, iCloud, Yahoo, Zoho, Proton Bridge and ordinary hosts.

This covers your press-material workflow from search to a finished draft, without any ability to send. One assumption still needs testing: that every AI client can read the files the server saves. Drafts move ahead of organizing mail, because the workflow needs them and they require no SMTP. Details: [MVP](../planning/mvp-definition.md).

## 4. Recommended architecture

One .NET 10 executable: command-line program and MCP server over stdio. One project with modules, of which only one speaks to mail servers through MailKit. No database, no local copy of mail, no plug-in system. Details: [overview](../architecture/architecture-overview.md).

## 5. Most important security decisions

1. **Assume the assistant will be fooled** by text in an email, and limit the consequences.
2. Permissions are checked in the server for every call, and no MCP tool can change them.
3. Server address and permissions are stored **together with the password**, so an assistant that can edit files but not run programs cannot widen its own access.
4. Nothing is permanently deleted. No direct send tool exists.
5. MCP approval prompts are additional friction, not protection: no client offers approval that the server can verify.

**What this cannot do:** stop an AI agent that has shell access as your user, stop a program started by a hostile repository's MCP configuration, or stop an assistant from leaking what it read through *other* tools. See [residual risks](../architecture/threat-model.md#residual-risks).

## 6. Largest risks

| Risk | Response |
|---|---|
| The name is taken in several places | Rename before publishing |
| Google's rule for AI tools, effective 2027-02-01, may cover IMAP | No Gmail promise until clarified |
| Demand is assumed, not shown, and providers are launching their own servers | Talk to 5 to 10 possible users before deciding on a new project |
| Microsoft 365 usually needs an administrator | Later phase, with a guide |
| macOS Keychain with an unsigned .NET program | Early spike |
| MailKit 5 is five weeks old and behaves differently from its FAQ under parallel use | Early spike, own locking |
| Users overestimate the protection | Plain statements in the README and during setup |

Full list: [risk register](../planning/risk-register.md).

## 7. Sign-in

App passwords first. Browser sign-in for Outlook.com in phase 5, with Microsoft 365 where an administrator approves. Gmail on hold. Signing in always happens in the command-line program, never through the assistant. Details: [authentication](../architecture/authentication-and-credentials.md).

## 8. Distribution

NuGet tool, GitHub Releases and an entry in the MCP registry for v0.1. Claude Desktop bundles, Homebrew, Scoop and winget later. Details: [distribution](../engineering/distribution-strategy.md).

## 9. Decisions needed from you

| ID | Decision | Recommendation |
|---|---|---|
| D-01 | Name | Rename; first candidate MailLatch |
| D-02 | New project or contribute to an existing one | Wait briefly: user conversations and a question to Adjutant first |
| D-03 | Scope of v0.1 | Pilot reading first; then attachments and drafts |
| D-04 | Licence | Apache-2.0 |
| D-05 | Security base, including its stated limits | Accept as revised |
| D-06 | Technical base | Accept as revised, provisional until the spikes are done |

D-07, whether sending always needs approval, can wait until phase 6. Details and later decisions: [decision register](../planning/decision-register.md).

## 10. Open questions

The ones with the most influence: whether Google's rule covers IMAP (Q-01), how the macOS Keychain treats a .NET tool (Q-03), whether MailKit may run a rejected command later (Q-04), and real start time and size (Q-06). The [full list](assumptions-and-open-questions.md) names who answers each and when.

## 11. Next steps

1. Talk to 5 to 10 possible users and ask Adjutant about a truly read-only permission.
2. Decide D-01 to D-06, check the chosen name for domains and trademarks, and ask Google about Q-01.
3. Start phase 1: repository foundation with a separate GitHub identity for AI agents, and three spikes. Their results may change the ADRs, so accept ADR-0004, ADR-0005 and ADR-0008 provisionally.
4. Return to the owner with the results before building the reading tools.

Three independent reviews, and a fourth by Codex, led to substantial corrections; see the [review summary](review-summary.md).
