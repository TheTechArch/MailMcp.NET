# ADR-0005: Official MCP C# SDK 2.x, no connection state

Status: Proposed · Date: 2026-12-14

**Context.** The specification of 2026-07-28 removed sessions and the handshake. Clients of both generations are in use. SDK 2.x supports both.

**Decision.** Use `ModelContextProtocol` 2.4.1 or later. Keep no state per connection: cursors and references carry what is needed. Rely on tools alone; everything else has a fallback. Register tools explicitly. Keep tracing off.

**Alternatives.** SDK 1.x (older specification); own implementation (no benefit).

**Consequences.** Handlers that ask for approval run twice and must not act before the answer is validated. State passed through the client is treated as attacker-controlled (SEC-18). Tests must cover both generations.

**Reconsider when** target clients have dropped the older protocol versions.
