# ADR-0004: MailKit, used by one module only

Status: Proposed · Date: 2026-12-14

**Context.** MailKit is the established .NET mail library: MIT licence, active, 5.1.0 released 2026-12-09. Some of its conveniences are unsafe for us: simulated move and expunge, `Auto` TLS, a silent retry that can damage non-ASCII search terms, and an unsupported claim about concurrent use.

**Decision.** Use MailKit 5.x. Only the `Mail` module references it; MimeKit is also permitted in `Content`. Forbid `SecureSocketOptions.Auto`, `None` and `StartTlsWhenAvailable`, closing with expunge, and move or expunge without a capability check.

**Alternatives.** Writing an IMAP client: no. Other .NET libraries: none of comparable scope came up, but this was not an exhaustive search.

**Consequences.** Dependence on one main maintainer. Version 5 is five weeks old, so expect fixes. Most published examples use version 4.

**Reconsider when** maintenance stops or a serious flaw stays open.
