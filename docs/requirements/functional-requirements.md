# Functional requirements

## How to read this

- **Priority.** **Must**: v0.1 does not ship without it. **Should**: planned for a release before 1.0. **Could**: only if users ask. **Won't**: not before 1.0.
- "Should" concerns timing, not quality. When a later feature ships, its acceptance criteria and the linked security requirements are mandatory.
- **Phase** refers to the [roadmap](../planning/product-roadmap.md). Use cases (`UC`) are in [personas and use cases](../discovery/personas-and-use-cases.md).
- Tool behaviour is specified in the [tool catalog](../architecture/mcp-tool-catalog.md).

## Account management

| ID | Requirement | Priority | Phase | Use cases | Acceptance criteria |
|---|---|---|---|---|---|
| FR-ACC-01 | Several accounts, each with a unique alias | Must | 1 | UC-09 | 10 accounts at different hosts work in one process; an alias matches `[a-z0-9-]{1,32}`; duplicates are refused |
| FR-ACC-02 | Guided account creation from the command line | Must | 1 | UC-12 | A new account is created without editing any file; the password is not echoed, not accepted as a command argument and not left in shell history |
| FR-ACC-03 | Provider presets | Must | 1 | UC-12 | Fastmail, iCloud, Yahoo, Zoho, Proton Bridge and "other" are offered. A preset sets host, port, TLS mode and user-name form (iCloud uses the part before `@`), asks for what varies (Zoho region and plan, Bridge port) and links to the provider's app-password page. Presets are labelled *documented* until demonstrated |
| FR-ACC-04 | Connection test | Must | 1 | UC-12 | `account test` reports DNS, TLS, sign-in, capabilities and folder roles as separate steps, and names the first that failed |
| FR-ACC-05 | Capabilities per account | Must | 1 | UC-09, UC-12 | Each account holds its own set of `read`, `download`, `draft`, `organize`, `trash`, `send`; a new account has `read` only |
| FR-ACC-06 | The assistant can list accounts | Must | 1 | UC-09 | `mail_list_accounts` returns alias, address, capabilities, the command that grants missing ones, and the status seen by this process (`unknown` until first use). It returns no secret, host or user name |
| FR-ACC-07 | Change and remove accounts | Must | 1 | UC-12 | Removal deletes the stored credential and is verified by reading the store back; every save is read back and compared; two commands run at once cannot undo each other's change; removing an account or a permission takes effect in running servers before their next mail operation, and their open connections for that account are closed; a changing command already sent is completed and reported. An added permission may need a restart, and the command says so. Tested with two running servers |
| FR-ACC-08 | Account may be omitted when unambiguous | Should | 2 | UC-09 | With one account, `account` is optional. With several, search must name the accounts and otherwise returns `invalid_argument` with the list, because search terms are sent to every provider searched; every other tool identifies the account explicitly or through the reference |
| FR-ACC-09 | OAuth sign-in for Outlook.com | Should | 5 | UC-12 | Sign-in through the system browser completes; the server then runs unattended and renews tokens |
| FR-ACC-10 | OAuth for Microsoft 365 | Should | 5 | UC-12 | Works with a tenant-approved client or a client ID supplied by the user; a consent block produces instructions for the administrator |
| FR-ACC-11 | OAuth for Gmail with the user's own client | Could | 5 | UC-12 | Blocked until Q-01 is answered; then works with a user-supplied client |
| FR-ACC-12 | Connection problems are distinguishable | Must | 2 | UC-12 | Failed sign-in, TLS failure, throttling and network failure return different error codes with a next step. A disabled protocol or expired sign-in is named only when the server says so explicitly; otherwise the result is `auth_required` with the possible causes. Tested with several causes that give the same server reply |
| FR-ACC-14 | Pin a certificate for a server without a publicly trusted one | Must | 1 | UC-12 | Needed for Proton Bridge and some own servers. Follows the pinning rules in SEC-07; setup never offers "trust anyway" for a remote host |
| FR-ACC-13 | Credentials for machines without a desktop session | Could | 7 | UC-12 | A mounted secret file is accepted only when configured by the user and unreadable by other users |

## Email discovery and reading

| ID | Requirement | Priority | Phase | Use cases | Acceptance criteria |
|---|---|---|---|---|---|
| FR-READ-01 | List folders with their roles | Must | 2 | UC-01, UC-02 | Returns path and role (inbox, sent, drafts, archive, trash, junk, all); roles come from SPECIAL-USE, then user setting, then a guess marked as such. `account add` asks the user to confirm guesses |
| FR-READ-02 | Folder counts | Should | 2 | UC-01 | Total and unread counts on request, without opening each folder where the server supports it |
| FR-READ-03 | Search by criteria | Must | 2 | UC-01, UC-02, UC-13 | Filters: text, subject, from, to, date range, unread, flagged, has attachment; each one is covered by integration tests. Messages already marked as deleted are left out |
| FR-READ-04 | Search across folders and accounts | Must | 2 | UC-02, UC-09 | One call covers up to 10 folders and every account named in it; failure in one is reported beside results from the others |
| FR-READ-05 | Paging | Must | 2 | UC-02, UC-08 | Walking all pages of an unchanged mailbox returns every match exactly once; new mail during paging causes no duplicates |
| FR-READ-06 | Compact results | Must | 2 | UC-01, UC-08 | Default result holds reference, date, sender, subject, flags and attachment count, without body; a snippet is optional |
| FR-READ-07 | Read message text | Must | 2 | UC-03 | Plain text is returned, converted from HTML when needed; a corpus covering UTF-8, ISO-8859-1, Windows-1252, ISO-2022-JP, GB18030 and KOI8-R decodes correctly |
| FR-READ-08 | Read several messages in one call | Must | 2 | UC-03, UC-08, UC-13 | Up to 10 references per call, as many as fit the size limit are returned and the rest listed; one failed message does not fail the others |
| FR-READ-09 | Long messages in parts | Must | 2 | UC-03 | Truncation is always stated with the next offset. The total length is given only when the whole text was processed; a text above the processing limit says so. Parts join without loss up to that limit, also for multi-byte and stateful character sets and for HTML elements that cross a fetch boundary; at least part of the first message is always returned |
| FR-READ-10 | Reading changes nothing | Must | 2 | UC-01, UC-13 | After every read tool has run, flags on the server are identical to before |
| FR-READ-11 | Read a conversation | Must | 2 | UC-03 | Finds replies from message headers in the message's folder, Inbox, Sent and Archive; reports which folders were searched and whether a limit was reached; never claims to be complete; never groups by subject alone |
| FR-READ-12 | Selected headers | Should | 2 | UC-15 | Message-ID, In-Reply-To, References, List-Unsubscribe and Reply-To on request |
| FR-READ-13 | Count without listing | Should | 2 | UC-01, UC-08 | A search with `limit: 0` returns only the number of matches, marked as an estimate when the server's day-based dates make it inexact |
| FR-READ-14 | Find messages waiting for a reply | Should | 4 | UC-04 | Two directions, waiting for me and waiting for others; excludes bulk mail; on a test mailbox labelled by the owner, at least 90% precision and 80% recall |
| FR-READ-15 | Trust signals | Should | 2 | UC-03 | Reports removed hidden text, removed invisible characters and differing Reply-To. No sender-authentication verdict in v0.1: a sender can write the same header, and a message added over IMAP may never have passed the provider's check |
| FR-READ-16 | Outdated references are detected | Must | 2 | UC-02 | When UIDVALIDITY changed, the message is gone, or the account was removed and its alias reused, the call fails with `stale_reference` and never returns another message. Tested with one alias used for two mailboxes that have identical UIDs |
| FR-READ-18 | Find a message by its `Message-ID` | Must | 2 | UC-04, UC-17 | An exact `Message-ID`, with or without angle brackets, finds the message after it was moved to another searched folder. Every match is returned, since senders can repeat an identifier; partial matches are left out; no match gives an empty result that names the folders searched |
| FR-READ-17 | Limited folder view is visible | Must | 2 | UC-02 | When a provider shows only part of a folder, such as Yahoo's default of 1,000 messages, results carry the warning `folder_view_limited` |

## Attachments

| ID | Requirement | Priority | Phase | Use cases | Acceptance criteria |
|---|---|---|---|---|---|
| FR-ATT-01 | Attachment details without download | Must | 2 | UC-05 | Name, type, size and part number come from message structure; no attachment bytes are fetched |
| FR-ATT-02 | Save one or several attachments | Must | 2 | UC-05, UC-13, UC-15 | Saves selected or all attachments of up to 10 messages; returns path, size and SHA-256 for each. When time runs out, returns finished files and a list of the rest. Repeating the call reuses identical files |
| FR-ATT-03 | Safe location and names | Must | 2 | UC-05, UC-13 | Files are only created inside the account's download folder; existing files are never replaced (see SEC-11) |
| FR-ATT-04 | Size and type limits | Must | 2 | UC-05 | Defaults: 25 MB per file, 100 MB per call; executable and script types are refused unless the user allowed them in account settings |
| FR-ATT-05 | Embedded images are marked | Should | 2 | UC-05 | Inline parts are listed separately and left out of "all attachments" unless requested |
| FR-ATT-06 | Return attachment content through MCP | Won't | - | UC-05 | Binary content consumes context. This relies on clients being able to read the saved files (A-09); if MM-005 disproves that for a target client, reopen this requirement |
| FR-ATT-07 | Attach files to drafts | Should | 3 | UC-06 | Only files inside the configured outbox folder can be attached |

## Composition

| ID | Requirement | Priority | Phase | Use cases | Acceptance criteria |
|---|---|---|---|---|---|
| FR-COMP-01 | Create a draft | Must | 3 | UC-06, UC-13 | Draft appears in the provider's Drafts folder, which the server identified or the user confirmed, and can be edited and sent in an ordinary mail program |
| FR-COMP-14 | Repeating a draft request is safe | Must | 3 | UC-06, UC-13 | The assistant supplies a `requestId`, recorded before saving. Repeating the call with the same content returns the recorded outcome and adds no second draft, also when the first answer was lost; the same `requestId` with other content is refused |
| FR-COMP-02 | Reply and reply-all drafts | Must | 3 | UC-06, UC-13 | In-Reply-To and References follow RFC 5322; the draft shows in the right conversation in two mail programs; no Bcc field is offered; Reply-To differing from From is reported |
| FR-COMP-03 | Forward drafts | Should | 3 | UC-06 | Original text and, when requested, original attachments are included |
| FR-COMP-04 | Replace a draft | Should | 4 | UC-06 | Only a draft created by this server and unchanged since can be replaced ([definition](../architecture/email-protocol-analysis.md#drafts)); the old version goes to Trash |
| FR-COMP-05 | Sender identities | Must | 3 | UC-06 | From must be an address listed for the account; anything else is refused |
| FR-COMP-06 | HTML composition | Could | - | UC-06 | To be defined if demand appears |
| FR-COMP-07 | Send an existing draft | Should | 6 | UC-11 | Only a draft created by this server and unchanged since can be sent; no tool sends text directly |
| FR-COMP-13 | Bcc | Could | 6 | UC-11 | Left out at first, because a hidden recipient added by a misled assistant is easy to overlook |
| FR-COMP-08 | Approval for every send | Should | 6 | UC-11 | Without an accepted approval nothing is sent and the draft remains (SEC-18) |
| FR-COMP-09 | Honest send result | Should | 6 | UC-11 | Result is `accepted`, `not_sent` or `unknown`; a connection dropped after the message data gives `unknown` and no retry |
| FR-COMP-10 | No duplicate sends | Should | 6 | UC-11 | A draft is never submitted again after `accepted` or `unknown`, also across processes and restarts. After `not_sent`, a new attempt needs a new approval |
| FR-COMP-11 | Sent copy handled per provider | Should | 6 | UC-11 | The user chooses whether the program saves a copy, and the answer says only what the program did itself; failure to save the copy is reported separately from the send result |
| FR-COMP-12 | Scheduled or bulk sending | Won't | - | - | Outside the product's purpose |

## Organization

| ID | Requirement | Priority | Phase | Use cases | Acceptance criteria |
|---|---|---|---|---|---|
| FR-ORG-01 | Set read and flagged state | Should | 4 | UC-07 | Idempotent; other flags are untouched |
| FR-ORG-02 | Move and archive | Should | 4 | UC-07, UC-08 | Returns the new reference when the server supplies it; a move that stops halfway is reported with both references; refused when the server lacks UIDPLUS |
| FR-ORG-03 | Create folder | Should | 4 | UC-07 | Works with the server's own separator and non-ASCII names; an existing folder is reported as such |
| FR-ORG-04 | Move to Trash | Should | 4 | UC-07 | Needs its own capability; on an account without a known Trash folder the call is refused |
| FR-ORG-05 | Batches with individual results | Should | 4 | UC-07, UC-08 | Up to 50 messages per call; each gets `done`, `failed`, `copied_not_removed` or `unknown` |
| FR-ORG-06 | Support for undoing | Should | 4 | UC-07 | The result contains what is needed to reverse the change: previous flags, previous folder, new reference |
| FR-ORG-07 | Copy messages and edit Gmail labels | Could | - | UC-07 | To be defined if demand appears |
| FR-ORG-08 | Permanently delete messages; rename or delete folders | Won't | - | - | No tool exists for it (SEC-16) |

## Command line and client setup

| ID | Requirement | Priority | Phase | Use cases | Acceptance criteria |
|---|---|---|---|---|---|
| FR-CLI-01 | One executable for server and administration | Must | 1 | UC-12 | `mailmcp serve` starts the MCP server; all other commands work without it running |
| FR-CLI-02 | Client setup help | Must | 2 | UC-12 | `mailmcp setup <client>` prints the exact command or configuration for Claude Code, Claude Desktop, Codex and VS Code; it changes files only with `--write`, after showing the change and making a backup |
| FR-CLI-03 | Diagnosis | Must | 3 | UC-12 | `mailmcp doctor` checks runtime, credential store, accounts and folders; its output can be pasted in a public issue without exposing addresses or secrets |

## Advanced functionality

The evaluation is in [architecture alternatives](../architecture/architecture-alternatives.md).

| ID | Requirement | Priority | Phase | Use cases | Reason |
|---|---|---|---|---|---|
| FR-ADV-01 | Local index and full-text search | Won't | - | UC-02 | Creates a second copy of private mail and synchronization work; first measure whether server search is inadequate |
| FR-ADV-02 | Semantic search | Won't | - | UC-02 | Depends on FR-ADV-01 and an embedding model |
| FR-ADV-03 | Background synchronization, IDLE, change notices | Won't | - | UC-01 | An stdio server lives only as long as its client |
| FR-ADV-04 | Classification and deduplication | Won't | - | UC-08 | The AI client does this with compact results |
| FR-ADV-05 | Automatic processing of incoming mail | Won't | - | - | Lets a stranger start an agent (SEC-20) |
| FR-ADV-06 | HTTP transport and remote hosting | Won't | - | - | Different threat model ([ADR-0001](../architecture/adr/0001-local-stdio-imap-server.md)) |
| FR-ADV-07 | Microsoft Graph backend | Could | - | UC-12 | Useful where IMAP is disabled or enforced read-only is required |
| FR-ADV-08 | Gmail API or JMAP backend | Won't | - | - | Gmail: policy question. JMAP: few providers |
