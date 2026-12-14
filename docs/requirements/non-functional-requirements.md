# Non-functional requirements

All figures are **proposed targets**. Nothing has been measured yet. Spike MM-005 supplies the first real numbers, after which each target is confirmed or changed through the [decision register](../planning/decision-register.md).

**Reference setup:** GitHub-hosted Linux runner, 300,000 generated messages in one folder, 50 ms added round-trip delay. The *scripted server* measures our own overhead and memory. *Dovecot* measures search on a real mail server. Neither predicts a commercial provider, so the provider checklist records real search times too.

| ID | Area | Priority | Phase | Requirement | Verification |
|---|---|---|---|---|---|
| NFR-PERF-01 | Startup | Must | 1 | From process start to answered tool list: p95 under 2 s, with no network access | Timed process test on three operating systems |
| NFR-PERF-02 | Search | Must | 2 | A full page of compact results from 300,000 messages with a date filter: p95 under 5 s on Dovecot, of which at most 1 s is our overhead. Text search is measured and reported without a target | Performance test, scripted server and Dovecot |
| NFR-PERF-03 | Tool call duration | Must | 2 | Every call ends within 25 s, including time spent waiting for a connection. It returns partial results with a cursor that has moved forward, or the error `timeout`. Exceptions: one very large attachment, drafts with attachments, and sending | Stalled-server test |
| NFR-PERF-04 | Result size | Must | 2 | The result's JSON is at most 16 KiB in UTF-8. It is sent twice, as structured content and as text; MM-005 measures how each client counts this | Property test over generated mailboxes |
| NFR-PERF-05 | Tool definitions | Must | 3 | Serialized definitions at most 12 KB for v0.1 and 24 KB for the full set | CI check |
| NFR-RES-01 | Memory | Must | 2 | At most 150 MB resident when idle and 300 MB while saving a 25 MB attachment or searching the reference mailbox. An oversized structure reply, header reply or MCP message stays under 300 MB too, or ends the connection | Performance test |
| NFR-REL-01 | Reliability | Must | 2 | No server, network or message fault ends the process | Full fault script of the test server |
| NFR-REL-02 | Recovery | Must | 2 | The next call after a dropped connection succeeds without restart. Reads, and changes for which no changing command has been sent yet, are retried once at most | Fault test |
| NFR-REL-03 | Write safety | Must | 3 | After the first changing command has been sent, nothing is retried automatically; an uncertain outcome is reported as `unknown` | Fault test at each protocol step |
| NFR-REL-04 | Shutdown | Must | 1 | The process ends within 5 s after standard input closes, leaving no child processes | Process test on three operating systems |
| NFR-REL-05 | Long running | Should | 3 | 24 hours of mixed calls without connection leaks and with memory growth under 20 MB after warm-up | Nightly soak test before releases |
| NFR-CONC-01 | Concurrency | Must | 2 | 10 parallel calls complete or return `busy`, using at most 2 connections per account and process; saving attachments never blocks reading | Concurrency test |
| NFR-CONC-02 | Several processes | Must | 3 | Two server processes on one account do not corrupt local state | Multi-process test |
| NFR-SCAL-01 | Scale | Must | 2 | 10 accounts, 1,000 folders per account, 300,000 messages per folder | Performance test |
| NFR-PORT-01 | Platforms | Must | 3 | win-x64, win-arm64, linux-x64, linux-arm64, osx-arm64. Intel Mac through the framework-dependent package | CI on Windows, Linux and macOS; arm64 smoke tests |
| NFR-COMP-01 | MCP versions | Must | 1 | Works with protocol 2026-07-28 and with 2025-11-25 and 2025-06-18 clients | Protocol tests per version |
| NFR-COMP-02 | MCP clients | Must | 3 | Search, read, save and draft are demonstrated on current Claude Code, Claude Desktop, Codex and VS Code before each release. UC-13 in full, where the AI also reads saved files, on at least two of them | Recorded checklist |
| NFR-USE-01 | Onboarding | Must | 3 | First successful search within 5 minutes and 4 commands, starting with .NET installed and an app password at hand. The time from a machine without .NET is recorded too, without a target | Three observed first-time users |
| NFR-USE-02 | Accessible CLI | Should | 3 | No meaning carried by colour alone; works with screen readers; `NO_COLOR` respected; complete without mouse or animation | Manual checklist |
| NFR-USE-03 | Error messages | Must | 2 | Every error states what failed and what to do next, for both person and assistant | Test that every error code has a documented next step |
| NFR-OBS-01 | Observability | Must | 1 | Logs go to standard error with a call ID, duration and result code; standard output carries only MCP messages | Process test |
| NFR-PRIV-01 | Privacy | Must | 1 | No telemetry, and no network contact except configured mail and sign-in servers and the certificate checks those connections require | Network capture test |
| NFR-PRIV-02 | Data at rest | Must | 2 | No mail content is stored locally except files the user asked to save | Folder inspection after the test suite |
| NFR-MAINT-01 | Maintainability | Must | 1 | Warnings are errors; nullable analysis on; only the mail component references MailKit | Build and architecture test |
| NFR-TEST-01 | Testability | Must | 1 | All automated tests run without a real mailbox or secrets | CI on a fork |

**Availability.** The server runs only while a client uses it, so an uptime figure has no meaning. NFR-REL covers the equivalent need.

**Scalability** means large mailboxes and several accounts for one person. Serving many users from one instance is outside scope.
