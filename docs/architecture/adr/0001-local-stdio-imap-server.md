# ADR-0001: Local stdio server on IMAP and SMTP

Status: Proposed · Date: 2026-12-14

**Context.** Built-in connectors cover Gmail and Microsoft 365, while most other providers speak IMAP. HTTP adds authentication, rebinding and hosting concerns. Every target client supports stdio.

**Decision.** The product is a program on the user's computer, started by the AI client, using stdio only. IMAP and SMTP are the only mail protocols until 1.0.

**Alternatives.** Local HTTP; hosted service; provider APIs. See [alternatives](../architecture-alternatives.md#transport).

**Consequences.**
- No open port and no server accounts to administer.
- No mobile or web clients, and no background work.
- The server shares an OS user with the agent, which is the largest residual risk.

**Reconsider when** users show a concrete need for remote access, or IMAP becomes unavailable at a provider that matters.
