# 03 - Email protocols, MailKit, test servers (2026-12-14)

Legend: **V** = verified against the cited source today. **I** = inferred from verified facts. **U** = unverified (general knowledge, check before relying on it).
"MK" = MailKit source at tag 5.1.0. RFC n = https://www.rfc-editor.org/rfc/rfcn.txt. Nothing was run: server capabilities come from source code, not from live sessions.

## 1. IMAP

### 1.1 Identifiers (the core contract)

| Claim | Mark |
|---|---|
| UID is a non-zero 32-bit value. UID + UIDVALIDITY "MUST NOT refer to any other message in the mailbox or any subsequent mailbox with the same name forever" | V RFC 9051 2.3.1.1 |
| UIDs are strictly ascending, not contiguous. They MUST NOT change during a session and only SHOULD NOT change between sessions; any change MUST be detectable through UIDVALIDITY | V same |
| (mailbox name, UIDVALIDITY, UID) refers to one immutable message: internal date, size, envelope, structure and body never change; flags can | V same, item 4 |
| UIDNEXT is a prediction, not a promise of the next UID | V same |
| A server that cannot persist UIDs must issue a new UIDVALIDITY each session | V same, item 2 |
| UIDNOTSTICKY mailboxes exist; COPYUID/APPENDUID may then be omitted | V RFC 4315 s3 |
| MK keeps only the low 32 bits of oversized UIDVALIDITY values that some servers send | V MK ReleaseNotes 5.1.0 |

**Design (I):** message reference = account + mailbox + UIDVALIDITY + UID, checked after every SELECT/EXAMINE. On mismatch return "stale reference", never guess. Never expose sequence numbers. UIDs are not global: moving a message always changes its reference.

### 1.2 After COPY / MOVE

| Server has | Result | Mark |
|---|---|---|
| MOVE + UIDPLUS | New UID in target. COPYUID SHOULD be sent, so still handle its absence | V RFC 6851 s3, 4.3 |
| COPY + UIDPLUS | COPYUID gives UIDVALIDITY, source set, destination set | V RFC 4315 s3 |
| MOVE without UIDPLUS | Moved, new UID unknown | V/I RFC 6851 |
| Neither | COPY + STORE \Deleted + EXPUNGE; new UID unknown | V RFC 4315 2.1 |

- Finding the copy without COPYUID: RFC 4315 s3 suggests selecting the target and using FETCH/SEARCH, e.g. on Message-ID (V). Message-ID can be missing or duplicated, so accept only a single match (I).
- MOVE can fail partway. Each message SHOULD be moved or unaffected, and none may be lost, "even if the server returns a tagged NO" (V RFC 6851 s3). Report per-message results; a NO does not mean nothing happened (I).
- COPY is all-or-nothing: on failure the server MUST restore the destination (V RFC 3501 6.4.7).
- **Expunge hazard:** plain EXPUNGE and CLOSE remove *every* `\Deleted` message, including ones flagged by other clients (V RFC 9051 6.4.2, 6.4.3). UID EXPUNGE limits this to the given UIDs (V RFC 4315 2.1).
- The documented fallback is: unflag the others, EXPUNGE, reflag (V RFC 4315 2.1). It races with other clients, and a crash midway loses their flags (I).
- **MailKit does exactly that silently.** Without UIDPLUS, `Expunge(uids)` runs SEARCH, STORE -\Deleted, EXPUNGE, STORE +\Deleted. Without MOVE, `MoveTo(uids)` runs COPY, STORE, then `Expunge(uids)` (V MK ImapFolder.cs ~4330, ~5899).
- MailKit's *index-based* `MoveTo` without MOVE copies and flags but does not expunge (V ~6321).
- `folder.Close(expunge: true)` sends CLOSE (V ~675). Always pass `false` (I).

**Design (I):** gate on capabilities ourselves. MOVE: use it. UIDPLUS only: COPY, STORE, UID EXPUNGE, as separately reported steps. Neither: copy and flag `\Deleted` without expunging, or refuse, and say so. This is a real case: hMailServer 5.7.2 advertises neither MOVE nor UIDPLUS (V, section 5).

### 1.3 RFC 3501 vs 9051 for a client

All V, RFC 9051 Appendix E.

- Built in: NAMESPACE, UNSELECT, UIDPLUS, ESEARCH, SEARCHRES, ENABLE, IDLE, SASL-IR, LIST-EXTENDED, LIST-STATUS, MOVE, LITERAL-, FETCH side of BINARY, SPECIAL-USE attributes, STATUS SIZE and DELETED.
- **Not** built in: CONDSTORE/QRESYNC, SORT, THREAD, OBJECTID, PREVIEW, PARTIAL.
- SEARCH must answer with ESEARCH. RECENT, `\Recent`, NEW, UNSEEN code, LSUB, CHECK and RFC822.* are removed or deprecated. Mailbox names are UTF-8. Sizes are 63-bit.
- MailKit stays on rev1 unless rev2 is the only version offered or `Enable(ImapFeatures.IMAP4rev2)` is called (V MK ReleaseNotes).

**Design (I):** target rev1 plus capabilities; do not enable rev2 in v1.

### 1.4 Extensions

None is mandatory for a rev1 server. "MK" column: V from ImapEngine.cs capability map and a usage search in the Imap folder, engine and client files.

| Extension | Gives us | Fallback | MK | Need |
|---|---|---|---|---|
| UIDPLUS 4315 | COPYUID, APPENDUID, safe expunge | Message-ID search; no safe purge | yes | Strongly wanted |
| MOVE 6851 | Single-step move | COPY+STORE+UID EXPUNGE | yes | Strongly wanted |
| SPECIAL-USE 6154 | \Sent \Drafts \Trash \Junk \Archive \All \Flagged | User config, then name guess with confirmation | yes | Wanted |
| CONDSTORE 7162 | MODSEQ, CHANGEDSINCE, conditional STORE (UNCHANGEDSINCE) | Refetch flags | yes | Optional |
| QRESYNC 7162 | VANISHED, fast resync | Compare UID sets | yes | Only with a cache |
| IDLE 2177 | Push for the one selected mailbox; re-issue at least every 29 min | NOOP/STATUS poll | `ImapIdleSession`: 9 min refresh, 1 min NOOP poll, cancels cleanly | Not for v1 |
| SORT/THREAD 5256 | Server ordering/threads, one mailbox | Client side | yes | Optional |
| ESEARCH 4731 | MIN/MAX/COUNT/ALL | Plain SEARCH | yes | Optional |
| SEARCHRES 5182 | `$` reuse | Send UIDs | Recognised, no API found | Skip |
| MULTISEARCH 7377 | Multi-mailbox search; results carry mailbox and UIDVALIDITY | SELECT+SEARCH per mailbox | Recognised, no API found | Skip |
| PARTIAL 9394 | Paged SEARCH/FETCH | Page UIDs in client | yes; throws if absent | Optional |
| LIST-STATUS 5819 | Counts in one round trip | STATUS per mailbox | yes | Optional |
| NAMESPACE 2342 | Prefix and delimiter | LIST "" "" | yes | Use if present |
| OBJECTID 8474 | MAILBOXID (survives rename), EMAILID (kept on COPY/MOVE), optional THREADID | Our reference + Message-ID | yes | Good extra key |
| X-GM-EXT-1 | X-GM-MSGID, THRID, LABELS, RAW search | n/a | yes | Gmail only |
| PREVIEW 8970 | Snippet: SHOULD 200, MUST NOT exceed 256 characters | Partial text fetch | yes; falls back itself | Optional |
| UTF8=ACCEPT 6855 | UTF-8 names/headers after ENABLE | Modified UTF-7 | yes | Optional |
| STATUS=SIZE 8438 | Mailbox size | Omit | yes | Optional |

- EMAILID: the server MUST return the same value after COPY/MOVE, but may also share it between identical messages, so it identifies content, not a location (V RFC 8474 5.1). THREADID may be NIL (V 5.2).
- **Read-only:** EXAMINE opens read-only, and CLOSE there removes nothing (V RFC 9051 6.4.2). BODY[] sets `\Seen`; BODY.PEEK[] does not (V RFC 9051 6.4.5). MailKit's message, header, part and preview fetches use BODY.PEEK (V MK ImapFolderFetch.cs). Use both: `FolderAccess.ReadOnly` for every read tool (I).

### 1.5 SEARCH problems

- BEFORE/ON/SINCE use the internal date; SENTBEFORE/SENTON/SENTSINCE use the Date header. Both ignore time and timezone (V RFC 9051 6.4.4). Day granularity only: widen by a day, then filter in the client on INTERNALDATE (I).
- Strings are specified as case-insensitive substrings (V RFC 3501 6.4.4), but rev2 only requires this "unless otherwise specified" and singles out HEADER for substring search (V RFC 9051 6.4.4). Token-based matching on Gmail, Exchange and full-text backends is U. Report results as "server matched" and do not promise exactness (I).
- Non-ASCII terms need CHARSET; a server may answer NO [BADCHARSET] (V RFC 9051 6.4.4). Retry or report; never silently drop the term (I).
- BODY/TEXT may scan the whole mailbox when unindexed (I). Require a mailbox, default to a date window, and apply a separate timeout.

## 2. SMTP

### 2.1 Transport

| Claim | Mark |
|---|---|
| Implicit TLS is preferred over STARTTLS; clients SHOULD support both 465 and 587 | V RFC 8314 s3, 3.3 |
| The two are equivalent only if the client *requires* TLS before submitting | V RFC 8314 3.3 |
| After STARTTLS the client MUST discard everything learned before it | V RFC 3207 s4.2; RFC 9051 6.2.1 |
| **MailKit `SecureSocketOptions.Auto` becomes `StartTlsWhenAvailable` on any port except 993/465**, so an attacker can strip STARTTLS and force plaintext | V MK ImapClient.cs ~1347, SmtpClient.cs ~1320; consequence I |
| `StartTls` throws if STARTTLS is not offered | V same files |

**Design (I):** accept only `SslOnConnect` or `StartTls`. Never use `Auto`, `StartTlsWhenAvailable` or `None`, except an explicit loopback-only test option.

- SIZE: send the declared size and compare it with the advertised limit before DATA (V RFC 1870; MK `SmtpClient.MaxSize`).
- DSN is optional; MailKit exposes ENVID/RET through `SmtpSendRequest` (V). Not needed in v1.

### 2.2 Ambiguous outcome after end-of-data

- The client should wait **10 minutes** for the reply after the final dot; a premature timeout causes duplicates (V RFC 5321 4.5.3.2.6). RFC 1047 describes the same gap (V).
- **MailKit's default timeout is 2 minutes** (V SmtpClient.cs:93), and any exception during a send disconnects (V ~2536). Set the send timeout to at least 10 minutes (I).
- `SmtpSendRequest.OnStarted()` fires when the server is ready for the message data and `OnCompleted()` after acceptance (V MK ReleaseNotes 5.0). These mark the uncertain window exactly (I).

**Design (I):** three outcomes.
1. Failure before `OnStarted`, or an explicit 4xx/5xx: *not sent*.
2. 2xx: *accepted*, which is not the same as delivered.
3. Connection loss, timeout or cancellation between the two: *unknown*. Never retry automatically.

For *unknown*: generate and store the Message-ID before sending, then search Sent for it. Finding it proves acceptance; not finding it proves nothing.

**Message-ID is not stable everywhere.** A Microsoft external-staff answer says smtp.office365.com may replace it and move the original to `X-Microsoft-Original-Message-ID` (V that it is stated; no official documentation found). So also search that header, and fall back to date + recipients + subject (I).

### 2.3 Who saves to Sent

| Provider | Behaviour | Mark |
|---|---|---|
| Gmail | Automatic when sending through its SMTP | V support.google.com/mail/answer/78892 |
| Exchange Online | Stored in Sent Items | V Microsoft Learn, smtp-submission-improvements |
| Outlook.com consumer | Probably the same | U |
| iCloud, Yahoo, Fastmail | No official statement found | U |
| Generic IMAP host | Client must APPEND | I |

Exchange Online limits: 3 concurrent connections, 30 messages/minute, 10,000 recipients/day (V same page).

**Design (I):** per-account `saveToSent: server | client | none`, preset for Gmail and Exchange. For unknown hosts, look for the Message-ID in Sent first and APPEND only if it is absent. A failed APPEND must never be reported as a failed send.

### 2.4 Composition

- Reply headers (V RFC 5322 3.6.4): In-Reply-To = parent's Message-ID. References = parent's References + parent's Message-ID. If the parent has no References but a single In-Reply-To ID, start from that.
- An edited message gets a new Message-ID; a retry of the same message keeps it (V principle 3.6.4; application I).
- **Bcc leak risk in MailKit:** Bcc, Resent-Bcc and Content-Length are hidden only by `MailTransport`'s default `FormatOptions` (V MailTransport.cs:48-50; no other reference in the SMTP files). Passing your own `FormatOptions` skips that (V by source; test it). IMAP APPEND keeps Bcc, which suits Sent copies (V MK ReleaseNotes ~1201).
- RFC 5322 3.6.3: when replying, original Bcc addresses SHOULD NOT be placed in To/Cc (V).
- Encodings: RFC 2047 (header words), RFC 2231 (parameter charset and continuations), RFC 6532 (UTF-8 headers, needs SMTPUTF8). MimeKit handles these (I).
- Filenames are untrusted: strip paths, control and bidi characters, reserved Windows names and trailing dots; cap length; never derive the save path from them (I).
- Calendar parts (`text/calendar`), S/MIME and PGP: report presence only. S/MIME/PGP needs `MimeKit.Cryptography` since 5.0 (V). winmail.dat: MimeKit has a TNEF parser, which had a memory DoS fixed in 4.18.1 (V). Show as an opaque attachment in v1 (I).

## 3. MailKit and MimeKit

### 3.1 Packages (all V: nuget.org index/nuspec, release notes)

| Item | Fact |
|---|---|
| Latest | **MailKit 5.1.0 and MimeKit 5.1.0** (5.1.0 dated 2026-12-09; 5.0.0 2026-11-10; last 4.x is 4.18.1) |
| License | MIT |
| Targets | net462, net47, net48, netstandard2.0/2.1, net8.0, net10.0 |
| Dependencies on net8/net10 | `MimeKit.Core` 5.1.0 and `System.Formats.Asn1` 10.0.0. **No BouncyCastle** |
| Crypto | Separate `MimeKit.Cryptography` (BouncyCastle.Cryptography 2.7.0). `MimeKit` is now a meta-package of Core + Cryptography |
| Lite packages | **`MailKitLite` is retired**, stops at 4.18.1 |
| AOT | `IsAotCompatible` = true for net7+ targets in both projects |
| Support | MimeKit security fixes go **only to the latest 5.x**, with no 4.x backports (MimeKit SECURITY.md) |

Reference `MailKit` only; do not add `MimeKit` (I). Most online samples use 4.x APIs: in 5.x capability enums became classes, `Send` returns `SendResult`, and sizes are `long` (V). 5.1.0 is five days old, so pin it and watch for fixes (I).

### 3.2 Advisories (V, GitHub)

| ID | Issue | Fixed |
|---|---|---|
| GHSA-9j88-vvj5-vhgr / CVE-2026-41319 | MailKit STARTTLS response injection, SASL downgrade | 4.16.0 |
| GHSA-g7hc-96xr-gvvx / CVE-2026-30227 | MimeKit CRLF in quoted local-part, SMTP command injection | 4.15.1 |
| GHSA-69fc-whp6-jr2q | MimeKit TNEF unbounded allocation | 4.18.1 |
| GHSA-gmc6-fwg3-75m5 / CVE-2024-38095 | System.Formats.Asn1 DoS | 4.7.1 |

GHSA-69fc was in the MimeKit repository's advisories but not in the global-database query, so NuGet audit may miss it (I). Still validate addresses and headers for CR/LF ourselves (I).

### 3.3 Concurrency: the FAQ is misleading

- One command at a time per `ImapClient`. A second command while busy throws `InvalidOperationException` "currently busy" (V ImapEngine.cs `PopNextCommand`). No user-facing pipelining found (V search).
- The FAQ says `Async` methods "already do this locking for you". **The 5.1.0 source does not**: the only locks are around the internal queue, and `RunAsync` calls `PopNextCommand`, which throws (V).
- Worse: the busy check throws *before* the new command is removed from the queue, so a "failed" command may be run by the next caller (I from source; prove with a test). That could be a STORE or MOVE.
- One selected folder per connection, so multi-mailbox work is serial or needs more connections (V RFC 9051 s3; I).

**Design (I):** one `SemaphoreSlim` or actor per connection, held for the whole open-folder-plus-commands unit. Small pool, 1-2 per account. Never share `ImapClient` or `ImapFolder` directly.

### 3.4 Cancellation and timeouts

- **Cancelling a running command disconnects the client**: any exception in `Iterate`/`IterateAsync` calls `Disconnect` (V). Cancelling before the command starts does not (V).
- `Timeout` defaults to 2 minutes, applies to each network read or write, and is enforced for async calls too (V ImapClient.cs:71, NetworkStream.cs). It is not a total deadline (I).

**Design (I):** treat cancellation as "connection gone, outcome unknown" for writes. Reconnect and recheck UIDVALIDITY before continuing. Add our own overall deadline.

### 3.5 TLS, authentication, logging

- Default validation accepts only `SslPolicyErrors.None` (V MailService.cs:459). `SslProtocols.None` lets the OS choose versions (V).
- **`CheckCertificateRevocation` defaults to true (online)**, and an unreachable CRL/OCSP server makes the connection fail (V MailService.cs:79, 205-214). Keep it on, give a distinct error, allow a per-account opt-out (I).
- SASL: SCRAM-SHA-1/256/512 and -PLUS, OAUTHBEARER, XOAUTH2, PLAIN, LOGIN, NTLM, GSSAPI, CRAM-MD5, DIGEST-MD5, ANONYMOUS (V SaslMechanism.cs). Pass the mechanism explicitly for OAuth (I).
- `ProtocolLogger.RedactSecrets` defaults to true and covers authentication only (V ProtocolLogger.cs). Message content, addresses and search terms are logged in full (I). Off by default, never to stdout: that would corrupt the MCP stdio stream (I).

### 3.6 Large or hostile content

| Fact | Mark |
|---|---|
| `ParserOptions.MaxMimeDepth` defaults to 1024. The parser is not recursive, but `WriteTo` and other operations are, and the docs warn of stack overflow if it is too large | V ParserOptions.cs |
| `MaxHeaderLength` defaults to 32 KiB. No option for total size or part count found in ParserOptions | V |
| MailKit rejects string literals over 4,096 bytes (`ResponseTooLarge`), and a protocol error disconnects | V ImapEngine.cs:150, 1291 |
| So one message with a huge literal subject could break an entire summary fetch | I; test it |
| `GetStream(uid, section, offset, count)` gives partial fetches; `BodyPartIterator` walks structure without recursion | V |

**Design (I):** fetch ENVELOPE, BODYSTRUCTURE and SIZE first; enforce limits; then fetch only the chosen part with offset/count. Never call `GetMessage` by default. Set MaxMimeDepth around 50. If a batch fetch fails, reconnect and bisect by UID to isolate the bad message. BODYSTRUCTURE sizes are encoded octets and server-supplied, so cap decoded bytes as well.

## 4. Threads without server support

- RFC 5256 REFERENCES is the public, normative form of the JWZ approach: use References; if absent or invalid, use the *first* valid In-Reply-To ID; normalise IDs before comparing (V).
- `MessageThreader` offers `OrderedSubject` and `References` on fetched summaries (V). It needs Envelope and References, gives duplicate Message-IDs a dummy ID, and compares IDs case-insensitively (V). The threader file has no In-Reply-To handling (V); add those IDs ourselves if testing shows they are lost (I).
- It only threads what you fetched, so it does not find missing messages (I).

**Workable algorithm (I):**
1. Gmail: X-GM-THRID. THREADID if non-NIL. Otherwise continue.
2. Fetch Message-ID, In-Reply-To and References of the seed message.
3. In the chosen mailbox plus Sent (optionally Archive/All), search `HEADER Message-ID <id>` for ancestors and `HEADER References <id>` / `HEADER In-Reply-To <id>` for descendants.
4. Repeat with new IDs, capped (e.g. 3 rounds, 100 messages, time limit).
5. Deduplicate by Message-ID, keeping all locations. Build the tree with `MessageThreader`.
6. Return `complete: false` when a cap is hit. Never merge by subject alone, or label it a guess.

Do not use server THREAD in v1: it covers one mailbox and returns no Sent replies.

## 5. Test servers

### 5.1 Capabilities (V from source at the version shown, unless marked)

| Server | Version / license | MOVE | UIDPLUS | CONDSTORE | SORT | THREAD | IDLE | OAuth |
|---|---|---|---|---|---|---|---|---|
| **Dovecot CE** | 2.4.5 | y | y | y + QRESYNC | y | y | y | Configurable (U) |
| **GreenMail** | 2.1.18, Apache-2.0 | y | y | n | y | n | y | XOAUTH2 |
| Stalwart | 1.3.0, AGPL-3.0 or commercial | y | y | y + QRESYNC | y | y | y | Both, if enabled |
| Cyrus (docker-test-server) | imapd 3.12.5 | y | y | y + QRESYNC | y | y | y | U |
| Apache James | master, Apache-2.0 | y | y | y + QRESYNC | n (no constant) | n | y | U |
| smtp4dev | 3.16.1, BSD-3 | n | n | n | n | n | y | n (U) |
| hMailServer | 5.7.2, Windows only | n | n | n | configurable | n | configurable | n |
| Mailpit | 1.35.1, MIT | no IMAP; SMTP + optional POP3; Chaos injects SMTP error codes | | | | | | |

- Dovecot also advertises SPECIAL-USE, PREVIEW, SEARCHRES, LIST-STATUS, STATUS=SIZE, NOTIFY, REPLACE and IMAP4rev2. It does **not** list OBJECTID, PARTIAL or MULTISEARCH.
- Cyrus lists PARTIAL, MULTISEARCH, OBJECTID and PREVIEW, so it is the best server for rare extensions. Stalwart advertises `OBJECTID+`, not `OBJECTID`, so MailKit's `ObjectID` check would not match (I).

### 5.2 Dovecot 2.4 Docker (V: docs, image config)

- `dovecot/dovecot:2.4.5`, amd64 + arm64, rootless. IMAP 31143, IMAPS 31993, submission 31587. Drop-ins in `/etc/dovecot/conf.d`, mail in `/srv/vmail`.
- Login is refused until `USER_PASSWORD` is set; then any username works with it (the repository README says otherwise, the config agrees with the docs).
- 2.4 config is not compatible with 2.3 snippets: `dovecot_config_version` is required, and passdb syntax is `passdb static { password = ... }`.
- Capabilities are individual `imap_capability/<NAME>` settings, default yes (V imap-settings.c). Turning off MOVE/UIDPLUS to test fallbacks should therefore work (I; hiding a capability may not disable the command).
- Image *sources* are CC BY-NC-SA; hosted images may be used commercially (V README). Pull, do not rebuild or redistribute.

### 5.3 UIDVALIDITY change

| Method | Mark |
|---|---|
| Dovecot: `doveadm mailbox update --uid-validity N <mailbox>` | V doveadm-mail-mailbox.c (command's effect not run) |
| GreenMail: set from clock seconds at folder creation, so delete and recreate at least a second later | V InMemoryStore.java; procedure I |
| smtp4dev: constant value, cannot simulate it | V SessionHandler.cs |
| Scripted fake server: any value, also mid-session | I |

### 5.4 CI runners

- GitHub: service containers and container jobs require Linux; on hosted runners, Ubuntu (V docs.github.com).
- macOS images list no Docker, and arm64 runners do not support nested virtualization (V runner-images, GitHub docs). So no containers there.
- Windows Server 2025 image *does* ship Docker 29.7.2 and WSL2 (V runner-images). Running Linux containers there is not documented as supported; whether it can be made to work is U. Plan as if it cannot.
- Java 21 is on the Windows 2025, macOS and (U) Ubuntu images, so **GreenMail standalone can run as a plain Java process on all three** (I).
- Testcontainers for .NET 4.17.0, MIT (V). It has a Mailpit module but no GreenMail or Dovecot module; use the generic container builder (V repository listing).

### 5.5 In-process .NET IMAP server

No maintained, test-oriented package found (GitHub search). LumiSoft.Net has IMAP server code; smtp4dev embeds a copy (V). McNNTP has partial IMAP (V description). MailKit tests itself with `ImapReplayStream`, a scripted command/response stream (V UnitTests/Net/Imap).

### 5.6 Recommended set (I)

| Layer | Tool | Runs on | Covers |
|---|---|---|---|
| 1 | Our own **scripted fake IMAP/SMTP server**: TcpListener, optional TLS, ordered expect/respond script | All OS, every PR | Faults and missing capabilities |
| 2 | **GreenMail** 2.1.18, Java process or container | All OS, or Ubuntu first | Real send/receive, MOVE, UIDPLUS, XOAUTH2 |
| 3 | **Dovecot** 2.4.5 container | Ubuntu | Full extensions, UIDVALIDITY, capability removal |
| 4 | Cyrus | Nightly, optional | PARTIAL, OBJECTID, MULTISEARCH |
| 5 | Real Gmail / Microsoft 365 / generic accounts | Manual before release | Sent handling, Message-ID rewriting, search behaviour |

Skip Stalwart (AGPL, little extra), James, hMailServer, smtp4dev, and Mailpit unless SMTP error codes are wanted.

Fake-server script list: drop after final dot before 250; 250 delayed past timeout; STARTTLS missing; extra plaintext after STARTTLS; no MOVE; no UIDPLUS; COPYUID absent; MOVE partial then NO; UIDVALIDITY changed on reselect; oversized literal; malformed BODYSTRUCTURE; BYE mid-FETCH; BADCHARSET; stalled read; two concurrent commands (section 3.3); cancellation mid-STORE.

## 6. Other finding

MarimerLLC/adjutant is an active MIT C# MCP server covering Microsoft 365, Google Workspace, IMAP/SMTP and calendars (V gh search, pushed 2026-12-13). Review it before settling scope and positioning.

## Could not verify

- Sent-folder behaviour for iCloud, Yahoo, Fastmail, Outlook.com consumer.
- An official Microsoft rule for Message-ID replacement, or which ID the Sent copy carries.
- Token versus substring matching per provider.
- Live behaviour of any server; capability tables are from source only.
- Whether a command left in MailKit's queue really executes later, and whether a >4 KB envelope literal breaks a batch (both from source reading).
- Linux containers on hosted Windows runners.
- OAuth support in Cyrus and James; Dovecot OAuth setup for tests.
- JWZ's original page (jwz.org served unrelated content); RFC 5256 used instead.
- Persistence guarantees of X-GM-MSGID/THRID: Google's page states none.

## Sources

- RFCs 1047, 1870, 2177, 2342, 3207, 3461, 3501, 4315, 4731, 5182, 5256, 5321, 5322, 5819, 6154, 6409, 6851, 6855, 7162, 7377, 8314, 8438, 8474, 8970, 9051, 9394 (rfc-editor.org). 2047, 2231 and 6532 cited by scope only.
- https://github.com/jstedfast/MailKit/tree/5.1.0 (ReleaseNotes.md, FAQ.md, MailKit/*, Net/Imap/*, Net/Smtp/*)
- https://github.com/jstedfast/MimeKit/tree/5.1.0 (ReleaseNotes.md, SECURITY.md, ParserOptions.cs, FormatOptions.cs)
- https://api.nuget.org/v3-flatcontainer/{mailkit,mimekit,mailkitlite,mimekitlite,testcontainers}/index.json and nuspecs
- https://github.com/jstedfast/MailKit/security/advisories , https://github.com/jstedfast/MimeKit/security/advisories
- https://support.google.com/mail/answer/78892 , https://developers.google.com/workspace/gmail/imap/imap-extensions
- https://learn.microsoft.com/en-us/exchange/troubleshoot/send-emails/smtp-submission-improvements
- https://learn.microsoft.com/en-us/answers/questions/1421147/how-to-prevent-ms365-smtp-server-to-override-the-o
- https://doc.dovecot.org/latest/installation/docker.html , https://github.com/dovecot/docker , https://github.com/dovecot/core/tree/2.4.5
- https://github.com/greenmail-mail-test/greenmail/tree/release-2.1.18 , https://github.com/axllent/mailpit , https://github.com/rnwood/smtp4dev/tree/3.16.1
- https://github.com/stalwartlabs/stalwart/tree/v1.3.0 , https://github.com/cyrusimap/cyrus-imapd/tree/cyrus-imapd-3.12.5 , https://github.com/cyrusimap/cyrus-docker-test-server
- https://github.com/apache/james-project , https://github.com/hmailserver/hmailserver
- https://github.com/testcontainers/testcontainers-dotnet , https://github.com/actions/runner-images
- https://docs.github.com/en/actions/tutorials/use-containerized-services/use-docker-service-containers , https://docs.github.com/en/actions/reference/runners/github-hosted-runners
- https://github.com/MarimerLLC/adjutant
