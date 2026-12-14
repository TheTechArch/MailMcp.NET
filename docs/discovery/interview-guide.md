# Interview guide

For work item MM-013: 5 to 10 conversations of about 20 minutes, held before [D-02](../planning/decision-register.md) is decided. They test assumptions A-01, A-02 and A-05.

## Who to ask

At least five people, and no more than half of them close friends.

| Group | Wanted | Tests |
|---|---|---|
| Uses an AI assistant and has mail outside Gmail and Microsoft 365 | 3 or more | A-02 |
| Works with many emails and attachments, such as publishing, press or research | 2 or more | A-01, UC-13 |
| Developer using Claude Code, Codex or similar | 2 or more | A-01 |
| Uses AI but would not connect it to mail | 1 or more | What stops people |

One person can belong to several groups.

## Before you start

- Say that you are exploring an idea and that "I would not use this" is a useful answer.
- **Do not describe the product until part 3.** People are polite, and the description steers the answers.
- Ask about what they did, not what they would do.
- Do not ask to see their mail, and do not record without permission.

## Questions

### Part 1: today (8 minutes)

1. Which email accounts do you use, and who hosts them?
2. Which AI assistants do you use, and for what?
3. Tell me about the last time you spent too long on something in your email. What did you do?
4. Have you used an AI with your email, also by copying and pasting? What happened?
5. Have you tried to connect an AI to your mailbox? If you stopped, why?

### Part 2: trust (5 minutes)

6. What would you let an assistant do in your mailbox without asking you? What must it never do?
7. When it has written a reply, where do you want to find it, and what happens next?
8. Do you have accounts that must be kept apart, such as work and private?

### Part 3: the idea (5 minutes)

Read this aloud:

> A small program on your own computer that lets your AI assistant search and read your mail, save attachments and write drafts. It cannot send. You set the permissions for each account. What the assistant reads is sent to the company behind it.

9. What would you use it for first, if anything?
10. What is missing, or would stop you?
11. You install it from a terminal and create an app password at your mail provider. Would you do that? Have you made an app password before?

### Close (2 minutes)

12. May I contact you when there is something to try? Who else should I ask?

## Notes

One sheet per conversation. **Keep the notes out of this public repository**, use a number instead of a name, and delete them when D-02 is decided. Only totals and anonymous findings go into the documents.

```text
Number:            Date:
Mail hosts:        AI clients:
Real problem from the past (question 3):
Has tried to connect an AI (4, 5):   yes / no, because
Must never (6):
Draft enough (7):  yes / wants sending / unclear
Accounts to keep apart (8):
First use (9):
Blocker (10, 11):
Wants to try it (12): yes / no
```

## Reading the answers

Set before the first conversation, so that the result is not adjusted to fit. The numbers are rules of thumb for a small group, not statistics.

| Question | Supports the plan | Suggests a change |
|---|---|---|
| A-01: is the need real? | At least half describe a recent problem that search, reading, attachments or drafts would solve | Fewer than a third do: do not start a product. Contribute, or build only for your own use |
| A-02: are other providers common? | At least a third want this for a mailbox outside Gmail and Microsoft 365 | Nearly all need Microsoft: OAuth moves ahead of v0.1, or contribute to a project that has it |
| A-05: is a draft enough? | Most are content to send by hand | Most call it useless without sending: reconsider phase 6 |
| Attachments and drafts in v0.1 | Either appears as a first use, unprompted | Neither does: release reading alone |
| Terminal installation | At least half would do it | Most would not: move the Claude Desktop bundle (MM-080) forward |

Results between the two columns are unclear: hold a few more conversations, up to ten.

"I would use it" counts for little. A problem they have already tried to solve, or asking to try it, counts for much more.
