# Provider compatibility

**Status of all entries, including "supported" below: documented, not demonstrated.** No account was used. A provider becomes *demonstrated* when the [provider checklist](../engineering/testing-strategy.md) has been run against it, with the date recorded here. Sources and limits per provider: [R4](../discovery/research/04-providers.md).

## Support tiers

| Tier | Meaning | Providers | Phase |
|---|---|---|---|
| **1. Supported first** | Works with a password or app password | Generic IMAP hosts, Fastmail, iCloud, Yahoo, Zoho, Proton Mail Bridge | 2 |
| **2. Supported with OAuth** | Browser sign-in with a client ID from the project | Outlook.com | 5 |
| **3. Conditional** | Needs an administrator or the user's own client ID | Microsoft 365, Exchange Online | 5 |
| **On hold** | Technically possible, policy unresolved | Gmail, Google Workspace | After Q-01 |

## Matrix

| Provider | IMAP | SMTP | Sign-in available to us | Own app registration | Administrator | Setup effort | Main obstacle |
|---|---|---|---|---|---|---|---|
| Generic host, cPanel, Dovecot | Yes, 993 | Yes, 465 or 587 | Password | No | No | Low | Certificate names, shared-host limits |
| Fastmail | Yes | Yes | App password | No | No | Low | Basic plan has no IMAP or SMTP |
| iCloud Mail | Yes | Yes, 587 | App-specific password | No | No | Low | Two-factor sign-in required |
| Yahoo Mail | Yes | Yes | App password; OAuth only by approval | - | No | Low | Folder view capped at 1,000 messages by default |
| Zoho Mail | Yes, host varies by region and plan | Yes | App password | No | No | Medium | New free users have no IMAP |
| Proton Mail Bridge | Local, STARTTLS or TLS | Local | Bridge credentials | No | No | Medium | Paid plan; Bridge must run; local certificate |
| Outlook.com | Yes, off until the user enables it | Yes, 587 | OAuth only | Project supplies it | No | Medium | Registration of the client ID |
| Microsoft 365, Exchange Online | Yes, can be disabled | Yes, can be disabled | OAuth | Project or tenant | **Usually** | High | Default policy blocks user consent to IMAP |
| Gmail | Yes | Yes | App password, or OAuth with own client | Yes, per user | No | High | AI Tools Addendum |
| Google Workspace | Yes | Yes | As Gmail, administrator decides | Yes | Often | High | AI Tools Addendum |

## Behaviour that affects the design

| Provider | Folders and identity | Sent copy after SMTP | Documented limits |
|---|---|---|---|
| Gmail | Labels appear as folders, so one message has several references. `X-GM-MSGID` identifies it. Removing it from a folder leaves it in All Mail | Saved by server | 15 connections; 2,500 MB/day download; 500 or 2,000 messages/day |
| Microsoft 365 | Folder roles may be missing, so names may be needed | **Sources conflict** | 3 SMTP connections; 30 messages/minute; 10,000 recipients/day |
| Outlook.com | As above | Unknown | Up to 5,000 recipients/day, 500 per message |
| iCloud | Sign-in name for IMAP is usually the part before `@` | Unknown | 1,000 messages/day; 20 MB |
| Yahoo | Default cap of 1,000 visible messages per folder unless `UIDONLY` is used | Unknown | Connections unknown |
| Fastmail | Broad extension support seen before sign-in | Unknown | 8,000 messages/day on Standard |
| Zoho | - | Saved by server, duplicates possible | Depends on reputation |
| Proton Bridge | Labels may appear as folders (unverified) | Unknown | - |
| Dovecot | No folder roles by default | Not saved, client must add it | 10 connections per user and address by default |

**Consequences**
- At most two connections per account.
- `CONDSTORE`, `SORT`, `THREAD` and `SPECIAL-USE` are never required.
- The Yahoo cap must be visible: when a server limits the folder view, results carry a warning (FR-READ-17). Whether MailKit can use `UIDONLY` is unverified (Q-13, MM-004). If it cannot, describe Yahoo support as limited to recent mail.
- The Sent-copy rule is an account setting with a preset. If it is unknown, look for the message in Sent before adding it.

## Microsoft

1. Basic password sign-in for IMAP has been removed from Exchange Online and Outlook.com.
2. For SMTP, password sign-in becomes off by default for existing tenants at the end of December 2026. The final removal date is to be announced in the second half of 2027. OAuth for SMTP remains.
3. Under Microsoft's managed consent policy, a user cannot approve `IMAP.AccessAsUser.All`. Six mail clients, including Thunderbird, are exempt. Verified on the live page, updated 2026-12-07.
4. Graph does not avoid this: `Mail.Read` is blocked as well.
5. `SMTP.Send` is not named in the block list, so request it separately and only when sending is enabled.

**Plan:** one project client ID for Outlook.com; for Microsoft 365, an administrator approval link with a one-page guide, or a client ID supplied by the organization.

## Google

1. **AI Tools Addendum**, last modified 2026-11-24, in effect from 2027-02-01. A tool that gives an AI agent access to Workspace user data must use Google's own MCP server or command-line tool. Verified on the live page.
2. The text names APIs, connectors, proxies and third-party services. It does **not** mention IMAP, SMTP, app passwords, consumer Gmail or local programs. Whether they are covered is unknown ([Q-01](../discovery/assumptions-and-open-questions.md)).
3. A shared client ID is not workable: unverified clients stop at 100 users, and verification may require a yearly paid assessment.
4. A user's own client in Google's "Personal" mode has no such cap. Sign-in by device code does not support Gmail access.

**Plan:** no Gmail preset and no claim of Gmail support until Q-01 is answered. The "other" option is not technically blocked for Gmail; the documentation states the unresolved policy and points to Google's official MCP server.

## Provider APIs: Graph, Gmail API and JMAP

| API | What it adds over IMAP | Recommendation |
|---|---|---|
| Microsoft Graph | Read-only access enforced by the provider; works where IMAP and SMTP are disabled | **Could**, after 1.0, when users ask |
| Gmail API | Narrower permissions | **No**, until the Addendum is clarified |
| JMAP | Cleaner protocol | **No**; among the listed providers only Fastmail was found to offer it |

**Read-only over IMAP is a promise made by this program, not by the provider.** Neither Google nor Microsoft offers a read-only IMAP permission. A stolen token or app password gives full access to the mailbox.

No provider abstraction is introduced now. The internal boundary described in the [architecture overview](../architecture/architecture-overview.md) is where one would be added when a second backend is real.
