# Distribution and onboarding

Evidence: [R6 §2 to §4](../discovery/research/06-engineering.md). Names below are placeholders until [D-01](../planning/decision-register.md).

## Channels

| Channel | Phase | User needs | Effort | Comment |
|---|---|---|---|---|
| **NuGet tool**, package type `McpServer` | **3** | .NET 10 SDK | Low | Main channel |
| **GitHub Releases**, self-contained archives | **3** | Nothing | Low | For users without .NET |
| **Official MCP registry** | **3** | - | Low | Listing only, still in preview. Requires an `mcp-name` line in the package README |
| Claude Desktop bundle, `.mcpb` | 7 | Nothing | Medium | One file per system and processor. Installs by double-click |
| Homebrew, own tap; Scoop, own bucket | 7 | Homebrew or Scoop | Low | Homebrew core asks for 225 stars, 90 forks or 90 watchers for self-submitted projects |
| Windows Package Manager | 7 | Built in | Medium | After signing |
| Claude plugin directory | 7 | Claude | Medium | No longer accepts `.mcpb` directly; compiled programs are reviewed by hand |
| Container image | After 1.0 | Docker | Medium | No access to the host's credential store |
| Docker catalog, GitHub MCP registry | After 1.0 | - | Medium | When there is demand |
| Smithery | No | - | - | Hosting ended 2026-10-31 |

### Use an installed tool, not `dnx`, as default

`dnx` starts a package without installing it. That suits a trial, but the first download of about 50 MB may exceed a client's start limit (10 s in Codex's documentation), and it can silently pick up a new version of a program with mailbox access. **Recommend `dotnet tool install -g`**, and mention `dnx` with a fixed version for trials.

Both read NuGet settings from the current folder upwards, so a hostile repository could supply the package from its own feed even with a fixed version. Instructions therefore say to run them outside any repository and name the source. Client entries never use `dnx`.

## Code signing

| Platform | Situation | Plan |
|---|---|---|
| NuGet | Signed by nuget.org | Nothing to do |
| Windows | Azure signing costs about 10 USD a month but excludes individuals outside the USA and Canada. Norwegian organizations qualify. SignPath is free for open source but requires an existing release | Unsigned archives in v0.1, with checksums and provenance. Apply to SignPath afterwards |
| macOS | Apple membership costs 99 USD a year. Without it, the keychain may ask again after every update | Decide after MM-003 ([D-11](../planning/decision-register.md)) |

## Commands

| Command | Purpose | Phase |
|---|---|---|
| `mailmcp account add` | Guided: provider, address, secret, test, permissions | 1 |
| `mailmcp account list`, `show <alias>` | Overview; settings without secrets | 1 |
| `mailmcp account test [alias]` | Step-by-step connection check | 1 |
| `mailmcp account set <alias>` | Change permissions, folders, identities, folder roles, certificate pin | 1 |
| `mailmcp account remove <alias>` | Delete settings and secret | 1 |
| `mailmcp serve [--account a] [--read-only]` | MCP server, started by the client | 1 |
| `mailmcp setup <client> [--write]` | Show or write client configuration | 2 |
| `mailmcp doctor` | Diagnosis that is safe to share | 3 |
| `mailmcp account login <alias>` | OAuth sign-in again | 5 |
| `mailmcp sends` | Show uncertain sends and settle them | 6 |

Differences from the suggestion: no `init`, because adding the first account does it. `configure` became `setup`, one command for every client.

## From installation to the first answer

```powershell
dotnet tool install -g <package> --source https://api.nuget.org/v3/index.json
```

```powershell
mailmcp account add
```

```text
Provider?   1 Fastmail  2 iCloud  3 Yahoo  4 Zoho  5 Proton Bridge  6 Other
> 1
Email address: kari@example.com
Create an app password: https://...          (the provider's own page)
App password: ********
  Server found      ok
  Encrypted         ok
  Signed in         ok
  Folders           inbox, sent, drafts, archive, trash
Short name for this account [example]: press
The AI may read this mailbox. Also allow:
  Save attachments to a folder?            [y/N] y
  Create drafts? You send them yourself.   [y/N] y
Saved. Read docs/limits for what this does not protect against.
```

```powershell
mailmcp setup claude-code --write
```

Then ask the assistant: "Which unread messages from this week need an answer?"

**Three commands, no files to edit.** An account at an unknown host needs host name and port in addition; the program tries common names on the address's own domain and asks for confirmation before sending a password. If folder roles had to be guessed, it asks the user to confirm them.

The goal is 5 minutes ([NFR-USE-01](../requirements/non-functional-requirements.md)). The app password is usually the slowest step, so the direct link matters most.

## What each client needs

| Client | What `setup` does |
|---|---|
| Claude Code | Runs or prints `claude mcp add --scope user`. User scope avoids writing into a repository |
| Claude Desktop | Adds an entry to `claude_desktop_config.json` |
| Codex | Runs or prints `codex mcp add` |
| VS Code | Prints an install link, or adds an entry to the user's MCP file |

The entry contains only the program path and `serve`. It never contains a password.
