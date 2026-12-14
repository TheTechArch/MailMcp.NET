# Product vision

## Statement

MailMcp.NET lets an AI assistant work with the mailbox you already have, at any IMAP provider, while you decide exactly what it may do. It runs on your own computer, starts read-only, and keeps its limits in the server, where the assistant's tools cannot change them.

## The problem

AI assistants are useful with email, but the available routes have gaps:

- The AI vendors' connectors cover Gmail and Microsoft 365. Fastmail offers its own server. Users of most other providers are left out, and nobody covers several mailboxes with one set of permissions.
- Most open-source IMAP servers start with writing enabled, or leave permission to the AI client.
- Mail passwords often end up in plaintext files or environment variables.
- Email is written by strangers. An assistant that reads it can be manipulated by it, and a server that also sends mail gives an attacker a way out.

Evidence: [market analysis](market-analysis.md), [threat model](../architecture/threat-model.md).

## Who it is for

| Priority | Audience | Why they would choose it |
|---|---|---|
| Primary | People whose mail is at their own host, iCloud, Yahoo, Zoho or Proton, and who use an MCP client | The AI vendors' connectors we reviewed do not reach these mailboxes |
| Secondary | Fastmail users with a second provider or a need for local files | Fastmail has its own MCP server with read-only, write and send levels, so a Fastmail-only user may not need us |
| Primary | Developers and technical professionals with several mailboxes | One server, separate permissions per account, works with coding agents and local files |
| Secondary | Independent publishers, journalists and researchers | Search, extraction and attachment collection with local control |
| Secondary | .NET developers who want to read, trust or extend the code | Small C# codebase, NuGet distribution |
| Later | Microsoft 365 organizations | Needs administrator consent |

**Not a target:** someone who uses only Gmail or only Outlook through Claude. Anthropic's connectors already read, draft and send there ([R1 §2](research/01-market.md)). Competing for that user would be costly and unlikely to succeed.

## Principles

1. **Assume the assistant can be fooled.** Limit what it can do; do not rely on detecting the attack.
2. **Read-only until told otherwise.** Each further capability is granted per account, by a person, outside MCP.
3. **The person sends.** The normal result of writing is a draft in the user's own mail program.
4. **Say what happened.** Partial failure and unknown outcomes are reported, never smoothed over.
5. **Spend tokens carefully.** Compact results first, full content on request.
6. **Keep it small.** Add an abstraction when a second real use needs it.
7. **Be honest about limits.** Document what the security model does not protect against.

## What success looks like

Proposed targets, to be reviewed after the first public release. The baselines are judgement, not market data.

| Goal | Measure |
|---|---|
| Easy to start | New user completes a first search within 5 minutes of having an app password ([NFR-USE-01](../requirements/non-functional-requirements.md)) |
| Trustworthy | Every security requirement has an automated test; no known way to exceed a granted capability through MCP |
| Interoperable | Demonstrated on Claude Code, Claude Desktop, Codex and VS Code |
| Useful | The press-material workflow ([UC-13](personas-and-use-cases.md)) completes without manual copying |
| Adopted | Outside contributions and issue reports from people unknown to the maintainer within six months of release |

## Non-goals

- A mail client, or a replacement for one
- Bulk or marketing email
- An autonomous agent that reacts to incoming mail
- Protection against software that already runs as the same user with shell access
- A hosted service
