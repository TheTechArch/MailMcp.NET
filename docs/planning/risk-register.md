# Risk register

Project and product risks. Security threats are in the [threat model](../architecture/threat-model.md). P = probability, I = impact (L, M, H); both are judgements.

| ID | Risk | P | I | Response | Warning sign |
|---|---|---|---|---|---|
| RK-01 | The field is crowded and the project is not noticed | H | M | Narrow positioning, complete one workflow well, register early. Success as a showcase does not depend on reach | Few outside issues after 6 months |
| RK-02 | Name conflict | H | H | Rename before publishing (D-01) | - |
| RK-03 | Google applies its rule to IMAP | M | H | No Gmail promise; point to Google's server; ask (Q-01) | Enforcement from 2027-02-01 |
| RK-04 | Microsoft tightens consent or retires IMAP | M | M | OAuth only; own client ID possible; Graph as an option | Microsoft message centre |
| RK-05 | MCP or its SDK changes incompatibly again | M | M | Use a small part of the protocol; contract tests; one module uses the SDK | New specification candidate |
| RK-06 | Clients differ from their documentation | H | M | Spike MM-005, checklist per release | Issues naming one client |
| RK-07 | macOS Keychain works poorly with an unsigned program | M | M | Spike MM-003; signed self-contained build | Repeated permission prompts |
| RK-08 | MailKit 5 is new and behaves unexpectedly | M | M | Spike MM-004; pin version; own locking and checks | Upstream issues |
| RK-09 | A public security incident involving this project | L | H | Safe defaults, honest limits, private reporting, fast releases | Reports, dependency advisories |
| RK-10 | Users overestimate the protection | H | H | Residual risks in the README, during setup and in permission texts | Questions such as "is it safe with shell access?" |
| RK-11 | One maintainer: overload or absence | H | M | Small scope, automation, documented decisions | Unanswered reports |
| RK-12 | Large amounts of plausible but wrong AI-written code | M | H | Requirements first, independent review, transcript tests, small pull requests | Review becomes a formality |
| RK-13 | Too much process for a small project | M | M | These documents are the maximum; remove what is not used | Documents out of date |
| RK-14 | Server search is too slow or inaccurate | M | M | Measure on Dovecot (MM-030) and at real providers (MM-046); index as a later option | Search times over 10 s |
| RK-15 | Packages are too large or start too slowly | M | L | Measure in MM-005; AOT as a later option | Start-up timeouts |
| RK-17 | More providers launch their own MCP servers, as Fastmail, Google and Microsoft have | H | M | Strength lies in several providers at once, own hosts and local control; check demand in MM-013 | Announcements by iCloud, Yahoo, Proton or Zoho |
| RK-16 | App passwords are withdrawn by providers | L | H | OAuth groundwork in phase 5 | Provider announcements |
