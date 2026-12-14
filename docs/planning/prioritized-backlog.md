# Prioritized backlog

Order within a phase is the suggested order of work. No GitHub issues have been created.

**Size:** S is up to half a day of agent work including review, M about one day, L two to three days. These are rough estimates. L items are delivered as several pull requests; the implementing agent proposes the split before coding.
**Every item is done when** its acceptance criteria hold, tests carry the requirement IDs, documents are updated and CI passes.

## Phase 1: Foundations

| ID | Work item | Size | Depends on | Requirements | Specific result |
|---|---|---|---|---|---|
| MM-014 | **Owner:** ask Adjutant whether it would accept a read permission that excludes delete and move | S | - | - | Answer, or two weeks without one, recorded as input to D-02 |
| MM-001 | **Owner:** decisions D-01 to D-06; check name for domains and trademarks | S | MM-013, MM-014 | - | Decisions recorded, repository and package name fixed |
| MM-013 | **Owner:** short conversations with 5 to 10 possible users about providers, drafts and permissions ([guide](../discovery/interview-guide.md)) | M | - | - | Findings change or confirm A-01, A-02 and A-05 before D-02 is decided |
| MM-002 | Solution, analyzers, central versions, lock files, build and test on three systems, `AGENTS.md`, document check | M | MM-001 | NFR-MAINT-01, NFR-TEST-01 | Empty program builds and is tested on three systems |
| MM-012 | Protection: separate GitHub identity for agents without rights to merge, tag or release; rulesets; code owners; CodeQL, audit, secret scanning | S | MM-002 | SEC-22 | An agent's attempt to merge or tag is refused |
| MM-003 | **Spike:** credential stores on Windows, macOS and Linux, including an upgrade, the shared `dotnet` host, interrupted and simultaneous writes, changed `HOME` and session bus, putting back an older vault, cost of checking for changes before each call | M | MM-002 | SEC-03, SEC-04, SEC-06 | Short report; ADR-0008 confirmed or changed |
| MM-005 | **Spike:** MCP SDK with four clients: both protocol generations, structured output and its size accounting, elicitation, reading saved files (A-09), start time, size, memory, oversized incoming MCP message. Set time limits explicitly; record message size, text seen by the model, and truncation separately | M | MM-002 | NFR-COMP-01, NFR-PERF-01, NFR-RES-01 | Measured values; NFR targets confirmed or changed |
| MM-006 | Scripted IMAP test server with TLS and transcript | L | MM-002 | NFR-TEST-01 | First ten fault scripts run on three systems |
| MM-004 | **Spike:** MailKit with parallel calls, cancellation, over-long values, header-field fetch, damaged search terms, MOVE without UIDPLUS, Yahoo's `UIDONLY`, peak memory for an oversized structure or header reply and whether a byte limit below MailKit can stop it | M | MM-006 | NFR-REL-01, NFR-CONC-01 | Report answering Q-04, Q-05, Q-13 and Q-14, with tests kept |
| MM-007 | Account model and vault | M | MM-003 | FR-ACC-01, SEC-04, SEC-06 | Interrupted and simultaneous writes lose nothing; failed save is noticed; file edits cannot change permissions; an older vault is refused where MM-003 found a way |
| MM-008 | Policy: capabilities, narrowing launch options | M | MM-007 | FR-ACC-05, SEC-01, SEC-03 | Grant checks independent of MCP |
| MM-009 | Connection manager: leases, TLS rules, time limits, error codes | L | MM-004, MM-006, MM-008 | SEC-07, NFR-CONC-01, NFR-REL-02, NFR-PERF-03, FR-ACC-12 | TLS, sign-in and transport fault scripts pass; a removed account stops working in two running servers |
| MM-010 | `account` commands and provider presets | M | MM-007, MM-009 | FR-ACC-02, FR-ACC-03, FR-ACC-04, FR-ACC-07, FR-ACC-14, FR-CLI-01, SEC-05, SEC-07 | Guided setup works against a test server, also with a pinned certificate |
| MM-011 | MCP host with `mail_list_accounts`, tool registration, result limits, logging | M | MM-005, MM-008 | FR-ACC-06, SEC-01, SEC-02, SEC-14, SEC-23, SEC-24, NFR-OBS-01, NFR-REL-04, NFR-PRIV-01, NFR-PERF-04, NFR-USE-03 | Claude Code lists accounts through the real process; automatic matrix test of tools and capabilities |

## Phase 2: Reading

| ID | Work item | Size | Depends on | Requirements | Specific result |
|---|---|---|---|---|---|
| MM-020 | Folders, roles, counts | M | MM-009, MM-011 | FR-READ-01, FR-READ-02, FR-READ-17 | Works with and without SPECIAL-USE; capped folder is reported |
| MM-021 | Message references | S | MM-009 | FR-READ-16 | Property tests with unusual folder names; reused alias gives `stale_reference` |
| MM-022 | Search and cursor | L | MM-020, MM-021, MM-023 | FR-READ-03, FR-READ-04, FR-READ-05, FR-READ-06, FR-READ-13, FR-READ-18, FR-ACC-08, NFR-PERF-03, NFR-PERF-04, SEC-08 | Paging tests with mail arriving meanwhile, failed folders and a search that never finishes; message found by `Message-ID` after a move, and two messages sharing one |
| MM-023 | Text extraction and cleaning | L | MM-002 | FR-READ-07, FR-READ-15, SEC-09, SEC-10, SEC-13 | Character-set and hidden-text corpus passes |
| MM-024 | `mail_read` | M | MM-021, MM-023 | FR-READ-08, FR-READ-09, FR-READ-10, FR-READ-12, FR-ATT-01, SEC-08, SEC-20 | Flags unchanged, shown by transcript; stateful character set and HTML element crossing a fetch boundary |
| MM-025 | `mail_get_thread` | M | MM-022 | FR-READ-11 | Conversation across Inbox and Sent rebuilt; limits reported |
| MM-026 | `mail_save_attachments` | M | MM-024 | FR-ATT-02, FR-ATT-03, FR-ATT-04, FR-ATT-05, SEC-08, SEC-11 | File-name corpus passes on three systems |
| MM-027 | `setup` for four clients | M | MM-011 | FR-CLI-02 | Backup and repeated use tested |
| MM-028 | GreenMail and Dovecot suites | M | MM-022, MM-024 | NFR-REL-01, SEC-16 | Includes UIDVALIDITY change and hidden capabilities |
| MM-029 | Hostile-message corpus, fuzzing, attacker client | M | MM-024, MM-026 | SEC-01, SEC-08, SEC-09, SEC-10, SEC-13, NFR-REL-01 | Attacker client cannot exceed permissions |
| MM-030 | Performance harness: scripted server for overhead, Dovecot for real search | M | MM-022, MM-024, MM-028 | NFR-PERF-02, NFR-RES-01, NFR-SCAL-01, NFR-PRIV-02 | Measured against targets with 300,000 messages, with and without text search |

## Phase 3: Drafts and first release

| ID | Work item | Size | Depends on | Requirements | Specific result |
|---|---|---|---|---|---|
| MM-040 | Composer: new, reply, reply to all, forward, address checks | L | MM-024 | FR-COMP-02, FR-COMP-03, FR-COMP-05, SEC-08, SEC-15 | Header and injection tests |
| MM-041 | Journal and audit log, safe across processes | M | MM-008 | SEC-26, NFR-CONC-02 | Multi-process and crash tests |
| MM-042 | `mail_create_draft` with outbox attachments | M | MM-040, MM-041 | FR-COMP-01, FR-COMP-14, FR-ATT-07, SEC-08, SEC-12, NFR-REL-03 | Draft opens in two mail programs; crash between saving and journal is recovered; answer lost after saving gives no second draft |
| MM-043 | `doctor`, accessible command line | M | MM-010 | FR-CLI-03, NFR-USE-02 | Output free of addresses and secrets |
| MM-044 | Release process: packages, provenance, SBOM, trusted publishing, registry entry | L | MM-002 | SEC-22, NFR-PORT-01 | Trial release to a test feed |
| MM-045 | User documentation, limits page, security policy, guide to skills and private data | M | MM-042 | - | Residual risks stated in the README; the `press-material` example has been run with test data |
| MM-046 | **Person:** client and provider checklists | M | MM-042, MM-044 | NFR-COMP-02 | Results dated and recorded; presets that were run become *demonstrated* |
| MM-047 | **Person:** three first-time users | S | MM-044, MM-045 | NFR-USE-01 | Times and obstacles recorded |
| MM-048 | Soak test and size of tool definitions | S | MM-042 | NFR-REL-05, NFR-PERF-05 | Report |
| MM-049 | Independent security review (D-12), then owner's release decision | M | MM-029, MM-046, MM-048 | SEC-01, SEC-04, SEC-11, SEC-12 | No open finding rated high; v0.1 approved |

## Phase 4: Organizing

| ID | Work item | Size | Depends on | Requirements | Specific result |
|---|---|---|---|---|---|
| MM-050 | Batch changes with result per message; `mail_set_flags` | M | MM-041 | FR-ORG-01, FR-ORG-05, FR-ORG-06, SEC-21 | Partial failure tested |
| MM-051 | `mail_move`, `mail_create_folder` | L | MM-050 | FR-ORG-02, FR-ORG-03, SEC-16 | Every combination of MOVE and UIDPLUS, an interruption after each command, and success without a reported new reference, tested by transcript |
| MM-052 | `mail_trash` | S | MM-051 | FR-ORG-04, SEC-16 | Refused without a Trash folder |
| MM-053 | `mail_replace_draft` | M | MM-051, MM-042 | FR-COMP-04 | Draft edited by a person is never replaced |
| MM-054 | `mail_find_unanswered` | L | MM-025 | FR-READ-14 | Precision measured on a labelled test mailbox |

## Phase 5: OAuth

| ID | Work item | Size | Depends on | Requirements | Specific result |
|---|---|---|---|---|---|
| MM-060 | Microsoft sign-in, token storage, Outlook.com | L | MM-007, D-09 | FR-ACC-09, SEC-27 | Unattended renewal across two processes |
| MM-061 | Microsoft 365: administrator link, own client ID, clear errors | M | MM-060 | FR-ACC-10 | Guide checked in a test tenant |
| MM-062 | Gmail: act on the answer to Q-01 | M | MM-060, Q-01 | FR-ACC-11 | Support added, or a documented refusal |

## Phase 6: Sending

| ID | Work item | Size | Depends on | Requirements | Specific result |
|---|---|---|---|---|---|
| MM-070 | SMTP transport, final envelope check, Sent copy | L | MM-040 | FR-COMP-09, FR-COMP-11, SEC-07, SEC-25 | Every sending fault script passes; received message equals the approved one, with and without 8-bit support |
| MM-071 | Send states and limits | M | MM-041, MM-070 | FR-COMP-10, SEC-19 | Killed process never causes a second send; missing or older journal stops sending; a similar copy already in Sent leaves the state `unknown` |
| MM-072 | Approval by elicitation, allowlist | L | MM-071 | FR-COMP-08, SEC-08, SEC-17, SEC-18 | Behaviour recorded for four clients; altered, expired and replayed state refused |
| MM-073 | `mail_send_draft`, `sends` command | M | MM-072 | FR-COMP-07 | Complete path tested, including decline |
| MM-074 | Independent security review of sending | M | MM-073 | SEC-15, SEC-17, SEC-18, SEC-19, SEC-25 | Findings fixed before release |

## Phase 7: Wider distribution and 1.0

| ID | Work item | Size | Depends on | Requirements | Specific result |
|---|---|---|---|---|---|
| MM-080 | Claude Desktop bundles | M | MM-044 | NFR-PORT-01 | Installs on Windows and macOS without .NET |
| MM-081 | Homebrew tap and Scoop bucket | S | MM-044 | NFR-PORT-01 | Automatic update on release |
| MM-082 | Windows and macOS signing; winget | M | MM-044, D-11 | NFR-PORT-01 | Signed files in a release |
| MM-083 | Secret file for machines without a desktop | M | MM-007 | FR-ACC-13 | Refuses files readable by others |
| MM-084 | Interface review for 1.0 | M | all phases | - | Stability promise published |

## Later, only on demand

HTML composition (FR-COMP-06), Bcc (FR-COMP-13), copying and Gmail labels (FR-ORG-07), Microsoft Graph (FR-ADV-07).

## Working in parallel

After MM-002, these groups touch different modules: {MM-003, MM-007}, {MM-006, MM-004} and {MM-005}. MM-023 can begin at the same time. MM-013 and MM-014 come first, because D-02 depends on them.

When an item becomes an issue, add: modules it may touch, what is out of scope, and documents to read. In phase 2, MM-026 and MM-027 are independent of MM-025. In phase 3, MM-041, MM-043 and MM-044 are independent of MM-040.
