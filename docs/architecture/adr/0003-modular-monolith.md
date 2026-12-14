# ADR-0003: Modular monolith in one project

Status: Proposed · Date: 2026-12-14

**Context.** One maintainer, a limited number of tools, one mail backend.

**Decision.** One executable project with the modules Accounts, Policy, Mail, Content, Tools and Cli. Architecture tests enforce the permitted dependencies.

**Alternatives.** Clean Architecture with several projects; plug-in architecture. See [alternatives](../architecture-alternatives.md#code-structure).

**Consequences.** Quick to understand for people and AI agents. Module limits hold only while the architecture test is kept.

**Reconsider when** a second backend is approved, or a library package is requested.
