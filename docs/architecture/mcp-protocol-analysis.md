# MCP protocol analysis

Evidence and links: [R2](../discovery/research/02-mcp.md). Client behaviour comes from documentation and source code dated December 2026 and changes often.

## Specification

The current version is **2026-07-28**, which breaks with earlier ones:

| Change | Effect on us |
|---|---|
| No `initialize` handshake, no sessions | Keep no state per connection |
| Server questions are returned as a result, and the client calls the tool again with the answer | The handler runs twice; nothing may happen before the answer is validated. State passed through the client needs integrity protection and single use (SEC-18) |
| Sampling, roots and protocol logging deprecated | Do not use them |
| Earlier clients remain common | Support both generations |

**C# SDK 2.4.1** (Apache-2.0 package) supports both generations over stdio. 2.4.0 had serialization faults, so 2.4.1 is the minimum.

## Feature use

| Feature | Use | Reason |
|---|---|---|
| Tools | Yes | The only feature that works in every target client |
| Structured results | Yes, with the same JSON as text | Codex passes only the structured part to the model; others may use only text |
| Output schemas | Yes | Contract tests, clearer results |
| Annotations | Yes, all four set explicitly | Codex uses them for approval. They are hints, never protection |
| Error results | Yes, with stable codes | Lets the assistant correct itself |
| Server instructions | Yes, brief; the first 512 characters stand alone | Codex may shorten them |
| Progress | When requested by the client | Optional aid for saving attachments |
| Cancellation | Yes | Frees the connection |
| Elicitation | Only for send approval, phase 6 | See below |
| Resources | No | Not consistently offered to the model |
| Prompts | No in v0.1 | Support varies; examples in the documentation do the same job |
| Tasks, Apps, Skills extensions | No | Little support, no need |
| Protocol paging | Not needed | It pages the tool list; mailbox results have their own cursor |

## Clients

| | Claude Code | Claude Desktop | Codex | VS Code Copilot |
|---|---|---|---|---|
| stdio | Yes | Yes | Yes | Yes |
| Elicitation from a local server | Yes | **Yes in the Code tab** (tested 2026-12-15); reportedly not for `.mcpb` extensions | Yes | Yes |
| Can be answered without a person | **Yes, by hooks** | Yes in the Code tab, by hooks | **Yes, for empty forms in full-access mode** | Cancelled in Autopilot |
| `readOnlyHint` affects approval | Not documented | Depends on settings | **Yes, skips it in `auto`** | Do not assume |
| Result limit | 25,000 tokens or 50,000 characters | About 150,000 characters | Varies by model | Copilot CLI: 20 KiB |
| Call limit | Long | 240 s | 60 s documented, 300 s in source; MM-005 sets it explicitly | Copilot CLI: 30 s |
| Configuration | `claude mcp add`, `.mcp.json` | `claude_desktop_config.json`, `.mcpb` | `~/.codex/config.toml` | `~/.copilot/mcp-config.json`, `.mcp.json` |

Cursor and Gemini CLI also run stdio servers. They are expected to work but are not release criteria.

**Design limits:** 16 KiB of JSON per result. It is sent twice, as text and structured content, so the message itself is at least twice that; MM-005 measures message size, what the model sees, and truncation separately. Also 25 s per call, at most 15 tools, full tool names under 64 characters.

## Can one executable serve all clients?

**Yes, we expect so (A-06).** All of them start a command with arguments. The server looks at declared capabilities, never at the client's name, and asks for input only if the client declared form elicitation. Only the setup text differs. One vendor-specific field is included as static data: `anthropic/requiresUserInteraction` on the send tool, which others are expected to ignore.

Points to handle:
- Codex may share one process between conversations, and Claude Desktop may start two. Local files need locking across processes.
- Clients pass on different environment variables, so the server depends on none.

## Approval in clients is not a security control

1. Each client can be set to approve everything, by rule, mode or hook.
2. A client may let a second AI model decide.
3. The specification treats a client and its stdio server as one trust domain. An answer received through the client is the client's statement, not proof of a person.

Consequently:

| Layer | Role |
|---|---|
| Server policy: capabilities, allowlist, limits | **The control** |
| Draft, sent by the user in their mail program | **The strongest ordinary approval** |
| Elicitation and client prompts | Additional friction; recorded as "client reported acceptance" |

## Telemetry caution

An open SDK issue (2060) reports that error text can end up in trace data. Tracing stays off, and errors contain only fixed text (SEC-24).
