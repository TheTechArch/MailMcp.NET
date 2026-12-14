# ADR-0006: Readable message references

Status: Proposed · Date: 2026-12-14

**Context.** A UID is valid only within a folder and its UIDVALIDITY. The assistant needs something to pass back, over any length of conversation, without server state.

**Decision.** References are text: `account.tag:folder:uidvalidity:uid`. The tag is six random characters, created when the account is registered and again when its host or user name changes. Cursors and journal entries carry it too. Alias and tag exclude the colon, so the first and the last two parts are unambiguous and the folder may contain anything. References are checked on every use. A mismatch gives `stale_reference`.

**Alternatives.**
- Short numbers with a local table: fewer tokens, but state that can be lost or mixed up between processes.
- Encoded or signed text: longer, easily miscopied by models, and no gain, since references grant nothing.
- Message-ID: may be missing, duplicated or forged.

**Consequences.** References reveal folder names to the assistant, which sees them anyway. They change when a message moves. An alias reused for another mailbox gets a new tag, so old references fail instead of naming another person's message. The tag adds a few tokens per reference.

**Reconsider when** a second backend needs another form. The parser is in one place.
