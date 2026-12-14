# 04 - Email providers: IMAP/SMTP, auth, barriers

Date: 2026-12-14. Everything here is **documented compatibility, never tested**; no account was created and no login attempted.

Labels: **V** = VERIFIED (official page, source number in brackets). **S** = SECONDARY. **U** = UNVERIFIED. **I** = our inference from verified facts. **O** = OBSERVED: capability line or EHLO reply returned *before* login by the public server on 2026-12-14. More may be advertised after login.

## 0. Findings that drive strategy

1. **Google now has a rule aimed at this product category.** The Workspace AI Tools Addendum (last modified 2026-11-24) says a "GWS Access Tool" that is, or is driven by, an AI agent, harness or model "must use a Google MCP", and bars circumventing this (V [1]). Google gives 2027-02-01 for enforcement (V [2][3]).
   - The Addendum supplements the Google APIs Terms. Its "Access Point" covers "a GWS API, connector, proxy, command line interface, or third-party service" connected to a listed Workspace service (V [1]).
   - It never mentions IMAP, SMTP, app passwords or local tools (V, full text read [1]). The rollout pages speak of REST APIs (V [2][3]) and also do not address consumer @gmail.com accounts.
   - Whether IMAP via a Google OAuth client is caught is **unresolved (U)**. The wording is broad enough that it should not be assumed exempt (I). Get Google's answer or legal advice before marketing Gmail support.
2. **Google "Personal mode"** makes bring-your-own-client (BYO) far more workable: one user, no verification, no user cap, no 7-day expiry, no warning screen (V [4][5]).
3. **Microsoft 365: a public client ID will not let ordinary users self-onboard** under the Microsoft-managed consent policy. `IMAP.AccessAsUser.All` is excluded from user consent; six named mail clients are exempt (V [6]). Switching to Graph does not help: `Mail.Read` is excluded too (V [6]).
4. **No read-only IMAP OAuth scope** was found at Google or Microsoft. Least privilege requires Gmail API or Graph; over IMAP, "read-only" is only our own client-side promise.
5. **Passwords/app passwords cover most of the rest**: iCloud, Yahoo, Fastmail, Zoho, Proton Bridge, generic hosts.

## 1. Matrix

| Provider | IMAP (implicit TLS unless noted) | SMTP | Auth usable by a new OSS app | Complexity | Main barrier |
|---|---|---|---|---|---|
| Gmail personal | imap.gmail.com:993 [7] | smtp.gmail.com:465 TLS / 587 STARTTLS [7] | App password (2SV) or OAuth | High | Addendum; restricted scope |
| Google Workspace | same | same | OAuth; app password if available | High | Same, plus admin app control |
| Outlook.com | outlook.office365.com:993 [8] | smtp-mail.outlook.com:587 STARTTLS [8] | OAuth only | Medium | App registration; IMAP off by default |
| Microsoft 365 | outlook.office365.com:993 [9] | smtp.office365.com:587 STARTTLS [9] | OAuth (IMAP); OAuth advised for SMTP | High | Admin consent; SMTP AUTH/IMAP disabled |
| iCloud | imap.mail.me.com:993 [10] | smtp.mail.me.com:587 (STARTTLS) [10] | App-specific password | Low | 2FA required |
| Yahoo | imap.mail.yahoo.com:993 [11] | smtp.mail.yahoo.com:465/587 [11] | App password | Low | OAuth is approval-gated |
| Fastmail | imap.fastmail.com:993 [12] | smtp.fastmail.com:465 TLS / 587 STARTTLS [12] | App password; OAuth for JMAP | Low | Basic plan has no IMAP/SMTP |
| Proton Bridge | local, default port 1143 (S) | local, default 1025 (S) | Bridge-generated credentials (U) | Medium | Paid plan; local certificate |
| Zoho | imap.zoho.com / imappro.zoho.com:993 [13] | smtp.zoho.com / smtppro.zoho.com:465/587 [13] | Password or app password | Medium | Region/plan hosts; new free users lack IMAP |
| cPanel-style | mail.example.com:993 [14] | mail.example.com:465 [14] | Password | Low | Certificate name, host limits |

Hosts and ports are V unless marked.

## 2. Google (question a)

**Scope.** `https://mail.google.com/` is the scope for IMAP, POP and SMTP. The only alternative, `gmail.imap_admin`, works solely with Workspace domain-wide delegation (V [15]). `gmail.readonly`, `gmail.modify` and `gmail.send` are Gmail API scopes. `mail.google.com`, `readonly`, `modify`, `compose` and `metadata` are *restricted*; `gmail.send` is only *sensitive* (V [16]).

**Endpoints.** Authorization `https://accounts.google.com/o/oauth2/auth`, token `https://www.googleapis.com/oauth2/v3/token`, as configured in Thunderbird (S for general use [17]). Use Google's discovery document in implementation.

**Verification of a shared client**
- Needs brand verification, home page and privacy policy on the same domain, a demo video, scope justification and a permitted app type; can take "several weeks" (V [18]).
- Permitted types include email clients that work "via a user interface" and productivity tools such as AI summaries (V [19]). Whether a headless MCP server qualifies is U.
- **Security assessment (CASA).** One page ties it to apps able to access data "from or through a third-party server" (V [18]). The Gmail scopes page says storing *or transmitting* restricted data on servers triggers it (V [16]). Other pages phrase it as applying to restricted-scope apps generally (V [19][20]).
  - So a purely local app has an *argument* for exemption, but no explicit local-app exemption was found (U). Sending mail content to a cloud LLM weakens that argument (I).
- Reassessment is yearly (V [18][20]). Google takes no fee; price is agreed with the assessor (V [21]). Figures: community reports of about $540-675 per app/year; a search summary attributed "$500-4,500" to Google's CASA page but we could not find it in the page text (S/U). Budget as unknown.
- Policy also requires encrypted tokens at rest, prompt-injection protection, and gives "granularly require users to confirm the MCP, tool, skill" as an example of contextual consent (V [19]). Good design requirements regardless.

**Unverified use**

| Mode | Users | Refresh token | Warning |
|---|---|---|---|
| External, Testing | 100 listed test users | expires after 7 days | yes |
| External, In production, unverified | 100 new users, project lifetime, not resettable | no 7-day rule documented | yes |
| **Personal** | only the creating account | no 7-day expiry | no |
| Internal (Workspace) | own organisation | n/a | no |

All V [4][5]. Personal mode is chosen once and cannot be converted. Thus shipping one unverified shared client dies at 100 users; **BYO client in Personal mode is the practical OAuth path** for a single account. The user still needs a Google Cloud project, and Workspace users may still need admin action (V [4]).

**Agentic client flag.** Google says AI agent/MCP integrations must use a separate client with "Use this client for an AI-powered agent" selected. Tagging grants no extra scopes or verification relief (V [22]).

**Desktop flow**
- Loopback `http://127.0.0.1:port` with a random port, PKCE S256. Custom URI schemes and copy/paste (OOB) are unsupported for desktop (V [23]).
- Google says an installed app's client secret is "obviously not treated as a secret" (V [24]); it lists it as optional in exchanges (V [23]). Never treat it as protection.
- **Device flow cannot be used**: no Gmail scope is in its allowed list (V [25]). Headless hosts need authorization on a machine with a browser, then token transfer or port forwarding (I).
- Refresh tokens die after six months unused, on password change when Gmail scopes are included, and when 100 tokens per account per client is exceeded (V [24]).

**App passwords.** Require 2-Step Verification; unavailable with security-key-only 2SV, Advanced Protection, and, per the consumer help page, for work/school accounts; all are revoked on password change (V [26]). Yet Workspace documentation keeps app passwords as the exception to password retirement and recommends them for SMTP devices (V [27]). Treat Workspace as "may work, admin-dependent". Plain-password ("less secure apps") access ended 2025-03-14 (V [27]). Google calls app passwords not recommended (V [28]).

**Workspace admin.** By default users may access any third-party app; admins can restrict Gmail, which revokes tokens of untrusted apps (V [29]).

**Server behaviour**
- Labels appear as folders, so one message can appear in several. Use `X-GM-MSGID`, `X-GM-THRID`, `X-GM-LABELS`, `X-GM-RAW`; special-use flags are supported (V [30]). Capabilities O: IDLE, NAMESPACE, QUOTA, X-GM-EXT-1, XOAUTH2, OAUTHBEARER. No MOVE or CONDSTORE pre-login.
- SMTP saves to Sent automatically; Google says not to save a copy. Deleting from a folder leaves the message in All Mail, whereas messages in Trash are purged after 30 days (V [31]).
- Limits: 15 simultaneous clients (V [28]); IMAP 2,500 MB/day down, 500 MB/day up (V [32]); about 24 h sessions, about 1 h with OAuth (V [7]). Sending: 500/day personal, 2,000/day paid Workspace, 100 recipients per SMTP message (V [7]).

**Other open-source clients**
- *Thunderbird* ships its own client IDs; the source says "Don't copy these values for your own application - register one for yourself!" (V, source [17]).
- *NeoMutt/mutt* script: users register their own client and pass the ID in (V, source [33]).
- *email-oauth2-proxy*: BYO, or reuse of another client's ID "with care and restraint" (V, source [34]). MailMcp.NET should not reuse others' IDs.

**Competition.** Google runs an official Gmail MCP server (`gmailmcp.googleapis.com/mcp/v1`) with readonly/compose/modify scopes and confirmation for sensitive actions (V [35]).

## 3. Microsoft (question b)

**Scopes and endpoints.** `https://outlook.office.com/IMAP.AccessAsUser.All`, `https://outlook.office.com/SMTP.Send`, plus `offline_access`; SASL XOAUTH2. Available for Microsoft 365 *and* Outlook.com; authorization code and device code are both documented (V [36]). Endpoints: `https://login.microsoftonline.com/common/oauth2/v2.0/authorize` and `/token` (S, Thunderbird [17]). Shared mailbox: user's token with the shared address as username (V [36]).

**Can we ship one public multi-tenant client ID?** Technically yes (I):
- "Any Entra ID tenant + personal Microsoft accounts" is a supported audience (V [37]), and both permissions can be consented to by personal accounts (V [38]).
- The project needs a tenant and an Azure account with an active subscription (V [37]).
- A public client needs no secret. Redirect `http://localhost`: the port is ignored in matching; IPv6 loopback is unsupported (V [39]).

Result by audience:
- **Outlook.com:** shared client is viable. We found no published user cap (U).
- **Tenants on the Microsoft-managed policy** (default for new tenants): a user cannot consent to IMAP/POP/EAS/EWS scopes. Exempt: Apple Mail, Spark, eM Client, Samsung, Android Mail, **Thunderbird** (V [6]). The change rolled out from late October to late November 2025; existing consents survive (S, Message Center mirror [40]). June-July 2026 added contacts/tasks/people scopes (S [41]).
- `SMTP.Send` and `Mail.Send` are not in the published exclusion list (V [6]), so users may be able to consent to send-only (I). Requesting IMAP and SMTP together would hit the IMAP block (I). **Request scopes incrementally.**
- Other tenants: custom policy decides.
- No application route to join the exempt list was found (U).
- Provide an admin-consent URL, a short admin guide, and a BYO `clientId`/`tenantId` setting.

**Publisher verification.** Free, but needs a verified Microsoft AI Cloud Partner Program account for the organisation, an app registered with a work/school account, and a matching non-`onmicrosoft.com` domain. Risk-based step-up consent blocks most unverified multi-tenant apps registered after 2020-11-08 (V [42]). The managed policy lists no verified-publisher exception, so verification does not unlock IMAP consent (I). Individuals without an organisation may struggle to qualify (I).

**Device code and Conditional Access.** Microsoft recommends getting "as close as possible to a unilateral block" (V [43]). A Microsoft-managed "Block device code flow" policy exists; managed policies start report-only and are switched on after at least 30 days unless opted out (V [44]). MSAL supports device code for personal accounts (V [45]). Use system browser + loopback first; device code as a fallback with a clear error.

**Protocol switches**
- Security defaults disable both IMAP/POP (V [9]) and SMTP AUTH (V [46]). IMAP is otherwise on by default (V [9]). SMTP AUTH can be off per tenant, with a per-mailbox override (V [46]).
- Consequence: a valid OAuth token can still fail. Report "protocol disabled" separately from "authentication failed".

**Basic auth, status today**

| Service | Status |
|---|---|
| Exchange Online IMAP/POP/EWS/EAS | Removed in all tenants; cannot be re-enabled (V [47]) |
| Exchange Online SMTP AUTH | Still works where enabled. **End of December 2026:** off by default for existing tenants, admin can re-enable. Tenants created after December 2026: unavailable by default. Final removal date to be announced in second half of 2027 (V [48]) |
| Outlook.com | Ended 2024-09-16 (V [49]); settings page requires OAuth2/Modern Auth (V [8]) |

The previously announced March/April 2026 rejection schedule was superseded. On 2026-11-19 Microsoft said the exact date and procedure were still to come (V, blog comment [48]). A trade blog says 2027-01-01 (S [50]). OAuth SMTP AUTH is not being retired.

Outlook.com has POP/IMAP access **disabled by default**; the user enables it in settings (V [8]).

**Token lifetimes.** Access 60-90 min (V [51]). Refresh 90 days for public clients, but **12 hours** for some federated guests; tokens rotate and can be revoked (V [52]).

**MSAL.NET**
- `Microsoft.Identity.Client` 4.93.0, `...Extensions.Msal` 4.93.0 (2026-12-01), MIT, targets .NET 8 and netstandard2.0 (V [53][54]).
- Persistence: the extension library is the recommended desktop cache, configured with macOS Keychain and Linux keyring; DPAPI is used in Microsoft's Windows sample. There is an *unencrypted* ACL-restricted file fallback, which must be an explicit opt-in (V [55]).
- Broker: needs `Microsoft.Identity.Client.Broker`. Windows WAM requires an interactive user session and window handle (V [56]). Linux since 4.69.1 needs Microsoft's broker package and X11 (V [57]). macOS was added in 4.72.0, console support in 4.73.0 (V, changelog [58]); the WAM page still says Mac falls back to browser, so docs conflict.
- Recommendation: system browser by default, broker later as optional. An MCP stdio process has no window and stdout is reserved, so sign-in should be a **separate CLI command** (I).

**Server behaviour**
- Capabilities O: UIDPLUS, MOVE, IDLE, NAMESPACE, LOGINDISABLED, AUTH=XOAUTH2. No CONDSTORE, SPECIAL-USE or SORT seen pre-login, so sync must work without CONDSTORE and folder roles may need name mapping.
- **Sent copy conflict:** Microsoft says SMTP submissions are stored in Sent Items (V [59]); a December 2026 trade article says they are not (S [50]). Detect by Message-ID before appending.
- Limits: 30 messages/min, 10,000 recipients/day, 35 MB default send size (V [60]). Outlook.com subscribers: 5,000 recipients/day, 500 per message, 1,000 new recipients/day; lower otherwise (V [61]).

## 4. Other providers (question c)

**iCloud.** App-specific password, requires 2FA, maximum 25, all revoked on Apple password change (V [62]). IMAP username is normally the name without domain; SMTP uses the full address (V [10]). No POP. 1,000 messages and 1,000 recipients/day, 500 per message, 20 MB (V [63]). XOAUTH2 is advertised (O), but no public third-party registration was found (U). Extensions largely unknown until login.

**Yahoo.** App password documented (V [11]). OAuth mail scopes (`mail-r`, `mail-w`) are not self-service: apply by form, prove security and policy compliance, accept terms; Yahoo may revoke access at any time (V [64]). email-oauth2-proxy reports no new registrations are accepted (S [34]). `mail-r` is the one documented **read-only IMAP-related scope** (V listing [65]; enforcement U). Docs describe a default folder cap of 1,000 messages unless `ENABLE UIDONLY`, and IDLE that does not report deletions (V [65]). O: MOVE, UIDPLUS, OBJECTID, SPECIAL-USE, PARTIAL, UIDONLY. **Do not assume full folder visibility or sequence numbers.** Connection limits not found.

**Fastmail.** App password for IMAP/SMTP; not on Basic plan (V [12]). Public OAuth docs cover JMAP scopes; native clients on localhost need no manual registration (V [66]). Thunderbird uses `https://www.fastmail.com/dev/protocol-imap` and `protocol-smtp`, which the public page does not list (S [17]). Refresh tokens rotate and reuse revokes the grant (V [66]), so serialise refresh across processes. Sending 8,000/day Standard, 500 logins/10 min, 70 MB (V [67]). Fastmail has an official MCP server with read-only, write and send levels (V [68]). O: IMAP4rev2, CONDSTORE, QRESYNC, MOVE, SORT, SPECIAL-USE.

**Proton Mail Bridge.** Paid plan only, desktop only (V [69]). STARTTLS/SSL switchable, certificate exportable (V [70]). Linux needs a secret-service keychain or `pass` (V [71]). Support certificate pinning or import for loopback; never a blanket "accept any certificate". Ports are user-changeable. Sent-copy behaviour not found.

**Zoho.** Separate hosts for personal/free and paid organisations, and the account page shows the right one per data centre. New free users get no IMAP (V [13]). App password needed with 2FA or SAML (V [13]). OAuth scope `ZOHOMAIL.PROTOCOL.IMAP` is documented with a *Self Client* (V [72]); generic Zoho OAuth also offers device flow (V [73]). SMTP OAuth is not documented there, and smtp.zoho.com advertised only LOGIN/PLAIN (O). Prefer app passwords. SMTP auto-saves to Sent, duplicates possible (V [74]). Sending limit is reputation-based, no number (V [75]). O: MOVE, UIDPLUS, CONDSTORE, LIST-STATUS.

**Generic/self-hosted.** cPanel recommends 993/465; unencrypted 143/587 only as fallback (V via search excerpt [14]). Dovecot defaults to **10 IMAP connections per user per IP** (V [76]) and defines no special-use folders by default (V [77]). Keep a small pool (1-2). Plain SMTP submission normally does not file a Sent copy, so the client must APPEND (U, common knowledge). Never fall back silently to plaintext.

## 5. IMAP versus Graph / Gmail API (question d)

| Need | IMAP OAuth | API alternative |
|---|---|---|
| Server-enforced read-only | No (Google, Microsoft) | `gmail.readonly` [16]; Graph `Mail.Read` / `Mail.ReadBasic` [38] |
| Read/write without send | Microsoft: omit `SMTP.Send`. Google: impossible, single scope | Graph `Mail.ReadWrite` excludes send [38] |
| No permanent delete | No | `gmail.modify` cannot bypass Trash [16] |
| Send only | `SMTP.Send`; Google none | `gmail.send` (sensitive, not restricted) [16]; `Mail.Send` [38] |
| SMTP AUTH disabled | Blocked | Graph `sendMail`, saves to Sent by default [78] |
| Avoid admin consent in M365 | No | **No**: `Mail.Read*` also excluded [6] |
| Avoid Google restricted verification | No | **No** for reading |

- Microsoft describes the IMAP permission as "Read and write access to mailboxes via IMAP" (V [38]). `EXAMINE` and tool gating limit our behaviour, not a stolen token's power (I).
- **Gmail API is a worse bet than before:** external AI agents are told to use Google's MCP/CLI rather than REST (V [2][3]).
- Graph is justified for M365 tenants with IMAP/SMTP off, or admins demanding least privilege.
- Suggested order: IMAP/SMTP core; Graph as optional second backend behind the same interface; no Gmail API backend until the Addendum is clarified.

## 6. JMAP (question e)

Fastmail offers JMAP publicly (V [66]). The project list shows Cyrus, Apache James, Stalwart and a few small hosts, plus Thunderbird-family Thundermail by a client's claim; no .NET client library was spotted (V list [79]; absence U). No evidence found of Gmail, Microsoft, Apple, Yahoo or Zoho support (U). Defer; keep the abstraction free of IMAP-only concepts such as sequence numbers.

## 7. Recommended support tiers (I)

1. **Tier 1, password/app password:** generic, Fastmail, iCloud, Yahoo, Zoho, Proton Bridge.
2. **Tier 1, OAuth:** Outlook.com with project client ID.
3. **Tier 2:** Microsoft 365 with admin consent or BYO client.
4. **Tier 2, conditional:** Gmail by app password or Personal-mode BYO client, *with a prominent notice on the Addendum*, pending clarification. No shared Google client.

## 8. Could not verify

- Whether the Addendum covers IMAP/SMTP, app passwords, consumer Gmail or locally run tools; what "technical enforcement" does to IMAP tokens.
- Whether Personal mode permits `https://mail.google.com/` in practice (no exclusion found).
- CASA exemption for local apps, and current prices.
- Exact December 2026 date for SMTP AUTH; whether Exchange currently saves Sent copies.
- Whether Microsoft accepts applications to its exempt mail-client list.
- Exchange/iCloud/Yahoo/Zoho IMAP connection limits; post-login capabilities anywhere.
- Sent auto-save for iCloud, Yahoo, Fastmail SMTP and Proton.
- Proton default ports, loopback address and Bridge password beyond search excerpts of Proton support pages.
- Default SMTP AUTH state of individual existing tenants.

## Sources

1. https://workspace.google.com/terms/ai-tools/
2. https://developers.google.com/workspace/tools-safety ; https://developers.google.com/workspace/guides/quota-usage-tiers
3. https://workspaceupdates.googleblog.com/2026/11/mcp-servers-cli-standardized-usage-tiers-now-available.html
4. https://support.google.com/cloud/answer/15549945
5. https://support.google.com/cloud/answer/13464323
6. https://learn.microsoft.com/en-us/entra/identity/enterprise-apps/manage-app-consent-policies
7. https://developers.google.com/workspace/gmail/imap/imap-smtp
8. https://support.microsoft.com/en-us/office/pop-imap-and-smtp-settings-for-outlook-com-d088b986-291d-42b8-9564-9c414e2aa040
9. https://learn.microsoft.com/en-us/exchange/clients-and-mobile-in-exchange-online/pop3-and-imap4/pop3-and-imap4
10. https://support.apple.com/en-us/102525
11. https://help.yahoo.com/kb/SLN4075.html
12. https://www.fastmail.help/hc/en-us/articles/1500000278342
13. https://www.zoho.com/mail/help/imap-access.html
14. https://docs.cpanel.net/cpanel/email/set-up-mail-client/
15. https://developers.google.com/workspace/gmail/imap/xoauth2-protocol
16. https://developers.google.com/workspace/gmail/api/auth/scopes
17. https://raw.githubusercontent.com/mozilla/releases-comm-central/master/mailnews/base/src/OAuth2Providers.sys.mjs
18. https://developers.google.com/identity/protocols/oauth2/production-readiness/restricted-scope-verification
19. https://developers.google.com/workspace/workspace-api-user-data-developer-policy
20. https://support.google.com/cloud/answer/13465431
21. https://support.google.com/cloud/answer/13463817
22. https://support.google.com/cloud/answer/15549257
23. https://developers.google.com/identity/protocols/oauth2/native-app
24. https://developers.google.com/identity/protocols/oauth2
25. https://developers.google.com/identity/protocols/oauth2/limited-input-device
26. https://support.google.com/accounts/answer/185833
27. https://knowledge.workspace.google.com/admin/sync/transition-from-less-secure-apps-to-oauth
28. https://support.google.com/mail/answer/7126229
29. https://knowledge.workspace.google.com/admin/apps/control-which-apps-access-google-workspace-data
30. https://developers.google.com/workspace/gmail/imap/imap-extensions
31. https://support.google.com/mail/answer/78892
32. https://knowledge.workspace.google.com/admin/gmail/gmail-bandwidth-limits
33. https://raw.githubusercontent.com/neomutt/neomutt/main/contrib/oauth2/README.md
34. https://raw.githubusercontent.com/simonrob/email-oauth2-proxy/main/README.md
35. https://developers.google.com/workspace/gmail/api/guides/configure-mcp-server
36. https://learn.microsoft.com/en-us/exchange/client-developer/legacy-protocols/how-to-authenticate-an-imap-pop-smtp-application-by-using-oauth
37. https://learn.microsoft.com/en-us/entra/identity-platform/quickstart-register-app
38. https://learn.microsoft.com/en-us/graph/permissions-reference
39. https://learn.microsoft.com/en-us/entra/identity-platform/reply-url
40. https://mc.merill.net/message/MC1163922
41. https://mc.merill.net/message/MC1304287
42. https://learn.microsoft.com/en-us/entra/identity-platform/publisher-verification-overview
43. https://learn.microsoft.com/en-us/entra/identity/conditional-access/policy-block-authentication-flows
44. https://learn.microsoft.com/en-us/entra/identity/conditional-access/managed-policies
45. https://learn.microsoft.com/en-us/entra/msal/dotnet/acquiring-tokens/desktop-mobile/device-code-flow
46. https://learn.microsoft.com/en-us/exchange/clients-and-mobile-in-exchange-online/authenticated-client-smtp-submission
47. https://learn.microsoft.com/en-us/exchange/clients-and-mobile-in-exchange-online/deprecation-of-basic-authentication-exchange-online
48. https://techcommunity.microsoft.com/blog/exchange/updated-exchange-online-smtp-auth-basic-authentication-deprecation-timeline/4489835
49. https://support.microsoft.com/en-us/office/modern-authentication-methods-now-needed-to-continue-syncing-outlook-email-in-non-microsoft-email-apps-c5d65390-9676-4763-b41f-d7986499a90d
50. https://office365itpros.com/2026/12/09/smtp-auth-oauth2/
51. https://learn.microsoft.com/en-us/entra/identity-platform/configurable-token-lifetimes
52. https://learn.microsoft.com/en-us/entra/identity-platform/refresh-tokens
53. https://api.nuget.org/v3-flatcontainer/microsoft.identity.client/index.json
54. https://www.nuget.org/packages/Microsoft.Identity.Client.Extensions.Msal
55. https://learn.microsoft.com/en-us/entra/msal/dotnet/how-to/token-cache-serialization
56. https://learn.microsoft.com/en-us/entra/msal/dotnet/acquiring-tokens/desktop-mobile/wam
57. https://learn.microsoft.com/en-us/entra/msal/dotnet/acquiring-tokens/desktop-mobile/linux-dotnet-sdk
58. https://raw.githubusercontent.com/AzureAD/microsoft-authentication-library-for-dotnet/main/CHANGELOG.md
59. https://learn.microsoft.com/en-us/exchange/troubleshoot/send-emails/smtp-submission-improvements
60. https://learn.microsoft.com/en-us/office365/servicedescriptions/exchange-online-service-description/exchange-online-limits
61. https://support.microsoft.com/en-us/office/sending-limits-in-outlook-com-279ee200-594c-40f0-9ec8-bb6af7735c2e
62. https://support.apple.com/en-us/102654
63. https://support.apple.com/en-us/102198
64. https://senders.yahooinc.com/developer/developer-access
65. https://senders.yahooinc.com/developer/documentation/
66. https://www.fastmail.com/dev/
67. https://www.fastmail.help/hc/en-us/articles/1500000277382-Account-limits
68. https://www.fastmail.help/hc/en-us/articles/15869557281295-Connecting-AI-tools-via-Fastmail-s-MCP-server
69. https://proton.me/support/imap-smtp-and-pop3-setup
70. https://proton.me/support/comprehensive-guide-to-bridge-settings
71. https://raw.githubusercontent.com/ProtonMail/proton-bridge/master/README.md
72. https://www.zoho.com/mail/help/sasl-xoauth2-smtp-imap-pop-protocol-exchange.html
73. https://www.zoho.com/mail/help/api/using-oauth-2.html
74. https://www.zoho.com/mail/help/zoho-smtp.html
75. https://www.zoho.com/mail/help/usage-policy.html
76. https://doc.dovecot.org/main/core/summaries/settings.html
77. https://doc.dovecot.org/main/core/config/imap.html
78. https://learn.microsoft.com/en-us/graph/api/user-sendmail
79. https://jmap.io/software/index.html
