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

## Still unresolved

Reasoned from source code and awaiting a test: behaviour of the macOS Keychain (Q-03), a rejected MailKit command running later (Q-04), over-long values (Q-05), Yahoo's folder limit (Q-13), clients reading saved files (A-09), and a forged credential service on Linux (MM-003).
