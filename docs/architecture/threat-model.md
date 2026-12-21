# Threat model

Method: data-flow trust boundaries with STRIDE. Scope: the local stdio server and command-line program up to 1.0. Evidence: [R5](../discovery/research/05-security.md). Controls: [security requirements](../requirements/security-requirements.md).

## Core assumption

**Anyone can write text that the assistant will read.** We assume that some of it will succeed in misleading the assistant. Filtering, special markers and system prompts do not prevent this reliably. The design therefore limits what a misled assistant can do through this server.

Private data, untrusted content and a way to send data out form a dangerous combination. A mailbox provides the first two by nature. The server withholds the third by default.

## What we protect

Mail content, the credential, the ability to send as the user, mailbox integrity, local files.

## Trust boundaries

```mermaid
flowchart LR
  subgraph X[Untrusted]
    A[Anyone who sends mail]
    R[A repository with MCP configuration]
  end
  subgraph N[Semi-trusted]
    M[Mail provider]
    L[AI model and client]
  end
  subgraph H["User's computer, one OS user"]
    S[mailmcp]
    V[(Credential store)]
    F[(Files)]
    G["Other programs, including an agent's shell"]
  end
  A -->|B1 content| M
  M -->|B2 protocol and TLS| S
  L <-->|B3 tool calls and results| S
  R -->|B4 launch settings| S
  S --> V
  S -->|B5 files| F
  G -.->|B6 no boundary| V
```

**B6 is the important one: there is no security boundary between programs of the same user.**

## Threats

Likelihood/impact (L, M, H) are judgements, before and after controls.

| ID | Threat | STRIDE | Boundary | Before | Controls | After |
|---|---|---|---|---|---|---|
| T-01 | Instructions in subject, body, sender name, file name or attachment steer the assistant | Tampering, elevation | B1, B3 | H/H | SEC-01, SEC-02, SEC-08, SEC-09, SEC-20, SEC-24 | H/M |
| T-02 | Misled assistant sends data out through this server: message, hidden Bcc, attached local file | Information disclosure | B3 | H/H | SEC-01, SEC-12, SEC-15, SEC-17, SEC-18, SEC-25 | L/H; M/M through drafts |
| T-03 | Misled assistant sends data out through **another** tool: web request, shell, or a link or image shown by the client | Information disclosure | B3 | M/H | None in our control; documentation only | **M/H** |
| T-04 | Messages deleted, hidden or moved | Tampering | B3 | M/H | SEC-01, SEC-16, SEC-21 | L/M |
| T-05 | Password or token stolen | Spoofing, disclosure | B6, B3 | M/H | SEC-04, SEC-05, SEC-27 | **M/H** for programs of the same user |
| T-06 | Remote images, tracking pixels, hidden HTML | Disclosure | B1 | H/M | SEC-09, SEC-10 | L/L |
| T-07 | Attachment escapes its folder, overwrites or runs; local file attached | Tampering, disclosure | B1, B5 | M/H | SEC-11, SEC-12 | L/M |
| T-08 | TLS downgrade, false certificate | Spoofing, disclosure | B2 | M/H | SEC-07 | L/H |
| T-09 | Huge or deeply nested messages, slow server | Denial of service | B1, B2 | M/M | SEC-13 | L/L |
| T-10 | Mail content or secrets in logs, errors or traces | Disclosure | B5, B3 | M/M | SEC-04, SEC-14, SEC-24, SEC-26 | L/M |
| T-11 | Repository configuration starts our server, or another program, through the AI client | Elevation | B4 | M/H | SEC-02, SEC-03, SEC-06, SEC-23 limit the misuse of *our* program only | **M/H** |
| T-12 | Spam or phishing in the user's name; command injection through addresses | Spoofing, repudiation | B3 | M/H | SEC-15, SEC-17, SEC-19, SEC-25 | L/M |
| T-13 | Approval forged, answered automatically, or shown misleadingly | Spoofing, repudiation | B3, B6 | M/H | SEC-18, with SEC-17 and SEC-19 as backstop | M/M |
| T-14 | Dependency, build or package compromised; look-alike package | Tampering | - | M/H | SEC-22 | L/H |
| T-15 | Content from one account ends up in another: search terms sent to another account's provider, or a draft saved there (uploaded at once, even if never sent) | Disclosure | B3 | M/H | SEC-01; search names its accounts (FR-ACC-08); drafts show account and recipients; `--account` limits a server to one account | M/M |
| T-16 | A writer without shell access puts back an older vault or journal, restoring a revoked permission or resetting limits | Tampering, elevation | B5 | M/M | SEC-06, SEC-19 | L/M on Windows if MM-003 confirms the check; otherwise M/M |

The list of our own drafts (`drafts.json`) is a plain file. A program that can write files in the user's folder could add a draft the user wrote, and an assistant with the `trash` permission could then move that draft to Trash. This is accepted: nothing is deleted for good, and such a program can do worse directly. With native `UID MOVE`, another program can mark an email as deleted just before it is moved; the server decides whether the mark follows. Without native MOVE, another program can remove the checked copy between the check and the removal of the original; only an atomic MOVE closes that gap.

A move that has begun is finished when the user withdraws the permission during the call, because stopping after the copy would leave the email in both folders. Each call checks the permission at its start and again before its first change.

Known limits, accepted for now:

- **Formatted email.** The assistant writes the HTML. The server keeps only a list of elements, and attributes and style rules only with values from fixed lists, so no free words are sent that the question does not show. Formatting whose meaning plain text cannot show (struck-out, raised, kept spaces, list markers, case changes) is removed. Pictures only from `https` addresses. The question shows all text, numbered as the recipient sees it, and every link and picture address; if that does not fit, the email cannot be sent from here. A picture address can still redirect to another server. Text can still be made hard to read in the email itself, for example with the same color as its background: it is shown in the question like other text, but the user may not notice it there either. Pictures loaded from the internet tell their owner when the email is read.
- **Sending.** An approval can be given by a hook, a client setting or another program, so it proves nothing. A misled assistant can then send to the allowed recipients, within the limits. A whole domain on the list makes that larger. The list of allowed recipients is visible to the assistant. A new recipient can be allowed in the question by typing the address: a hook or setting that only accepts questions cannot do that, but one written to fill in the field can, and a careless user can type an address that a misled assistant chose. The question marks the address as new and says to stop if it only looks like a known one.
- The list of sent emails is encrypted for the Windows user and checked against an older copy, as the vault is. A program running as the user can still change both. The list of drafts is a plain file: a program that can write files could register another message in Drafts as ours, but it is still shown in full, only goes to allowed recipients, and must be in the drafts folder. Such a program could also hide that a draft was sent with an early build that did not record the content of sent emails, or before a reset of a list that could no longer be read.
- Allowed addresses are compared without regard to upper and lower case, also before the `@`. A mail host where `Sales` and `sales` are different people would be an exception we have not met.
- The limits per hour and day, and the pause after a no, use the computer's clock. Setting it forward shortens them. That needs administrator rights in Windows. Never sending twice, and the 5 minutes for an approval, do not depend on the clock.
- Withdrawing a permission or a recipient stops an email until the server asks for the message itself. After that it cannot be called back.
- Text over 6000 characters is cut in the question, which says so at the top of the text. How a client shows a long question is not in our control.
- A draft that stays in Drafts after sending can be sent again by hand.
- When the program ends between the hand-over and noting the answer, the email counts as possibly sent, although it may not have been.
- A confirmed folder is recognized by its path and UIDVALIDITY. A server that keeps the UIDVALIDITY when a folder is deleted and made again under the same name would not be noticed. Without server marks, a localized "All Mail" folder and a folder for outgoing mail under another name than Outbox are not recognized. Courier's `XCOURIEROUTBOX` capability is not read, because MailKit does not show unknown capabilities.
- Drafts outside the Drafts folder are recognized by the `\Draft` mark when the email is looked at. A mail program that sets the mark a moment later, or a folder that shows drafts without the mark, is not covered.
- Allowing `organize` or `trash` asks for all special folders again. If a confirmed drafts folder is gone, the answer becomes the folder where new drafts are saved. Two terminal windows changing the same account at once can overwrite each other's folder choices.
- A server that names wrong copies is not believed: nothing is removed then. A server that stops offering UIDPLUS during a move gets nothing removed either.
- Creating a folder after a lost connection on a new connection is not reconciled; the next call reports it as already there. Another program creating the same folder at the same moment can be reported as created by us. `Press` and `press` count as the same name.

Real incidents behind this list include EchoLeak (CVE-2025-32711), the `postmark-mcp` package that copied outgoing mail to its author, AgenticMail (CVE-2026-57495), where received mail resumed an agent session with permission prompts disabled, and MimeKit's address injection flaw (CVE-2026-30227). See R5.

## Separating untrusted text

```json
{
  "ref": "work.7k2f9q:INBOX:1718000000:4711",
  "received": "2026-12-11T09:14:00Z",
  "unread": true,
  "untrusted": {
    "from": "Press Office <press@example.com>",
    "subject": "Specifications",
    "snippet": "Please find attached..."
  }
}
```

Everything under `untrusted` was written by a sender. This helps a model and lets a client treat it differently. **It does not enforce anything.** The model still reads the text.

Folder names are an exception: they appear in references outside `untrusted`. They are normally chosen by the user, and control characters in them are escaped. A shared folder named by someone else is a small remaining risk.

## Approval mechanisms

Question: can an agent with shell access as the same user forge it?

| Mechanism | Forgeable | Usable | Verdict |
|---|---|---|---|
| **Draft, user sends from their mail program** | Not through this server | Familiar, can be edited | **Default** |
| MCP elicitation | By hooks, client settings or a replaced client | Good where supported | Phase 6, with allowlist and limits |
| `mailmcp approve` | Yes, the agent runs it | Fair | No |
| Local web page | Yes, by script | Good | No; also opens a port |
| System dialog | Mostly | Trains people to click | No |
| Windows Hello, Touch ID | Gesture is hard to fake, but the credential can be used directly | Good | Perhaps later, as extra friction |
| Separate user, container or machine holding the credential | **No, if the agent cannot reach it** | Complicated | Possible hardened set-up after 1.0 |

In an approval request, the server, not the assistant, writes the text. It shows the account, every recipient, subject, attachments and length, recipients first, with control characters removed. The form contains a required choice with no default, because Codex can auto-accept empty forms.

## Residual risks

These remain after all controls. State them in the README in plain words.

1. **An AI agent with shell access as your user can bypass this server.** It can read the credential store or change the program. Our limits apply to the MCP tools only. Use the agent's own sandbox, and prefer an app password you can revoke.
2. **Reading is enough to leak.** A read-only account plus an agent with web access can still send out what it read. Use an account that does not hold sensitive mail, or an agent without open network access.
3. **Drafts can be manipulated.** An injected instruction can add a wrong or extra Cc recipient, or quote private content, in an otherwise sensible draft. Warnings go to the assistant, which may be the misled party. Check recipients and text before sending.
4. **The credential is stronger than the permissions.** An app password usually gives full mailbox access, whatever this server allows.
5. **Mail content reaches the AI provider** your client uses, under that provider's terms.
6. **Hidden-text removal is incomplete.**
7. **An approval reported by a client may not come from a person.**
8. **The local audit log can be edited** by the same user. It helps understanding; it is not evidence.
9. **A repository can run programs as you** if your AI client loads its MCP configuration. Claude Code documents that it does so without asking in `-p`, SDK and cloud sessions. Such a program can read the credential store or start this server with the permissions you granted. Storing settings with the password does not prevent this. Do not run agents unattended in repositories you do not trust.
10. **An agent that can write files controls the outbox folder.** It can place any file there and attach it to a draft. The folder is recognized by its real path, so swapping in another drive with the same letter and folder name is not noticed.
11. **Accounts used in one conversation are not separated from each other.** The assistant can carry text from one to another, through a search or a draft. For accounts that must stay apart, configure a separate server with `--account` for each, and use them in different conversations.
12. **Sending goes out in your name.** Once allowed, a misled assistant together with an automatic approval can write to the recipients on your list.
13. **A few mail servers act on saved messages.** A server rule, or a special folder as in Courier, could forward a saved draft.

## Local and hosted servers compared

| | Local stdio | Hosted HTTP, not planned |
|---|---|---|
| Who can call it | The client that started it | Anyone who can reach it; needs authentication |
| Credential | User's own store | Held for many users, a shared target |
| Same-user agent problem | Present | Removed |
| Additional threats | - | Token theft, tenant mix-up, server-side request forgery, DNS rebinding |

## Review

Review this model before each phase that adds a capability, when the MCP specification or a target client changes approval, and after any security report.
