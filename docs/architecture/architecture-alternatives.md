# Architecture alternatives

## Code structure

| Option | For | Against | Verdict |
|---|---|---|---|
| **Modular monolith, one project** | Few files to navigate; modules checked by tests; one package | Boundaries need an architecture test rather than the compiler | **Recommended** |
| Clean Architecture, four or more projects | Familiar, compiler-enforced layers | The "domain" here is thin: most behaviour is IMAP behaviour. Adds mapping and interfaces with one implementation | No |
| Vertical slices, feature folders | Tools are natural slices | Shared search, cleaning and connection rules carry the risk and must not be duplicated per slice | Partly: one class per tool |
| Ports and adapters | Good test seams | Useful at the edges only | Partly: vault, clock, approval |
| Provider plug-ins | Ready for Graph and Gmail | No second provider exists; guesses would be wrong | No |

Reconsider when a second mail backend is approved, or when the project passes roughly 15,000 lines (a judgement).

## Connections

| Option | For | Against | Verdict |
|---|---|---|---|
| New connection per call | Simple, no shared state | Signing in every time is slow and may trigger throttling | No |
| One per account | Simple | One slow search blocks everything | No |
| One per MCP session | - | Sessions no longer exist in the specification | No |
| **Small pool per account, exclusive leases** | Parallel work within provider limits | Needs careful disposal | **Recommended**, maximum 2 |

## Transport

| Option | Verdict |
|---|---|
| **stdio** | **Until 1.0.** Works in every target client, opens no port |
| Local HTTP | No. Other programs and web pages may reach it; needs tokens and origin checks |
| Remote HTTP | No. Requires OAuth, tenancy and holding other people's credentials |

Remote hosting would need its own threat model. It would keep credentials away from the agent, which is safer in one respect, but the server would become a shared target.

## Runtime and packaging

| Option | For | Against | Verdict |
|---|---|---|---|
| **Self-contained packages per platform, plus a portable one** | Works without a matching runtime; recommended by Microsoft for MCP servers | Estimated 40 to 55 MB per platform | **Recommended** |
| Native AOT | Probably faster start, much smaller | One build per operating system; open MSAL and SQLite issues | Stay compatible; decide after MM-005 and phase 5 |
| Portable only | Small | Fails if the runtime is missing | Fallback only |
| .NET 11 | Newest | Same support end date, shorter reach | No |

## Advanced functionality

Each was evaluated against a simple test: does a v0.1 use case fail without it?

| Function | Value | Cost and risk | Verdict |
|---|---|---|---|
| SQLite cache with full-text search, synchronization | High for very large archives or poor server search | Second copy of private mail, encryption question, synchronization logic, AOT issue | Not before measurements show that server search is inadequate |
| Semantic search | Good for vague questions | Needs the index, a model, more disk | After the index, if ever |
| IMAP IDLE, change detection | Notices | The process lives only with its client; pushes untrusted content toward an agent | No |
| Classification | Sorting newsletters | The AI client already does it | No |
| Deduplication | Gmail labels, several accounts | Small | Mark duplicates within a search result by `Message-ID`; never hide them |
| Conversation reconstruction | Essential for UC-03 | Moderate | **In v0.1** |
| Waiting-for-reply detection | Everyday value; not seen among the features we reviewed | Moderate; must read Sent as well | Phase 4 |
| Address book, follow-up list | Everyday value | Personal data to store and protect; duplicates what files and skills can do | Not in the server; kept in the user's [private files](skills-and-private-data.md) |
| Automated processing | Convenience | Lets a stranger start an agent | No |

## Build or contribute

Covered in the [market analysis](../discovery/market-analysis.md#contribute-instead-of-building).
