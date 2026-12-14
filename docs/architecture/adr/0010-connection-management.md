# ADR-0010: Two connections per account, exclusive leases

Status: Proposed · Date: 2026-12-14

**Context.** An IMAP connection has one selected folder and, in MailKit, one command at a time. Contrary to its FAQ, the 5.1.0 source does not queue parallel async calls. Providers limit connections; Dovecot's default is 10 per user and address.

**Decision.** At most two connections per account and process. One operation holds a connection exclusively from opening the folder to its last command. Connections are created on demand, closed after 5 idle minutes and discarded after any error or cancellation. At most one long operation, such as saving attachments, runs per account, and it gives up the connection between files. Waiting counts toward the call's 25 s; afterwards the call returns `busy`.

**Alternatives.** Per call, one per account, one per session. See [alternatives](../architecture-alternatives.md#connections).

**Consequences.** Parallel calls may wait. The folder is reopened for each operation, which costs one round trip and checks UIDVALIDITY each time.

A connection that died while idle is replaced before the first changing command, never after it.

**Reconsider when** MM-030 shows waiting to be the main delay.
