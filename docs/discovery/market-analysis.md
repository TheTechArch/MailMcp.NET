# Market analysis

Evidence and links: [R1](research/01-market.md). Competitor features are as documented by each project, not tested.

## Conclusion

Email MCP servers are plentiful, and .NET versions exist. The opening is narrower than the original brief assumed: **a maintained, general-purpose IMAP/SMTP server installable from NuGet, read-only by default, with per-account permissions enforced in one place and passwords in the operating system's store on all platforms.** No project we read documents that combination. Most single elements exist somewhere.

## Landscape

| Group | Leading examples | What it means for us |
|---|---|---|
| First-party connectors | Anthropic's Gmail and Microsoft 365 connectors; Google's Gmail MCP; Microsoft Work IQ; **Fastmail's MCP server**, with read-only, write and send levels ([R4 §4](research/04-providers.md)) | Do not compete for users of only Gmail, Outlook or Fastmail |
| Open-source IMAP servers | Wh1isper/mcp-email-server (Python, 434 stars, about 27,000 PyPI downloads last month), codefuturist/email-mcp (TypeScript, 181), nikolausm/imap-mcp-server (TypeScript, 152), tecnologicachile/mail-mcp (Rust, 131) | The real competition |
| .NET servers | MarimerLLC/adjutant (29 stars, active), MailFathom (23), Postfach (0), awesome-imap-mcp (0) | The niche is occupied, but nobody leads it |
| Hosted services | mailmcp.ai, mailmcp.io, mailmcp.org, MCPEmails, Nylas | Different trust model: a third party handles the mail |

## Comparison with the closest projects

| | Language, licence | Sign-in | Secrets | Default access | Send control |
|---|---|---|---|---|---|
| Wh1isper | Python, BSD-3 | Password | Plaintext in SQLite on Windows and Linux; keyring on macOS | Writes on | Empty allowlist disables sending |
| codefuturist | TypeScript, LGPL-3 | Password; OAuth experimental | TOML; keychain on macOS and Linux | Writes on | Rate limit |
| nikolausm | TypeScript, MIT | Password | Encrypted file, key stored beside it | Read-only optional | Dry run |
| tecnologicachile | Rust, MIT | Password, OAuth | Env vars, `.env`, TOML | Sending off | Separate switches |
| Adjutant | C#, MIT | IMAP by app password | OS store for Microsoft tokens; Google tokens in plaintext | All on; `emailRead` also allows delete and move | Not found |
| Postfach | C#, MIT | Not checked | Not checked | Send and delete off | Content-bound single-use token, allowlist |
| **MailMcp.NET (planned)** | C#, Apache-2.0 proposed | App password first, OAuth in phase 5 | OS store on all three platforms | Read-only | Draft first; sending optional, approved and allowlisted |

## Gaps we can credibly fill

| Gap | Evidence | Our answer |
|---|---|---|
| Unsafe defaults | Three of the most visible servers start with writing enabled | Read-only default ([SEC-01](../requirements/security-requirements.md)) |
| Bundled permissions | Adjutant's read permission includes delete and move | Six separate capabilities ([ADR-0007](../architecture/adr/0007-server-side-capabilities.md)) |
| Passwords in plaintext | Wh1isper on Windows and Linux; open issue 257 | OS store, no silent fallback ([ADR-0008](../architecture/adr/0008-account-vault.md)) |
| Any local file can be attached | Wh1isper issue 256 | Outbox folder only ([SEC-12](../requirements/security-requirements.md)) |
| Long-run stability | codefuturist issues 55, 57, 60 (memory leak, crash on timeout, orphaned processes) | Explicit reliability requirements ([NFR-REL](../requirements/non-functional-requirements.md)) |
| An agent that can edit files can change its own limits | Settings files are the norm in the projects we read; zjor/imap-mcp has a host allowlist | Server address and permissions stored together with the password ([SEC-06](../requirements/security-requirements.md)) |

## What we must not claim

Multiple accounts, threading, batch operations, read-only mode, dry run, provider presets, "cross-platform", "local-first" and awareness of prompt injection all exist elsewhere. Postfach already documents fenced untrusted content, hidden-text removal and content-bound send tokens. emperor-mail is read-only by default, with separate switches for drafts and sending, and an empty recipient list refuses everyone. ni-c/imap-mcp and zjor/imap-mcp create drafts but never send. n24q02m/email asks through MCP before sending ([R5 §5](research/05-security.md)). These are expected features, and these projects deserve credit as prior art.

## Contribute instead of building?

Worth a deliberate answer, because Adjutant and Postfach are MIT-licensed C#.

| Option | For | Against |
|---|---|---|
| Contribute to Adjutant | Active, released, broader scope | Calendar, contacts, web admin and permissive defaults are a different product |
| Build on Postfach | Closest security thinking | A remote container that needs a public HTTPS address; no local desktop path described |
| New project | Small, local, NuGet-first, and a demonstration of AI-driven engineering | Starts from zero in a crowded field |

**Recommendation:** decide after two cheap checks: conversations with possible users (MM-013), and asking Adjutant whether it would accept a read permission that excludes delete and move (MM-014). Its `emailRead` includes both today, by a documented choice, so that a read-only account can still be tidied. We still lean towards a new project, because two stated goals (a local-first design and a showcase for the development process) are not served by either. This is [D-02](../planning/decision-register.md). If reach matters more than the showcase, contributing to Adjutant is the better choice.

## Name

**`MailMcp.NET` is a poor choice and should change before anything is published.**

| Where | Finding |
|---|---|
| NuGet `MailMcp` | Taken by another author. It is a .NET IMAP MCP server, and its command is already `mailmcp` |
| mailmcp.ai, mailmcp.io, mailmcp.org | Three live email MCP products; the first two are in the MCP registry |
| npm `mailmcp`, GitHub organization `mailmcp` | Taken |
| NuGet `MailMcp.NET` | Free, but easily confused with `MailMcp` |

Alternatives checked on 2026-12-14 against NuGet, npm, PyPI, GitHub and the MCP registry ([R1 addendum](research/01-market.md#addendum-alternative-names)):

| Name | Result |
|---|---|
| **MailLatch** | No hits in any of them, and no GitHub repositories found |
| **MailLantern**, **MailPostern** | Same result |
| LetterLatch | Free in the package indexes; one GitHub repository |
| MailWarden, Postern, MailSteward, InboxWarden | Already used |

**Recommendation: MailLatch**, described as "an email MCP server for .NET". A latch is what the product does: the mailbox opens only as far as you allow. Domains and trademarks were not checked; do that before deciding ([D-01](../planning/decision-register.md)).
