# Authentication and credentials

Evidence: [R4](../discovery/research/04-providers.md), [R5 §3](../discovery/research/05-security.md). Decisions: [ADR-0008](adr/0008-account-vault.md), [ADR-0011](adr/0011-authentication-strategy.md).

## Sign-in methods

| Method | Use | Assessment |
|---|---|---|
| App password | **v0.1, preferred** | Simple, revocable, broadly supported. Gives full mailbox access |
| Account password | v0.1, where the host offers nothing else | Accepted with a note |
| OAuth, authorization code with PKCE, system browser | **Phase 5**, Microsoft first | Best for providers that require it |
| OAuth device code | Phase 5, fallback only | Many organizations block it because it is used in phishing. Not available for Gmail |
| Embedded browser | No | Discouraged for native applications |
| Client secret in the program | No | Cannot be kept secret in distributed software |

## Separation of setup and use

Signing in is interactive and belongs in the command-line program. The server never asks for a secret, opens no browser and shows no dialog. If a sign-in has expired, the tool returns `auth_required` with the command to run.

```mermaid
sequenceDiagram
  actor U as User
  participant C as mailmcp CLI
  participant B as System browser
  participant P as Provider
  participant V as OS credential store
  participant S as mailmcp serve
  U->>C: account add (Outlook.com)
  C->>B: Open sign-in (PKCE, loopback callback)
  B->>P: User signs in and consents
  P-->>C: Code, exchanged for tokens
  C->>V: Save account record and token cache
  Note over C,V: No MCP client involved
  S->>V: Read at start
  S->>P: Renew access token when needed
  S->>V: Save rotated refresh token, locked across processes
```

Request the narrowest permission: IMAP first, SMTP only when the user enables sending.

## The account vault

One protected record per installation holds all accounts. For each account it contains the **secret together with everything that determines where the secret goes and what may be done with it**: server addresses, TLS mode, certificate pin, user name, identities, capabilities, recipient allowlist, download and outbox folders.

Why together: an agent that may edit files but not run commands could otherwise change an ordinary settings file, grant itself rights, or name the attacker's host and have the real password sent there. The same goes for launch settings that point to another file.

**Limit of this protection:** it does not stop a program that can call the credential store, or a repository whose MCP configuration starts a program of its own choice. See [residual risks](threat-model.md#residual-risks).

**Older copies.** An older vault file is still validly encrypted, so putting it back could restore a revoked permission or a removed password. Each save therefore increases a generation number. On Windows the latest number is also kept in the user's registry, outside ordinary files, and an older vault is refused; using the backup requires a command by the user. For macOS and Linux, MM-003 examines whether the same is possible. Until then this protection is not claimed there.

There is therefore **no configuration file to edit**. `mailmcp account show` displays the settings without secrets.

## Where it is stored

| Platform | Store | Protects against | Does not protect against |
|---|---|---|---|
| Windows | File encrypted with DPAPI | Other users, copied disk | Any program running as the user |
| macOS | Login Keychain | As above, partly other programs | A tool running under the shared `dotnet` host may share its access with other .NET programs (Q-03) |
| Linux | Secret Service, such as GNOME Keyring or KWallet | Other users, locked session | Any program in the unlocked session |
| No desktop session | User-configured secret file, phase 7 | Other users, by file permission | Any program running as the user |

Windows Credential Manager is not used because one entry is limited to 2,560 bytes.

**Library.** Windows: a small DPAPI adapter of our own, because MSAL's version overwrites the file in place and only logs a failed write. macOS and Linux: the `Storage` class in `Microsoft.Identity.Client.Extensions.Msal` 4.93.0 (MIT) is the first candidate, with own adapters as the alternative. Spike MM-003 decides. On every platform we add our own lock across processes and read each save back ([ADR-0008](adr/0008-account-vault.md)). `Devlooped.CredentialManager` is ruled out because its binary has a fee-based licence.

**No plaintext fallback.** When no store is available, setup stops and explains what to install.

## Rejected ways to supply secrets

| Option | Reason |
|---|---|
| Environment variables in client configuration | Plaintext, inherited by child processes, easily committed |
| Command arguments | Visible in process lists and shell history |
| MCP elicitation | Forbidden for secrets by the specification |
| Home-made encrypted file with the key beside it | Only looks protected |
| Password manager command, such as `op read` | Promising, since it can require a gesture. Reconsider after 1.0; must never be configurable from a repository |

## What remains exposed

A program running as the same user can read these stores or use the same credential directly. This includes an AI agent with shell access. See [residual risks](threat-model.md#residual-risks).
