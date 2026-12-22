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

## 2026-12-22 · Stage 1

### D-010: Chart series from the documented API, not the histogram
- **Facts (live calls):** for Sekiro, April 2019, the undocumented `appreviewhistogram` says 5,262 reviews; `GetAppReviews` says 2,553 (English) and 7,269 (all languages). The histogram matches neither.
- **Decision:** drop the histogram. The first page of each month's collection already carries `query_summary` with positive/negative counts **for that date range**, so the series costs zero extra calls (the brief assumed 2 calls per month) and uses the same language and filters as the collected reviews.
- **Consequence:** chart is English-only (consistent with the themes). The Steam store page shows all languages, so percentages may differ from it.

### D-011: Fixed query parameters
- `filter=1` (recent): sorted by creation date, the same field `date_range` filters on. `filter=2` (updated) would move edited reviews mid-run.
- `languages=["english"]` (same result as the default, now explicit).
- `filter_offtopic_activity=1`: exclude periods Steam flags as off-topic review bombs. Borderlands 2, April 2019: 724 reviews with 1, 4,804 with 0. Omitted behaves like 1.
- `purchase_type=1` (all).
- Date ranges are half-open UTC months; Steam's `date_range_end` is **inclusive** (verified: `[t, t]` returns the review created at `t`), so we send `End - 1`.
- `reviewsSince` per game includes early access: Hades has 12,445 reviews before its official release, Dead Cells 6,771.

### D-012: Concurrency 6, rate 5 requests/s, 5 retries
- First full Sekiro run: 103,883 reviews, 1,179 pages, **0 HTTP 429, 0 retries**, 3 min 56 s, ~200 MB RAM, 43 MB of JSONL.
- The rate limit was the bottleneck (1,179 ÷ 5 ≈ 236 s). Keep 5/s until all six games run cleanly; then consider raising it.
- **Adaptive split of big months: not needed.** Sekiro's launch month had only 49 pages and finished in the first minute. Revisit for Elden Ring and for Lambda's 900 s limit in stage 5.

### D-013: "Complete" = cursor reached the end
- 9 of 94 months differ from Steam's expected count, each by exactly 1. A manual recount of June 2019 showed Steam's summary says 1,566 but paging returns 1,565 unique reviews: the gap is in Steam, not in our code. Requiring equality would make resume re-run those months forever.

### D-014: Resilience pipeline built by hand
- Order: retry (exponential + jitter, honors `Retry-After`, 429/5xx/timeouts) → shared token bucket → 10 s per-attempt timeout. Not `AddStandardResilienceHandler` (see LEARNING.md).

### D-015: Fixes from the `reviewer` run on stage 1
Important:
- **Shared pause after a 429** (`SteamThrottleGate`): any 429 pauses every worker, not only the one throttled; the token bucket alone keeps feeding the others. Retry delay = max(Retry-After, shared pause), capped at 2 min. Implemented with our own `DelayGenerator` because Polly's replaces the backoff and ignores `MaxDelay`.
- **Page cap and "no new reviews" stop**: a month stops when a page adds nothing new, and fails after `expected/100 + 20` pages (10,000 if unknown).
- **Truncated closed month**: collected below Steam's count minus max(5, 1%) → `Failed`, so the next run collects it again.

Minor: a failed re-run keeps the previous counts (the chart keeps the month); temp manifest deleted on cancel; second Ctrl+C exits immediately; corrupt manifest ignored and rebuilt; option ranges validated; `default(DateRange)` rejected; deterministic parallelism test; tests for pipeline order, per-attempt timeout, open→closed month, missing file, cancellation.

Not changed: no fsync before rename (only matters on power loss for a local tool).

### D-016: Fixes from the first automated Claude review (PR #3)
- **Important, missed by both the main agent and the `reviewer`:** the rename to the final file happened before the "incomplete" check, so a truncated re-collection of a previously complete month would overwrite the good file. Now an incomplete result is discarded and the existing file stays.
- A Portuguese word ("porteiro") had slipped into a code comment, against the English-only rule.
- An I/O error while saving the manifest no longer aborts every month; the record stays in memory and the final save writes it.
- Lesson: three reviewers with different contexts (author, `reviewer` subagent, PR action) found different things. The PR review is worth its token cost.

### AI mistakes and fixes (stage 1)
- **Assumed `TokenBucketRateLimiter.TryReplenish` adds a fixed number of tokens per call in manual mode.** Tests timed out. Reading the .NET source showed manual mode adds tokens based on real elapsed time, so a fake clock cannot drive it. Switched to automatic replenishment and real-time tests with a fast rate.
- **`System.Text.Json` escaped `+` as `\u002B`** in the request JSON. Valid JSON, but not what was verified by hand. Switched the request serializer to relaxed escaping so the request matches the tested format.
- **`appsettings.json` was never loaded**: `Host.CreateApplicationBuilder` uses the current directory as content root, not the executable's folder. Noticed because HTTP and Polly logs that should be hidden appeared during the first real run. Fixed by setting `ContentRootPath = AppContext.BaseDirectory`.
- **Brief said the monthly series needs 2 calls per month** and relied on the histogram; both corrected by live calls (D-010).
- **First stage-1 plan asked the PR #2 (Dependabot skip) to be "the first real Claude review"**, but that PR edits the review workflow itself, which the action refuses to run by design (D-008). Corrected the PR description.

### AI mistakes and fixes (stage 0)
- **Assumed `dotnet new xunit` would give xUnit v3.** It generated v2. Fixed by switching to the `xunit.v3` package.
- **First test run failed:** the .NET 10 SDK refuses VSTest mode for xUnit v3 ("Testing with VSTest target is no longer supported by Microsoft.Testing.Platform on .NET 10 SDK"). Fixed by opting into MTP in `global.json` and removing `Microsoft.NET.Test.Sdk`, `xunit.runner.visualstudio` and `coverlet.collector` (a VSTest-only collector; coverage will come back with an MTP extension when needed).
- **Build failed on CA1707** (underscores in test names) because analyzers run with warnings as errors. Disabled CA1707 for `tests/` only in `.editorconfig`.
- **The generated `.editorconfig` had `insert_final_newline = false`**, which made `dotnet format` reject normal files. Changed to `true`.
- **Branch first created with a Portuguese name** (`etapa-0/...`); renamed to `stage-0/foundation` after the English-only decision.
- **Tried to call the new `reviewer` subagent in the same session that created it.** Claude Code loads subagents at session start, so it was not found. Ran the same prompt on a Sonnet general-purpose agent instead; from the next session on, `reviewer` and `architect` are available by name.
