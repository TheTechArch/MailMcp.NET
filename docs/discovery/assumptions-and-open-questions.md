# Assumptions and open questions

Decisions for the owner are in the [decision register](../planning/decision-register.md). This page holds what we believe without proof, and what we do not know.

## Assumptions

| ID | Assumption | If wrong | How to check |
|---|---|---|---|
| A-01 | The personas reflect real demand | We build for the wrong user | MM-013: talk to 5 to 10 people before D-02 is decided |
| A-02 | Users outside Gmail and Microsoft 365 are a large enough audience | Low adoption | Provider question in the issue template |
| A-03 | The first users can create an app password | Onboarding fails | Observe three first-time setups |
| A-04 | The maintainer works alone with AI agents, without a fixed deadline | The plan is too heavy or too light | Owner confirms |
| A-05 | A draft is an acceptable end point for most writing tasks | Demand for sending comes earlier | Feedback after v0.1 |
| A-06 | One stdio executable can serve every target client unchanged | Client-specific work | Spike MM-005 and interoperability tests |
| A-07 | Two IMAP connections per account are enough | Slow parallel calls | Performance test MM-030 |
| A-08 | MSAL Extensions' `Storage` class is usable for our record on macOS and Linux | We write two more small adapters | Spike MM-003 |
| A-09 | Every target client lets the AI read files saved in a local folder. Not confirmed by the research, least certain for Claude Desktop | UC-05, UC-13 and UC-16 are limited there; reopen FR-ATT-06 | Spike MM-005: each client reads a PDF and an image |

## Brief assumptions we challenged

| Original assumption | Finding | Result |
|---|---|---|
| The .NET niche is open | Several .NET servers exist | Narrower positioning |
| The name is suitable | It collides with a NuGet package, its command and three products | Rename |
| Gmail and Microsoft 365 are first targets | Gmail has an unresolved policy question; Microsoft 365 needs an administrator | App-password providers first |
| Organization comes before drafting | The main use case needs drafts, not moves, and drafts need no SMTP | Drafts moved into the MVP |
| Multiple accounts and secure configuration come third | Message references, permissions and credentials all depend on them | Moved to phase 1 |
| MCP prompts can serve as approval | No client offers approval that the server can verify | Server policy is the control; prompts are extra |
| HTTP transport alongside stdio | Adds authentication and rebinding risks with no MVP benefit | Deferred |

## Open questions

| ID | Question | Why it matters | Owner | Needed by |
|---|---|---|---|---|
| Q-01 | Does Google's AI Tools Addendum cover IMAP, app passwords, local tools or consumer Gmail? The text does not mention any of them | Whether Gmail can be recommended | Owner asks Google or a lawyer | Before documenting Gmail as supported |
| Q-02 | Does Google's "Personal" client mode allow the IMAP scope in practice? | Gmail OAuth route | Phase 5 | MM-062 |
| Q-03 | Does macOS Keychain give a tool running under the shared `dotnet` host stable, narrow access? | macOS packaging and signing | Spike | MM-003 |
| Q-04 | Does a command rejected by MailKit as "busy" run later? Source reading suggests it might | Could cause an unintended change | Spike | MM-004 |
| Q-05 | Does one over-long envelope value break a whole batch fetch? | Search reliability | Spike | MM-004 |
| Q-06 | Real startup time, memory and package size | Validates the NFR targets | Spike | MM-005 |
| Q-07 | Which clients show elicitation for local servers, and how do they treat structured output? Partly answered 2026-12-15: the Code tab of Claude Desktop (Claude Code 2.1.345) shows it; `claude -p` answers `cancel`. Others untested | Sending design, result format | Tests | MM-005, MM-072 |
| Q-08 | Do Exchange Online, iCloud, Yahoo, Fastmail and Proton save sent copies? Sources for Exchange conflict | Duplicate or missing Sent copies | Manual provider tests | MM-070 |
| Q-09 | How does each provider match search text: substring or whole word? | Search guidance for the assistant | Manual provider tests | MM-046 |
| Q-10 | Is a Norwegian sole proprietorship eligible for Azure Artifact Signing? | Windows signing route | Owner | Phase 7 |
| Q-11 | Are the candidate names free as domains and trademarks? | Rename | Owner | Before first publish |
| Q-14 | Can memory use be limited before MailKit and the MCP SDK build their objects from an oversized reply or message? | Memory safety (SEC-13); possibly our own byte-counting stream | Spike | MM-004, MM-005 |
| Q-13 | Can MailKit work with Yahoo's `UIDONLY` mode to see folders beyond 1,000 messages? | Yahoo support | Spike | MM-004 |
| Q-12 | Will Microsoft accept a shared client ID from an individual for Outlook.com users, and is there a user cap? | Outlook.com onboarding | Phase 5 | MM-060 |
