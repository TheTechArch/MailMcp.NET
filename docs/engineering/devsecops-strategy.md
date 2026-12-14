# DevSecOps and open-source engineering

Evidence: [R6 §5](../discovery/research/06-engineering.md). Sized for one maintainer working with AI agents.

## Pipeline

```mermaid
flowchart LR
  PR[Pull request] --> B[Build and format, warnings as errors]
  B --> T[Tests on Windows, Linux, macOS]
  T --> I[Dovecot and GreenMail]
  B --> Q[CodeQL, dependency audit, secret scan]
  I --> H{Human approval}
  Q --> H
  H --> M[main]
  M --> TAG[Version tag by a person]
  TAG --> PK[Package all platforms]
  PK --> A[SBOM, checksums, provenance]
  A --> E{Approve release environment}
  E --> N[NuGet, GitHub Release, MCP registry]
```

## Choices

| Topic | Choice | Reason |
|---|---|---|
| Branches | Short branches, squash merge to `main` | Simple history |
| Protection | Ruleset: pull request, passing checks, no force push, protected `v*` tags. **Agents use a separate GitHub App or bot account** without rights to merge, tag, change rules or approve releases; the owner is required reviewer for `main` and for the `release` environment | GitHub cannot tell the owner from an agent that uses the owner's login, and authors cannot approve their own pull requests. Without a separate identity the human gate does not exist |
| Commit style | Conventional Commits for the pull request title | Readable change log; no further enforcement |
| Versions | Semantic Versioning; MinVer reads the tag | No version file to maintain |
| Dependencies | Central versions, lock files, restore in locked mode | Repeatable builds |
| Updates | Dependabot, weekly, grouped; Renovate if its known lock-file faults get in the way | Built in |
| Vulnerabilities | NuGet audit on pull requests, weekly and before release. **Any** severity fails for MailKit, MimeKit, AngleSharp, MSAL and the MCP SDK; high and critical for the rest. Exceptions are dated and reviewed. The two mail-library flaws cited in the threat model were rated only medium. Follow MailKit and MimeKit advisories directly, since one was missing from the global database | Mail parsing is the exposed part |
| Static analysis | .NET analyzers, trimming and AOT analyzers, CodeQL default setup | Free and sufficient |
| Secrets | GitHub secret scanning with push protection | Free for public repositories |
| Actions | Pinned by full commit hash, plus GitHub's workflow lock file if generally available | Supply chain |
| SBOM | CycloneDX, one format | Enough for users and tools |
| Provenance | GitHub artifact attestations for every published file | Verifiable origin without own keys |
| Releases | Immutable releases: create draft, add files, publish | Files cannot be replaced later |
| NuGet | Trusted publishing with a protected `release` environment | No stored key |
| Repeatable builds | Deterministic compilation and SourceLink. Bit-identical packages are a goal, not a promise | Reasonable effort |
| OpenSSF Scorecard | Run it; do not chase the score | A single maintainer cannot satisfy the human-review check |

**Avoided test libraries:** FluentAssertions 8 (paid licence for commercial use) and Moq (earlier privacy complaints). Use xUnit's own assertions and hand-written fakes.

## Licences

Project: Apache-2.0, proposed in [ADR-0013](../architecture/adr/0013-apache-licence.md). All planned runtime dependencies are MIT or Apache-2.0. A CI check allows only MIT, Apache-2.0 and BSD for runtime packages. Self-contained packages include third-party notices.

## Community

| Topic | Approach |
|---|---|
| Contributions | `CONTRIBUTING.md` on one page: build, test, requirement or issue reference. No contributor agreement; Apache-2.0 §5 covers contributions |
| Conduct | Contributor Covenant |
| Bugs | Form asking for `mailmcp doctor` output, provider, client. Warns against pasting mail content or passwords |
| Features | Form asking for the use case first |
| Security reports | Private GitHub reporting; `SECURITY.md` promises acknowledgement within 7 days and supports the latest minor version. It links to the residual risks, so known limits are not reported as flaws |
| AI-written contributions | Welcome, declared, and held to the same tests. The submitter answers for them |

No bots for stale issues, no committees, no separate governance document until there are several maintainers.

## Releases and breaking changes

- Before 1.0: minor versions may break, always listed first in the release notes.
- **Public interface:** tool names, arguments, result fields, error codes, reference format, capability names, commands and exit codes. Log text and internal classes are not included.
- After 1.0: announce one minor version ahead and keep the old form until the next major version.
- Security fixes are released as soon as they are ready, for the latest minor version.
- A bad release is unlisted on NuGet and followed by a new version. Files are never replaced.

## Documentation upkeep

- Every pull request that changes a public interface updates its document in the same change.
- CI checks links and that every identifier exists (MM-002).
- Tool reference pages are generated from the code once it exists; the catalog then keeps only the reasoning.
- Provider and client facts carry a date. Review them before each release.
