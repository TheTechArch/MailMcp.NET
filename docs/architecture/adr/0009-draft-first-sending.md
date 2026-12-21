# ADR-0009: Draft first, sending optional and approved

Status: Accepted · Date: 2026-12-14, updated 2026-12-15

**Context.** Sending is the most harmful thing a misled assistant can do with an email server. No client offers approval that the server can verify. A draft reviewed in the user's own mail program is familiar and needs no approval channel.

**Decision.**
1. The normal result is a draft. Sending is off until the user allows it for an account in a terminal.
2. Sending comes later, as a separate capability. The only tool sends an existing draft made by this server and unchanged since.
3. Drafts have no Bcc field, because a hidden recipient is easy to overlook.
4. A send needs all of: the capability, recipients on the allowlist, remaining quota, and an acceptance reported by the client through MCP elicitation tied to the content hash.
5. Anything else leaves the draft unsent.

**Alternatives.** A direct `send_email` tool; a token returned to the model (shows what is sent, not that a person agreed); `confirmed: true`; an approval command. See the [threat model](../threat-model.md#approval-mechanisms).

**Consequences.** We first expected that Claude Desktop could not show the question for a local server. A test on 2026-12-15 showed that its Code tab does: the complete text was visible and the choice came back ([protocol analysis](../mcp-protocol-analysis.md#clients)). Its Chat tab was not tested. Clients that cannot ask cannot send. Unattended sending is not offered, **but it cannot be ruled out**: the server learns only that the client reported an acceptance, and hooks or a custom client can give one without a person. If a person must be guaranteed, the only answer is to send drafts by hand. The allowlist and limits are what hold without a person. The owner confirms this choice ([D-07](../../planning/decision-register.md)).

**As built.**
- The state that goes through the client is only a random key. What was asked (draft, hash of the final message, account, expiry) stays in the server process, so an altered, repeated or late answer finds nothing. This replaces the keyed hash first planned. An approval does not survive a restart.
- The approved hash covers the message with its From, To and Cc. The recipients given to the server are read from those same fields, and the sender is the account, which From must match.
- The final message is built from the checked fields of the draft, not copied from it, so nothing that a server or program added is sent.
- A formatted draft is sent only if its HTML is exactly what the cleaner makes and its plain text exactly what is made from that HTML. The question shows the text of the HTML with every link and picture address, not a rendering of it.
- Each question has a number in the list of sent emails, which all sessions share. Only the newest question about a draft can be answered with yes, and a no to any of them, also an old one, ends them all.
- The list knows an email by its content as well as by its draft ID, because the list of drafts is a plain file.
- One email at a time is handed over per account, and each attempt to sign in uses one method, so that a wrong password is tried once and not several times (another method only when the server says that it does not take the first).
- One recipient who is not on the list can be allowed in the question itself: it is marked as new, and the user must type the address. A client or hook that accepts questions on its own does not type it, so the list still holds then. Only exact addresses, never domains, and never more than one new address in one email. The address must be typed whenever the question asked for it, also if it was allowed elsewhere meanwhile. It is added to the list only while that question still counts in every session and the other recipients are still allowed, just before the email is handed over, and it stays there.
- A copy in Sent is saved by us unless the user says that the mail host does it.
- After sending, the draft is moved to Trash if that is allowed. Otherwise the answer says that it is still there.

**Reconsider when** users have a well-argued need for unattended sending to fixed recipients.
