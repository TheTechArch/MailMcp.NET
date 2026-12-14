# Architecture Decision Records

All records are **Proposed**. Only the project owner can accept one ([decision register](../../planning/decision-register.md)). An accepted record is not rewritten; a later record replaces it.

| ADR | Decision | Cost of reversing |
|---|---|---|
| [0001](0001-local-stdio-imap-server.md) | Local stdio server on IMAP and SMTP | Medium |
| [0002](0002-dotnet-10-self-contained.md) | .NET 10, self-contained packages, AOT-ready | Low |
| [0003](0003-modular-monolith.md) | Modular monolith in one project | Low |
| [0004](0004-mailkit-behind-mail-module.md) | MailKit, used by one module only | Medium |
| [0005](0005-mcp-sdk-dual-era.md) | Official MCP C# SDK 2.x, no connection state | Low |
| [0006](0006-message-references.md) | Readable message references | High after release |
| [0007](0007-server-side-capabilities.md) | Six capabilities per account, read-only default | High after release |
| [0008](0008-account-vault.md) | Account settings stored with the secret | Medium |
| [0009](0009-draft-first-sending.md) | Draft first, sending optional and approved | Medium |
| [0010](0010-connection-management.md) | Two connections per account, exclusive leases | Low |
| [0011](0011-authentication-strategy.md) | App passwords first, then Microsoft OAuth, Gmail on hold | Low |
| [0012](0012-no-local-mail-copy.md) | No local copy of mail | Low |
| [0013](0013-apache-licence.md) | Apache-2.0 licence | High after contributions |

Template: status, date, context, decision, alternatives, consequences, reconsider when.
