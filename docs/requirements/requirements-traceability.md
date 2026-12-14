# Requirements traceability

Links each requirement to its origin, decision, work item and test. **Generated** from the requirement tables and the [backlog](../planning/prioritized-backlog.md); correct those rather than this page. MM-002 adds this check to CI. Until code exists, the test column names the planned layer from the [testing strategy](../engineering/testing-strategy.md); afterwards it lists actual tests.

## Functional requirements

| Requirement | Priority | Phase | Use cases | ADR | Work items | Test |
|---|---|---|---|---|---|---|
| FR-ACC-01 | Must | 1 | UC-09 | [0007](../architecture/adr/0007-server-side-capabilities.md), [0008](../architecture/adr/0008-account-vault.md) | MM-007 | Unit |
| FR-ACC-02 | Must | 1 | UC-12 | [0007](../architecture/adr/0007-server-side-capabilities.md), [0008](../architecture/adr/0008-account-vault.md) | MM-010 | Protocol faults |
| FR-ACC-03 | Must | 1 | UC-12 | [0007](../architecture/adr/0007-server-side-capabilities.md), [0008](../architecture/adr/0008-account-vault.md) | MM-010 | Protocol faults |
| FR-ACC-04 | Must | 1 | UC-12 | [0007](../architecture/adr/0007-server-side-capabilities.md), [0008](../architecture/adr/0008-account-vault.md) | MM-010 | Protocol faults |
| FR-ACC-05 | Must | 1 | UC-09, UC-12 | [0007](../architecture/adr/0007-server-side-capabilities.md), [0008](../architecture/adr/0008-account-vault.md) | MM-008 | Unit |
| FR-ACC-06 | Must | 1 | UC-09 | [0007](../architecture/adr/0007-server-side-capabilities.md), [0008](../architecture/adr/0008-account-vault.md) | MM-011 | MCP contract |
| FR-ACC-07 | Must | 1 | UC-12 | [0007](../architecture/adr/0007-server-side-capabilities.md), [0008](../architecture/adr/0008-account-vault.md) | MM-010 | Protocol faults |
| FR-ACC-08 | Should | 2 | UC-09 | [0006](../architecture/adr/0006-message-references.md) | MM-022 | MCP contract |
| FR-ACC-09 | Should | 5 | UC-12 | [0008](../architecture/adr/0008-account-vault.md), [0011](../architecture/adr/0011-authentication-strategy.md) | MM-060 | Integration with simulated identity server; provider checklist |
| FR-ACC-10 | Should | 5 | UC-12 | [0008](../architecture/adr/0008-account-vault.md), [0011](../architecture/adr/0011-authentication-strategy.md) | MM-061 | Integration with simulated identity server; provider checklist |
| FR-ACC-11 | Could | 5 | UC-12 | [0008](../architecture/adr/0008-account-vault.md), [0011](../architecture/adr/0011-authentication-strategy.md) | MM-062 | Integration with simulated identity server; provider checklist |
| FR-ACC-12 | Must | 2 | UC-12 | [0010](../architecture/adr/0010-connection-management.md) | MM-009 | Protocol faults |
| FR-ACC-14 | Must | 1 | UC-12 | [0008](../architecture/adr/0008-account-vault.md), [0011](../architecture/adr/0011-authentication-strategy.md) | MM-010 | Protocol faults |
| FR-ACC-13 | Could | 7 | UC-12 | [0008](../architecture/adr/0008-account-vault.md), [0011](../architecture/adr/0011-authentication-strategy.md) | MM-083 | Protocol faults |
| FR-READ-01 | Must | 2 | UC-01, UC-02 | [0004](../architecture/adr/0004-mailkit-behind-mail-module.md), [0006](../architecture/adr/0006-message-references.md) | MM-020 | Integration |
| FR-READ-02 | Should | 2 | UC-01 | [0004](../architecture/adr/0004-mailkit-behind-mail-module.md), [0006](../architecture/adr/0006-message-references.md) | MM-020 | Integration |
| FR-READ-03 | Must | 2 | UC-01, UC-02, UC-13 | [0004](../architecture/adr/0004-mailkit-behind-mail-module.md), [0006](../architecture/adr/0006-message-references.md) | MM-022 | Integration |
| FR-READ-04 | Must | 2 | UC-02, UC-09 | [0004](../architecture/adr/0004-mailkit-behind-mail-module.md), [0006](../architecture/adr/0006-message-references.md) | MM-022 | Integration |
| FR-READ-05 | Must | 2 | UC-02, UC-08 | [0004](../architecture/adr/0004-mailkit-behind-mail-module.md), [0006](../architecture/adr/0006-message-references.md) | MM-022 | Integration |
| FR-READ-06 | Must | 2 | UC-01, UC-08 | [0004](../architecture/adr/0004-mailkit-behind-mail-module.md), [0006](../architecture/adr/0006-message-references.md) | MM-022 | Integration |
| FR-READ-07 | Must | 2 | UC-03 | [0004](../architecture/adr/0004-mailkit-behind-mail-module.md), [0006](../architecture/adr/0006-message-references.md) | MM-023 | Unit with corpus |
| FR-READ-08 | Must | 2 | UC-03, UC-08, UC-13 | [0004](../architecture/adr/0004-mailkit-behind-mail-module.md), [0006](../architecture/adr/0006-message-references.md) | MM-024 | Integration |
| FR-READ-09 | Must | 2 | UC-03 | [0004](../architecture/adr/0004-mailkit-behind-mail-module.md), [0006](../architecture/adr/0006-message-references.md) | MM-024 | Integration |
| FR-READ-10 | Must | 2 | UC-01, UC-13 | [0004](../architecture/adr/0004-mailkit-behind-mail-module.md), [0006](../architecture/adr/0006-message-references.md) | MM-024 | Integration |
| FR-READ-11 | Must | 2 | UC-03 | [0004](../architecture/adr/0004-mailkit-behind-mail-module.md), [0006](../architecture/adr/0006-message-references.md) | MM-025 | Integration |
| FR-READ-12 | Should | 2 | UC-15 | [0004](../architecture/adr/0004-mailkit-behind-mail-module.md), [0006](../architecture/adr/0006-message-references.md) | MM-024 | Integration |
| FR-READ-13 | Should | 2 | UC-01, UC-08 | [0004](../architecture/adr/0004-mailkit-behind-mail-module.md), [0006](../architecture/adr/0006-message-references.md) | MM-022 | Integration |
| FR-READ-14 | Should | 4 | UC-04 | [0004](../architecture/adr/0004-mailkit-behind-mail-module.md), [0006](../architecture/adr/0006-message-references.md) | MM-054 | Integration with labelled mailbox |
| FR-READ-15 | Should | 2 | UC-03 | [0004](../architecture/adr/0004-mailkit-behind-mail-module.md), [0006](../architecture/adr/0006-message-references.md) | MM-023 | Unit with corpus |
| FR-READ-16 | Must | 2 | UC-02 | [0004](../architecture/adr/0004-mailkit-behind-mail-module.md), [0006](../architecture/adr/0006-message-references.md) | MM-021 | Full IMAP |
| FR-READ-18 | Must | 2 | UC-04, UC-17 | [0004](../architecture/adr/0004-mailkit-behind-mail-module.md), [0006](../architecture/adr/0006-message-references.md) | MM-022 | Integration |
| FR-READ-17 | Must | 2 | UC-02 | [0004](../architecture/adr/0004-mailkit-behind-mail-module.md), [0006](../architecture/adr/0006-message-references.md) | MM-020 | Protocol faults |
| FR-ATT-01 | Must | 2 | UC-05 | [0007](../architecture/adr/0007-server-side-capabilities.md) | MM-024 | Integration |
| FR-ATT-02 | Must | 2 | UC-05, UC-13, UC-15 | [0007](../architecture/adr/0007-server-side-capabilities.md) | MM-026 | Integration |
| FR-ATT-03 | Must | 2 | UC-05, UC-13 | [0007](../architecture/adr/0007-server-side-capabilities.md) | MM-026 | Unit with corpus |
| FR-ATT-04 | Must | 2 | UC-05 | [0007](../architecture/adr/0007-server-side-capabilities.md) | MM-026 | Unit with corpus |
| FR-ATT-05 | Should | 2 | UC-05 | [0007](../architecture/adr/0007-server-side-capabilities.md) | MM-026 | Integration |
| FR-ATT-06 | Won't | - | UC-05 | [0007](../architecture/adr/0007-server-side-capabilities.md) | - | - |
| FR-ATT-07 | Should | 3 | UC-06 | [0007](../architecture/adr/0007-server-side-capabilities.md) | MM-042 | Integration |
| FR-COMP-01 | Must | 3 | UC-06, UC-13 | [0009](../architecture/adr/0009-draft-first-sending.md) | MM-042 | Integration; provider checklist |
| FR-COMP-14 | Must | 3 | UC-06, UC-13 | [0009](../architecture/adr/0009-draft-first-sending.md) | MM-042 | Integration |
| FR-COMP-02 | Must | 3 | UC-06, UC-13 | [0009](../architecture/adr/0009-draft-first-sending.md) | MM-040 | Integration; provider checklist |
| FR-COMP-03 | Should | 3 | UC-06 | [0009](../architecture/adr/0009-draft-first-sending.md) | MM-040 | Integration; provider checklist |
| FR-COMP-04 | Should | 4 | UC-06 | [0009](../architecture/adr/0009-draft-first-sending.md) | MM-053 | Integration |
| FR-COMP-05 | Must | 3 | UC-06 | [0009](../architecture/adr/0009-draft-first-sending.md) | MM-040 | Integration |
| FR-COMP-06 | Could | - | UC-06 | [0009](../architecture/adr/0009-draft-first-sending.md) | - | Integration |
| FR-COMP-07 | Should | 6 | UC-11 | [0009](../architecture/adr/0009-draft-first-sending.md) | MM-073 | Integration |
| FR-COMP-13 | Could | 6 | UC-11 | [0009](../architecture/adr/0009-draft-first-sending.md) | - | Integration |
| FR-COMP-08 | Should | 6 | UC-11 | [0009](../architecture/adr/0009-draft-first-sending.md) | MM-072 | MCP contract; client checklist |
| FR-COMP-09 | Should | 6 | UC-11 | [0009](../architecture/adr/0009-draft-first-sending.md) | MM-070 | Protocol faults |
| FR-COMP-10 | Should | 6 | UC-11 | [0009](../architecture/adr/0009-draft-first-sending.md) | MM-071 | Protocol faults |
| FR-COMP-11 | Should | 6 | UC-11 | [0009](../architecture/adr/0009-draft-first-sending.md) | MM-070 | Protocol faults |
| FR-COMP-12 | Won't | - | - | [0009](../architecture/adr/0009-draft-first-sending.md) | - | - |
| FR-ORG-01 | Should | 4 | UC-07 | [0004](../architecture/adr/0004-mailkit-behind-mail-module.md), [0007](../architecture/adr/0007-server-side-capabilities.md) | MM-050 | Protocol faults; integration |
| FR-ORG-02 | Should | 4 | UC-07, UC-08 | [0004](../architecture/adr/0004-mailkit-behind-mail-module.md), [0007](../architecture/adr/0007-server-side-capabilities.md) | MM-051 | Protocol faults; integration |
| FR-ORG-03 | Should | 4 | UC-07 | [0004](../architecture/adr/0004-mailkit-behind-mail-module.md), [0007](../architecture/adr/0007-server-side-capabilities.md) | MM-051 | Protocol faults; integration |
| FR-ORG-04 | Should | 4 | UC-07 | [0004](../architecture/adr/0004-mailkit-behind-mail-module.md), [0007](../architecture/adr/0007-server-side-capabilities.md) | MM-052 | Protocol faults; integration |
| FR-ORG-05 | Should | 4 | UC-07, UC-08 | [0004](../architecture/adr/0004-mailkit-behind-mail-module.md), [0007](../architecture/adr/0007-server-side-capabilities.md) | MM-050 | Protocol faults; integration |
| FR-ORG-06 | Should | 4 | UC-07 | [0004](../architecture/adr/0004-mailkit-behind-mail-module.md), [0007](../architecture/adr/0007-server-side-capabilities.md) | MM-050 | Protocol faults; integration |
| FR-ORG-07 | Could | - | UC-07 | [0004](../architecture/adr/0004-mailkit-behind-mail-module.md), [0007](../architecture/adr/0007-server-side-capabilities.md) | - | Protocol faults; integration |
| FR-ORG-08 | Won't | - | - | [0004](../architecture/adr/0004-mailkit-behind-mail-module.md), [0007](../architecture/adr/0007-server-side-capabilities.md) | - | - |
| FR-CLI-01 | Must | 1 | UC-12 | [0003](../architecture/adr/0003-modular-monolith.md) | MM-010 | Process test |
| FR-CLI-02 | Must | 2 | UC-12 | [0003](../architecture/adr/0003-modular-monolith.md) | MM-027 | Process test |
| FR-CLI-03 | Must | 3 | UC-12 | [0003](../architecture/adr/0003-modular-monolith.md) | MM-043 | Process test |
| FR-ADV-01 | Won't | - | UC-02 | [0001](../architecture/adr/0001-local-stdio-imap-server.md), [0012](../architecture/adr/0012-no-local-mail-copy.md) | - | - |
| FR-ADV-02 | Won't | - | UC-02 | [0001](../architecture/adr/0001-local-stdio-imap-server.md), [0012](../architecture/adr/0012-no-local-mail-copy.md) | - | - |
| FR-ADV-03 | Won't | - | UC-01 | [0001](../architecture/adr/0001-local-stdio-imap-server.md), [0012](../architecture/adr/0012-no-local-mail-copy.md) | - | - |
| FR-ADV-04 | Won't | - | UC-08 | [0001](../architecture/adr/0001-local-stdio-imap-server.md), [0012](../architecture/adr/0012-no-local-mail-copy.md) | - | - |
| FR-ADV-05 | Won't | - | - | [0001](../architecture/adr/0001-local-stdio-imap-server.md), [0012](../architecture/adr/0012-no-local-mail-copy.md) | - | - |
| FR-ADV-06 | Won't | - | - | [0001](../architecture/adr/0001-local-stdio-imap-server.md), [0012](../architecture/adr/0012-no-local-mail-copy.md) | - | - |
| FR-ADV-07 | Could | - | UC-12 | [0001](../architecture/adr/0001-local-stdio-imap-server.md), [0012](../architecture/adr/0012-no-local-mail-copy.md) | - | - |
| FR-ADV-08 | Won't | - | - | [0001](../architecture/adr/0001-local-stdio-imap-server.md), [0012](../architecture/adr/0012-no-local-mail-copy.md) | - | - |

## Security requirements

| Requirement | Priority | Phase | Threats | ADR | Work items | Test |
|---|---|---|---|---|---|---|
| SEC-01 | Must | 1 | T-01, T-02, T-04, T-15 | [0007](../architecture/adr/0007-server-side-capabilities.md) | MM-008, MM-011, MM-029, MM-049 | Permission matrix; attacker client |
| SEC-02 | Must | 1 | T-01, T-11 | [0007](../architecture/adr/0007-server-side-capabilities.md) | MM-011 | MCP contract |
| SEC-03 | Must | 1 | T-11 | [0007](../architecture/adr/0007-server-side-capabilities.md) | MM-003, MM-008 | Launch settings test |
| SEC-04 | Must | 1 | T-05, T-10 | [0008](../architecture/adr/0008-account-vault.md) | MM-003, MM-007, MM-049 | Leakage test |
| SEC-05 | Must | 1 | T-05 | [0008](../architecture/adr/0008-account-vault.md) | MM-010 | Leakage test |
| SEC-06 | Must | 1 | T-11 | [0008](../architecture/adr/0008-account-vault.md) | MM-003, MM-007 | Launch settings test |
| SEC-07 | Must | 1 | T-08 | [0004](../architecture/adr/0004-mailkit-behind-mail-module.md) | MM-009, MM-010, MM-070 | Protocol faults (TLS) |
| SEC-08 | Must | 2 | T-01 | [0005](../architecture/adr/0005-mcp-sdk-dual-era.md) | MM-022, MM-024, MM-026, MM-029, MM-040, MM-042, MM-072 | MCP contract |
| SEC-09 | Must | 2 | T-01, T-06 | [0005](../architecture/adr/0005-mcp-sdk-dual-era.md) | MM-023, MM-029 | Unit with corpus; fuzz |
| SEC-10 | Must | 2 | T-06 | [0005](../architecture/adr/0005-mcp-sdk-dual-era.md) | MM-023, MM-029 | Network test |
| SEC-11 | Must | 2 | T-07 | [0007](../architecture/adr/0007-server-side-capabilities.md) | MM-026, MM-049 | Unit with corpus; fuzz |
| SEC-12 | Must | 3 | T-02, T-07 | [0007](../architecture/adr/0007-server-side-capabilities.md) | MM-042, MM-049 | Unit |
| SEC-13 | Must | 2 | T-09 | [0010](../architecture/adr/0010-connection-management.md) | MM-023, MM-029 | Fuzz; performance |
| SEC-14 | Must | 1 | T-10 | [0012](../architecture/adr/0012-no-local-mail-copy.md) | MM-011 | Leakage test |
| SEC-15 | Must | 3 | T-02, T-12 | [0009](../architecture/adr/0009-draft-first-sending.md) | MM-040, MM-074 | Transcript test |
| SEC-16 | Must | 2 | T-04 | [0004](../architecture/adr/0004-mailkit-behind-mail-module.md) | MM-028, MM-051, MM-052 | Transcript test |
| SEC-17 | Should | 6 | T-02, T-12 | [0009](../architecture/adr/0009-draft-first-sending.md) | MM-072, MM-074 | Unit; transcript test |
| SEC-18 | Should | 6 | T-02, T-13 | [0009](../architecture/adr/0009-draft-first-sending.md) | MM-072, MM-074 | MCP contract; client checklist |
| SEC-19 | Should | 6 | T-12 | [0009](../architecture/adr/0009-draft-first-sending.md) | MM-071, MM-074 | Transcript test |
| SEC-20 | Must | 2 | T-01 | [0001](../architecture/adr/0001-local-stdio-imap-server.md) | MM-024 | Process test |
| SEC-21 | Should | 4 | T-04 | [0007](../architecture/adr/0007-server-side-capabilities.md) | MM-050 | Transcript test |
| SEC-22 | Must | 3 | T-14 | [0002](../architecture/adr/0002-dotnet-10-self-contained.md) | MM-012, MM-044 | CI checks |
| SEC-23 | Must | 1 | T-11 | [0001](../architecture/adr/0001-local-stdio-imap-server.md) | MM-011 | Process test |
| SEC-24 | Must | 1 | T-01, T-10 | [0005](../architecture/adr/0005-mcp-sdk-dual-era.md) | MM-011 | Leakage test |
| SEC-25 | Should | 6 | T-02, T-12 | [0009](../architecture/adr/0009-draft-first-sending.md) | MM-070, MM-074 | Transcript test |
| SEC-26 | Must | 3 | T-10 | [0012](../architecture/adr/0012-no-local-mail-copy.md) | MM-041 | Leakage test |
| SEC-27 | Should | 5 | T-05 | [0011](../architecture/adr/0011-authentication-strategy.md) | MM-060 | Integration with simulated identity server |

## Non-functional requirements

| Requirement | Priority | Phase | ADR | Work items | Verification |
|---|---|---|---|---|---|
| NFR-PERF-01 | Must | 1 | [0002](../architecture/adr/0002-dotnet-10-self-contained.md), [0012](../architecture/adr/0012-no-local-mail-copy.md) | MM-005 | Timed process test on three operating systems |
| NFR-PERF-02 | Must | 2 | [0002](../architecture/adr/0002-dotnet-10-self-contained.md), [0012](../architecture/adr/0012-no-local-mail-copy.md) | MM-030 | Performance test, scripted server and Dovecot |
| NFR-PERF-03 | Must | 2 | [0005](../architecture/adr/0005-mcp-sdk-dual-era.md), [0010](../architecture/adr/0010-connection-management.md) | MM-009, MM-022 | Stalled-server test |
| NFR-PERF-04 | Must | 2 | [0005](../architecture/adr/0005-mcp-sdk-dual-era.md), [0010](../architecture/adr/0010-connection-management.md) | MM-011, MM-022 | Property test over generated mailboxes |
| NFR-PERF-05 | Must | 3 | [0005](../architecture/adr/0005-mcp-sdk-dual-era.md), [0010](../architecture/adr/0010-connection-management.md) | MM-048 | CI check |
| NFR-RES-01 | Must | 2 | [0002](../architecture/adr/0002-dotnet-10-self-contained.md) | MM-005, MM-030 | Performance test |
| NFR-REL-01 | Must | 2 | [0010](../architecture/adr/0010-connection-management.md) | MM-004, MM-028, MM-029 | Full fault script of the test server |
| NFR-REL-02 | Must | 2 | [0010](../architecture/adr/0010-connection-management.md) | MM-009 | Fault test |
| NFR-REL-03 | Must | 3 | [0010](../architecture/adr/0010-connection-management.md) | MM-042 | Fault test at each protocol step |
| NFR-REL-04 | Must | 1 | [0010](../architecture/adr/0010-connection-management.md) | MM-011 | Process test on three operating systems |
| NFR-REL-05 | Should | 3 | [0010](../architecture/adr/0010-connection-management.md) | MM-048 | Nightly soak test before releases |
| NFR-CONC-01 | Must | 2 | [0010](../architecture/adr/0010-connection-management.md) | MM-004, MM-009 | Concurrency test |
| NFR-CONC-02 | Must | 3 | [0010](../architecture/adr/0010-connection-management.md) | MM-041 | Multi-process test |
| NFR-SCAL-01 | Must | 2 | [0012](../architecture/adr/0012-no-local-mail-copy.md) | MM-030 | Performance test |
| NFR-PORT-01 | Must | 3 | [0002](../architecture/adr/0002-dotnet-10-self-contained.md) | MM-044, MM-080, MM-081, MM-082 | CI on Windows, Linux and macOS; arm64 smoke tests |
| NFR-COMP-01 | Must | 1 | [0005](../architecture/adr/0005-mcp-sdk-dual-era.md) | MM-005 | Protocol tests per version |
| NFR-COMP-02 | Must | 3 | [0005](../architecture/adr/0005-mcp-sdk-dual-era.md) | MM-046 | Recorded checklist |
| NFR-USE-01 | Must | 3 | [0008](../architecture/adr/0008-account-vault.md) | MM-047 | Three observed first-time users |
| NFR-USE-02 | Should | 3 | [0008](../architecture/adr/0008-account-vault.md) | MM-043 | Manual checklist |
| NFR-USE-03 | Must | 2 | [0008](../architecture/adr/0008-account-vault.md) | MM-011 | Test that every error code has a documented next step |
| NFR-OBS-01 | Must | 1 | [0005](../architecture/adr/0005-mcp-sdk-dual-era.md) | MM-011 | Process test |
| NFR-PRIV-01 | Must | 1 | [0012](../architecture/adr/0012-no-local-mail-copy.md) | MM-011 | Network capture test |
| NFR-PRIV-02 | Must | 2 | [0012](../architecture/adr/0012-no-local-mail-copy.md) | MM-030 | Folder inspection after the test suite |
| NFR-MAINT-01 | Must | 1 | [0003](../architecture/adr/0003-modular-monolith.md), [0004](../architecture/adr/0004-mailkit-behind-mail-module.md) | MM-002 | Build and architecture test |
| NFR-TEST-01 | Must | 1 | [0004](../architecture/adr/0004-mailkit-behind-mail-module.md) | MM-002, MM-006 | CI on a fork |

## Use case coverage

| Use case | Requirements |
|---|---|
| UC-01 Triage: summarize unread mail and point out what matters | FR-READ-01, FR-READ-02, FR-READ-03, FR-READ-06, FR-READ-10, FR-READ-13 |
| UC-02 Search past correspondence | FR-READ-01, FR-READ-03, FR-READ-04, FR-READ-05, FR-READ-16, FR-READ-17 |
| UC-03 Understand a conversation and extract facts, citing the message | FR-READ-07, FR-READ-08, FR-READ-09, FR-READ-11, FR-READ-15 |
| UC-04 Find messages that still need a reply, from me or from others | FR-READ-14, FR-READ-18 |
| UC-05 Collect attachments for analysis | FR-ATT-01, FR-ATT-02, FR-ATT-03, FR-ATT-04, FR-ATT-05 |
| UC-06 Draft a reply or follow-up for review | FR-ATT-07, FR-COMP-01, FR-COMP-14, FR-COMP-02, FR-COMP-03, FR-COMP-04, FR-COMP-05, FR-COMP-06 |
| UC-07 Organize the mailbox: flag, move, archive, trash | FR-ORG-01, FR-ORG-02, FR-ORG-03, FR-ORG-04, FR-ORG-05, FR-ORG-06, FR-ORG-07 |
| UC-08 Process newsletters: digest, then file | FR-READ-05, FR-READ-06, FR-READ-08, FR-READ-13, FR-ORG-02, FR-ORG-05 |
| UC-09 Work across several accounts with different permissions | FR-ACC-01, FR-ACC-05, FR-ACC-06, FR-ACC-08, FR-READ-04 |
| UC-10 Combine mail with a repository or local files | Same tools as UC-02, UC-03 and UC-05; the AI client combines the results |
| UC-11 Send a reviewed message without leaving the assistant | FR-COMP-07, FR-COMP-13, FR-COMP-08, FR-COMP-09, FR-COMP-10, FR-COMP-11 |
| UC-12 Set up, check and repair an account | FR-ACC-02, FR-ACC-03, FR-ACC-04, FR-ACC-05, FR-ACC-07, FR-ACC-09, FR-ACC-10, FR-ACC-11, FR-ACC-12, FR-ACC-14, FR-ACC-13, FR-CLI-01, FR-CLI-02, FR-CLI-03, FR-ADV-07 |
| UC-13 Press-material workflow (below) | FR-READ-03, FR-READ-08, FR-READ-10, FR-ATT-02, FR-ATT-03, FR-COMP-01, FR-COMP-14, FR-COMP-02 |
| UC-14 Build a dated timeline or evidence list from mail | Same tools as UC-02 and UC-03 |
| UC-15 Summarize machine-generated mail: backup, monitoring and DMARC reports. Compressed reports are saved; the AI client must unpack them | FR-READ-12, FR-ATT-02 |
| UC-16 Compare document versions received over time, such as price lists or contracts | Same tools as UC-02 and UC-05 |
| UC-17 Keep own contacts and follow-up notes in private files, and let skills combine them with mail ([setup](../architecture/skills-and-private-data.md)) | FR-READ-18 |

## Totals

| Must | Should | Could | Won't | All |
|---|---|---|---|---|
| 77 | 31 | 6 | 10 | 124 |
