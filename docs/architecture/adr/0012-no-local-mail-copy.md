# ADR-0012: No local copy of mail

Status: Proposed · Date: 2026-12-14

**Context.** A local index would speed up searching and allow semantic search. It also creates a second store of private mail, a synchronization problem and, with SQLite, an obstacle to AOT.

**Decision.** No index, cache or database of mail content. Local files hold only the journal and audit metadata, plus attachments the user asked to save.

**Alternatives.** SQLite with full-text search; a memory cache per process.

**Consequences.** Search quality and speed depend on the mail server. Offline work is impossible. Removing the product leaves behind no mail except saved attachments.

**Reconsider when** the Dovecot measurements in MM-030, search times in the provider checklist, or user reports show that server search fails for common questions.
