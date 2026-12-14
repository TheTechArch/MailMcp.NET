# ADR-0011: App passwords first, then Microsoft OAuth, Gmail on hold

Status: Proposed · Date: 2026-12-14

**Context.** Fastmail, iCloud, Yahoo, Zoho, Proton Bridge and ordinary hosts work with passwords or app passwords. Outlook.com requires OAuth. Microsoft's managed policy prevents users from approving IMAP for a new application. Google's AI Tools Addendum, effective 2027-02-01, may or may not cover IMAP.

**Decision.**
1. v0.1: password and app password.
2. Phase 5: OAuth with browser sign-in for Outlook.com using a project client ID; Microsoft 365 by administrator approval or the user's client ID. Device code is a fallback.
3. Gmail: no preset and no claim of support until Google's position is known. Never a shared Google client ID, and never another application's client ID.

**Alternatives.** OAuth first (delays the first release for the hardest providers); Graph first (does not avoid administrator approval).

**Consequences.** The first release excludes Outlook.com and does not promote Gmail. This fits the positioning, because connectors already serve those users.

**Reconsider when** Google answers, or Microsoft changes its policy.
