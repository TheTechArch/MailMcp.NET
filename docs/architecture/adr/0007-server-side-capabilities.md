# ADR-0007: Six capabilities per account, read-only default

Status: Proposed · Date: 2026-12-14

**Context.** Clients differ in how they ask for approval, and they can be set not to ask. One competitor's read permission also allows deletion.

**Decision.** Each account holds a set of independent capabilities.

| Capability | Allows | Default |
|---|---|---|
| `read` | List, search, read | On |
| `download` | Save attachments to the download folder | Off |
| `draft` | Create and replace own drafts | Off |
| `organize` | Flags, moves, creating folders | Off |
| `trash` | Move to Trash | Off |
| `send` | Send own drafts, within the limits of ADR-0009 | Off |

They are checked when tools are registered and again for every call, and changed only with the command-line program.

**Alternatives.**
- Ordered levels: simpler, but moving mail and drafting are unrelated rights.
- Per client: cannot be verified, because a client's name is only its own claim. `--read-only` and `--account` narrow access per client instead.
- Per tool: too fine to explain.

**Consequences.** Users must grant rights deliberately, so `account add` asks in plain language. `trash` is separate because providers may empty Trash automatically.

**Reconsider when** users regularly grant everything, which would show that the split does not help them.
