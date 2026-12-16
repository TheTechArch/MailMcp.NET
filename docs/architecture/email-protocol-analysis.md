# Email protocol analysis

Detailed evidence, RFC sections and source references: [R3](../discovery/research/03-email.md). This page records what the findings mean for the design.

## Identifying a message

| Identifier | Scope | Stable? | Our use |
|---|---|---|---|
| Account alias and tag | This installation | The random tag is new for each registration, also when an alias is reused | Part of the reference |
| Folder path | Account | Until renamed | Part of the reference |
| UIDVALIDITY | Folder | Changes when UIDs are reassigned | Part of the reference, checked on every use |
| UID | Folder and UIDVALIDITY | Yes, within that pair | Part of the reference |
| Sequence number | Connection | No | Never used |
| `Message-ID` header | Intended to be global | Set by the sender: may be missing, duplicated or forged | Threading and duplicate detection, never as the only key |
| `X-GM-MSGID`, `EMAILID` | Account | Survives moves | Optional extra for removing duplicates |

The folder, UIDVALIDITY and UID together name one message that never changes, apart from its flags. A message's folder is part of its identity, so **moving a message always gives it a new reference**.

**Message reference.** Text in the form `account.tag:folder:uidvalidity:uid`, for example `work.7k2f9q:INBOX/Press:1718000000:4711`. It is parsed from both ends, because only the folder may contain a colon. It is readable, needs no local storage and grants nothing: permission is checked every time. See [ADR-0006](adr/0006-message-references.md).

When the account tag or UIDVALIDITY differs, or the message is gone, the result is `stale_reference`. The server may suggest a new search. It never silently looks for a substitute.

## Moving messages

| Server offers | Steps | New reference |
|---|---|---|
| MOVE and UIDPLUS | `UID MOVE` | Yes, if the server reports it |
| UIDPLUS only | COPY, flag as deleted, `UID EXPUNGE` for those UIDs | Yes |
| No UIDPLUS, with or without MOVE | **Refuse** with `unsupported_by_server` | - |

Why refuse: without UIDPLUS the only way to remove the original is plain EXPUNGE, which removes *every* message marked deleted, including ones marked by another program. MailKit hides this by unflagging the others, expunging and flagging them again. A crash in between loses flags, and other programs can interfere. With MOVE but no UIDPLUS, MailKit instead sends MOVE by sequence number, silently leaving out messages that have vanished. So:

- This is a limit we choose because of MailKit. `UID MOVE` itself does not need UIDPLUS.
- Even with UIDPLUS, a server may not report the new reference, for example for folders whose UIDs do not last. The result then has no new reference and cannot be undone automatically.
- Check capabilities before calling MailKit's move and expunge functions.
- Always close folders with `expunge: false`.
- A failed MOVE may have moved some messages. Check each one and report it individually.
- With COPY, never touch the original before the server has confirmed the copy. If a later step fails, report `copied_not_removed` with both references, since a repeat would create another copy.
- Refuse messages already marked as deleted: a copy may keep that mark and be removed by another program.

## Reading without side effects

Every read opens the folder read-only with `EXAMINE` and fetches with `BODY.PEEK`. Either one protects the unread state; we use both.

Fetch in order: selected header fields, structure, size and flags first; then only the text part, in ranges. Lists request header fields (`BODY.PEEK[HEADER.FIELDS (...)]`) and not ENVELOPE, because MailKit drops the connection when an envelope value exceeds 4 KB, and the sender controls the subject. MM-004 confirms this. A complete message is never downloaded by default.

## Searching

| Problem | Design response |
|---|---|
| Dates have whole-day precision and servers ignore time zones | Ask for one day extra on each side, then filter by received time. Dates mean the user's local days; `since` is inclusive, `before` exclusive. Counts are marked as estimates unless the edge days were checked |
| `SINCE` uses received date, `SENTSINCE` uses the sender's date | Use received date, which the sender does not control |
| Text matching differs by server, possibly substring or whole word | State in the tool description that matching is decided by the mail server |
| Body search may scan the entire folder and outlast the call | Without dates, limit it to the last 90 days and return the window used. Search in blocks of UIDs, newest first, and keep the last block examined in the cursor. If not even one block finishes, return `timeout` with advice to narrow the search |
| Non-ASCII text may be refused | Return `unsupported_by_server`; never change the term silently. MailKit retries by itself with damaged characters, so after any `BADCHARSET` reply discard the result and the connection |
| Messages marked as deleted still exist | Leave them out of every search |
| `Message-ID` has no search key of its own, and a header search matches parts of a value | Use `HEADER Message-ID`, then fetch the header of each candidate and keep exact matches only |
| "Has attachment" is not an IMAP criterion | Check structure of candidates, at most 500 per call, with a cursor to continue |
| SORT is optional | Order by UID, newest first, within a folder; merge folders by received date, taking the next entry of each. Across folders the order is therefore approximate, and the tool says so |

**Ordering caveat.** UID order is the order in which messages arrived in the folder. A message moved there recently counts as new even when its date is old. The tool description says so.

**Large folders.** A search returns only matching UIDs, and details are fetched for one page. Without filters, the server works backwards from the highest UIDs and does not list the entire folder.

## Extensions

None is mandatory.

| Extension | Use | Without it |
|---|---|---|
| UIDPLUS, MOVE | Safe moves and new references | As in the move table |
| SPECIAL-USE | Folder roles | User setting, then a guess marked as such |
| LIST-STATUS, STATUS=SIZE | Counts in one request | One request per folder |
| NAMESPACE | Correct paths on shared hosts | Default namespace |
| OBJECTID, X-GM-EXT-1 | Recognizing duplicates | `Message-ID` |
| PREVIEW | **Not used.** Server-made text would bypass our cleaning | First bytes of the text part, cleaned by us |
| CONDSTORE, QRESYNC, IDLE | **Not used.** They serve a local copy or live updates | - |
| SORT, THREAD, ESEARCH, PARTIAL, MULTISEARCH | **Not used in v0.1** | - |

**IMAP4rev1 is the baseline.** IMAP4rev2 is not switched on: its useful parts are available as separate extensions, and using one dialect halves the test matrix.

## Conversations

Server THREAD covers one folder only and would miss the replies in Sent. The method is therefore:

1. Read `Message-ID`, `In-Reply-To` and `References` of the starting message.
2. Search the message's folder, Inbox, Sent and Archive (or All) for related identifiers, and repeat with new ones: at most 3 rounds, 100 messages or the call's time limit.
3. Show messages with the same `Message-ID` as separate entries and mark them `duplicateOf`. The sender controls that header, so two different messages can share it; none is hidden.
4. Return `searchedFolders` and `limitReached`. The result never claims to be complete, because a reply may be filed elsewhere.

Provider conversation identifiers are left out of v0.1: MailKit can search by them only for Gmail.

Messages are never joined by subject alone.

## Drafts

**Creating.** Before APPEND, the journal stores the assistant's `requestId` with a hash of the request, `draftId`, our Message-ID, the Drafts folder and its UIDVALIDITY. The message is added with the `\Draft` flag. If the server returns no UID, or the outcome is unknown, the draft is looked up by Message-ID, accepting exactly one match. If the answer is lost, the assistant repeats the call with the same `requestId` and gets the recorded outcome instead of a second draft. If the draft cannot be found, it is not saved again, because the user may have moved or sent it.

**Saving can send on unusual servers.** Courier can mail anything saved in a designated folder (capability `XCOURIEROUTBOX`), and server-side Sieve scripts run on IMAP events (RFC 6785) can forward a saved message. The Drafts folder must therefore be named by the server or confirmed by the user, never only guessed, and setup warns when `XCOURIEROUTBOX` is offered (not built in the pilot, where the user confirms the folder in every case). We can state that we saved a message in a folder, not that no server rule acted on it.

**"Unchanged since"** means both:
1. The same reference still exists and is not marked deleted. An edit in another mail program creates a new message with a new UID.
2. A hash over sender, recipients, subject, decoded body and attachment hashes matches the one computed from the draft **as read back after saving**. Servers may rewrite messages, so the bytes we sent are not a reliable basis.

Drafts edited by a person are left to that person, who sends them in the mail program.

## Sending (phase 6)

Built on 2026-12-15. Differences from the plan below: the content hash is computed when the draft is made, from the message in its saved form, and not from a copy read back. The state `Sending` is written before the server is contacted, so a program that ends any time after that leaves the draft as possibly sent. A call may take 4 minutes in all, so the wait for the answer after the message data is shorter than the 10 minutes of RFC 5321; a server that needs longer gives `unknown`. Code 530 is a refusal at every stage. An address with letters other than a-z before the `@` cannot send, because that needs SMTPUTF8 all the way; such a domain name is encoded and works. Whether the mail host saves its own copy in Sent is not known to the program, so it only reports whether it saved one itself.

```mermaid
stateDiagram-v2
  [*] --> Draft
  Draft --> Reserved: approved, recorded locally
  Reserved --> NotSent: refused before message data
  Reserved --> Transmitting: server ready for data
  Transmitting --> Accepted: 2xx reply
  Transmitting --> NotSent: 4xx or 5xx reply
  Transmitting --> Unknown: connection lost, timeout, cancelled
  NotSent --> Draft: may be tried again with a new approval
  Unknown --> ManualCheck: a person decides
```

- A draft in state `Accepted` or `Unknown` is never submitted again.
- `Accepted` means the provider took responsibility. It does not mean delivered.
- The state is written to disk **before** the data is transmitted. A process that dies there leaves `Unknown`, not a message that looks unsent.
- The timeout after the message data is 10 minutes, as RFC 5321 advises. MailKit's default is 2.
- `Unknown` is never retried, and it stays `Unknown`. Finding a similar message in Sent is reported as a hint only: a mail program may have saved the copy without this submission being accepted. Not finding one proves nothing either.
- Some servers, reportedly including Microsoft 365, replace the Message-ID. Also compare time, recipients and subject.
- Our drafts have no Bcc. If it is added later (FR-COMP-13), note that MailKit hides Bcc only with its own default format options.

## MIME and composition

| Topic | Decision |
|---|---|
| Text | Prefer `text/plain`; convert HTML when it is missing or nearly empty |
| Character sets | MimeKit decoding; an unknown set is reported, with replacement characters |
| Attachments | Anything with attachment disposition or a file name; embedded images listed separately |
| `winmail.dat`, S/MIME, PGP | Shown as attachments; not unpacked, decrypted or verified |
| Calendar invitations | Reported as an attachment; no response is ever sent |
| Attached messages (`message/rfc822`) | Listed as attachments; can be saved as `.eml` |
| Reply headers | RFC 5322 §3.6.4, including the case where only In-Reply-To exists |
| Own drafts | Plain text, UTF-8, new Message-ID per version |

## Library

**MailKit 5.1.0** with its MimeKit dependency (MIT). Version 5 dropped the BouncyCastle dependency and is marked compatible with Native AOT. Points that shape our code:

| Finding | Consequence |
|---|---|
| One command at a time per connection. The FAQ says async calls lock; the source does not | Own lock, held for the entire folder operation ([ADR-0010](adr/0010-connection-management.md)) |
| Cancelling a running command disconnects | Discard the connection; a cancelled write is `unknown` |
| `SecureSocketOptions.Auto` can fall back to plaintext on unusual ports | Forbidden; enforced by an analyzer or architecture test |
| A value over 4 KB in an envelope ends the connection (from source, untested) | Lists use header fields instead. For structure data, reconnect, split the batch, and remember the bad message while the process runs |
| Security fixes are made only in 5.x | Stay current; most examples online use 4.x and will not compile |
