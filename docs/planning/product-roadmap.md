# Product roadmap

No dates: order and exit criteria only. Work items are in the [backlog](prioritized-backlog.md).

```mermaid
flowchart LR
  P0[0 Discovery] --> P1[1 Foundations]
  P1 --> P2[2 Reading]
  P2 --> P3[3 Drafts and v0.1]
  P3 --> P4[4 Organizing, v0.2]
  P3 --> P5[5 OAuth, v0.3]
  P4 --> P6[6 Sending, v0.4]
  P5 --> P6
  P6 --> P7[7 Distribution and v1.0]
  P7 -.-> P8[8 On demand]
```

Phases 4 and 5 can swap places, depending on what v0.1 users ask for.

## Changes to the suggested progression

| Suggested | Now | Reason |
|---|---|---|
| 1 Server foundation, 3 Multi-account and secure configuration | Merged in 1 | References, permissions and secrets depend on accounts |
| 5 Drafting and SMTP | Split into 3 (drafts) and 6 (sending) | Very different risk |
| 4 Organization | After drafting | Main use case does not need it |
| 7 Public distribution | Basic distribution in 3 | A release nobody can install teaches nothing |
| 8 Advanced functionality | Only on demand | No proven need |

## Phase 0: Discovery

| | |
|---|---|
| Objective | A sound basis for decisions |
| Scope, deliverables | These documents |
| Exit | User conversations and the question to Adjutant are done (MM-013, MM-014), then the owner decides D-01 to D-06 |
| Complexity | Done, except for approval |

## Phase 1: Foundations

| | |
|---|---|
| Objective | Safe base, and answers to the largest technical unknowns |
| Scope | MM-001 to MM-012: spikes, vault, permissions, connections, account commands, MCP host |
| Deliverables | A program that stores an account, tests it and lists it in an MCP client |
| Depends on | D-01 to D-06 |
| Requirements | FR-ACC (Must), FR-CLI-01, SEC-01 to SEC-07, SEC-14, SEC-23, SEC-24 |
| Security | Permissions and secrets exist **before** any tool reads mail |
| Tests | Permission matrix, TLS faults, secret leakage, redirection |
| Exit | Spike reports reviewed by the owner; fault scripts pass on three systems; ADRs updated |
| Complexity | High: most unknowns are here |

## Phase 2: Reading

| | |
|---|---|
| Objective | Useful, economical and harmless reading |
| Scope | MM-020 to MM-030 |
| Deliverables | Six tools, client setup. Pilot with one provider and one client, used by the maintainer and a few others, not published |
| Depends on | Phase 1 |
| Requirements | FR-READ (except 14), FR-ATT-01 to FR-ATT-05, FR-CLI-02, SEC-08 to SEC-11, SEC-13, SEC-16, SEC-20 |
| Security | First contact with hostile content: cleaning, limits, safe files |
| Tests | Corpus, fuzzing, real servers, performance |
| Exit | Performance targets measured; attacker client fails to exceed permissions; flags unchanged; owner reviews the pilot and confirms the content of v0.1 |
| Complexity | High |

## Phase 3: Drafts and first public release

| | |
|---|---|
| Objective | Complete UC-13 and publish v0.1 |
| Scope | MM-040 to MM-049 |
| Deliverables | `mail_create_draft`, `doctor`, release process, documentation, **v0.1** |
| Depends on | Phase 2, D-01 |
| Requirements | FR-COMP-01 to FR-COMP-03, FR-COMP-05, FR-ATT-07, FR-CLI-03, SEC-12, SEC-15, SEC-22, SEC-26 |
| Security | Manipulated drafts, attached files, supply chain |
| Tests | Draft in several mail programs, client and provider checklists, soak test |
| Exit | [MVP release criteria](mvp-definition.md#release-criteria) |
| Complexity | Medium |

## Phase 4: Organizing (v0.2)

| | |
|---|---|
| Objective | Tidy a mailbox without losing anything |
| Scope | MM-050 to MM-054 |
| Deliverables | Six tools, including the search for unanswered mail |
| Depends on | Phase 3 |
| Requirements | FR-ORG (Should), FR-COMP-04, FR-READ-14, SEC-16, SEC-21 |
| Security | First changes to existing mail; threat model review before start |
| Tests | Transcripts for every combination of MOVE and UIDPLUS; interruption after each command |
| Exit | No test scenario loses or permanently deletes a message |
| Complexity | Medium to high |

## Phase 5: OAuth (v0.3)

| | |
|---|---|
| Objective | Reach users whose provider requires OAuth |
| Scope | MM-060 to MM-062 |
| Deliverables | Outlook.com; Microsoft 365 with conditions; decision on Gmail |
| Depends on | Phase 3, D-09. Q-01 blocks only the Gmail item, MM-062 |
| Requirements | FR-ACC-09 to FR-ACC-11, SEC-27 |
| Security | Token storage and renewal, sign-in callback, narrow permissions |
| Tests | Simulated identity server; manual test accounts |
| Exit | 14 days of unattended use with a test account |
| Complexity | High, mostly outside our control |

## Phase 6: Sending (v0.4)

| | |
|---|---|
| Objective | Send a reviewed draft without surprises |
| Scope | MM-070 to MM-074 |
| Deliverables | `mail_send_draft`, allowlist, limits, approval |
| Depends on | Phase 3, D-07. A client used by non-developers supports elicitation for local servers, or developers clearly ask for sending. Phases 4 and 5 recommended |
| Requirements | FR-COMP-07 to FR-COMP-11, SEC-17 to SEC-19, SEC-25 |
| Security | Highest risk in the product; independent review required |
| Tests | Interruption at every step, parallel sends, approval behaviour per client |
| Exit | No test scenario sends twice, to an unapproved recipient, or with changed content |
| Complexity | High |

## Phase 7: Wider distribution and 1.0

| | |
|---|---|
| Objective | Easy installation for people without .NET, and a stable interface |
| Scope | MM-080 to MM-084 |
| Deliverables | `.mcpb`, Homebrew, Scoop, winget, signing, **v1.0** |
| Depends on | Phase 3 at the earliest, D-11. Single items may move forward |
| Requirements | NFR-PORT-01, FR-ACC-13 |
| Security | Signing keys, review by stores |
| Tests | Clean machines per channel |
| Exit | Three months without a breaking change; no open finding rated high |
| Complexity | Medium |

## Phase 8: On demand

Candidates: Microsoft Graph, local index, hardened set-up with a separate user or container, HTML composition, password-manager commands. Each needs evidence from users, its own ADR, and a threat model review.
