# ADR-0002: .NET 10, self-contained packages, AOT-ready

Status: Proposed · Date: 2026-12-14

**Context.** .NET 8 and 9 reached end of support on 2026-11-10. .NET 10 and 11 both end on 2028-11-14. Microsoft recommends self-contained, non-AOT packages for MCP servers on NuGet.

**Decision.** Target `net10.0` only and allow roll-forward to newer major versions. Publish self-contained packages per platform plus a portable one. Turn on the trimming and AOT analyzers from the first commit, but do not publish AOT builds yet.

**Alternatives.** .NET 11; several targets; AOT from the start.

**Consequences.** Estimated download of 40 to 55 MB. A later move to AOT stays possible because reflection-based registration and serialization are avoided from the beginning.

**Reconsider when** MM-005 shows slow start or excessive size, or the MSAL issue under AOT is resolved.
