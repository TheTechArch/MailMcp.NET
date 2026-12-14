# Email MCP servers: market and name check

Date: 2026-12-14. Discovery only; nothing was installed or run.

**Labels.** VERIFIED = read on this date at the linked source. Vendor and README statements are verified as *claims*, not tested. INFERRED = my conclusion. Stars, licence and dates come from `gh api repos/{owner}/{repo}`, so the repo link is the source.

## Bottom line

1. The niche is occupied, but not by a clear winner. Several .NET IMAP MCP servers exist; all are small. INFERRED from §3.
2. **The name is badly taken.** NuGet `MailMcp` is already a .NET IMAP MCP server whose tool command is `mailmcp`. Three live services also call themselves MailMCP. See §6.
3. Multi-account, threading, OAuth, read-only mode and prompt-injection warnings are not differentiators on their own. Each has good prior art.
4. The best-supported openings are safe defaults, OS-keystore secrets on all platforms, and a maintained .NET distribution through NuGet (§5).

## 1. Open-source IMAP/SMTP servers

All rows VERIFIED (repo metadata plus README, and docs where linked).

| Project | Stars | Lang / licence | Last push / release | Auth | Secrets |
|---|---|---|---|---|---|
| [Wh1isper/mcp-email-server](https://github.com/Wh1isper/mcp-email-server) | 434 | Python, BSD-3 | 12-13 / 1.20.2 | Password or app password; [no OAuth, so no Outlook/M365](https://mcp-email-server.wh1isper.top/providers/) | macOS keyring; [plaintext in SQLite on Windows and Linux](https://github.com/Wh1isper/mcp-email-server/blob/main/docs/security.md) |
| [codefuturist/email-mcp](https://github.com/codefuturist/email-mcp) | 181 | TypeScript, LGPL-3.0 | 11-16 / 0.6.0 | App password; OAuth2 "experimental" | TOML; keychain offered on macOS and Linux |
| [nikolausm/imap-mcp-server](https://github.com/nikolausm/imap-mcp-server) | 152 | TypeScript, MIT | 12-14 / 2.2.0 | Password; [OAuth still an open request](https://github.com/nikolausm/imap-mcp-server/issues/124) | AES-256-CBC file, key file beside it |
| [tecnologicachile/mail-mcp](https://github.com/tecnologicachile/mail-mcp) | 131 | Rust, MIT | 12-06 / 0.7.5 | Password and OAuth2; also Graph and EWS | Env vars, `.env` or TOML |
| [yunfeizhu/mcp-mail-server](https://github.com/yunfeizhu/mcp-mail-server) | 54 | TypeScript, MIT | 12-10 / 2.2.0 | Password only | Env vars |
| [leeguooooo/mail-use](https://github.com/leeguooooo/mail-use) | 48 | JavaScript, MIT | 12-14 / 4.0.2 | App password (OAuth not checked) | `~/.config/mailbox/auth.json`; encryption not checked |
| [n24q02m/email](https://github.com/n24q02m/email) | 41 | TypeScript, Apache-2.0 | 12-14 / 1.52.0 | App password; bundled Outlook device-code sign-in | Env vars or accounts file; token file mode 0600 |
| [marlinjai/email-mcp](https://github.com/marlinjai/email-mcp) | 28 | TypeScript, MIT | 12-14 / 1.11.0 | Gmail and Outlook OAuth, iCloud, IMAP | AES-256-GCM file |
| [MarimerLLC/adjutant](https://github.com/MarimerLLC/adjutant) | 29 | **C#**, MIT | 12-13 / 2.2.1 | See §3 | See §3 |
| [Albretsen/MCPEmails](https://github.com/Albretsen/MCPEmails) | 15 | TypeScript, AGPL-3.0 | 12-14 / 1.0.4 | OAuth and app password | AES-256-GCM in database |

Nearby, with a different shape (VERIFIED metadata): [TKasperczyk/thunderbird-mcp](https://github.com/TKasperczyk/thunderbird-mcp) (509 stars, works through Thunderbird), [gopkg-dev/damail](https://github.com/gopkg-dev/damail) (228, self-hosted mail hub), [adecubed/gigamail](https://github.com/adecubed/gigamail) (38, desktop app plus MCP).

### Safety and features (README or docs claims, VERIFIED as claims)

| Project | Server-side limits | Send control | Threads / batch |
|---|---|---|---|
| Wh1isper | [`allowed_mutations`](https://github.com/Wh1isper/mcp-email-server/blob/main/docs/configuration.md) global or per account; `[]` blocks mail writes. Default enables all five classes | Empty recipient allowlist disables sending | Threaded replies; multi-UID delete and move |
| codefuturist | `MCP_EMAIL_READ_ONLY` unregisters mailbox-write tools; off by default | Rate limit, scheduling | Bulk operations |
| nikolausm | `IMAP_MCP_READ_ONLY` or a tool allowlist; only those tools register | Dry run | Thread search; bulk delete with dry run |
| tecnologicachile | Separate IMAP-write, draft and SMTP-write switches | Off until enabled. [v0.7.0 fixed a Graph send path that skipped the switch](https://github.com/tecnologicachile/mail-mcp/issues/45) | Threading, bulk |
| n24q02m | Draft-only mode removes move and trash, and refuses them if called | Interactive MCP confirmation for send and trash, on by default | Threaded replies |
| marlinjai | README says it has **no** read-only switch; left to the client | Forwarding-rule allowlist; attachments limited to one folder | Batch up to 1,000 on Gmail |
| mail-use | Not checked | Mutations are dry-run until `--confirm`; MCP tools use the same defaults | Bulk by sender or subject |
| yunfeizhu | Attachment path allowlists | Not checked | Up to 200 UIDs per batch, UIDVALIDITY checked |

### Notable open issues (VERIFIED)

- Wh1isper: [compose tools accept any local path as an attachment](https://github.com/Wh1isper/mcp-email-server/issues/256); [Windows secrets in plaintext](https://github.com/Wh1isper/mcp-email-server/issues/257).
- codefuturist: [socket timeout crashes the process](https://github.com/codefuturist/email-mcp/issues/57); [orphaned stdio processes](https://github.com/codefuturist/email-mcp/issues/60); [memory leak](https://github.com/codefuturist/email-mcp/issues/55); [PR backlog](https://github.com/codefuturist/email-mcp/issues/68).
- nikolausm: [forward drops attachments](https://github.com/nikolausm/imap-mcp-server/issues/238); [base64 images reach the model and crowd out text](https://github.com/nikolausm/imap-mcp-server/issues/229).

### Adoption (VERIFIED)

Last-month downloads: [`mcp-email-server` 27,413](https://pypistats.org/api/packages/mcp-email-server/recent) on PyPI; [`@codefuturist/email-mcp` 4,864](https://api.npmjs.org/downloads/point/last-month/@codefuturist/email-mcp) and [`imap-mcp-server` 4,029](https://api.npmjs.org/downloads/point/last-month/imap-mcp-server) on npm. Download counts include automation.

## 2. Gmail and Microsoft 365

### First-party

| Offering | State |
|---|---|
| **Google Gmail MCP** | VERIFIED. Remote server at `gmailmcp.googleapis.com`. [30 tools, including `send_message`, `reply` and `forward`](https://developers.google.com/workspace/gmail/api/reference/mcp). [Needs a Google Cloud project and your own OAuth client; warns about prompt injection](https://developers.google.com/workspace/gmail/api/guides/configure-mcp-server). The pages do not say whether it is preview or GA. |
| **Microsoft Work IQ MCP** | VERIFIED. One endpoint with [generic tools over Graph-style paths, Entra ID auth](https://learn.microsoft.com/en-us/microsoft-365-copilot/extensibility/work-iq/mcp/overview) (updated 2026-11-18). Microsoft [announced GA for June 16 with consumption billing](https://devblogs.microsoft.com/microsoft365dev/work-iq-production-ready-intelligence-for-every-agent/). Personal accounts are not addressed there. |
| **Anthropic Gmail connector** | VERIFIED. [Reads, drafts, sends, replies, forwards, labels; opens attachments up to about 12 MB](https://support.claude.com/en/articles/10166901-use-google-workspace-connectors). |
| **Anthropic Microsoft 365 connector** | VERIFIED. [All plans; sends mail; supports personal Outlook.com accounts on Free to Ultra](https://claude.com/docs/connectors/microsoft/365.md). Cannot attach files to drafts or forward mail with attachments. Work accounts need Entra admin approval. |

INFERRED: for a Claude user with only Gmail or Outlook, the built-in connectors are the default choice. Our case is strongest for other IMAP providers, several mailboxes at once, other MCP clients, and local control.

### Community (VERIFIED metadata)

| Project | Stars | Note |
|---|---|---|
| [taylorwilsdon/google_workspace_mcp](https://github.com/taylorwilsdon/google_workspace_mcp) | 3,661 | Python, MIT, 2.10.2. Own OAuth client, `--read-only`, sandboxed file reads, explicit injection warning |
| [Softeria/ms-365-mcp-server](https://github.com/Softeria/ms-365-mcp-server) | 1,218 | TypeScript, MIT, 0.205.1. MSAL, `--read-only`, scope limits |
| [GongRzhe/Gmail-MCP-Server](https://github.com/GongRzhe/Gmail-MCP-Server) | 1,169 | **Archived**; last push 2025-08-06; 70 open issues and PRs |
| [ryaker/outlook-mcp](https://github.com/ryaker/outlook-mcp) | 467 | JavaScript, no detected licence, last push 2026-03-30 |

## 3. .NET email MCP servers

GitHub searches for C# with "email mcp", "mail mcp" and "imap mcp" returned dozens of repos, nearly all with 0 to 4 stars. The relevant ones (VERIFIED metadata and README):

| Project | Stars | What it covers | Gap |
|---|---|---|---|
| [MarimerLLC/adjutant](https://github.com/MarimerLLC/adjutant) | 29 | MIT, v2.2.1. M365, Outlook.com, Gmail, IMAP/SMTP, EWS, calendar, contacts. CLI, web admin, stdio and HTTP, installers for Windows, Linux and macOS | IMAP is app-password only. [`emailRead` also grants delete and move](https://github.com/MarimerLLC/adjutant#per-account-permissions), and everything is granted by default. [Tool docs](https://github.com/MarimerLLC/adjutant/blob/main/docs/mcp-tools.md) list no draft or thread tool. [Google tokens stored as plaintext JSON](https://github.com/MarimerLLC/adjutant/blob/main/docs/security.md) |
| [fathomise/MailFathom](https://github.com/fathomise/MailFathom) | 23 | AGPL-3.0, v0.8.0. IMAP synced to PostgreSQL, semantic search, hardened containers | Server deployment; pre-1.0 and says it may break compatibility |
| [LukasMerzOrg/postfach-mcp](https://github.com/LukasMerzOrg/postfach-mcp) | 0 | MIT, v1.0.1. **Strongest safety design found** (below) | Remote container needing a public HTTPS URL; no local desktop path described |
| [shahabmokhtari/awesome-imap-mcp](https://github.com/shahabmokhtari/awesome-imap-mcp) | 0 | MIT, .NET 10 + MailKit. 44 tools, SQLite cache, undo queue, web setup, Gmail/Outlook/Yahoo OAuth, binaries for three OSes | Only a March 2026 `snapshot` prerelease. Key derives from the machine ID unless a passphrase is set |
| [msiggi/SharpBoxAI](https://github.com/msiggi/SharpBoxAI) | 0 | MIT. IMAP read and organise, stdio and HTTP | No sending, by design |
| [djdelaney/Mailvec](https://github.com/djdelaney/Mailvec) | 0 | MIT, v0.12.2. Local archive search | One account, Docker, pull-only |
| [InfoTechBridge/email-mcp](https://github.com/InfoTechBridge/email-mcp) | 0 | MIT. MailKit, 16 tools | Credentials in `appsettings.json` |
| [yury-opolev/email-mcp](https://github.com/yury-opolev/email-mcp) | 0 | BSD-3. Gmail API; DPAPI on Windows | No IMAP yet |
| [sjkp/MailMcp](https://github.com/sjkp/MailMcp) | 0 | IMAP read, search and move; on NuGet | No SMTP tools seen; last push 2025-08-03; no licence detected |

**Postfach already does** (README claims): mail content only inside an `untrusted_content` field; hidden HTML text stripped and counted; SPF/DKIM/DMARC verdicts; send and delete off by default; sending only from a reviewed draft, with a single-use token bound to the draft's content hash; recipient allowlist; audit log. We cannot claim these ideas as new.

**NuGet** (VERIFIED through the [search API](https://azuresearch-usnc.nuget.org/query?q=imap&packageType=McpServer&prerelease=true)): package type `McpServer` returns **0** hits for "imap" and 0 for "outlook". For "gmail" it returns [`GmailMcp`](https://www.nuget.org/packages/GmailMcp) 0.0.9 and an outbound messaging tool. Package IDs `adjutant`, `awesome-imap-mcp`, `postfach`, `sharpboxai` and `mailfathom` return 404.

INFERRED: ".NET IMAP MCP server" is not a free niche. "Maintained, general-purpose .NET IMAP/SMTP MCP server installable from NuGet" looks free.

## 4. Hosted and commercial

VERIFIED as vendor claims, except where noted.

| Service | Offer |
|---|---|
| [MCPEmails](https://mcpemails.com/) | Free (1 inbox, 150 actions a month), $9, $19 and $39 a month. Per-inbox send approval, idempotency keys. AGPL source |
| [mailmcp.ai](https://mailmcp.ai/) | Free for 2 mailboxes; €49 a year hosted; €19 one-time self-hosted. Sending off by default, per-mailbox allowlist and hourly cap. [Prebuilt bundles under a commercial licence](https://github.com/kojott/mailmcp-dist) |
| [mailmcp.io](https://mailmcp.io/) | Free (1 mailbox, 5 calls a day) plus a Pro tier. Any IMAP/SMTP, CalDAV, hosted in France |
| [mailmcp.org](https://mailmcp.org/) | Free hosted service, [MIT source](https://github.com/VictorMinemu/mailmcp). IMAP, POP3, SMTP. States the operator holds the decryption key |
| [Nylas MCP](https://developer.nylas.com/docs/dev-guide/mcp/) | 40 tools; sends need a separate confirm call |
| [Zapier Gmail MCP](https://zapier.com/mcp/gmail), [Composio](https://composio.dev/toolkits/nylas_mcp) | Seen in search results only; not read |

**Crowding.** The [official registry](https://registry.modelcontextprotocol.io/v0/servers?search=mail) returned 727 entries matching "mail" (latest versions). Many are unrelated, such as marketing or postal mail. Across my "mail", "imap" and "outlook" searches, 73 of 762 distinct entries mention IMAP in the name or the first 90 characters of the description.

## 5. Gaps

| Gap | Evidence | Who already does it well |
|---|---|---|
| **Safe defaults** | Wh1isper, codefuturist and Adjutant enable writes by default; marlinjai has no read-only switch | Postfach, tecnologicachile |
| **OS keystore on every platform** | Wh1isper uses plaintext on Windows and Linux; codefuturist offers no Windows keystore; nikolausm keeps the key beside the data | None of the IMAP servers I read documents it for mail passwords on all three OSes. Adjutant does for Microsoft tokens |
| **Generic IMAP OAuth** | Missing in Wh1isper, yunfeizhu, nikolausm and Adjutant's IMAP provider; experimental in codefuturist | tecnologicachile, awesome-imap-mcp |
| **Outbound attachment limits** | Wh1isper issue 256; opt-in at tecnologicachile | marlinjai, yunfeizhu |
| **Structural injection defence** | Requested at [Wh1isper](https://github.com/Wh1isper/mcp-email-server/issues/290) and [nikolausm](https://github.com/nikolausm/imap-mcp-server/issues/240) | Postfach |
| **Send approval outside the model** | Many rely on client prompts. A token returned to the model shows what is being sent, not that a person agreed (INFERRED) | n24q02m (MCP prompt), MCPEmails (dashboard) |
| **Every send path behind one policy check** | tecnologicachile issue 45 | Not assessed elsewhere |
| **Long-running reliability** | codefuturist issues 55, 57 and 60 | Not assessed elsewhere |

**Do not market as unique:** multi-account, threaded replies, batch operations, read-only mode, dry run, stdio plus HTTP, provider auto-detection, "cross-platform", "local-first".

**Credible position (INFERRED):** a small .NET server, read-only until told otherwise, with per-account permissions checked in one place, secrets in DPAPI, Keychain or Secret Service, MCP-level confirmation for sends, and `dnx` or `dotnet tool` installation.

## 6. Name check

| Place | Result (VERIFIED) |
|---|---|
| **NuGet `MailMcp`** | **Taken.** [1.0.0 to 1.0.3](https://api.nuget.org/v3-flatcontainer/mailmcp/index.json), owner `sjkp`, 828 downloads, listed, last published 2025-08-03. A .NET IMAP MCP server |
| **Command `mailmcp`** | **Taken** by that package: [`ToolCommandName` is `mailmcp`](https://github.com/sjkp/MailMcp/blob/HEAD/MailMcp.csproj) |
| NuGet `MailMcp.NET`, `MailMcp-NET`, `MailMcpNet`, `MailMcp.Server`, `MailMcp.Core`, `MailMcp.Cli`, `MailMcp.Tool` | 404, so no published package |
| npm `mailmcp` | Taken, [0.1.0](https://registry.npmjs.org/mailmcp), an email MCP server from July 2025 |
| npm `mail-mcp`, `mailmcp.net` | 404 |
| PyPI `mailmcp` | 404. [`mail-mcp`](https://pypi.org/project/mail-mcp/) is taken (email MCP server) |
| GitHub org `mailmcp` | [Taken](https://github.com/mailmcp), created 2026-09-10 |
| GitHub repos | At least 20 named `mailmcp` in some casing. `TheTechArch/MailMcp.NET` exists, last pushed today; presumably this project (INFERRED) |
| MCP registry | `ai.mailmcp/mailmcp` and `io.mailmcp/mailmcp` both listed |
| Domains | `mailmcp.ai`, `mailmcp.io` and `mailmcp.org` are all live email MCP products |
| Homebrew | No core formula. A [third-party tap](https://github.com/whitesticker/homebrew-mailmcp) ships a `mailmcp` cask |
| Docker Hub | 0 results for `mailmcp` |
| winget | No publisher folder under `m` starting with "mailmcp"; package names were not searched |

### ".NET" in the name

- VERIFIED: Microsoft's guidelines say not to use its brand assets in a product or app name, and allow truthful compatibility statements ([source](https://www.microsoft.com/en-us/legal/intellectualproperty/trademarks)). That page does not mention ".NET". INFERRED: low practical risk, but the descriptive form "X, an email MCP server for .NET" is safer. Not legal advice.
- VERIFIED: NuGet may deny [prefix reservations](https://learn.microsoft.com/en-us/nuget/nuget-org/id-prefix-reservation) that do not clearly identify the owner, and advises against generic words. INFERRED: `MailMcp.*` would be hard to reserve while another owner holds `MailMcp`.
- INFERRED: `.NET` looks like a file extension or domain, so the command, folders and config keys would need another form anyway. Users would also confuse `MailMcp.NET` with `MailMcp`, since both are .NET IMAP MCP servers.

**Recommendation (INFERRED):** choose a distinct name before the first publish. If the name must stay, use a different command and do not publish under `MailMcp`. Asking the owner of `MailMcp` to transfer it is possible, but the domains and other products would still collide.

## Could not verify

- Whether Google's Gmail MCP server is preview or GA, and whether it downloads attachments.
- Current Work IQ prices, and whether it accepts personal Microsoft accounts.
- Any runtime behaviour. Safety claims come from READMEs and docs; I read source only for `sjkp/MailMcp` (partly).
- Cells marked "Not checked" in §1, and Zapier, Composio and AgentMail details. Pricing blogs disagreed, so I left those prices out.
- mailmcp.io's monthly Pro price, which the page did not state clearly.
- Trademark registrations for "MailMCP". No trademark database was searched.
- Completeness of "the 10 most significant": based on GitHub search by stars, one web search and the registry. Projects not matching those terms could be missing.

## Sources

Every link above was the source for its claim. Main query endpoints:

- GitHub: `gh search repos` for "imap mcp", "email mcp server", "mail mcp", "gmail mcp", "outlook mcp", "mailmcp", plus C#-only searches; `gh api repos/...` for metadata, READMEs, docs and issues
- https://api.nuget.org/v3-flatcontainer/mailmcp/index.json
- https://api.nuget.org/v3/registration5-gz-semver2/mailmcp/index.json
- https://azuresearch-usnc.nuget.org/query?q=mailmcp&prerelease=true
- https://registry.modelcontextprotocol.io/v0/servers?search=mail (also `imap`, `outlook`; `version=latest`)
- https://registry.npmjs.org/mailmcp
- https://pypi.org/pypi/mail-mcp/json
- https://hub.docker.com/v2/search/repositories/?query=mailmcp
- https://formulae.brew.sh/api/formula/mailmcp.json (404)
- https://github.com/microsoft/winget-pkgs/tree/master/manifests/m

## Addendum: alternative names

Queried 2026-12-14, after the main note. HTTP status from `api.nuget.org/v3-flatcontainer/{name}/index.json`, `registry.npmjs.org/{name}` and `pypi.org/pypi/{name}/json` (404 means no published package), plus `registry.modelcontextprotocol.io/v0/servers?search={name}`, `gh api users/{name}` and `gh search repos {name}`.

| Name | NuGet | npm | PyPI | MCP registry | GitHub account | GitHub repositories found |
|---|---|---|---|---|---|---|
| maillatch | 404 | 404 | 404 | none | none | none |
| maillantern | 404 | 404 | 404 | none | none | none |
| mailpostern | 404 | 404 | 404 | none | none | none |
| letterlatch | 404 | 404 | 404 | none | none | 1 |
| brevkasse | 404 | 404 | 404 | none | none | 1 |
| inboxsteward | 404 | 404 | 404 | none | none | 1 |
| inboxwarden | 404 | 404 | 404 | none | taken | 2 |
| mailsteward | 404 | 404 | 404 | none | taken | several |
| mailwarden | 404 | 200 | 404 | listed | taken | several |
| postbud | 404 | 200 | 404 | none | taken | several |
| postern | 404 | 200 | 200 | none | taken | several |

Not checked: domains, trademarks, app stores.
