# ADR-0009: Draft first, sending optional and approved

Status: Proposed · Date: 2026-12-14

**Context.** Sending is the most harmful thing a misled assistant can do with an email server. No client offers approval that the server can verify. A draft reviewed in the user's own mail program is familiar and needs no approval channel.

**Decision.**
1. The normal result is a draft. v0.1 contains no SMTP code at all.
2. Sending comes later, as a separate capability. The only tool sends an existing draft made by this server and unchanged since.
3. Drafts have no Bcc field, because a hidden recipient is easy to overlook.
4. A send needs all of: the capability, recipients on the allowlist, remaining quota, and an acceptance reported by the client through MCP elicitation tied to the content hash.
5. Anything else leaves the draft unsent.

**Alternatives.** A direct `send_email` tool; a token returned to the model (shows what is sent, not that a person agreed); `confirmed: true`; an approval command. See the [threat model](../threat-model.md#approval-mechanisms).

**Consequences.** Claude Desktop users probably cannot send through the server while it lacks elicitation for local servers; they send drafts by hand. Phase 6 is therefore worth starting only when a client used by non-developers supports elicitation for local servers, or enough developers ask for it. Unattended sending is not offered, **but it cannot be ruled out**: the server learns only that the client reported an acceptance, and hooks or a custom client can give one without a person. If a person must be guaranteed, the only answer is to send drafts by hand. The allowlist and limits are what hold without a person. The owner confirms this choice ([D-07](../../planning/decision-register.md)).

**Reconsider when** users have a well-argued need for unattended sending to fixed recipients.
