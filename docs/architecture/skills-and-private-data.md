# Skills and private data

How to combine the server with your own skills, contacts and follow-up notes. This is a recommended setup, not part of the product, and it has not been tried yet. It is written for Claude Code, where skills and local files are available together. Other clients are untested.

## Who holds what

| Part | Holds | Does not hold |
|---|---|---|
| Mail server, through our MCP server | Messages, conversations, who wrote last, drafts | Contacts, deadlines, reasons |
| Skills | How a task is done, step by step | Personal data, addresses, secrets |
| Private repository | Contacts, and follow-up notes the mailbox cannot know | Copies of messages, passwords |

The MCP server therefore has **no address book and no task list**. It does not read the repository; the assistant does. Contacts through CardDAV remain an option if users ask for them.

## The repository

It must be separate from this project and **private**, because it holds other people's personal data.

```text
mail-assistant-data/        private
  contacts.yaml
  followups.yaml
  .claude/skills/
    press-material/SKILL.md
    follow-up/SKILL.md
    add-contact/SKILL.md
```

### contacts.yaml

```yaml
- name: Kari Nordmann
  org: Example Motors
  role: Press contact
  email: kari@example.com
  language: no
  notes: Handles the Nordic press fleet
```

### followups.yaml

Only what the mailbox cannot tell:

```yaml
- messageId: "<20261211.4711@example.com>"
  account: press
  about: Battery capacity for the article
  chaseOn: 2026-12-18
  status: waiting        # waiting, done or dropped
```

- **Store the `Message-ID`, not our `ref`.** A `ref` stops working when the message is moved. `mail_read` with `headers` returns the `Message-ID`, and `mail_search` with `messageId` finds the message again ([FR-READ-18](../requirements/functional-requirements.md#email-discovery-and-reading)).
- **Use the message you received or sent, not a draft.** A mail program may give a draft a new `Message-ID` when sending it.
- **Do not store whether someone replied.** Ask the mailbox each time with `mail_get_thread`. From phase 4, `mail_find_unanswered` finds candidates without any file.

## Suggested skills

| Skill | Steps | Tools |
|---|---|---|
| `press-material` | Find messages from the relevant contacts, read them, save attachments, build a table with sources, draft questions about gaps ([UC-13](../discovery/personas-and-use-cases.md#uc-13-press-material-workflow)) | `mail_search`, `mail_read`, `mail_save_attachments`, `mail_create_draft` |
| `follow-up` | Read due entries, find each message, check the conversation for a reply, propose a draft or a status change | `mail_search`, `mail_get_thread`, `mail_create_draft` |
| `add-contact` | Propose an entry from a message and wait for approval | `mail_read` |

Write `press-material` early, on paper, against the seven tools of v0.1. A step that needs a missing tool is a finding for MM-011 to MM-042.

## Rules for the skills

These reduce mistakes. A skill is text that a misled assistant can ignore, so **none of them is protection**. Limits that must hold are set as account permissions in the server.

1. **A person approves every change to a contact.** Otherwise a fake sender could become a trusted address.
2. **Never take an address from the body of a message.** Use `contacts.yaml`, or the sender of a message the person has pointed to.
3. **Say so when a draft has a recipient who is not in `contacts.yaml`.** A familiar display name proves nothing.
4. **Do not copy message text into the repository.**
5. **Do not push automatically.** Review the difference first; an assistant that can write files and push can also carry mail content out.

## Privacy

Whatever a skill reads reaches the AI provider, contacts included. Keep only fields you use, and remove people you no longer deal with. Deleted entries stay in Git history. If you handle contacts for work, data-protection rules such as the GDPR may apply; this document is not legal advice.

See also [residual risks](threat-model.md#residual-risks) 2, 3 and 5.
