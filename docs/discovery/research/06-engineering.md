# 06 Engineering, distribution, DevSecOps, licensing (as of 2026-12-14)

Legend: **V** = verified at the linked source on 2026-12-14. **I** = inference or recommendation. **U** = unverified.

## 0. Findings that change the design

1. **The name is crowded.** NuGet ID `MailMcp` is taken (owner `sjkp`, v1.0.3, a DotnetTool, 828 downloads) **V** [nuget](https://api.nuget.org/v3-flatcontainer/mailmcp/index.json), [search](https://azuresearch-usnc.nuget.org/query?q=packageid:mailmcp&prerelease=true). `MailMcp.NET` returned 404, so it was free when checked **V** [nuget](https://api.nuget.org/v3-flatcontainer/mailmcp.net/index.json). The MCP registry already lists `ai.mailmcp/mailmcp` and `io.mailmcp/mailmcp`, both direct competitors **V** [registry](https://registry.modelcontextprotocol.io/v0.1/servers?search=mailmcp&version=latest). Decide the name before anything is published. **I**
2. **Anthropic's directory no longer accepts MCPB.** Local servers must be wrapped in a *plugin*. MCPB still installs by double-click **V** [publish](https://claude.com/docs/directory/publish.md), [mcpb](https://claude.com/docs/connectors/building/mcpb.md).
3. **.NET 8 and 9 reached end of support on 2026-11-10.** Target `net10.0` only. **V/I**
4. **MailKit, MimeKit and the MCP SDK are marked AOT-compatible.** Microsoft.Data.Sqlite and MSAL's interactive browser flow are the AOT problems. **V**
5. **An individual in Norway cannot get an Azure public-trust signing certificate.** A Norwegian *organization* can. **V**

## 1. .NET runtime

| Channel | Latest | Phase | End of support |
|---|---|---|---|
| 8.0 LTS | 8.0.34 | eol | 2026-11-10 |
| 9.0 STS | 9.0.23 | eol | 2026-11-10 |
| **10.0 LTS** | 10.0.16 (SDK 10.0.405) | active | **2028-11-14** |
| 11.0 STS | 11.0.1 (SDK 11.0.101) | active | **2028-11-14** |

All **V** [releases-index.json](https://raw.githubusercontent.com/dotnet/core/main/release-notes/releases-index.json). LTS gets 3 years, STS 2 years **V** [policy](https://dotnet.microsoft.com/en-us/platform/support/policy/dotnet-core).

**Recommendation (I): single-target `net10.0`.**
- .NET 11 ends support on the same day, so it adds no support time.
- CodeQL documents C# up to 14 and .NET up to 10 **V** [CodeQL](https://codeql.github.com/docs/codeql-overview/supported-languages-and-frameworks/).
- Every runtime package checked in section 6 has a usable asset for net10.0.

**Roll-forward.** Framework-dependent apps roll forward across minor versions by default, not major **V** [selection](https://learn.microsoft.com/en-us/dotnet/core/versions/selection). A net10 framework-dependent tool therefore fails on a machine with only .NET 11, unless the project sets `<RollForward>Major</RollForward>` **I** or the user passes `--allow-roll-forward` **V** [tool install](https://learn.microsoft.com/en-us/dotnet/core/tools/dotnet-tool-install).

| Audience | Channel | Must have installed |
|---|---|---|
| .NET developer | `dnx` / `dotnet tool` | .NET 10+ SDK for `dnx`; it is not in the runtime ([sdk#49796](https://github.com/dotnet/sdk/issues/49796), open) **V** |
| Claude Desktop user | `.mcpb`, binary server | Nothing **V** [manifest](https://github.com/modelcontextprotocol/mcpb/blob/main/MANIFEST.md) |
| CLI user without .NET | Self-contained archive, Homebrew tap, Scoop, winget | Nothing **I** |
| Container user | OCI image | Docker or compatible engine |

## 2. .NET distribution

**`dnx` / `dotnet tool exec`**
- Ships from SDK 10.0.100. Supports `pkg@version` and floating versions such as `pkg@2.*` **V** [tool exec](https://learn.microsoft.com/en-us/dotnet/core/tools/dotnet-tool-exec).
- The same page documents `--yes` as "available starting with .NET 11", while NuGet's MCP docs use `--yes` with the .NET 10 `dnx` **V** [NuGet MCP](https://learn.microsoft.com/en-us/nuget/concepts/nuget-mcp). The sources conflict: test config snippets on SDK 10 and 11. The .NET 11 SDK notes say exec no longer asks for an extra approval **V** [SDK 11](https://learn.microsoft.com/en-us/dotnet/core/whats-new/dotnet-11/sdk).
- If `global.json` or the installed SDK selects version 9, `dnx` is not recognized (SDK team comment) **V** [#49796](https://github.com/dotnet/sdk/issues/49796).

**RID-specific tools (SDK 10+)** **V** [docs](https://learn.microsoft.com/en-us/dotnet/core/tools/rid-specific-tools)
- `ToolPackageRuntimeIdentifiers=win-x64;...;any` creates a pointer package, self-contained packages per RID, and a framework-dependent `any` fallback.
- Push RID packages first and the pointer package last, all with the same version.
- CoreCLR builds need one `dotnet pack`. AOT needs `pack -r <rid>` on a matching OS (cross-architecture works, cross-OS does not).

**MCP on NuGet**
- Microsoft recommends self-contained **without** AOT for MCP servers **V** [NuGet MCP](https://learn.microsoft.com/en-us/nuget/concepts/nuget-mcp).
- nuget.org uses the `McpServer` package type plus an embedded `.mcp/server.json`. It reads only the first `packages` entry whose type is `nuget` **V** [quickstart](https://learn.microsoft.com/en-us/dotnet/ai/quickstarts/build-mcp-server).
- nuget.org search returned 497 McpServer packages **V** [query](https://azuresearch-usnc.nuget.org/query?packageType=McpServer&prerelease=true&take=1).
- Template: `Microsoft.McpServer.ProjectTemplates` 1.2.1. Its default is a self-contained tool package for the common platforms **V** (same quickstart).

**Official MCP registry**
- Still **preview**; breaking changes or data resets are possible. API v0.1 has been frozen since 2025-10-24 **V** [README](https://github.com/modelcontextprotocol/registry), [FAQ](https://github.com/modelcontextprotocol/registry/blob/main/docs/modelcontextprotocol-io/faq.mdx).
- Package types: npm, pypi, nuget, cargo, oci, mcpb **V** [types](https://github.com/modelcontextprotocol/registry/blob/main/docs/modelcontextprotocol-io/package-types.mdx).
- NuGet ownership proof: `mcp-name: <server name>` in the package README; an HTML comment is accepted. OCI uses the label `io.modelcontextprotocol.server.name`. MCPB must be on GitHub or GitLab releases with `fileSha256` **V** (same page).
- Namespaces: `io.github.<user>/*` through GitHub login, or reverse-DNS through a domain. Interactive login cannot currently publish to a GitHub *organization* namespace; Actions OIDC or a PAT can **V** [auth](https://github.com/modelcontextprotocol/registry/blob/main/docs/modelcontextprotocol-io/authentication.mdx).
- Published metadata is immutable; `deleted` only hides it **V** [FAQ](https://github.com/modelcontextprotocol/registry/blob/main/docs/modelcontextprotocol-io/faq.mdx).

**Size reference points** (compressed, HTTP Content-Length) **V**

| Artifact | Size |
|---|---|
| [.NET runtime 10.0.16 win-x64 zip](https://builds.dotnet.microsoft.com/dotnet/Runtime/10.0.16/dotnet-runtime-10.0.16-win-x64.zip) | 37.0 MB |
| [.NET SDK 10.0.405 win-x64 zip](https://builds.dotnet.microsoft.com/dotnet/Sdk/10.0.405/dotnet-sdk-10.0.405-win-x64.zip) | 303.6 MB |
| [`NuGet.Mcp.Server.win-x64` 1.4.23](https://api.nuget.org/v3-flatcontainer/nuget.mcp.server.win-x64/index.json) | 5.5 MB |
| [`Azure.Mcp.win-x64` 4.0.0-beta.13](https://api.nuget.org/v3-flatcontainer/azure.mcp.win-x64/index.json) | 52.0 MB |
| [`dotnet10-hybrid-tool.linux-x64`](https://api.nuget.org/v3-flatcontainer/dotnet10-hybrid-tool.linux-x64/index.json), AOT demo | 2.4 MB |

Expect roughly 40-55 MB per RID untrimmed self-contained **I**. Single-file compression reduces size but adds startup time and memory **V** [single-file](https://learn.microsoft.com/en-us/dotnet/core/deploying/single-file/overview).

**Native AOT readiness**

| Component | State |
|---|---|
| MailKit / MimeKit 5.1.0 | `IsAotCompatible=true` on modern TFMs **V** [MailKit](https://github.com/jstedfast/MailKit/blob/master/MailKit/MailKit.csproj), [MimeKit](https://github.com/jstedfast/MimeKit/blob/master/MimeKit/MimeKit.csproj) |
| MCP C# SDK 2.4.1 | `IsAotCompatible=true`, with an AOT test app in the repo **V** [csproj](https://github.com/modelcontextprotocol/csharp-sdk/blob/main/src/ModelContextProtocol.Core/ModelContextProtocol.Core.csproj). Attribute-scanning registration: prefer explicit tool registration ([#317](https://github.com/modelcontextprotocol/csharp-sdk/issues/317), a source-generated alternative, is open) **I** |
| Microsoft.Data.Sqlite | **Open blocker**: the issue reports `e_sqlite3` not found at run time under AOT, plus analyzer warnings **V** [efcore#36068](https://github.com/dotnet/efcore/issues/36068) |
| MSAL.NET | Core was marked AOT-compatible (PR [#5458](https://github.com/AzureAD/microsoft-authentication-library-for-dotnet/pull/5458), merged). Open bug: after system-browser sign-in under AOT the token is returned, but the browser shows "can't be reached" **V** [#6232](https://github.com/AzureAD/microsoft-authentication-library-for-dotnet/issues/6232) |
| General | No `Reflection.Emit`, trimming required **V** [AOT](https://learn.microsoft.com/en-us/dotnet/core/deploying/native-aot/) |

**Startup.** I found no primary-source figure for an AOT or CoreCLR stdio MCP server. The nearest is the Aspire dashboard: 66% lower median page-visible startup with AOT **V** [Aspire](https://devblogs.microsoft.com/aspire/aspire-dashboard-native-aot/). Codex allows 10 s for server startup by default **V** [Codex MCP](https://learn.chatgpt.com/docs/extend/mcp.md?surface=cli), so a first `dnx` download of about 50 MB could time out **I**.

**Recommendation (I):** v1 ships self-contained CoreCLR plus `any`. Enable the AOT analyzers from day one, and move to AOT only if SQLite is avoided or #36068 is resolved.

**Dependency change to note.** MailKit 5.x depends on `MimeKit.Core`, not BouncyCastle. S/MIME, OpenPGP, DKIM and ARC require adding `MimeKit.Cryptography` and initializing it **V** [README](https://github.com/jstedfast/MailKit#cryptography-support-smime-openpgp-dkim-and-arc). MCP SDK 2.0 follows the 2026-07-28 spec and deprecates Roots, Sampling and Logging **V** [v2.0.0](https://github.com/modelcontextprotocol/csharp-sdk/releases/tag/v2.0.0); do not design on those.

## 3. Client packaging and discovery

### MCPB
- Spec 0.3, last updated 2025-12-02; the `uv` type needs 0.4. Types: `node`, `python`, `binary`, `uv` **V** [MANIFEST](https://github.com/modelcontextprotocol/mcpb/blob/main/MANIFEST.md). Latest CLI release is v2.1.2, 2025-12-04 **V** [releases](https://github.com/modelcontextprotocol/mcpb/releases).
- `platform_overrides` are per OS. A CPU-architecture override is an open request **V** [#10](https://github.com/modelcontextprotocol/mcpb/issues/10). Plan one bundle per OS and architecture **I**.
- `user_config` with `sensitive: true` masks input and stores it securely **V** (manifest). Anthropic says sensitive values go to the OS keychain **V** [engineering post](https://www.anthropic.com/engineering/desktop-extensions). They still reach the server through env or args, so prefer the server's own OS credential store **I**.
- `privacy_policies` is required when the extension connects to external services that process user data **V** (manifest).
- Signing: `mcpb sign` with a PEM certificate, self-signed possible **V** [CLI](https://github.com/modelcontextprotocol/mcpb/blob/main/CLI.md). Unsigned bundles install by default, but an administrator can require signatures **V** [admin](https://claude.com/docs/connectors/custom/desktop-extensions-admin.md).
- Claude Desktop targets are macOS and Windows. Anthropic strongly recommends Node because it is bundled with the app **V** [mcpb](https://claude.com/docs/connectors/building/mcpb.md).

### Claude directory through a plugin
- Needs a paid Claude plan and a public GitHub repo before the listing goes live **V** [publish](https://claude.com/docs/directory/publish.md).
- Local servers in plugins are **ignored in Chat**, load in Cowork when the session runs on the user's computer, and load in Claude Code. Cowork does not prompt for `user_config` values, so account setup must work without them **V** [support table](https://claude.com/docs/plugins/platform-support.md).
- Missing license blocks. Compiled executables, `.mcpb` bundles and pinned registry launchers are *held for a reviewer* **V** [checklist](https://claude.com/docs/plugins/pre-submission-checklist.md). Any .NET server will hit manual review **I**.
- Plugin `userConfig` with `sensitive` goes to Claude Code's credential store **V** [reference](https://code.claude.com/docs/en/plugins-reference.md).

### Others

| Channel | State |
|---|---|
| VS Code | `vscode:mcp/install?{url-encoded JSON}` and `vscode:mcp/by-name/<registry name>` **V** [guide](https://code.visualstudio.com/api/extension-guides/ai/mcp) |
| Cursor | `cursor://anysphere.cursor-deeplink/mcp/install?name=..&config=<base64>`. The docs now call the product "Grok Build" **V** [links](https://cursor.com/docs/mcp/install-links.md) |
| Codex | `codex mcp add name -- cmd`, or `[mcp_servers.x]` in `~/.codex/config.toml`; `env_vars` forwards variables without storing values; per-tool approval modes **V** [docs](https://learn.chatgpt.com/docs/extend/mcp.md?surface=cli) |
| GitHub MCP Registry | Public preview, curated, 1,140 servers shown **V** [docs](https://docs.github.com/en/copilot/concepts/context/mcp), [site](https://github.com/mcp). Admission process **U** |
| Docker MCP catalog | PR with `server.yaml` and a Dockerfile; Docker reviews it and asks for test credentials. "MIT or Apache 2 are great, GPL is not" **V** [CONTRIBUTING](https://github.com/docker/mcp-registry/blob/main/CONTRIBUTING.md) |
| Smithery | Proxy, accounts, API and CLI shut down 2026-10-31; only a public directory remains, now part of Arcade. Skip **V** [notice](https://smithery.ai/docs/build/publish.md) |

## 4. OS package managers and code signing

| Channel | Requirement | Cost |
|---|---|---|
| winget | PR to winget-pkgs with automated validation, sometimes manual review **V** [docs](https://learn.microsoft.com/en-us/windows/package-manager/package/repository). I found no signing requirement in the policy page, but did not read it in full **U** | Free |
| Homebrew core/cask | 30 forks, 30 watchers or 75 stars. **Self-submission: 90 / 90 / 225.** Repo normally at least 30 days old **V** [policy](https://docs.brew.sh/Package-Acceptance-Policy). Formulae build from source **V** [formulae](https://docs.brew.sh/Acceptable-Formulae); casks must pass Gatekeeper **V** [casks](https://docs.brew.sh/Acceptable-Casks) | Free |
| Homebrew own tap | No notability rule **I**. Since Homebrew 6.0.0 non-official taps need explicit trust; `brew install user/repo/formula` trusts only that item **V** [tap trust](https://docs.brew.sh/Tap-Trust) | Free |
| Scoop Main | Guideline of 500 stars and 150 forks, non-GUI **V** [criteria](https://github.com/ScoopInstaller/Scoop/wiki/Criteria-for-including-apps-in-the-main-bucket). An own bucket avoids this **I** | Free |
| GHCR/Docker | Containers cannot easily reach the host credential store, so secrets need another path **I** | Free for public images **U** |

**Windows signing**
- Azure Artifact Signing (formerly Trusted Signing) Basic: $9.99/month; Premium: $99.99/month **V** [price API](https://prices.azure.com/api/retail/prices?$filter=contains(productName,'Trusted%20Signing')). Needs a paid subscription **V** [FAQ](https://learn.microsoft.com/en-us/azure/artifact-signing/faq).
- Public Trust: organizations in the US, Canada, EU, UK, **Norway** and others. **Individual developers must be in the US or Canada** **V** [quickstart](https://learn.microsoft.com/en-us/azure/artifact-signing/quickstart). Whether a Norwegian sole proprietorship counts as an organization: **U**.
- SignPath Foundation: free. Needs an OSI license, no commercial dual licensing, no proprietary code, an existing release, MFA, verifiable CI builds, manual approval per release, and a code-signing policy page. The publisher shown is SignPath Foundation **V** [terms](https://signpath.org/terms.html). So it is a post-v1 step, not a launch option **I**.
- SmartScreen: new signed files can still warn until reputation builds; EV no longer bypasses it. Unsigned files restart at zero each version. Smart App Control can block unsigned files even when not downloaded from the internet **V** [SmartScreen](https://learn.microsoft.com/en-us/windows/apps/package-and-deploy/smartscreen-reputation).

**macOS**
- Apple Developer Program: 99 USD/year **V** [Apple](https://developer.apple.com/programs/whats-included/). The SDK only ad-hoc signs the apphost locally; distributed apps need proper signing, and Keychain access is tied to application identity **V** [.NET notarization](https://learn.microsoft.com/en-us/dotnet/core/install/macos-notarization-issues).
- With ad-hoc signing, Keychain prompts may recur after upgrades **I**; test this early.

**Suggested order (I):** (1) NuGet tool, MCP registry, GitHub Releases with checksums and attestations; (2) `.mcpb` per platform; (3) own Homebrew tap and Scoop bucket, GHCR; (4) SignPath, then winget; (5) Claude plugin and Docker catalog; (6) Apple notarization if macOS demand justifies it.

## 5. DevSecOps

| Topic | Finding | Recommendation (I) |
|---|---|---|
| NuGet publishing | Trusted Publishing is live; key valid 1 hour; policy can bind to workflow file and environment **V** [docs](https://learn.microsoft.com/en-us/nuget/nuget-org/trusted-publishing) | Use from the first release, with a protected `release` environment |
| Provenance | Attestations alone give SLSA v1.0 Build L2; public repos use public Sigstore **V** [docs](https://docs.github.com/en/actions/concepts/security/artifact-attestations). `actions/attest` is v4.2.2 **V** [release](https://github.com/actions/attest/releases) and takes an SBOM **V** [how-to](https://docs.github.com/en/actions/how-tos/secure-your-work/use-artifact-attestations/use-artifact-attestations) | Attest nupkg, archives, mcpb, image and SBOM |
| Immutable releases | Locks tag and assets and auto-creates a release attestation. Draft first, attach assets, then publish **V** [docs](https://docs.github.com/en/code-security/concepts/supply-chain-security/immutable-releases) | Enable before v0.1 |
| Action pinning | GitHub now recommends **workflow lockfiles** (`.github/workflows/actions.lock`, `gh actions-lock`), which cover transitive actions and supersede SHA pinning **V** [lockfiles](https://docs.github.com/en/actions/concepts/security/workflow-dependency-lockfiles), [secure use](https://docs.github.com/en/actions/reference/security/secure-use). A repo policy can require full SHAs **V** [settings](https://docs.github.com/en/repositories/managing-your-repositorys-settings-and-features/enabling-features-for-your-repository/managing-github-actions-settings-for-a-repository) | SHA-pin and adopt the lockfile |
| SBOM | `CycloneDX` 6.3.2, defaults to spec 1.7 **V** [README](https://github.com/CycloneDX/cyclonedx-dotnet). Microsoft sbom-tool 4.1.13, SPDX 2.2 and 3.0 **V** [README](https://github.com/microsoft/sbom-tool) | CycloneDX; one format is enough |
| SourceLink | In the SDK since .NET 8 **V** [docs](https://learn.microsoft.com/en-us/dotnet/core/compatibility/sdk/8.0/source-link) | No package needed; set `ContinuousIntegrationBuild` in CI |
| NuGet audit | `NuGetAuditMode` defaults to `all` for net10.0+ **V** [audit](https://learn.microsoft.com/en-us/nuget/concepts/auditing-packages) | Treat high and critical as errors in CI |
| Lock files | Opt in with `RestorePackagesWithLockFile` **V** [docs](https://learn.microsoft.com/en-us/nuget/consume-packages/package-references-in-project-files) | Enable, with `--locked-mode` in CI |
| Update bot | Dependabot has open bugs with Central Package Management plus lock files: [#13950](https://github.com/dependabot/dependabot-core/issues/13950), [#15699](https://github.com/dependabot/dependabot-core/issues/15699), [#10863](https://github.com/dependabot/dependabot-core/issues/10863) **V**. It has a default 3-day cooldown **V** [options](https://docs.github.com/en/code-security/reference/supply-chain-security/dependabot-options-reference). Renovate needs `rangeStrategy: bump` for bare NuGet versions **V** [nuget](https://github.com/renovatebot/renovate/blob/main/lib/modules/manager/nuget/readme.md) | Dependabot if the solution stays small; Renovate if lock-file PRs break |
| CodeQL | C# modes `none`, `autobuild`, `manual`; default setup uses `none` **V** [docs](https://docs.github.com/en/code-security/reference/code-scanning/codeql/codeql-build-options-and-steps-for-compiled-languages) | Default setup |
| Secret scanning | Free and automatic on public repos **V** [docs](https://docs.github.com/en/code-security/concepts/secret-security/about-secret-scanning) | Add push protection |
| Rulesets | Cover branches and tags, with named bypass actors **V** [docs](https://docs.github.com/en/repositories/configuring-branches-and-merges-in-your-repository/managing-rulesets/about-rulesets) | Require PR and checks; protect `v*`; no bypass for agents |
| Scorecard | v5.7.0. Code-Review wants human review, which a sole maintainer cannot satisfy **V** [checks](https://github.com/ossf/scorecard/blob/main/docs/checks.md) | Run it; do not chase a perfect score |

**Versioning.** MinVer 8.0.0 is tag-driven. Nerdbank.GitVersioning 3.10.94 is file plus git height. release-please 17.12.0 lists no .NET type in its README; `simple` is the nearest **V** [README](https://github.com/googleapis/release-please). Recommendation: MinVer **I**.

**Tests**
- xUnit v3 is at **4.0.4**; 4.0 (2026-08-14) added Native AOT support and dropped Microsoft.Testing.Platform (MTP) v1 **V** [4.0.0](https://xunit.net/releases/v3/4.0.0). MTP is 2.5.3; TUnit is 1.92.1.
- On SDK 10+, opt in to MTP through `global.json` (`"test": {"runner": "Microsoft.Testing.Platform"}`) **V** [dotnet test](https://learn.microsoft.com/en-us/dotnet/core/testing/unit-testing-with-dotnet-test).
- TUnit ships very often (1.92.0 and 1.92.1 on the same day **V** [releases](https://github.com/thomhurst/TUnit/releases)), which means more update noise. Recommendation: xUnit v3 on MTP **I**.

**Assertions.** FluentAssertions 8.x uses an Xceed license: free for non-commercial use, including open-source testing, otherwise paid **V** (LICENSE in the 8.11.0 package). Avoid it because forks and commercial contributors inherit the question **I**. Alternatives: plain `Assert`, AwesomeAssertions 9.6.0 (Apache-2.0), Shouldly 4.3.0 (BSD-3).

**Mocks.** Moq 4.20 raised privacy complaints over SponsorLink **V** [#1372](https://github.com/devlooped/moq/issues/1372). Moq 4.21.0 declares no SponsorLink dependency **V** [nuspec](https://api.nuget.org/v3-flatcontainer/moq/4.21.0/moq.nuspec). Use NSubstitute 6.2.0 or hand-written fakes, plus a real IMAP server through Testcontainers **I**.

## 6. Licensing

Latest stable version and license from each package's nuspec at `https://api.nuget.org/v3-flatcontainer/{id}/{version}/{id}.nuspec`. All **V**.

| Package | Version | License |
|---|---|---|
| MailKit / MimeKit | 5.1.0 | MIT |
| BouncyCastle.Cryptography | 2.7.0 | MIT |
| ModelContextProtocol (+ .Core, .AspNetCore) | 2.4.1 | Apache-2.0 |
| Microsoft.Identity.Client (+ Extensions.Msal) | 4.93.0 | MIT |
| Microsoft.Extensions.Hosting / Logging | 11.0.1 (has net10.0 assets) | MIT |
| System.CommandLine | **3.0.1**, stable since 2.0.0 (2025-11-11, [release](https://github.com/dotnet/command-line-api/releases)) | MIT |
| Spectre.Console / .Cli | 0.57.2, still pre-1.0 | MIT |
| Testcontainers | 4.17.0 | MIT |
| Microsoft.Data.Sqlite | 11.0.1 (net10.0) | MIT |
| SQLitePCLRaw.bundle_e_sqlite3 | 3.0.5 | Apache-2.0 |
| AngleSharp | 1.11.1 | MIT |
| HtmlAgilityPack | 1.13.1 | MIT |
| HtmlSanitizer | 11.0.88 | MIT |
| xunit.v3 / TUnit | 4.0.4 / 1.92.1 | Apache-2.0 / MIT |
| NSubstitute / Moq | 6.2.0 / 4.21.0 | BSD-3-Clause |

The MCP SDK repo is moving from MIT to Apache-2.0; some older contributions remain MIT **V** [LICENSE](https://github.com/modelcontextprotocol/csharp-sdk/blob/main/LICENSE). Self-contained builds redistribute dependencies, so ship a `THIRD-PARTY-NOTICES` file **I**.

**Project license (I, not legal advice)**

| License | Fit |
|---|---|
| MIT | Simplest; matches MailKit; no explicit patent grant |
| **Apache-2.0** | Patent grant and contribution terms; matches the MCP SDK |
| MPL-2.0 | File-level copyleft; adds friction for little benefit here |
| AGPL-3.0 | Deters hosted forks, but also corporate users; Docker's catalog rejects GPL |

Either MIT or Apache-2.0 works with every runtime dependency above. Apache-2.0 has a slight edge.

## 7. AI-agent repository conventions

**AGENTS.md** was contributed by OpenAI to the Agentic AI Foundation under the Linux Foundation, announced 2025-12-09 **V** [LF](https://www.linuxfoundation.org/press/linux-foundation-announces-the-formation-of-the-Agentic-ai-Foundation).

| Tool | Behaviour |
|---|---|
| Claude Code | **Reads AGENTS.md natively from v2.1.277**, but by default only when no `CLAUDE.md` or `CLAUDE.local.md` exists in or above the working directory. `@AGENTS.md` import still works and is not loaded twice. On Windows use the import, not a symlink. Target under 200 lines **V** [memory](https://code.claude.com/docs/en/memory.md) |
| Codex | One file per directory from root to cwd; stops at 32 KiB combined (`project_doc_max_bytes`) **V** [docs](https://learn.chatgpt.com/docs/agent-configuration/agents-md.md) |
| Copilot | Reads AGENTS.md (nearest wins), `.github/copilot-instructions.md`, and `.github/instructions/**/*.instructions.md`; support varies by surface **V** [how-to](https://docs.github.com/en/copilot/how-tos/custom-instructions/adding-repository-custom-instructions-for-github-copilot), [matrix](https://docs.github.com/en/copilot/reference/custom-instructions-support) |

**Skills** (`SKILL.md`, [agentskills.io](https://agentskills.io/specification.md)): keep under 500 lines and 5,000 tokens **V**.

| Location | Claude Code | Codex | Copilot |
|---|---|---|---|
| `.claude/skills` | Yes | Not documented | Yes |
| `.agents/skills` | Not documented | Yes | Yes |
| `.github/skills` | Not documented | Not documented | Yes |

**V** [Claude](https://code.claude.com/docs/en/skills.md), [Codex](https://learn.chatgpt.com/docs/build-skills.md), [Copilot](https://docs.github.com/en/copilot/concepts/agents/about-agent-skills). No single folder serves both Claude Code and Codex.

**Do context files help?**
- "Evaluating AGENTS.md" (current abstract): no general gain in success rate and over 20% more inference cost. Instructions are followed; repository overviews do not help. Useful for non-standard practices **V** [arXiv 2602.11988](https://arxiv.org/abs/2602.11988). Search summaries of earlier versions reported a slight gain for developer-written files **U**.
- A 288-run ablation with Claude Code and Codex found no measurable change in correctness **V** [arXiv 2607.27250](https://arxiv.org/abs/2607.27250).

**Recommendation (I):**
- One hand-written `AGENTS.md`, about 60-120 lines: exact build/test commands, security invariants (no secrets in logs, email content is untrusted data, stdout reserved for MCP), and non-obvious rules. No overview.
- A one-line `CLAUDE.md` containing `@AGENTS.md`, for older versions and unsupported sessions.
- No `copilot-instructions.md` unless a surface that ignores AGENTS.md is needed.
- Enforce rules with analyzers, tests and rulesets rather than prose. Add skills only for repeated procedures such as releases.

## Could not verify

- Startup time and size of *this* server under CoreCLR or AOT; needs a spike.
- Whether a Norwegian sole proprietorship passes Artifact Signing organization validation.
- Whether `dnx --yes` works on every SDK 10 band; the docs conflict.
- How servers are admitted to GitHub's MCP Registry.
- Whether MCPB signatures affect the Claude Desktop install UI for ordinary users.
- Whether the workflow lockfile feature is GA; the concept page shows no preview label.
- winget's position on unsigned portable executables.
- Who governs the Agent Skills specification.
- Trademark status of "MailMCP"; not researched.

## Sources

Primary sources are linked inline. Main groups:
- .NET: dotnet/core releases-index.json; learn.microsoft.com (.NET, NuGet, Artifact Signing, SmartScreen, winget); api.nuget.org nuspecs
- MCP: modelcontextprotocol/registry, /mcpb, /csharp-sdk; registry.modelcontextprotocol.io
- Clients: claude.com/docs, code.claude.com/docs, learn.chatgpt.com/docs, code.visualstudio.com, cursor.com/docs, docs.github.com
- Distribution: docs.brew.sh, ScoopInstaller wiki, docker/mcp-registry, signpath.org, developer.apple.com, smithery.ai
- Libraries: jstedfast/MailKit and MimeKit, dotnet/efcore, AzureAD MSAL.NET, xunit.net, devlooped/moq
- Research: arXiv 2602.11988, 2607.27250
