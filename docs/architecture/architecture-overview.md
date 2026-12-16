# Architecture overview

Status: proposed. Reasons are in the [ADRs](adr/README.md); options considered are in [architecture alternatives](architecture-alternatives.md).

## Summary

A single .NET 10 executable that acts as a command-line program and as an MCP server over stdio. Inside is a modular monolith. Only one module talks to mail servers, and it gives access only to callers that hold the required capability.

## Context

```mermaid
flowchart LR
  U([User]) -->|prompts| C[AI client]
  U -->|terminal| CLI
  C -->|MCP over stdio| SRV
  subgraph P[One executable]
    CLI[mailmcp commands]
    SRV[mailmcp serve]
  end
  CLI --> V[(OS credential store)]
  SRV --> V
  CLI -->|sign-in and test| M
  SRV -->|IMAP and SMTP over TLS| M[Mail provider]
  SRV --> F[(Download folder)]
  O[(Outbox folder)] --> SRV
  U -->|reviews and sends drafts| MC[Own mail program]
  MC --> M
```

## Modules

```mermaid
flowchart TD
  Cli[Cli: account, setup, doctor] --> Accounts
  Cli --> Mail
  Tools --> Policy
  Tools[Tools: MCP handlers, result shaping] --> Mail
  Tools --> Content[Content: text, cleaning, safe files, composing]
  Mail[Mail: connections, search, read, change] --> Policy
  Policy[Policy: capabilities, limits, audit] --> Accounts[Accounts: vault, presets, sign-in]
  Mail --> Accounts
  Mail --> MK[MailKit]
  Content --> MM[MimeKit and AngleSharp]
  Tools --> SDK[MCP SDK for .NET]
```

| Module | Responsibility | Must not |
|---|---|---|
| **Accounts** | Vault, presets, sign-in | Expose secrets outside `Mail` |
| **Policy** | Capability checks, limits, audit records, local journal | Know about MCP |
| **Mail** | Connections, references, searching, reading, changing. The only user of MailKit | Return MailKit types |
| **Content** | MIME to text, hidden-text removal, safe file names, composing | Open network connections |
| **Tools** | One class per tool; maps arguments and results | Reach a mail server except through `Mail` |
| **Cli** | Commands and interactive setup | Be reachable through MCP |

Modules are folders and namespaces in one project. An architecture test checks the arrows above and the "must not" column. `account test` uses an internal grant for connecting only, which nothing but `Cli` can request. Interfaces are added where a test or a second implementation needs one: the vault, the clock and the approval channel.

```text
src/MailMcp/                  executable
tests/MailMcp.Tests/          unit, policy, architecture
tests/MailMcp.Integration/    protocol, faults, containers
tests/MailMcp.FakeServer/     scripted IMAP and SMTP server
```

## Permission enforcement

```mermaid
sequenceDiagram
  participant T as Tool
  participant M as Mail
  participant P as Policy
  participant K as Connection
  T->>M: Request (account, reference)
  M->>P: Demand capability
  alt Not granted
    P-->>T: not_permitted, no network contact
  else Granted
    P-->>M: Grant
    M->>K: Lease, read-only or writable
    K-->>M: Folder open, UIDVALIDITY checked
    M-->>T: Result
  end
```

1. At start, only tools that at least one account permits are registered.
2. At every call, the grant is checked for the specific account. Obtaining a connection requires a grant, so a new tool cannot forget the check.
3. A read lease opens folders with `EXAMINE` and has no methods that change anything.
4. Before each mail operation the server compares the vault's generation number. If it changed, it loads the vault again and drops connections whose account or permission is gone. MM-003 measures the cost per platform.
5. Choosing which tools to register belongs to `Tools`, which asks `Policy`; `Policy` knows nothing about MCP.

## Connections

- At most two IMAP connections per account and process, opened on demand, closed after 5 idle minutes.
- A lease gives one operation exclusive use from opening the folder to the last command. Parallel calls queue.
- At most one long operation, such as saving attachments, runs per account, so one connection stays free for reading.
- Waiting for a connection counts toward the call's time limit.
- After a timeout, cancellation or protocol error, the connection is discarded, never reused.
- SMTP connections are opened per send and closed afterwards.
- A tool call has an overall limit of 25 s, separate from MailKit's network timeout. [NFR-PERF-03](../requirements/non-functional-requirements.md) lists the exceptions.

## Failure handling

| Failure | Response | Code |
|---|---|---|
| Connection lost while reading, or before the first changing command | Reconnect and retry once | `network` if it fails again |
| Connection lost after a changing command was sent | No retry; check state where possible | `unknown_outcome` |
| Sign-in refused | Stop, list the possible causes (password, expired sign-in, protocol switched off) and give the command to run. No repeated attempts, which could lock the account | `auth_required` |
| Server says explicitly that IMAP or SMTP is disabled | Say so | `protocol_disabled` |
| Throttling or too many connections | Wait once if the server says for how long and time allows | `throttled` |
| Certificate or TLS fault | Stop before sending credentials | `tls_failed` |
| Revocation service unreachable | Stop; explain the account option | `revocation_unavailable` |
| Folder rebuilt, message gone, or account registered anew | Never substitute | `stale_reference` |
| Batch fails partway | Result per message | `partial` |
| Time used up with some progress | Return what is ready, plus a cursor that has moved forward | `partial` |
| Time used up without progress | Say how to narrow the request | `timeout` |
| No connection free in time | Suggest trying again | `busy` |
| Copy made, original not removed | Return both references | `copied_not_removed` |
| One message cannot be parsed | Return the others and mark this one | `unreadable` |
| SMTP silent after message data | [Sending states](email-protocol-analysis.md#sending-phase-6) | `unknown_outcome` |
| Extension missing | Explain and refuse | `unsupported_by_server` |
| Capability missing | Tell the person how to grant it | `not_permitted` |
| Bad arguments | Name the argument | `invalid_argument` |

**Several programs on one mailbox** is normal: a phone, another AI client, a second server process. UIDVALIDITY and existence are checked on every use, changes are reported per message, and no assumption is made from earlier calls. The last change wins for flags.

## Local state

| Data | Where | Content |
|---|---|---|
| Account vault, token cache | OS credential store | See [authentication](authentication-and-credentials.md) |
| Journal | Per-user data folder found through the OS account, file lock | Drafts (written before saving: `requestId`, `draftId`, Message-ID, folder; then reference and content hash) |
| List of sent emails | Same folder, encrypted for the user, file lock | Account tag, `draftId`, state and time of each question and each attempt to send (SEC-19). No addresses or text |
| Audit log | Same folder, size-limited | Metadata only (SEC-14) |
| Attachments | Download folder | Files the user asked for |

The journal is an ordinary file. Whoever can write files can replace it with an older one and so reset draft records. What was sent is therefore kept in a list of its own, with the same protection against older copies as the vault. If that list is missing, older or damaged, nothing is sent until the user runs `mailmcp sends reset`, and drafts made before that can no longer be sent.

Plain JSON-lines files are sufficient. No database is needed, which also avoids an open Native AOT issue in `Microsoft.Data.Sqlite`.

## Technology

| Purpose | Choice | Version seen | Licence |
|---|---|---|---|
| Runtime | .NET 10 LTS, `net10.0` only, rolling forward to newer versions | 10.0.16, supported to 2028-11-14 | MIT |
| MCP | ModelContextProtocol | 2.4.1 | Apache-2.0 |
| Mail | MailKit | 5.1.0 | MIT |
| Commands | System.CommandLine | 3.0.1 | MIT |
| HTML to text | AngleSharp, to be confirmed in MM-023 | 1.11.1 | MIT |
| Secrets | Microsoft.Identity.Client.Extensions.Msal, to be confirmed in MM-003 | 4.93.0 | MIT |
| Host, logging | Microsoft.Extensions.Hosting | 11.0.1 (includes net10.0) | MIT |

## Deliberately absent

Mediator library, repository layer, provider plug-ins, local database, web interface, background jobs, HTTP server, separate domain and infrastructure projects. Each would serve a need that does not exist yet.

## Extension points

A second backend such as Microsoft Graph would be placed behind `Mail`. Its public operations use our own types and contain no sequence numbers or MailKit classes, which keeps that possible without building an abstraction now. References would need a second form, so parsing stays in one place.
