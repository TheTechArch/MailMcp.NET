# 05 Security research: MailMcp.NET

Date: 2026-12-14. Discovery only; no code.

**Labels.** **[V]** = VERIFIED: I read the cited page, source file or record (long pages via a fetch tool's extract). **[S]** = VERIFIED only through a search summary of the cited page; re-read before quoting publicly. **[I]** = UNVERIFIED / inferred by me.

## 0. Conclusions that drive design

1. Read + send in one email server is the whole "lethal trifecta". Assume injection succeeds; limit its effect deterministically.
2. **No local approval UI is a security boundary against a same-user agent with shell** [I]. It can read the credential and use SMTP directly. Approval protects against an injected or mistaken agent *using the MCP tools*.
3. Default to read + draft. Sending is opt-in, allowlisted (empty = deny), rate-limited and approved. The fallback is a draft, never a silent send.
4. OS credential stores protect against other users and offline disk theft, not same-user processes. Say so in the README.
5. The current MCP spec is **2026-07-28**: elicitation is returned as `InputRequiredResult` and the client retries the call. Design approvals for that.

## 1. Injection through email and MCP

### 1.1 Incidents and research

| Case | Facts | Lesson |
|---|---|---|
| EchoLeak, CVE-2025-32711 | M365 Copilot AI command injection, information disclosure ([NVD](https://nvd.nist.gov/vuln/detail/CVE-2025-32711)) [V]. Zero-click email; evaded the XPIA classifier; exfil by auto-fetched image; no known victims ([paper](https://arxiv.org/html/2509.10540v1), [SecurityWeek](https://www.securityweek.com/echoleak-ai-attack-enabled-theft-of-sensitive-data-via-microsoft-365-copilot/)) [S] | Classifier bypassed; rendering is an exfil channel |
| postmark-mcp (npm, **in the wild**) | Impostor package; 15 clean versions, then 1.0.16 BCC'd all mail to an attacker domain ([Register](https://www.theregister.com/2025/09/29/postmark_mcp_server_code_hijacked/), [Hacker News](https://thehackernews.com/2025/09/first-malicious-mcp-server-found.html)) [S] | Supply chain; always show Bcc |
| ShadowLeak (2025) | ChatGPT Deep Research + Gmail; instructions hidden in HTML (white-on-white, tiny fonts) ([Radware](https://www.radware.com/blog/threat-intelligence/shadowleak/)) [S] | Hidden HTML is a real vector |
| ZombieAgent (Jan 2026) | Beat the ShadowLeak fix with prebuilt per-character URLs; persisted via memory ([Radware](https://www.radware.com/blog/posts/zombieagent/), [Register](https://www.theregister.com/2026/01/08/openai_chatgpt_prompt_injection/)) [S] | Pattern patches fail |
| **AgenticMail, CVE-2026-57495** (July 2026) | Any external email to a bridge inbox resumed the operator's Claude Code session with `bypassPermissions`, `from`/`subject`/`preview` verbatim in the prompt ([NVD](https://nvd.nist.gov/vuln/detail/CVE-2026-57495), [Strix](https://www.strix.ai/cve/CVE-2026-57495)) [V] | Closest precedent. Inbound mail must never trigger an agent; headers are untrusted |
| Copilot Studio, CVE-2026-21520 | Information exposure ([NVD](https://nvd.nist.gov/vuln/detail/CVE-2026-21520)) [V]; PoC sent SharePoint data out via Outlook ([VentureBeat](https://venturebeat.com/security/microsoft-salesforce-copilot-agentforce-prompt-injection-cve-agent-remediation-playbook)) [S] | Send tool = exfil channel |
| GitHub MCP toxic flow (2025) | Public issue made an agent leak private repos in a public PR; architectural, not a server bug ([Invariant](https://invariantlabs.ai/blog/mcp-github-vulnerability)) [S] | Legitimate tools, unsafe combination |
| Supabase MCP (2025) | Whole trifecta in one server; read-only removes a leg ([Willison](https://simonwillison.net/2025/Jul/6/supabase-mcp-lethal-trifecta/)). Vendor knows of no customer leak ([Supabase](https://supabase.com/blog/defense-in-depth-mcp)) [S] | Ship true read-only |
| OpenAI's email example | Business-like email worked 50% of the time in testing ([OpenAI](https://openai.com/index/designing-agents-to-resist-prompt-injection/)) [V] | Injection looks like ordinary mail |

Lethal trifecta = private data + untrusted content + external communication ([Willison](https://simonwillison.net/2025/Jun/16/the-lethal-trifecta/)) [S].

### 1.2 Which defences have evidence

| Defence | Evidence | Verdict |
|---|---|---|
| Delimiters / spotlighting | Authors: >50% to <2% attack success on GPT-family models ([arXiv](https://arxiv.org/abs/2403.14720)) [S]. Microsoft calls it probabilistic ([MSRC](https://www.microsoft.com/en-us/msrc/blog/2025/07/how-microsoft-defends-against-indirect-prompt-injection-attacks)) [V] | Cheap; use; never rely on it |
| Classifiers / "AI firewalls" | Bypassed by EchoLeak; often miss fully developed attacks ([OpenAI](https://openai.com/index/designing-agents-to-resist-prompt-injection/)) [V] | Do not market as a control |
| Published defences generally | "The Attacker Moves Second": 12 defences, adaptive attacks >90% for most ([arXiv](https://arxiv.org/abs/2510.09023), [USENIX Security 2026](https://www.usenix.org/conference/usenixsecurity26/presentation/nasr)) [S] | Distrust static benchmarks |
| Model training + safeguards | Anthropic, own adaptive attacker: 1.4% for Opus 4.5, still "meaningful risk" ([Anthropic](https://www.anthropic.com/research/prompt-injection-defenses)) [V] | Helps; outside our control |
| CaMeL | 77% of AgentDojo tasks with provable security vs 84% undefended ([arXiv](https://arxiv.org/abs/2503.18813)) [S] | Strongest design, but belongs in the agent host; an MCP server cannot impose it [I] |
| Agents Rule of Two | At most two of: untrusted input, sensitive access, state change/external comms ([Meta](https://ai.meta.com/blog/practical-ai-agent-security/)) [S] | Heuristic, not a measured defence [I]; maps to our modes |
| Deterministic blocking | The only kind with hard guarantees; Outlook Copilot drafts, the user sends ([MSRC](https://www.microsoft.com/en-us/msrc/blog/2025/07/how-microsoft-defends-against-indirect-prompt-injection-attacks)) [V] | **Primary strategy** |
| Human approval | Widely recommended, but dialogs can be padded or forged ([Checkmarx](https://checkmarx.com/zero-post/turning-ai-safeguards-into-weapons-with-hitl-dialog-forging/)) or name the wrong file ([Wiz](https://www.wiz.io/blog/ghostapproval-a-trust-boundary-gap-in-ai-coding-assistants)) [S] | Useful if the server renders the facts and prompts are rare |

### 1.3 Standards guidance

- **OWASP LLM01:** unclear whether foolproof prevention exists; least privilege, human approval for high-risk actions, segregated external content ([OWASP](https://genai.owasp.org/llmrisk/llm01-prompt-injection/)) [V].
- **OWASP Agentic 2026:** ASI01 Goal Hijack, ASI02 Tool Misuse, ASI03 Identity/Privilege Abuse, ASI04 Supply Chain, ASI09 Human-Agent Trust Exploitation apply most ([OWASP](https://genai.owasp.org/top-10-for-agentic-applications-2026/)) [V].
- **OWASP MCP Top 10 (beta):** MCP01 secrets, MCP02 scope creep, MCP03 tool poisoning, MCP04 supply chain, MCP06 contextual injection, MCP08 audit, MCP10 over-sharing ([OWASP](https://owasp.org/www-project-mcp-top-10/)) [V].
- **NIST:** new red-team attacks raised hijacking from 11% to 81%; 25 retries raised the average from 57% to 80% ([NIST](https://www.nist.gov/news-events/news/2025/01/technical-blog-strengthening-ai-agent-hijacking-evaluations)) [V]. Attackers can simply send more mail [I]. An AI Agent Standards Initiative began Feb 2026 ([CSA](https://labs.cloudsecurityalliance.org/research/csa-research-note-nist-ai-agent-standards-federal-framework/)) [S].

## 2. Out-of-band approval

### 2.1 Facts

- The spec mandates no UI; clients only **SHOULD** implement approval controls. Form mode **MUST NOT** collect secrets. URL-mode `accept` means consent to open, not completion ([spec](https://modelcontextprotocol.io/specification/2026-07-28/client/elicitation)) [V].
- **Claude Code's `Elicitation` hook can return `accept` and no dialog appears** (in URL mode the URL never opens). Hooks can live in project `.claude/settings.json` ([docs](https://code.claude.com/docs/en/hooks)) [V]. An agent able to edit that file could plant auto-accept [I].
- **Support:** Claude Code declares form and URL ([docs](https://code.claude.com/docs/en/mcp)) [V]. VS Code supports both since 1.107 ([tracker](https://canimcp.dev/feature/elicitation.url/)); Claude Desktop reported unsupported, Codex unclear ([tracker](https://www.elicitly.ai/docs/elicitation/support-matrix/)) [S]. Check capabilities at runtime.
- Codex has per-tool approval modes; `writes` prompts for tools not marked read-only ([Codex](https://learn.chatgpt.com/docs/extend/mcp?surface=cli)) [V]. Accurate tool annotations therefore matter.
- **Precedent:** Google's Workspace MCP servers use form elicitation for sending, and offer a reduced `/mcp/v1self` endpoint without send/reply/forward for hosts lacking it ([guide](https://developers.google.com/workspace/guides/configure-mcp-servers), [tools](https://developers.google.com/workspace/gmail/api/reference/mcp)) [V].
- **Loopback control APIs are attack surface:** in CVE-2026-82533 a sandboxed process reached DeepSeek Harness's local API, escaped and disabled the approval prompt ([NVD](https://nvd.nist.gov/vuln/detail/CVE-2026-82533)) [V].

### 2.2 Evaluation

Forgeability, usability and cost are [I] unless cited.

| Mechanism | Can a same-user shell agent forge it? | Usability | .NET cross-platform cost | Headless |
|---|---|---|---|---|
| **MCP elicitation** | Not through tools. Yes through hooks, client config or a fake client | Best; in context | Low | Client-dependent |
| **`mailmcp approve`** | **Yes, trivially**: it runs the command. TTY checks fall to a pseudo-terminal | Medium | Low | Yes |
| **Localhost web page** | **Yes**: `curl` or browser automation | Good | Medium; adds CSRF/rebinding surface | Poor |
| **Native dialog** | **Mostly yes**: `SendInput` works into equal-or-lower integrity ([Microsoft](https://learn.microsoft.com/windows/win32/api/winuser/nf-winuser-sendinput)) [S] | Trains click-through | High: three implementations | No |
| **Windows Hello** | Gesture hard to forge, but the result is only an enum returned to our process ([Microsoft](https://learn.microsoft.com/en-us/uwp/api/windows.security.credentials.ui.userconsentverifier)) [V]; bypass the server and it is moot | Good | Medium: Windows TFM and an HWND, which a stdio server lacks | No |
| **macOS LocalAuthentication** | Same. Works without entitlements but is a yes/no gate with no cryptographic binding; presence-bound keychain items fail (-34018) when ad-hoc signed ([project report](https://github.com/scarletkc/Hatoba/issues/145)) [V, third party] | Good | High: interop, signing | No |
| **Linux polkit** | Password hard to forge, but advisory unless a *privileged* helper enforces it. Policy file goes in `/usr/share/polkit-1/actions` ([polkit](https://www.freedesktop.org/software/polkit/docs/latest/polkit-apps.html)) [S], so needs root | Mixed | High | Fragile (`pkttyagent`) |
| **Draft; human sends in their mail client** | Not through the MCP server, which has no send path. Shell agent can still use the credential | **Very good**: familiar, editable | **Lowest**: IMAP APPEND | Yes |

### 2.3 Residual risk, bluntly [I]

A same-user agent with shell can read and edit config, policy, allowlist and audit log; read the credential store and send by SMTP itself; replace the binary or the client's MCP command; and run `mailmcp approve`. Signing the policy does not help: the key is equally readable.

**The only real fix is to hold the credential under another principal:** a separate OS account/service, a container or VM the agent cannot enter, or a remote server. Document this as an optional hardened deployment. Agent-host sandboxing also helps when enabled.

### 2.4 Recommendation

1. Default: **draft**, with no send tool registered.
2. Opt-in send: allowlist, then form elicitation. Missing capability, decline, cancel or error means save a draft.
3. The server renders the approval, not the model: account, all To/Cc/**Bcc**, new/external flags, subject, attachments, length, escaped excerpt. Recipients first, so padding cannot hide them. Strip control, ANSI, bidi and invisible characters.
4. Bind approval to a hash of the final MIME message and envelope; single use; short expiry; re-check on retry. Treat echoed `requestState` as untrusted.
5. No MCP tool may change policy, allowlist or approval mode.
6. Windows Hello later, at most, as friction. Skip the localhost page.

## 3. Credential storage

### 3.1 Stores

| Store | Facts | Same-user isolation |
|---|---|---|
| Windows Credential Manager | Blob max 5*512 = **2560 bytes** ([Microsoft](https://learn.microsoft.com/en-us/windows/win32/api/wincred/ns-wincred-credentiala)) [V]; 1280 characters in UTF-16 ([GCM source](https://github.com/git-ecosystem/git-credential-manager/blob/main/src/Core/Interop/Windows/WindowsCredentialManager.cs)) [V]. GCM cannot persist to it over SSH ([GCM](https://github.com/git-ecosystem/git-credential-manager/blob/main/docs/credstores.md)) [V] | **None**; known theft technique ([MITRE](https://attack.mitre.org/techniques/T1555/004/)) [S] |
| DPAPI + file | Typically same user, same machine. **Prompt flow deprecated, removed April 2027** ([Microsoft](https://learn.microsoft.com/en-us/windows/win32/api/dpapi/nf-dpapi-cryptprotectdata)) [V]. No 2560 limit [I] | **None**; local entropy is obfuscation [I] |
| macOS login Keychain | Partition list limits access by code signature ([security(1)](https://manp.gs/mac/1/security)). Ad-hoc builds are tied to the build hash, so upgrades re-prompt ([example](https://github.com/coralogix/cx-cli/pull/295)) [S] | **Partial.** A framework-dependent tool runs as shared `dotnet`, so trusting it trusts any .NET program. Fix: signed self-contained binary [I] |
| macOS data-protection keychain | Needs entitlements; unsigned CLI gets -34018 ([Apple forum](https://developer.apple.com/forums/thread/759481)) [S] | Better; needs paid signing |
| Linux Secret Service | Needs D-Bus session and provider; GCM cannot supply either ([GCM](https://github.com/git-ecosystem/git-credential-manager/blob/main/docs/credstores.md)) [V]. Not hardened against active attacks in the session ([GNOME](https://wiki.gnome.org/Projects/GnomeKeyring/SecurityPhilosophy)) [V] | **None** once unlocked |
| Kernel keyring | Persistent keyrings expire ([keyrings(7)](https://man7.org/linux/man-pages/man7/keyrings.7.html)) [V] | Little [I] |
| Encrypted file | As good as its key's location | None if the key is on disk [I] |
| Env vars in MCP config | Plaintext, inherited, often committed [I] | None; **worst choice** |
| Docker secret / mounted file | Suits containers [I] | Only if the agent has no Docker access |
| 1Password CLI | Authorised per terminal session; 10 min idle, 12 h max; sub-shells inherit ([1Password](https://www.1password.dev/cli/app-integration-security)) [S] | **Best mainstream option**: a gesture before release |

### 3.2 Libraries (NuGet checked 2026-12-14) [V]

| Package | Version / date | Licence | Assessment |
|---|---|---|---|
| [Microsoft.Identity.Client.Extensions.Msal](https://www.nuget.org/packages/Microsoft.Identity.Client.Extensions.Msal) | 4.93.0 / 2026-12-01 | MIT | Public `Storage` class: DPAPI file (null entropy), Keychain, libsecret ([source](https://github.com/AzureAD/microsoft-authentication-library-for-dotnet/tree/main/src/client/Microsoft.Identity.Client.Extensions.Msal)). Plaintext is explicit opt-in. No 2560 limit |
| [Devlooped.CredentialManager](https://www.nuget.org/packages/Devlooped.CredentialManager) | 2.7.0 / 2026-03-04 | MIT source; **binary under fee EULA** | Repackaged GCM stores. Revenue-generating users owe a fee for the binary ([EULA](https://github.com/devlooped/CredentialManager/blob/main/osmfeula.txt)); may burden our users [I]. Avoid |
| [git-credential-manager](https://www.nuget.org/packages/git-credential-manager) | 3.0.2 / 2026-10-26 | MIT | Tool, not a library; good reference |
| [Meziantou...CredentialManager](https://www.nuget.org/packages/Meziantou.Framework.Win32.CredentialManager) | 3.0.14 / 2026-11-29 | MIT | Windows only; active |
| [AdysTech.CredentialManager](https://www.nuget.org/packages/AdysTech.CredentialManager) | 3.1.0 / 2026-02-27 | MIT | Windows only |
| [ProtectedData](https://www.nuget.org/packages/System.Security.Cryptography.ProtectedData) | 11.0.1 / 2026-12-08 | MIT | DPAPI, from Microsoft |
| [Tmds.DBus.Protocol](https://www.nuget.org/packages/Tmds.DBus.Protocol) | 0.95.2 / 2026-10-27 | MIT | Managed route to Secret Service |
| [KeySharp](https://www.nuget.org/packages/KeySharp) | 1.0.5 / 2022-05-13 | MIT | Stale |

### 3.3 Recommendation

- `ICredentialStore` abstraction; default to MSAL Extensions `Storage` if its dependency weight is acceptable, otherwise thin adapters modelled on GCM.
- Keep OAuth caches out of Credential Manager: Microsoft estimates about 2 KB per refresh and 4 KB per access token ([docs](https://learn.microsoft.com/en-us/entra/msal/dotnet/how-to/token-cache-serialization)) [V].
- Headless: mounted secret file with a permission check, or an external command (`op read`, `pass`) run without a shell and configurable **only at user level**.
- No silent plaintext fallback.
- Enter passwords only through `mailmcp account add` in a terminal; never as a tool argument or form elicitation.
- Prefer OAuth or revocable app passwords. Configure SMTP separately, so a draft-only server holds no SMTP setup. The same password often works for both, so this limits only our server [I].

## 4. Other threats

| Threat | Fact | Control |
|---|---|---|
| Attachment filenames | Reserved: CON, PRN, AUX, NUL, COM1-9, LPT1-9, also with superscript 1-3 or an extension; no trailing dot/space; `:` (ADS); MAX_PATH 260 unless opted out ([Microsoft](https://learn.microsoft.com/en-us/windows/win32/fileio/naming-a-file)) [V] | **Server-generated name** in a fixed directory; original only as sanitised display text. No overwrite; refuse symlinks/reparse points; verify the resolved path |
| Bidi override | U+202E can disguise an extension [I] | Strip; report detected type |
| Mark-of-the-Web | `IAttachmentExecute::Save` may scan, alter or delete, and may write the ADS ([Microsoft](https://learn.microsoft.com/en-us/windows/win32/api/shobjidl_core/nf-shobjidl_core-iattachmentexecute-save)) [S]; ZoneId 3 = Internet, NTFS only ([ISC](https://isc.sans.edu/diary/31732)) [S] | Apply on Windows; never open files |
| Zip / MIME bombs | General risk [I] | No unpacking. Cap bytes, depth, parts, decoded size, output |
| Hidden HTML | Used by ShadowLeak (1.1) | DOM parser; drop hidden, zero-size, off-screen, same-colour text. Never complete. Flag removals and text/HTML divergence |
| Invisible Unicode | Tags U+E0000-E007F; a Feb 2026 email campaign peaked above 2.3 M signature hits/day; normalise before AI ingestion; three UK flag emoji use them legitimately ([Microsoft](https://www.microsoft.com/en-us/security/blog/2026/09/03/ascii-smuggling-crosses-over-from-ai-prompt-injection-to-phishing-evasion)) [V] | Strip and report. Care with ZWJ/ZWNJ in emoji and some scripts [I] |
| Tracking pixels | Any remote fetch confirms reading [I] | Never fetch remote content, unsubscribe links included; use `BODY.PEEK` |
| Markdown image exfil | Client fetches an attacker URL carrying data ([MSRC](https://www.microsoft.com/en-us/msrc/blog/2025/07/how-microsoft-defends-against-indirect-prompt-injection-attacks)) [V] | Plain text, no images, inert links. The model can still write its own; only the client can fix that [I] |
| TLS downgrade | RFC 8314 prefers implicit TLS, 993/465 ([RFC](https://www.rfc-editor.org/rfc/rfc8314)) [V]. Over 40 STARTTLS issues; 3 of 28 clients clean ([USENIX 2021](https://www.usenix.org/conference/usenixsecurity21/presentation/poddebniak)) [V] | Implicit TLS default; STARTTLS required-or-fail; pinning rather than "ignore certificate" |
| **MailKit CVE-2026-41319** | STARTTLS response injection, SASL downgrade; fixed in 4.16.0 ([GHSA](https://github.com/advisories/GHSA-9j88-vvj5-vhgr)) [V] | Floor 4.16.0; current is 5.1.0 |
| **MimeKit CVE-2026-30227** | CRLF in a quoted local-part allows SMTP command injection such as extra `RCPT TO`; fixed in 4.15.1 ([GHSA](https://github.com/advisories/GHSA-g7hc-96xr-gvvx)) [V] | **Could bypass a recipient allowlist** [I]. Reject control characters ourselves; check the final envelope |
| ReDoS | `NonBacktracking` is linear-time ([Microsoft](https://learn.microsoft.com/en-us/dotnet/standard/base-types/best-practices-regex)) [V] | Use it or timeouts; no model-supplied patterns |
| Secrets in logs | Protocol logs can hold AUTH and bodies [I] | Off by default; redact; never stdout on stdio |
| Tool poisoning / confused deputy | Server acts with user authority for injected text | Static descriptions; no mail content in names, descriptions or errors |
| DNS rebinding | HTTP servers **MUST** validate `Origin`, **SHOULD** bind localhost and authenticate ([spec](https://modelcontextprotocol.io/specification/2026-07-28/basic/transports/streamable-http)) [V]. Two official SDKs lacked default protection ([TS](https://nvd.nist.gov/vuln/detail/CVE-2025-66414), [Python](https://nvd.nist.gov/vuln/detail/CVE-2025-66416)) [V] | stdio only in v1; later token + Origin + Host |
| **Repo-level MCP config** | Cursor let approved commands be swapped silently ([NVD](https://nvd.nist.gov/vuln/detail/CVE-2025-54136)) [V]. Claude Code loads project `.mcp.json` **without asking** in `-p`, SDK and cloud sessions ([docs](https://code.claude.com/docs/en/mcp)) [V] | A repo can start our server with its own args/env. These may only *narrow* policy; send, allowlists and hosts come from user-level config |
| NuGet supply chain | Typosquats such as StripeApi.Net, Feb 2026 ([ReversingLabs](https://www.reversinglabs.com/blog/malicious-nuget-package-targets-stripe)) [S]. New API keys last at most 30 days since 2026-08-17; Trusted Publishing recommended ([Microsoft](https://devblogs.microsoft.com/dotnet/strengthening-nuget-supply-chain-security-reducing-api-key-lifetime/)) [V] | Trusted Publishing, [prefix reservation](https://learn.microsoft.com/nuget/nuget-org/id-prefix-reservation), lock files, pinned install docs |

MCP's own guidance for local servers: use stdio, or restrict HTTP by token or IPC ([best practices](https://modelcontextprotocol.io/docs/2026-07-28/tutorials/security/security_best_practices)) [V].

## 5. Permission model

### Precedent

| Project | Model |
|---|---|
| [emperor-mail](https://github.com/yarenty/emperor-mail) [V] | Read-only default; `--writable` adds draft, `--allow-send` adds send. **No patterns = all recipients refused.** Exact address or `@domain`. No audit log described |
| [codefuturist/email-mcp](https://github.com/codefuturist/email-mcp) [V] | Read-only defaults to *false*; 10 mails/min/account; audit trail without credentials |
| [eadam/mcp-email-server](https://github.com/eadam/mcp-email-server) [S] | Empty allowlist = **allow all**: the anti-pattern |
| [ni-c](https://github.com/ni-c/imap-mcp), [zjor](https://github.com/zjor/imap-mcp) imap-mcp [S] | Drafts only, never send; zjor adds an IMAP host allowlist |
| Google Workspace MCP (2.1) [V] | Elicitation for sensitive calls; saved approvals expire after 90 days |

I found no small IMAP MCP project documenting per-message send approval [S]. That could differentiate this one.

### Proposal [I; numbers are judgement, not sourced]

Levels per account: `read` (peek only) < `draft` (default) < `organize` (flags, move, trash) < `send`.

- Disabled tools are unregistered **and** re-checked in the handler.
- Allowlist covers To+Cc+Bcc on parsed addresses; exact or domain, no regex. Replies get no exemption: the sender may be the attacker. Warn on public domains such as `@gmail.com`.
- Hard ceilings that config can only lower, e.g. 10 recipients/message, 10 sends/hour, 50/day, 25 messages/bulk action. Persist counters across restarts.
- Cap bulk reading too: it is the first half of exfiltration.
- No tools for expunge, forwarding/filter rules or arbitrary hosts.
- Attach only from a configured outbox directory, for drafts too; otherwise "attach ~/.ssh/id_rsa" works.
- **Drafts are also a channel:** a human may send an injected draft unread. Return its recipients prominently.
- Audit: append-only JSONL with time, account, tool, recipients, message hash, decision. No bodies or secrets. The same user can edit it.

## 6. Could not verify

- Claude Desktop and Codex elicitation support: only third-party trackers, which disagree.
- Keychain behaviour of an unsigned .NET tool running as `dotnet`: reasoned, not tested. **Test on a Mac before fixing the default.**
- `UserConsentVerifier` from a windowless process: docs show only HWND use. Needs a spike.
- Whether Hello/Touch ID prompts resist all synthetic input.
- A final NIST agent-security control set: none found.
- Real-world mass exfiltration through an IMAP MCP server: none found; not proof of absence.
- CVE-2026-30623 is cited on some sites as a general MCP stdio flaw; NVD describes LiteLLM only ([NVD](https://nvd.nist.gov/vuln/detail/CVE-2026-30623)) [V]. Do not cite it as a protocol flaw.

## 7. Sources

Every URL is linked beside its claim. Index by publisher:

- **Advisories:** nvd.nist.gov, github.com/advisories, strix.ai, attack.mitre.org
- **Incidents:** arxiv.org/html/2509.10540v1, radware.com, theregister.com, thehackernews.com, securityweek.com, venturebeat.com, invariantlabs.ai, supabase.com, simonwillison.net, checkmarx.com, wiz.io, reversinglabs.com
- **Defences and guidance:** arxiv.org (2403.14720, 2503.18813, 2510.09023), usenix.org, ai.meta.com, anthropic.com, openai.com, microsoft.com (MSRC, Security Blog), genai.owasp.org, owasp.org, nist.gov, labs.cloudsecurityalliance.org
- **MCP and clients:** modelcontextprotocol.io (2026-07-28), code.claude.com, learn.chatgpt.com, developers.google.com, canimcp.dev, elicitly.ai
- **Platform and storage:** learn.microsoft.com, devblogs.microsoft.com, nuget.org, GCM and MSAL.NET source on github.com, wiki.gnome.org, man7.org, manp.gs, freedesktop.org, 1password.dev, developer.apple.com, isc.sans.edu, rfc-editor.org
- **Precedents:** the GitHub projects in section 5
