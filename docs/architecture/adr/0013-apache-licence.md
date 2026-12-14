# ADR-0013: Apache-2.0 licence

Status: Proposed · Date: 2026-12-14

**Context.** All planned runtime dependencies use MIT or Apache-2.0. The project wants wide use and outside contributions.

**Decision.** Apache-2.0, with a third-party notice file in self-contained packages.

**Alternatives.**

| Licence | Assessment |
|---|---|
| MIT | Shortest and best known; no explicit patent grant. Also a good choice |
| **Apache-2.0** | Explicit patent grant and contribution terms; same as the MCP SDK package |
| MPL-2.0 | Changes to files must be shared; little benefit here |
| AGPL-3.0 | Discourages closed hosted versions, but also many companies; Docker's MCP catalog does not accept GPL |

**Consequences.** Others may build closed products on the code. This is not legal advice.

**Reconsider** before accepting outside contributions; changing afterwards needs their consent.
