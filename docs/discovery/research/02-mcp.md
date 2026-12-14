# 02: MCP spec, C# SDK, client compatibility (checked 2026-12-14)

Legend: **V** = VERIFIED at the linked source. **V-src** = read in client source at a tag. **R** = user/staff report in an issue or forum, not vendor documentation. **I** = my inference. **U** = unverified.

## 0. Decisions this changes

1. Current spec is **2026-07-28**, a breaking, stateless revision. Ship a **dual-era** server: C# SDK 2.x does this. A 2026-only server fails with legacy clients.
2. **Elicitation is not a trustworthy human-approval channel.** Claude Code hooks can answer it; Codex auto-accepts empty confirmation forms in full access; Claude Desktop local extensions reportedly do not declare it.
3. Claude Code has a stronger, vendor-specific tool flag, `_meta["anthropic/requiresUserInteraction"]: true`, that no permission mode skips. Other clients ignore it (I).
4. Keep no state per connection or process. Use explicit handles (draft IDs, confirmation tokens). Codex shares one modern stdio process across chats.
5. Design for **20 KiB** per result, a 30 s call, and structured output equivalent to the text output.

## 1. Specification

Latest release: `2026-07-28` (RC 2026-05-29). **V** [releases](https://github.com/modelcontextprotocol/modelcontextprotocol/releases)

### Changes versus 2025-11-25
All **V** from the [changelog](https://modelcontextprotocol.io/specification/2026-07-28/changelog) unless linked otherwise.

| Area | 2025-11-25 and earlier | 2026-07-28 |
|---|---|---|
| Lifecycle | `initialize` handshake | Removed. Version and client capabilities travel in `_meta` on every request. Servers MUST implement `server/discover` |
| Sessions | `Mcp-Session-Id` | Removed. Cross-call state uses server-minted handles as tool arguments. Lists must not vary per connection |
| Server-to-client requests | `elicitation/create`, `sampling/createMessage`, `roots/list` sent by server | Replaced by MRTR: result `resultType:"input_required"` with `inputRequests`/`requestState`; client **retries the call** with `inputResponses` |
| Notifications | GET stream, `resources/subscribe` | `subscriptions/listen` |
| Tasks | Experimental core | Extension `io.modelcontextprotocol/tasks`; `tasks/get` polling, `tasks/update`, no `tasks/list` |
| Roots, Sampling, Logging | Active | **Deprecated**; new implementations should not adopt them. Log to stderr or OpenTelemetry. Minimum 12-month window |
| URL elicitation | `elicitationId`, completion notification | Both removed; outcome is learned on retry |
| Removed RPCs | `ping`, `logging/setLevel` | Log level is per-request `_meta` |
| List/read results | none | `ttlMs` and `cacheScope` required; tools SHOULD be in deterministic order |
| Schemas | Restricted | Any JSON Schema 2020-12 keyword; `structuredContent` may be any JSON value |
| Errors | Resource missing `-32002` | `-32602`; spec range `-32020..-32099` |
| Authorization | DCR | DCR deprecated in favour of Client ID Metadata Documents; `iss` validation; credentials bound to issuer |

Versus 2025-06-18: URL-mode elicitation arrived in 2025-11-25 (**V** [elicitation](https://modelcontextprotocol.io/specification/2026-07-28/client/elicitation)), as did experimental tasks (the changelog above moves them out of core). I did not itemise the rest of that older delta.

Extensions are opt-in through `capabilities.extensions`: MCP Apps (`io.modelcontextprotocol/ui`), Tasks, Skills, Events, and two auth extensions. **V** [matrix](https://modelcontextprotocol.io/extensions/client-matrix) (community maintained)

**Era rules.** A modern-only server fails with legacy clients; a dual-era server works with all. On stdio, clients probe `server/discover` and fall back to `initialize`. **V** [versioning](https://modelcontextprotocol.io/specification/2026-07-28/basic/versioning)

### Feature rules that matter here

| Topic | Rule | Source |
|---|---|---|
| Annotations | Clients MUST treat as untrusted unless the server is trusted. Defaults: readOnly=false, destructive=true, idempotent=false, openWorld=true | **V** [tools](https://modelcontextprotocol.io/specification/2026-07-28/server/tools), [schema.ts](https://github.com/modelcontextprotocol/modelcontextprotocol/blob/main/schema/2026-07-28/schema.ts) |
| Structured output | With `outputSchema`, the server MUST conform. SHOULD also return serialized JSON as text | **V** tools |
| Resource links | Tool-returned links need not appear in `resources/list` | **V** tools |
| Errors | Unknown tool/malformed request = JSON-RPC error. Validation, API and business failures = `isError:true` with actionable text, so the model can self-correct | **V** tools |
| Dialect | 2020-12 by default. Parameterless tool: `{"type":"object","additionalProperties":false}` | **V** tools |
| Tool names | 1-128 characters of `A-Za-z0-9_-.` (SHOULD) | **V** tools |
| Pagination | Opaque cursors, server-chosen page size. Covers protocol **lists**, not mailbox results, which need their own cursor argument (I) | **V** [pagination](https://modelcontextprotocol.io/specification/2026-07-28/server/utilities/pagination) |
| Progress | Only against a client-supplied token; must increase | **V** [progress](https://modelcontextprotocol.io/specification/2026-07-28/basic/patterns/progress) |
| Cancellation | stdio: `notifications/cancelled`. HTTP: closing the response stream | **V** [stdio](https://modelcontextprotocol.io/specification/2026-07-28/basic/transports/stdio), [HTTP](https://modelcontextprotocol.io/specification/2026-07-28/basic/transports/streamable-http) |
| stdio | stdout carries only MCP messages; logs go to stderr; exit when stdin closes | **V** stdio |
| HTTP | Validate `Origin`; bind to 127.0.0.1 locally | **V** HTTP |
| Form elicitation | Flat schema only. MUST NOT ask for passwords, keys or tokens | **V** elicitation |
| URL elicitation | `accept` means consent to open, **not** completion. No pre-authenticated URLs | **V** elicitation |
| `requestState` | Treat as attacker-controlled: HMAC/AEAD, bind to principal and request digest, short TTL. Single use must be enforced server-side | **V** [MRTR](https://modelcontextprotocol.io/specification/2026-07-28/basic/patterns/mrtr) |
| stdio trust | Client and stdio server share one trust domain; protocol does not defend one against the other | **V** [local security](https://modelcontextprotocol.io/docs/2026-07-28/tutorials/security/local-server-security) |

The last row is decisive: an approval that arrives through the client is only the client's assertion.

## 2. C# SDK

| Item | Finding |
|---|---|
| Version | **2.4.1** (2026-12-04). 2.0.0 shipped 2026-07-28. 1.x line is at 1.4.2. **V** [NuGet](https://api.nuget.org/v3-flatcontainer/modelcontextprotocol/index.json), [releases](https://github.com/modelcontextprotocol/csharp-sdk/releases) |
| Packages | `.Core`, main (hosting + DI), `.AspNetCore`, `.Extensions.Apps`, `.Extensions.Tasks`, `.Extensions.Skills` (experimental). **V** [README](https://github.com/modelcontextprotocol/csharp-sdk/blob/v2.4.1/README.md) |
| TFMs | Core and main: net10.0, net9.0, net8.0, netstandard2.0. AspNetCore: net8.0-net10.0. **V** [csproj](https://github.com/modelcontextprotocol/csharp-sdk/blob/v2.4.1/src/ModelContextProtocol/ModelContextProtocol.csproj) |
| License | Package is Apache-2.0; repo is in an MIT-to-Apache transition. **V** [LICENSE](https://github.com/modelcontextprotocol/csharp-sdk/blob/main/LICENSE) |
| Spec support | 2026-07-28, plus 2025-11-25 and earlier through `initialize`. **V** [versioning](https://github.com/modelcontextprotocol/csharp-sdk/blob/main/docs/versioning.md) |
| Stability | SemVer. `[Experimental]` APIs may break in any release; narrow nullability corrections may break in a minor (2.3.0 did). Critical fixes reach one previous major. **V** versioning |
| Attributes | `[McpServerTool]`: Name, Title, ReadOnly, Destructive, Idempotent, OpenWorld, UseStructuredContent, OutputSchemaType, IconSource. **V** [source](https://github.com/modelcontextprotocol/csharp-sdk/blob/v2.4.1/src/ModelContextProtocol.Core/Server/McpServerToolAttribute.cs) |
| Errors | Thrown exceptions become `isError`; only `McpException` messages are exposed, others become generic text. **V** [tools](https://github.com/modelcontextprotocol/csharp-sdk/blob/main/docs/concepts/tools/tools.md) |
| Filters | `WithRequestFilters` (for example `AddCallToolFilter`) and `WithMessageFilters`: a good place for policy, audit and redaction. **V** [filters](https://github.com/modelcontextprotocol/csharp-sdk/blob/main/docs/concepts/filters.md) |
| Elicitation | Throw `InputRequiredException`: native MRTR on 2026-07-28, auto-translated to legacy `elicitation/create` on older **stateful** (including stdio) sessions, up to 10 rounds. The handler **re-runs from the start**, so no side effects before the answer (I). `ElicitAsync` works on stdio but throws when stateless. **V** [mrtr](https://github.com/modelcontextprotocol/csharp-sdk/blob/main/docs/concepts/mrtr/mrtr.md) |
| AOT/trim | `IsAotCompatible=true` on modern TFMs and an AOT test app exists. `WithTools<T>()` is usable; `WithToolsFromAssembly` and the `Type` overload are `RequiresUnreferencedCode`. Use source-generated JSON. **V** csproj, [builder](https://github.com/modelcontextprotocol/csharp-sdk/blob/v2.4.1/src/ModelContextProtocol/McpServerBuilderExtensions.cs). Whether the IMAP/SMTP library is AOT-safe is outside this note |

Notable issues:
- **Privacy:** [#2060](https://github.com/modelcontextprotocol/csharp-sdk/issues/2060) (open): telemetry span status contains error-result content and exception messages. For mail, scrub it or leave tracing off by default.
- 2.4.0 broke results with annotated content blocks and dropped required nulls; both fixed in 2.4.1. **V** [2.4.1](https://github.com/modelcontextprotocol/csharp-sdk/releases/tag/v2.4.1). Require >= 2.4.1.
- [#2004](https://github.com/modelcontextprotocol/csharp-sdk/issues/2004) (open): no upper bound on stdio message size, about 9x memory per large request. Matters for inline attachments.
- [#1673](https://github.com/modelcontextprotocol/csharp-sdk/issues/1673) (open, needs confirmation): annotation defaults not applied. Set all four hints explicitly.

## 3. Clients

### 3.1 Capabilities

| Client | Protocol (stdio) | Elicitation | Resources / prompts | Structured output | listChanged |
|---|---|---|---|---|---|
| **Claude Code** 2.1.346 | v2 runtime probes for 2026-07-28, else legacy **V** [mcp](https://code.claude.com/docs/en/mcp) | Form + URL **V** | Both (`@` mentions, `/` commands) **V** | U | Yes **V** |
| **Claude Desktop, local server** | Reported 2025-11-25 **R** [#114333](https://github.com/anthropics/claude-code/issues/114333) | **Not declared for `.mcpb`** (R, open, updated 2026-12-13). Vendor docs promise it only for *remote* servers on 2026-07-28 **V** [elicitation](https://claude.com/docs/connectors/building/elicitation) | Both, documented for connectors **V** [building](https://claude.com/docs/connectors/building/index) | U | U |
| **Codex** 0.177.4 (CLI, desktop, IDE share config) | Local stdio probes 2026-07-28 by default, falls back to 2025-06-18 **V-src** [protocol_mode](https://github.com/openai/codex/blob/rust-v0.177.4/codex-rs/rmcp-client/src/protocol_mode.rs) | Form; URL handled in source but user-facing support U | Docs list tools and instructions only **V** [mcp](https://learn.chatgpt.com/docs/extend/mcp) | If `structuredContent` is non-null the model gets **only that**, not `content` **V-src** [models.rs](https://github.com/openai/codex/blob/rust-v0.177.4/codex-rs/protocol/src/models.rs) | Flag `mcp_tool_list_changed`, off by default **V-src** |
| **VS Code Copilot** 1.150 | Negotiated version U | Form + URL in an active turn; **cancelled in Autopilot** **V** [guide](https://code.visualstudio.com/api/extension-guides/ai/mcp) | Resources only for MCP Apps; native servers not in the resource browser **V** | U | "Verify in each client" **V** |
| **Cursor** (docs now redirect to docs.grok.com, named "Grok Build") | U | Supported; modes not stated **V** [mcp](https://cursor.com/docs/mcp) | Both **V** | U | U |
| **Gemini CLI** | U | Absent from its MCP doc (so U) | Both **V** [doc](https://github.com/google-gemini/gemini-cli/blob/main/docs/tools/mcp-server.md) | U | U |

Sampling and roots: deprecated; do not use. All the clients above support stdio. Claude Code, Codex, VS Code and Cursor also document Streamable HTTP. **V**

### 3.2 Limits

| Client | Output | Timeouts | Tools and names |
|---|---|---|---|
| Claude Code | 25,000 tokens **or** 50,000 characters, then saved to a file. Per-tool `_meta["anthropic/maxResultSizeChars"]` up to 500,000. **V** | Startup 30 s; stdio idle 30 min; overall ~28 h **V** | Tool search on by default, no fixed cap. Full name <= 128. Descriptions/instructions cut at 4,096 chars (16,384 when loaded by search). Bad property names or invalid 2020-12 schemas exclude the tool **V** |
| Claude.ai / Desktop | ~150,000 characters **V** | 240 s **V** | Directory rule: names <= 64 **V** [criteria](https://claude.com/docs/connectors/building/review-criteria) |
| Codex | Model-dependent truncation; `output_token_limit` per tool **V** | Docs: 10 s startup, 60 s tool. Source at 0.177.4: 30 s and 300 s (**conflict**) [rmcp_client.rs](https://github.com/openai/codex/blob/rust-v0.177.4/codex-rs/codex-mcp/src/rmcp_client.rs) | Full name <= 128, longer names hashed; MCP tools deferred when search is available **V-src**. Input schemas compacted above 5,000 bytes; keep first 512 chars of instructions self-contained **V** |
| Copilot CLI | **20 KiB** (`COPILOT_LARGE_OUTPUT_THRESHOLD_BYTES`) **V** [reference](https://docs.github.com/en/copilot/reference/copilot-cli-reference/cli-command-reference) | **30 s** default, discovery and calls **V** | `deferTools: auto`. VS Code Local harness: 128 tools per request **V** [settings](https://code.visualstudio.com/docs/agents/reference/ai-settings) |
| Cursor | U | ~60 s seen during elicitation **R** [forum](https://forum.cursor.com/t/172829) | U |
| Gemini CLI | U | 600 s **V** | Names over 63 chars are truncated **V** |

### 3.3 Configuration and secrets

| Client | Location and command | Env handling |
|---|---|---|
| Claude Code | `claude mcp add`; project `.mcp.json`, user/local scope | `env`, `${VAR}`, `${VAR:-default}` **V** |
| Claude Desktop | `%APPDATA%\Claude\claude_desktop_config.json`, macOS `~/Library/Application Support/Claude/`, Linux `~/.config/Claude/` **V** [local](https://modelcontextprotocol.io/docs/2026-07-28/develop/connect-local-servers); or `.mcpb` | `.mcpb` supports `binary` servers **V** [manifest](https://github.com/modelcontextprotocol/mcpb/blob/main/MANIFEST.md); `sensitive` fields go to OS secure storage **V** [help](https://support.claude.com/en/articles/10949351-getting-started-with-local-mcp-servers-on-claude-desktop) |
| Codex | `~/.codex/config.toml`, `[mcp_servers.<name>]`, trusted-project `.codex/config.toml`; `codex mcp add n --env K=V -- cmd` | `env` (literal) and `env_vars` (forwarded names) **V** |
| Copilot (VS Code + CLI) | `~/.copilot/mcp-config.json` or root `.mcp.json`, key `mcpServers`. `.vscode/mcp.json` (`servers`) is now the deprecated Local format | `${NAME}`; `${input:}` is not supported natively **V** [config](https://code.visualstudio.com/docs/agents/reference/mcp-configuration) |
| Cursor | `~/.cursor/mcp.json`, `.cursor/mcp.json` | `${env:NAME}`, `envFile` **V** |
| Gemini CLI | `settings.json` `mcpServers` | Redacts sensitive inherited variables unless declared in `env` **V** |

Env inheritance differs, so never depend on undeclared variables. Prefer an OS credential store set up by a separate CLI command; config then holds only an account name (I).

### 3.4 Approvals, annotations, bypass

| Client | Annotations affect approval? | Bypass |
|---|---|---|
| Claude Code | Docs tie `readOnlyHint` to parallel calls and retry, not approval **V** | Allow rules, PreToolUse hooks, `auto`, `bypassPermissions` **V** [modes](https://code.claude.com/docs/en/permission-modes). **Exception:** tools flagged `anthropic/requiresUserInteraction` prompt in every mode, have no "don't ask again", ignore allow rules and hook "allow", and are denied in `-p`/`dontAsk`. An Agent SDK host can still approve in code **V** |
| Claude Desktop | "Can" use them; depends on user and org settings **V** criteria | Details for local servers U |
| Codex | **Yes.** In `auto`, `readOnlyHint:true` skips approval. Otherwise it asks unless both destructive and openWorld are false **V-src** [mcp_tool_call.rs](https://github.com/openai/codex/blob/rust-v0.177.4/codex-rs/core/src/mcp_tool_call.rs) | `approval_mode="approve"`, `--yolo`, PermissionRequest hooks, `approvals_reviewer=auto_review` (a model decides) **V** [approvals](https://learn.chatgpt.com/docs/agent-approvals-security) |
| VS Code Copilot | "Don't assume … `readOnlyHint` bypasses approval" **V**. Local harness does use it | Assisted (model review), Allow all, saved approvals; CLI `--yolo`, `permissionRequest` hooks **V** [approvals](https://code.visualstudio.com/docs/agents/run/approvals), [hooks](https://docs.github.com/en/copilot/reference/hooks-reference) |
| Cursor | Not documented | Allowlist, Auto-review (LLM; "not a security boundary"), Run Everything **V** [run modes](https://docs.grok.com/build/agents-window/agent/security/run-modes) |
| Gemini CLI | U | `trust: true` skips all confirmations **V** |

## 4. Conclusions

### Can elicitation be a trustworthy human approval?

**No, not on any client as a sole control.** It is useful extra friction.

| Client | Auto-answer possible? | Verdict |
|---|---|---|
| Claude Code | **Yes.** An `Elicitation` hook can return `accept` with content and no dialog appears. `ElicitationResult` hooks can turn a human decline into accept. For URL mode, hook `accept` means the URL never opens. **V** [hooks](https://code.claude.com/docs/en/hooks#elicitation) | Use `requiresUserInteraction` as the primary prompt |
| Claude Desktop (local) | Reportedly not declared for `.mcpb` (R) | Unavailable; needs fallback |
| Codex | **Yes.** With approvals `never` + full access, a form with **no properties** is accepted unseen. Forms **with** fields are declined, or shown if the host opts in. With `never` in a sandbox, all are declined. Auto-review applies only to specially tagged requests. **V-src** [elicitation.rs](https://github.com/openai/codex/blob/rust-v0.177.4/codex-rs/codex-mcp/src/elicitation.rs) | Never send an empty confirmation form; require a typed or selected value |
| VS Code Copilot | Autopilot cancels, so it fails closed **V**. No auto-accept found; behaviour under Allow all U | Better, still client-asserted |
| Cursor | No elicitation hook found in its [hooks doc](https://docs.grok.com/build/agents-window/hooks); Run Everything effect U. Forms may fail to show or be auto-declined **R** ([staff reply](https://forum.cursor.com/t/165391)) | Unreliable |
| Agent SDKs / custom hosts | Yes, by design: the host supplies the handler (I, from the SDK handler APIs) | Not trustworthy |

Codex form pitfall: its parser rejects extra top-level schema keys (`title`, `description`) and returns `cancel`. **R** [#60158](https://github.com/openai/codex/issues/60158). Send only `type`, `properties`, `required`; check what the C# SDK emits.

**Recommended design (I):**
1. Enforce policy in the server from a config file the tools cannot edit: send off by default, recipient allowlist, rate limits, no permanent delete. This holds whatever the client does.
2. Split prepare from commit: `create_draft` returns a handle; `send_draft` needs a single-use, expiring token bound to a digest of recipients, subject, body and attachments.
3. Mark the commit tool destructive + openWorld and `anthropic/requiresUserInteraction`. It costs nothing elsewhere.
4. When elicitation is declared, add a form showing recipients and subject with a required non-default field. Treat anything but a valid `accept` as no. Do not record it as "human approved".
5. For strong assurance, approve outside MCP: the user sends the draft from their mail client, or confirms in a server-owned UI. An agent with shell or computer control as the same user may still reach a local UI, so leaving a draft for the user is the strongest default.
6. If elicitation is missing, default to draft only. Never let the model pass `confirm=true` as approval.

### Reliable baseline
- **Rely on:** stdio, `tools/list`, `tools/call`, text content, `isError`, simple object input schemas, explicit env, server instructions as a hint.
- **Use with fallback:** structured output (always mirrored in text), elicitation, progress, resources/resource links (also expose a read tool), prompts, annotations, vendor `_meta`.
- **Avoid:** sampling, roots, MCP logging, listChanged-dependent behaviour, per-connection state, root-level `anyOf/oneOf/allOf` (Claude Code has to flatten it, **V** mcp), long-running tools without paging.

### One stdio executable for all?
**Yes (I, strongly supported).** Every client launches a command with args and env, and the SDK serves both eras. No branching on client name is needed; branch on declared capabilities. Only install snippets and packaging differ, plus an optional `.mcpb`. Vendor `_meta` keys are static data, not client-specific logic. Test with both eras, and expect several processes at once (Desktop reportedly starts two per extension, **R** #114333) or one shared by several chats (Codex, **V-src** [connection_pool.rs](https://github.com/openai/codex/blob/rust-v0.177.4/codex-rs/codex-mcp/src/connection_pool.rs)). Local stores need cross-process locking.

## 5. Tool design evidence

| Finding | Source |
|---|---|
| Build a few workflow-level tools, not one per API call; overlapping tools distract agents | **V** [Anthropic](https://www.anthropic.com/engineering/writing-tools-for-agents) |
| Claude's tool choice degrades beyond 30-50 available tools; five typical servers cost ~55k tokens; search cuts that by over 85% | **V** [tool search](https://platform.claude.com/docs/en/agents-and-tools/tool-use/tool-search-tool) |
| Plain tool calling fits best under 10 tools; consider search above 10k definition tokens | **V** same |
| `response_format: concise/detailed`: the example used 72 versus 206 tokens | **V** Anthropic |
| Default paging, filtering and truncation, with text telling the agent how to narrow. Meaningful names or short indexes beat UUIDs. Actionable errors | **V** Anthropic |
| Separate read and write tools; ideally split create, update, delete | **V** [criteria](https://claude.com/docs/connectors/building/review-criteria) |
| Hosts should defer tools once definitions reach about 1-5% of context; stable ordering protects prompt caching | **V** [client practices](https://modelcontextprotocol.io/docs/2026-07-28/develop/clients/client-best-practices) |

**For MailMcp.NET (I):** about 10-15 tools, `mail_` prefix, names <= 40 characters so prefixed names stay under 63. Put search keywords at the start of descriptions. Default to about 20 compact messages per page, cap a result at about 16 KiB, and return bodies in ranges. Never inline attachments: save to a configured folder or return a handle. Finish within 25 s. Keep read and write tools separate because Codex skips approval on `readOnlyHint`; therefore never mark a tool read-only if it sets `\Seen`.

## Could not verify
- Claude Desktop: elicitation for servers added through `claude_desktop_config.json` (the report covers `.mcpb`), and its exact local approval options.
- Protocol revision negotiated by VS Code Copilot, Cursor and Gemini CLI.
- Cursor: elicitation modes, behaviour under Run Everything, output and tool-count limits.
- VS Code: elicitation under Allow all.
- `structuredContent` handling outside Codex.
- Codex default timeouts: docs and source disagree.
- Whether clients other than Claude Code act on `anthropic/*` `_meta`.
- Nothing was run; all findings come from docs, source and issues.

## Sources
- Spec: modelcontextprotocol.io/specification/2026-07-28 (changelog, versioning, MRTR, elicitation, tools, stdio, streamable-http, pagination, progress), schema.ts, local-server-security, client-best-practices, client-matrix
- C# SDK: github.com/modelcontextprotocol/csharp-sdk (v2.4.1 source, docs, releases, issues 1673, 2004, 2060), NuGet index
- Anthropic: code.claude.com/docs/en (mcp, hooks, permission-modes, permissions, env-vars); claude.com/docs/connectors/building (index, elicitation, mcpb, review-criteria); support article 10949351; platform.claude.com tool search; "Writing tools for agents"; anthropics/claude-code#114333
- OpenAI: learn.chatgpt.com/docs (mcp, hooks, config-reference, approvals); github.com/openai/codex at rust-v0.177.4; issues 60158, 66715
- Microsoft/GitHub: microsoft/vscode-docs (dated 2026-12-09); docs.github.com Copilot CLI and hooks references
- Cursor: cursor.com/docs/mcp (redirects to docs.grok.com), run-modes, hooks, permissions; forum threads 162243, 165391, 172829
- Google: google-gemini/gemini-cli docs/tools/mcp-server.md
