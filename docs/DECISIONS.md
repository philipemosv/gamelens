# Decisions

Lightweight decision records. Each entry: context, decision, alternatives, consequences. AI mistakes and their fixes are recorded too.

## 2026-12-22 · Stage 0

### D-001: English for everything in the repository
- **Decision:** code, docs, file names, commits and branch names in English. Conversation with the AI stays in Portuguese.
- **Why:** portfolio for international interviews.
- **Consequence:** the original brief `PROJETO.md` (first commit) was translated to `PROJECT.md`; the subagents are `architect` and `reviewer`; the logs are `LEARNING.md` and `DECISIONS.md`.

### D-002: Public repository from day one
- **Decision:** public on GitHub.
- **Why:** portfolio visibility and free GitHub Actions minutes.
- **Consequence:** zero tolerance for secrets in code; credentials only via GitHub secrets and, later, OIDC.

### D-003: Automated Claude review on every PR
- **Alternatives:** only on demand with `@claude`.
- **Why:** consistent review history. **Cost:** tokens on every PR.

### D-004: `reviewer` subagent has shell access
- **Alternative:** no shell; the main agent passes the diff in.
- **Why:** it can run `git diff`, build and tests itself. **Trade-off:** read-only is enforced by instructions, not technically.

### D-005: xUnit v3 on Microsoft.Testing.Platform, `.slnx`, central package management
- **Why:** current defaults for .NET 10; one place for versions; same SDK locally and in CI via `global.json`.

### D-006: Corrections to the original brief
Reviewed before any code and applied to `PROJECT.md`:
1. .NET 10 on Lambda is confirmed: managed runtime `dotnet10` since 2026-01-08 ([AWS announcement](https://aws.amazon.com/about-aws/whats-new/2026/01/aws-lambda-dot-net-10/)).
2. "Last chunk completed" had no mechanism (race condition). Open point for stage 5: atomic DB counter or Step Functions.
3. "Max. 5 concurrent collectors" needs to name the mechanism: SQS event source maximum concurrency vs Lambda reserved concurrency. Verify in stage 5.
4. Aurora Serverless v2 resume after pause: up to ~15 s, retry logic recommended ([AWS docs](https://docs.aws.amazon.com/AmazonRDS/latest/AuroraUserGuide/aurora-serverless-v2-auto-pause.html)).
5. The US$ 5–7/month estimate is unsourced; must be rebuilt from official prices before stage 3.
6. Steam API terms must be read before stage 4 (first public demo), not at the end, especially about displaying review text.
7. Never store the review author's Steam id.
8. Suggestions for six games can be static JSON; no Steam key needed yet.
9. Clarified that "change record" = PR description + `DECISIONS.md` entry.
10. Claude Haiku model id must be pinned in stage 3.

### D-007: Fixes from the first `reviewer` run
- Actions pinned to commit SHAs (a moved or compromised tag cannot change what runs); Dependabot keeps them and NuGet packages updated.
- `global.json` floor raised to 10.0.116 so CI and the local machine use the same SDK.
- `SteamAppId.IsValid` added and documented: `default(SteamAppId)` bypasses the constructor and holds 0.
- Not changed: CI builds in Release while local commands use Debug (no divergence today).

### D-008: Claude review workflow written by hand
- **Context:** `/install-github-app` failed: the local `gh` token lacked the `workflow` scope, which GitHub requires to create files under `.github/workflows/` (the API answered 404). It left only an empty branch, which was deleted.
- **Decision:** write `.github/workflows/claude-review.yml` manually from the official `pr-review-comprehensive` example, pinned to a SHA, with a sticky comment and concurrency cancel to save tokens.
- **First run on PR #1 showed green but did nothing:** the action skips when the workflow file in the PR differs from the default branch ("workflow validation"). This is a security guard: a PR cannot modify the review workflow to exfiltrate the token. The review starts working after the workflow is merged into `main`.
- **Credentials:** Philipe installs the Claude GitHub App and creates the `CLAUDE_CODE_OAUTH_TOKEN` secret; the AI never sees it.

### D-009: Skip the Claude review on Dependabot PRs
- **Why:** workflows triggered by Dependabot get a read-only token and no Actions secrets ([GitHub docs](https://docs.github.com/en/code-security/reference/supply-chain-security/troubleshoot-dependabot/dependabot-on-actions)), so the review would always fail with a red X that is not a code problem.
- **How:** `if: github.event.pull_request.user.login != 'dependabot[bot]'`. Not `github.actor`, which becomes the person who re-runs a job.
- **Rejected:** copying the Claude token into Dependabot secrets (spreads the credential for little value; dependency bumps are covered by CI).

### AI mistakes and fixes (stage 0)
- **Assumed `dotnet new xunit` would give xUnit v3.** It generated v2. Fixed by switching to the `xunit.v3` package.
- **First test run failed:** the .NET 10 SDK refuses VSTest mode for xUnit v3 ("Testing with VSTest target is no longer supported by Microsoft.Testing.Platform on .NET 10 SDK"). Fixed by opting into MTP in `global.json` and removing `Microsoft.NET.Test.Sdk`, `xunit.runner.visualstudio` and `coverlet.collector` (a VSTest-only collector; coverage will come back with an MTP extension when needed).
- **Build failed on CA1707** (underscores in test names) because analyzers run with warnings as errors. Disabled CA1707 for `tests/` only in `.editorconfig`.
- **The generated `.editorconfig` had `insert_final_newline = false`**, which made `dotnet format` reject normal files. Changed to `true`.
- **Branch first created with a Portuguese name** (`etapa-0/...`); renamed to `stage-0/foundation` after the English-only decision.
- **Tried to call the new `reviewer` subagent in the same session that created it.** Claude Code loads subagents at session start, so it was not found. Ran the same prompt on a Sonnet general-purpose agent instead; from the next session on, `reviewer` and `architect` are available by name.
