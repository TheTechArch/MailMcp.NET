# MailMcp.NET documentation

Status: **building a read-only pilot** (2026-12-14). What the owner has approved is in the [decision register](planning/decision-register.md); everything else here is still a proposal.

`MailMcp.NET` and the command `mailmcp` are **working names**. Both collide with existing products ([D-01](planning/decision-register.md)).

## Start here

1. [Executive summary](discovery/executive-summary.md): the whole proposal in a few pages
2. [Decision register](planning/decision-register.md): what needs your approval
3. [MVP definition](planning/mvp-definition.md): what would be built first

## How the documents relate

```mermaid
flowchart TD
  R[Research notes R1-R6] --> M[Market analysis]
  R --> P[Provider compatibility]
  R --> E[Protocol analyses]
  M --> V[Product vision]
  V --> U[Personas and use cases: UC]
  U --> F[Functional requirements: FR]
  U --> N[Non-functional requirements: NFR]
  T[Threat model: T] --> S[Security requirements: SEC]
  P --> F
  E --> A[Architecture overview and ADRs]
  F --> A
  N --> A
  S --> A
  A --> C[MCP tool catalog]
  F --> B[Backlog: MM]
  S --> B
  N --> B
  B --> RM[Roadmap and MVP]
  F --> X[Traceability matrix]
  S --> X
  N --> X
  B --> X
```

## Where each fact lives

Each subject has one home. Other documents link to it.

| Subject | Home |
|---|---|
| Vision, audience, positioning | [product-vision](discovery/product-vision.md) |
| Competitors, gaps, name check | [market-analysis](discovery/market-analysis.md) |
| Personas and use cases (`UC`) | [personas-and-use-cases](discovery/personas-and-use-cases.md) |
| Assumptions (`A`) and open questions (`Q`) | [assumptions-and-open-questions](discovery/assumptions-and-open-questions.md) |
| Questions for possible users | [interview-guide](discovery/interview-guide.md) |
| What the independent reviews changed | [review-summary](discovery/review-summary.md) |
| Evidence and sources (`R1`-`R6`) | [research-sources](discovery/research-sources.md) |
| What the product does (`FR`) | [functional-requirements](requirements/functional-requirements.md) |
| How well it does it (`NFR`) | [non-functional-requirements](requirements/non-functional-requirements.md) |
| What it must prevent (`SEC`) | [security-requirements](requirements/security-requirements.md) |
| Provider facts and support tiers | [provider-compatibility](requirements/provider-compatibility.md) |
| Requirement to work item to test | [requirements-traceability](requirements/requirements-traceability.md) |
| Structure, components, failure handling | [architecture-overview](architecture/architecture-overview.md) |
| Options considered | [architecture-alternatives](architecture/architecture-alternatives.md) |
| Decisions and reasons (`ADR`) | [adr/](architecture/adr/README.md) |
| IMAP, SMTP and MIME behaviour | [email-protocol-analysis](architecture/email-protocol-analysis.md) |
| MCP specification and clients | [mcp-protocol-analysis](architecture/mcp-protocol-analysis.md) |
| Tool contracts | [mcp-tool-catalog](architecture/mcp-tool-catalog.md) |
| Using it with skills, contacts and follow-up notes | [skills-and-private-data](architecture/skills-and-private-data.md) |
| Sign-in and secrets | [authentication-and-credentials](architecture/authentication-and-credentials.md) |
| Threats (`T`) and residual risk | [threat-model](architecture/threat-model.md) |
| Tests | [testing-strategy](engineering/testing-strategy.md) |
| CI, releases, community | [devsecops-strategy](engineering/devsecops-strategy.md) |
| Packaging and onboarding | [distribution-strategy](engineering/distribution-strategy.md) |
| Working with AI agents | [ai-development-workflow](engineering/ai-development-workflow.md) |
| First release | [mvp-definition](planning/mvp-definition.md) |
| Phases | [product-roadmap](planning/product-roadmap.md) |
| Work items (`MM`) | [prioritized-backlog](planning/prioritized-backlog.md) |
| Project risks (`RK`) | [risk-register](planning/risk-register.md) |
| Decisions for the owner (`D`) | [decision-register](planning/decision-register.md) |

## Conventions

- Identifiers are stable. A dropped requirement is marked withdrawn; its number is never reused.
- **Verified** means read at the source on the stated date, or tested. **Assumption** and **recommendation** are labelled as such. Nothing in this phase was tested against a live mailbox.
- Provider support is called *documented* until an integration test proves it, and only then *demonstrated*.
