# Research sources

Verified 2026-12-14 unless a note says otherwise.

## Evidence base

Six research notes hold the detailed findings, each with a source link beside every claim. Other documents cite them as `R1` to `R6`.

| Ref | Note | Covers |
|---|---|---|
| R1 | [Market and name](research/01-market.md) | Competing servers, first-party connectors, hosted services, name availability |
| R2 | [MCP](research/02-mcp.md) | Specification 2026-07-28, C# SDK, client behaviour, approvals, tool design |
| R3 | [Email protocols](research/03-email.md) | IMAP, SMTP, MIME, MailKit and MimeKit 5.1.0, test servers |
| R4 | [Providers](research/04-providers.md) | Hosts, sign-in, OAuth policies, limits, Graph versus IMAP |
| R5 | [Security](research/05-security.md) | Incidents, defences, approval mechanisms, credential stores, permission precedent |
| R6 | [Engineering](research/06-engineering.md) | .NET support, packaging, signing, DevSecOps, licences, agent instructions |

## How the research was done

- One AI research agent per note, working independently from official specifications, vendor documentation, source code, package indexes and GitHub metadata.
- The claims with the largest effect on strategy were fetched a second time by a separate agent: the Google Workspace AI Tools Addendum, its enforcement date, and Microsoft's managed consent policy. All three were confirmed.
- Name availability was queried a second time against NuGet, npm, PyPI, GitHub and the MCP registry, together with alternative names.

## Limitations

- **Nothing was run.** Client behaviour, MailKit behaviour and server capabilities come from documentation and source code. Items that need an experiment are listed as spikes in the [backlog](../planning/prioritized-backlog.md).
- **No mailbox was accessed.** The provider research opened unauthenticated connections to public IMAP and SMTP endpoints to read the greeting and capability lines. These are marked `O` (observed) in R4. Servers may advertise more after sign-in.
- Competitor safety claims are taken from their documentation, not tested.
- Some incident reports were read only as search summaries. R5 marks them `[S]`; re-read them before quoting them publicly.
- No trademark database was searched and no legal advice was obtained.
- This area changes quickly. Re-check client behaviour, provider policy and package versions before acting on them if more than about three months have passed.
