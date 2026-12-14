# ADR-0008: Account settings stored with the secret

Status: Proposed · Date: 2026-12-14

**Context.** Many AI agents can edit files without being able to run commands freely. If permissions, server address or allowlist were in an ordinary file, a misled agent could grant itself sending rights, or point the program at another host and have the real password sent there, with a simple file edit. Launch settings from a repository could do the same by naming another file.

**Decision.** Address, TLS settings, user name, secret, identities, capabilities, allowlist and folders form one record in the operating system's credential store. There is no configuration file.

Storage rules: one lock across processes around every read-change-write; every save is read back and compared; an unreadable record is an error, never an empty vault; on Windows our own small DPAPI adapter writes to a temporary file, replaces atomically and keeps one backup. Each save raises a generation number, also kept in the user's registry on Windows; an older vault is refused unless the user restores it by command. Running servers check the number before each mail operation, so a revoked permission stops working without a restart. For macOS and Linux, MSAL Extensions' `Storage` class is the first candidate, to be confirmed by spike MM-003.

**Alternatives.** MSAL `Storage` on all platforms (see consequences); a JSON file plus the secret in the store (usual, but open to redirection); the same with a signature (more complex, and the key is readable by the same user); an own encrypted file.

**Consequences.**
- Nobody edits JSON, and nothing sensitive can be committed by accident.
- Settings cannot be managed with ordinary file tools; `account show` compensates.
- It gives no protection from programs of the same user. That includes a repository whose MCP configuration starts a program of its own. On Linux, a changed session-bus address could also present a forged record; MM-003 checks whether the standard address can be enforced.
- Without the generation check, anyone able to write files could put back an older vault and with it a revoked permission. On macOS and Linux this remains possible until MM-003 shows a way to prevent it.
- Reading the MSAL source showed no cross-process lock, direct overwriting on Windows, and write failures that are only logged. Hence the storage rules above.

**Changed while building the pilot (2026-12-14).**
- The previous version is deleted as soon as the new one has been read back. A lasting backup would keep passwords and permissions that were just removed.
- The file is `.mailmcp\vault.bin` in the user's profile folder, not in AppData, because packaged desktop programs see a private copy of AppData.

**Reconsider when** MM-003 shows that a platform store cannot hold the record reliably.
