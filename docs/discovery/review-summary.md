# Independent review summary

Date: 2026-12-14. Three AI agents with no part in the writing reviewed the complete set, each from a fresh context: product and consistency; architecture, protocols and tests; security and MCP. They read primary sources, including MailKit, MSAL and .NET source code, RFCs and the MCP specification. Nothing was run. A review by AI is not a substitute for review by a person (D-12).

They reported 60 findings. All but one led to a change.

## Changes that matter most

| Finding | Before | Now |
|---|---|---|
| Protection from hostile repositories overstated | Settings stored with the password were said to defeat redirection | Claim limited to file edits and our own arguments. A repository can start any program; recorded as residual risk 9, and T-11 is rated high |
| Fastmail's own MCP server overlooked | Fastmail listed as unserved | Added to the market analysis; audience and positioning corrected |
| Vault could be lost or fail to save unnoticed | MSAL's storage class on all platforms | Own lock, read-back, atomic replacement with a backup on Windows |
| A slow text search could repeat forever | Partial result and cursor | Search in blocks, a cursor that always moves forward, and a `timeout` error |
| Drafts could not be found again after a fault | Reference stored after saving | Journal entry before saving; lookup by Message-ID |
| "Unchanged draft" undefined | Content hash | Defined by reference and by a hash of what was read back |
| Batch sizes did not fit the size limit | "Read 10 at a time" | About 4 full messages or 45 search entries per call |
| Human approval gate did not work | Rulesets | Separate GitHub identity for agents |
| Conversations reported as complete when they were not | `complete: true` | Shows folders searched and whether a limit was reached |
| Received mail could be moved to Sent or a misnamed Trash | Trash, Junk, Drafts refused | Sent refused too; folder roles must be confirmed |
| Bcc easy to overlook in a manipulated draft | Allowed | Left out |
| Performance test measured our own fake server | Scripted server only | Dovecot for search, plus times at real providers |
| A Must requirement could not be met in v0.1 | SEC-15 included the SMTP envelope | Split into SEC-15 and SEC-25 |
| Demand checked only after release | Before phase 4 | Conversations in phase 1 (MM-013) |

## Not adopted

**A secret launch ID per client.** It was proposed so that a repository could not start the server with the user's permissions. A repository that can start our program can start any program and read the same store, so the added complexity would give a false sense of safety. Reason recorded in the [security requirements](../requirements/security-requirements.md#considered-and-not-adopted).

## Fourth review: Codex

The three reviewers were Claude agents, like the authors. Codex CLI (model `gpt-6.2-astra`, read-only) therefore reviewed the set on the same day and reported 20 findings. We checked them against these documents and, for the main technical claims, the cited sources. We judged 13 valid, 6 partly valid or already partly covered, and 1 a matter of strategy. Nothing was tested against a live server.

| # | Finding | Result |
|---|---|---|
| 1 | Saving a draft can send it on unusual servers | `sent: false` removed; Drafts folder must be confirmed; residual risk 12 |
| 2 | An older vault or journal can be put back | Generation number; claim in SEC-06 narrowed; T-16 |
| 3 | Search sends its terms to every account by default | Accounts must be named; residual risk 11 |
| 4 | Revoked permissions last until restart | Checked before each mail operation |
| 5 | A reused alias can make an old reference name another message | Random account tag in references |
| 6 | Memory limits apply too late | Limits before parsing; Q-14 and the spikes measure it |
| 7 | A lost answer leads to a second draft | `requestId`; FR-COMP-14 |
| 8 | Authentication verdict cannot be trusted | Left out of v0.1. The documents already warned about forgery, but not about messages added over IMAP |
| 9 | "Unattended sending is impossible" was wrong | ADR-0009 and D-07 corrected |
| 10 | A copy in Sent does not prove submission | State stays `unknown`; the copy is only a hint |
| 11 | Approved hash not tied to what MailKit sends | Transport form fixed before approval; SEC-18 |
| 12 | Decision to build comes before the evidence | Conversations and a question to Adjutant come before D-02; pilot before v0.1. The lean towards a new project stays |
| 13 | Exact text length conflicts with partial reading | Length optional, processing limit stated |
| 14 | Promised search order cannot be kept across folders | Described as approximate |
| 15 | Conversations hid messages with the same Message-ID | Shown and marked. References were already kept |
| 16 | Attachment names collide | Digest in the name |
| 17 | Move rules mix an IMAP rule with a MailKit limit | Clarified; the refusal itself was already justified |
| 18 | Causes of a failed sign-in cannot always be told apart | `auth_required` with possible causes |
| 19 | Codex test needs separate measurements | MM-005 extended; most facts were already recorded |
| 20 | Linking a Claude skill does not register it in Codex | Ordinary runbooks instead |

## Still unresolved

Reasoned from source code and awaiting a test: behaviour of the macOS Keychain (Q-03), a rejected MailKit command running later (Q-04), over-long values (Q-05), Yahoo's folder limit (Q-13), clients reading saved files (A-09), and a forged credential service on Linux and protection against older vaults (MM-003), and memory limits before parsing (Q-14).

## Code review of the pilot (2026-12-14)

Codex CLI reviewed the code in pull request 1 and advised against merging. It reported 20 findings. All were accepted, two of them with changes:

- **Nested emails (finding 8).** MailKit builds the whole structure before we can limit it. Measured: 20,000 nested levels took 882 MB for a moment, without a crash. The data limit per operation was lowered from 32 to 12 MB. A hostile **mail server** can still make the program use much memory or stop. This is accepted for the pilot.
- **100 MB per call (finding 13).** The limit now counts the size the server states, also for failed transfers. A server that states a wrong size can exceed it by one file of at most 25 MB.

The most important ones were that simple emails were read together with their headers, that a forged sender could choose the recipients of a reply, and that an uncertain draft could be saved twice. The fake mail server had hidden the first one, because it answered differently from real servers.
