# Decision register

All decisions are **open** until the owner fills in the last column. Architecture decisions are accepted together with their [ADR](../architecture/adr/README.md).

## Needed before implementation

| ID | Question | Recommendation | Alternatives | If postponed | Decision |
|---|---|---|---|---|---|
| **D-01** | Which name? | Rename. First candidate **MailLatch**, subject to a domain and trademark check | MailLantern, MailPostern, or keep `MailMcp.NET` with another command | Nothing can be published; renaming later breaks users | |
| **D-02** | New project or contribution to an existing one? | New project | Contribute to Adjutant, build on Postfach. Note that Fastmail also has its own MCP server ([market](../discovery/market-analysis.md)) | - | |
| **D-03** | Scope of v0.1? | Read, save attachments, **drafts**; no organizing and no sending ([MVP](mvp-definition.md)) | Read-only; or include organizing | Phase 1 can start | |
| **D-04** | Licence? | Apache-2.0 ([ADR-0013](../architecture/adr/0013-apache-licence.md)) | MIT | No outside contributions | |
| **D-05** | Security base: local stdio, read-only default, six permissions, settings stored with the secret? | Accept ADR-0001, ADR-0007, ADR-0008 | Configuration file; ordered levels | Blocks MM-007 and MM-008 | |
| **D-06** | Technical base: .NET 10, one project, MailKit, MCP SDK 2.x, references, connections, no local mail copy? | Accept ADR-0002 to ADR-0006, ADR-0010, ADR-0012 | See ADRs | Blocks MM-002 | |

## Needed later

| ID | Question | Recommendation | Needed by | Decision |
|---|---|---|---|---|
| **D-07** | Sending: always with approval, never unattended? | Yes ([ADR-0009](../architecture/adr/0009-draft-first-sending.md)). Affects how the product is described, so an early opinion helps | Phase 6 | |
| **D-08** | Position on Gmail? | No support claim until Google's rule is clarified; ask Google now ([ADR-0011](../architecture/adr/0011-authentication-strategy.md)) | v0.1 documentation | |
| **D-09** | Register a Microsoft client ID in your name or an organization's? It needs a tenant and an Azure account | Yes, preferably for an organization | Phase 5 | |
| **D-10** | Organizing or OAuth first after v0.1? | Organizing, unless users ask for Outlook.com | End of phase 3 | |
| **D-11** | Pay for Apple membership (99 USD a year), and which Windows signing route? | Decide after MM-003; apply to SignPath after v0.1 | Phase 7 | |
| **D-12** | Who reviews security before v0.1 and v0.4? | An outside person if possible, otherwise a different AI model plus the owner | End of phase 3 | |
| **D-13** | Paid AI runs for the prompt-injection measurements? | Small fixed budget, run by hand | Phase 2 | |

## Accepted limits that deserve a conscious yes

Approving D-03 and D-05 also means accepting these:

1. The server does not protect against an agent with shell access as the same user, or against a repository whose MCP configuration your AI client runs.
2. A read-only account does not stop leaks through the agent's other tools.
3. The first release does not serve Outlook.com or Microsoft 365, and does not promote Gmail.

## History

| Date | Change |
|---|---|
| 2026-12-14 | First version, all decisions open |
| 2026-12-14 | Revised after three independent reviews ([summary](../discovery/review-summary.md)) |
