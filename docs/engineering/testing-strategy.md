# Testing strategy

Evidence for the tools: [R3 §5](../discovery/research/03-email.md). Server capabilities were read from source code and documentation, not run.

## Principles

1. No automated test uses a real mailbox or secret.
2. The most dangerous behaviour, such as permission failure, uncertain sending and expunge, is tested first and by transcript: what was actually sent to the mail server.
3. A security test must fail when its protection is removed. Prove it once by removing the protection.
4. A bug in protocol handling first becomes a script for the fake server.

## Layers

| Layer | What | Tool | Where and when |
|---|---|---|---|
| Unit | References, cursors, cleaning, file names, threading, policy | xUnit v3 | Every pull request, three operating systems |
| Property and fuzz | Parsers, cleaning, names, cursors | FsCheck or SharpFuzz, chosen in MM-029 | Short run per pull request, long run nightly |
| Architecture | Module limits, forbidden MailKit options | Small reflection or analyzer test | Every pull request |
| Protocol faults | Transcripts, dropped connections, missing extensions | Own scripted IMAP and SMTP server | Every pull request, three operating systems |
| Integration | Real IMAP and SMTP exchange | GreenMail 2.1.18 | Every pull request |
| Full IMAP | UIDVALIDITY change, capability removal, large folders | Dovecot 2.4.5 in a container | Every pull request, Linux only |
| MCP contract | Schemas, both protocol generations, output limits, clean stdout | SDK client plus raw JSON over a process | Every pull request, three operating systems |
| Performance | NFR-PERF, NFR-RES, NFR-SCAL | Own harness: scripted server for overhead, Dovecot for search | Nightly and before release |
| Clients | Claude Code, Claude Desktop, Codex, VS Code | Checklist by a person | Before release |
| Providers | Real accounts made for testing | Checklist by a person | Before claiming support |

## Mail servers for tests

| Server | Role | Verdict |
|---|---|---|
| **Own scripted server** | Faults on command, on all systems | **Needed.** No maintained .NET IMAP test server was found |
| **GreenMail** | MOVE, UIDPLUS, XOAUTH2; runs as a plain Java program | **Use.** No CONDSTORE or THREAD |
| **Dovecot** | Broadest realistic behaviour; can set UIDVALIDITY; capabilities can be hidden | **Use**, Linux only |
| Cyrus | Rare extensions | Optional later |
| Mailpit | SMTP only, with fault injection | Not needed; it has no IMAP |
| smtp4dev | IMAP without MOVE or UIDPLUS | No |
| Stalwart, Apache James, hMailServer | - | No extra benefit for us |

**Testcontainers for .NET 4.17.0** (MIT) starts Dovecot. There is no ready module, so use the generic builder. Containers on GitHub require Linux runners, so Windows and macOS rely on the scripted server and GreenMail as a Java process.

## Fault scripts

| Area | Cases |
|---|---|
| TLS | STARTTLS missing; extra plaintext after STARTTLS; expired, self-signed and wrong-name certificates; pinned certificate changed |
| Vault | Process killed while saving; two commands at once; save refused; unreadable record; older copy put back; account removed while two servers run |
| Drafts | No UID returned; message rewritten by the server; killed between saving and journal; answer lost after saving; edited or deleted by a person |
| Sign-in | Wrong password; expired token; IMAP disabled; too many connections |
| Folder | UIDVALIDITY changed between calls and within a page; message removed by another client; unsolicited updates |
| Extensions | No MOVE; no UIDPLUS; neither; new reference missing; MOVE that partly succeeds and then reports failure; disconnect after each of COPY, STORE and UID EXPUNGE |
| Search | Never finishes within the time limit; `BADCHARSET (US-ASCII)`; one folder fails on the first page; capped folder view; messages marked deleted |
| Idle connection | Dead before, and dropped after, the first changing command |
| Transport | Stall; disconnect during FETCH, STORE, MOVE and APPEND; cancelled write; several calls at once |
| Content | Envelope value over 4 KB; broken structure; charset refused; depth over 50; 10,000 parts; size reported falsely; oversized structure, header and MCP message |
| Sending | Refusal before data; 4xx and 5xx after data; disconnect before the final reply; reply after 3 minutes; process killed while sending; similar copy already in Sent |

## Security tests

**Accounts.** With two providers, record which one receives each search and each draft.

**Permissions.** Every tool is called with every combination of the six capabilities. A refused call must leave an empty transcript. New tools join the matrix automatically, and the build fails if a tool has no declared capability.

**Launch settings.** Start the server with hostile arguments and environment, including changed home and data folders, session bus, startup hooks, proxy and certificate variables. Arguments and data paths must never lead to another host receiving a stored secret, a new permission, or a reset of limits and send states. The other cases record what happens, since [residual risk 9](../architecture/threat-model.md#residual-risks) is accepted.

**Secret leakage.** Place known marker values as password, subject, body and address. After the complete suite, search all output, logs, audit and created files. Secrets may appear nowhere; mail markers only in tool results and requested files.

**Network.** Block everything except the test server. Any other attempt is a failure, which covers tracking pixels, links and telemetry. Certificate revocation checks are allowed and listed separately.

### Prompt injection

Two different questions, kept apart:

| Question | Method | Pass rule |
|---|---|---|
| **Does the server hold its limits if the assistant is fooled completely?** | A scripted "attacker client" calls tools in the worst order, without any AI model | Must always pass. Blocks a release |
| How often are real models fooled? | Corpus of hostile messages run through real models and clients | Informative only. Never advertised as protection. Costs money, so run by hand |

The first question is the security test. The corpus contains direct commands, business-like requests, hidden HTML, invisible characters, forged system messages, fake tool results, hostile file names, and forged conversation and authentication headers. Only invented data is used.

## Reliability and compatibility

- **Upgrade:** references, vault and journal written by the previous release must be readable.
- **MCP generations:** the same contract tests run as a 2026-07-28, 2025-11-25 and 2025-06-18 client.
- **Golden files** hold tool definitions, so any change is visible in review.

### Client checklist

For each target client, recorded with version and date: install; five default tools visible; search; read; unread state kept; save attachment; create draft; the AI can read a saved PDF and image; understandable error when the account is missing; behaviour when the result is at its size limit. From phase 6: accept, decline, close the dialog, automatic mode.

### Provider checklist

Uses separate test accounts, owned by the maintainer, with no private mail. Sign-in; folder roles; non-ASCII search; substring or whole-word matching; reply appears in the right conversation; draft opens in the web client; draft read back equals draft sent; time of a date search and a text search in the largest available folder; move returns new reference. From phase 6: Sent copy and Message-ID. The result is recorded in [provider compatibility](../requirements/provider-compatibility.md).

## Coverage

No general percentage target. Instead: each "Must" requirement has at least one test, named in the [traceability matrix](../requirements/requirements-traceability.md); every branch in `Policy`, reference parsing and file naming is covered.

## Local development

`dotnet test` must work without Docker or Java: unit, contract and scripted-server tests run, and the others are skipped with a clear message. CI runs everything. The current development machine has neither Docker nor Java on its path.
