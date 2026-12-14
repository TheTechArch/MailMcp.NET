# Personas and use cases

The personas are representative and hypothetical. No user interviews were held ([A-01](assumptions-and-open-questions.md)).

## Personas

| Persona | Situation | Needs | Worries |
|---|---|---|---|
| **Kari, automotive publisher** (primary) | Runs a car information site. Receives press releases, specifications and images from manufacturers. Own domain at an IMAP host, plus a private mailbox. Comfortable following terminal instructions | Find material per model, extract figures, collect images, draft follow-ups | Publishing wrong figures; sending something unfinished to a press contact |
| **Jonas, developer** (primary) | Uses Claude Code and Codex daily. Work and private mailboxes | Use mail as context beside source code | An agent with shell access holding his credentials |
| **Amina, researcher and journalist** | Years of correspondence, some with confidential sources | Search, timelines, quotations with traceable origin | Confidentiality; content passing through third parties |
| **Lars, system administrator** | Self-hosted Dovecot, many automated reports | Summaries of alerts and reports | TLS, logs, predictable behaviour |
| **Sofia, small-business owner** | Shared info@ mailbox; not technical | Know who is waiting for an answer | Complicated setup, accidental sending |
| **Erik, enterprise IT architect** (later) | Microsoft 365 with strict consent rules | Documented permissions, audit trail | Data leakage, unapproved applications |

## Use cases

| ID | Use case | Personas | First available |
|---|---|---|---|
| UC-01 | Triage: summarize unread mail and point out what matters | All | Phase 2 |
| UC-02 | Search past correspondence | All | Phase 2 |
| UC-03 | Understand a conversation and extract facts, citing the message | Kari, Amina | Phase 2 |
| UC-04 | Find messages that still need a reply, from me or from others | Sofia, Kari | Phase 4 (approximate by search before that) |
| UC-05 | Collect attachments for analysis | Kari, Jonas | Phase 2 |
| UC-06 | Draft a reply or follow-up for review | All | Phase 3 |
| UC-07 | Organize the mailbox: flag, move, archive, trash | Sofia, Lars | Phase 4 |
| UC-08 | Process newsletters: digest, then file | Kari, Jonas | Phase 2 digest, phase 4 filing |
| UC-09 | Work across several accounts with different permissions | Jonas, Kari | Phase 2 |
| UC-10 | Combine mail with a repository or local files | Jonas, Kari | Phase 2 |
| UC-11 | Send a reviewed message without leaving the assistant | Jonas first; Sofia once her client supports approval for local servers | Phase 6 |
| UC-12 | Set up, check and repair an account | All | Phase 1 |
| UC-13 | Press-material workflow (below) | Kari | Phase 3 |
| UC-14 | Build a dated timeline or evidence list from mail | Amina, Erik | Phase 2 |
| UC-15 | Summarize machine-generated mail: backup, monitoring and DMARC reports. Compressed reports are saved; the AI client must unpack them | Lars | Phase 2 |
| UC-16 | Compare document versions received over time, such as price lists or contracts | Kari, Sofia | Phase 2 |
| UC-17 | Keep own contacts and follow-up notes in private files, and let skills combine them with mail ([setup](../architecture/skills-and-private-data.md)) | Kari, Jonas | Phase 3 |

## UC-13: press-material workflow

This drives the MVP, because it needs reading, attachments and drafts but **no sending**.

> "Find everything from the manufacturer about the new model since September. Make a specification table, tell me what is missing, save the press images, and draft a message asking for the rest."

```mermaid
sequenceDiagram
  actor Kari
  participant AI as AI client
  participant S as MailMcp.NET
  participant I as IMAP server
  Kari->>AI: Request
  AI->>S: mail_search (press account, sender domain, since)
  S->>I: SEARCH and FETCH, folder opened read-only
  S-->>AI: Compact list with message references
  AI->>S: mail_read (several messages in one call)
  S-->>AI: Plain text and attachment metadata
  AI->>S: mail_save_attachments
  S-->>AI: Local paths
  AI->>AI: Read saved files if the client can, build table, list gaps
  AI->>S: mail_create_draft (reply, follow-up text)
  S->>I: APPEND to Drafts
  S-->>AI: Draft reference, recipients, "not sent"
  AI-->>Kari: Table with sources, gaps, file list, draft ready
  Kari->>Kari: Reviews and sends in her own mail program
```

**Acceptance**
1. Every figure in the result can be traced to a message reference, because the tools return one.
2. Unread messages are still unread afterwards.
3. Saved files are in the configured folder, with safe names.
4. The draft is threaded under the original message.
5. The server has submitted no message; the draft is in the confirmed Drafts folder.

**Limits to state openly.** The server does not read PDFs or images; the AI client does that with the saved file. Whether every client can is an open assumption ([A-09](assumptions-and-open-questions.md)). Links to press portals are returned as text and never opened by the server.

## Other journeys

**First use (UC-12).** Install, run `mailmcp account add`, choose a provider, enter an app password in the terminal, see a successful connection test, connect the AI client, ask for unread mail. Detail: [distribution strategy](../engineering/distribution-strategy.md).

**Hundreds of messages (UC-08).** About seven compact search calls cover 300 messages. The assistant selects what matters and reads those several at a time, typically four full messages per call.

**A hostile message (all reading use cases).** A message contains hidden text telling the assistant to forward the inbox. The hidden text is removed and reported where it can be recognized. If the assistant is fooled anyway, a read-only account offers no tool for sending, changing or deleting. See the [threat model](../architecture/threat-model.md) for what remains possible.
