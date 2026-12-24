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

## 2026-12-22 · Stage 2

### D-017: Series-only collector mode for the five other games
- `--series-only` asks for one review per month (page size 1) only to read `query_summary`: 419 requests for five games, 0 HTTP 429. A full collection of Elden Ring alone would be ~5,800 pages.
- Games with a full collection (`manifest.json` exists) are skipped, so each `monthly.json` has a single writer. If any month fails, the previous file stays.

### D-018: Public data contract v1
- One `games.json` index and one `reports/{appId}.json` per game, written by `GameLens.Publisher`. Same shape as the future API (stage 6), so the front end will not change when the source does.
- **Deterministic output:** fixed field order, 2-space indent, `\n`, trailing newline; `asOf` comes from the data, never from the clock. A second run changes nothing (`0 changed`), so diffs in Git are real data changes.
- `analysis: null` means the report is partial (no themes yet); the UI shows a notice instead of empty columns.
- Theme `share` is a fraction 0..1 of the analysed reviews of that polarity. *(Amended by D-036: estimated from a classified sample.)*
- The index carries `reportPath`: the front end never builds file names. Paths are validated as relative `.json` paths under the data root.
- `releaseDate` is in the contract; marking the end of early access on the chart is deferred.
- The same example files in `contracts/` are tested byte for byte in C# and parsed in TypeScript, so both sides agree on the contract.

### D-019: Angular stack
- Angular 22, standalone components, zoneless, signals, Vitest (the CLI defaults). No UI library: three screens do not justify the bundle size or the styling fight. Initial load is 69 kB compressed; the report page is a 6 kB lazy chunk.
- Fonts self-hosted through `@fontsource` packages: no request to Google from visitors' browsers.
- Data access through `HttpClient` + `firstValueFrom` in one service (`GameDataService`), not `httpResource`: a plain Promise is enough here and easy to fake in tests.
- **Runtime validation** of every loaded file (`parseReport`, `parseGameIndex`): TypeScript types disappear at runtime. An unknown `schemaVersion` or a bad shape gives a clear error page, not a broken chart.
- Theme text will come from an LLM: rendered only through interpolation, never `innerHTML` (tested with a hostile title).
- Node 26 pinned in `web/.nvmrc`; CI reads the same file.

### D-020: Trend chart design
- **Two stacked charts sharing the month axis**, not one chart with two y axes: % positive on top, number of reviews below. Two scales on one plot make the crossing points of the lines look meaningful when they are not.
- The % axis ends at 100 and starts at the tens below the lowest month. Starting at 0 would flatten a 85% to 95% change into a straight line. Bars always start at 0.
- A month with no reviews breaks the line instead of plotting 0%.
- The open month is drawn dashed with a hollow marker and lighter bar, and the legend says "data as of". It is excluded from the direct label and the screen-reader summary.
- Accessibility: focusable chart, arrow keys / Home / End move a crosshair, a live region reads the month, a text summary describes range and extremes, and a "Show the data as a table" view lists every month.
- Colors checked with a palette validator, not by eye: accent `#2447D8` passes contrast on white. A lighter blue for bars failed (2.3:1), so bars use the accent with opacity and never carry information alone.

### D-021: Published aggregates are committed
- `web/public/data` is 68 KB for six games and contains only aggregates (no review text, no user ids). Committing it makes the site build without running the collector and lets the contract tests check the real files in CI. Raw reviews stay out of Git (`data/`).

### D-022: Fixes from the `reviewer` run on stage 2
Important:
- **Blocker: the web data layer and the published data were never committed.** The `.gitignore` rule `data/` matched *every* folder named `data`, including `web/src/app/data/` and `web/public/data/`. Tests passed locally only because the files existed on disk; CI would have failed on missing imports. Rule anchored to the root (`/data/`) and the branch verified from a fresh clone.
- **A failed month could publish a wrong series.** The collector wrote `monthly.json` even when a month failed: stale counts shown as a complete month under a newer `asOf`, or a missing month that the chart silently joined. Now the previous file is kept when any month fails (same rule as `--series-only`), and `ReportBuilder` rejects non-contiguous months or a partial month that is not the last.
- **Missing input silently shrank the index.** On a machine with only part of `data/`, the Publisher rewrote `games.json` with fewer games and exited 0. Now it is all or nothing: any game without a series, or any invalid series, writes nothing and exits 1 (`PublishRun`, tested).

Minor: a tap on the chart selects the month under the finger (`pointerdown`); year labels thin out on narrow screens; the partial month no longer sets the % axis (its marker is clamped); Enter with nothing highlighted does nothing; clicking the search field reopens the list; a live region announces the number of matches; page titles reset per state; tests for the index cache, out-of-order report loads (checked by breaking the guard and watching the test fail) and the search page; Prettier check in CI.

## 2026-12-23 · Stage 3

### D-023: Theme writer is DeepSeek, behind `IThemeWriter`; embeddings stay on Bedrock
- **Change to the brief:** the LLM that names themes is the DeepSeek API (`deepseek-flash`), not Claude Haiku on Bedrock. Embeddings stay on Bedrock (Titan Text Embeddings V2), so IAM, Bedrock and budgets are still exercised.
- **Honest reason:** the owner already has prepaid DeepSeek credit, and the provider is swappable. Not cost: per run both are cents (DeepSeek Flash ~$0.05; Claude Haiku would be in the same range).
- DeepSeek has no embeddings API, so it cannot replace Titan.
- **Data leaves AWS:** DeepSeek's privacy policy says data is processed in the PRC and may be used for training (opt-out available). Accepted by the owner: only public review text is sent, never author ids.
- `deepseek-flash` is a moving alias; the model id each response reports is stored in `themes.json`.
- Bedrock implementation of `IThemeWriter` (Claude via Converse, or DeepSeek on Bedrock): a follow-up option, not built.

### D-024: Pipeline: adaptive window, sample, k-means, specific clusters only
- **Filter:** at least 80 characters, at least 50% letters (drops ASCII art), whitespace collapsed, capped at 2,000 characters, duplicates removed by a normalized-text key.
- **Adaptive window:** starts at the last 12 months and grows backwards until each polarity has at least 500 eligible reviews. Sekiro: 12 months had only 298 negative reviews; the window became 19 months (524). The actual dates go to `analysis.from/to`. Not enough in the whole history → the run fails instead of publishing weak themes.
- **Sample:** seeded uniform, up to 2,000 per polarity (no month stratification: uniform sampling is already proportional).
- **Clustering:** k-means++ with a fixed seed, 5 restarts, lowest inertia; k = 10 per polarity, fixed (no automatic k selection). Titan vectors are 512-d and normalized, so Euclidean distance ranks like cosine.
- **Naming:** largest clusters first; the 15 reviews closest to the centre (≤600 chars each) go to the theme writer, which also answers `specific: true/false`. Generic clusters ("great game", memes) are dropped. Specific names are then grouped (D-030) and the 3 largest groups per polarity are published.

### D-025: Share means "main topic of", and generic reviews stay in the denominator
- *Amended by D-036: shares now come from classifying a sample, not from cluster sizes; "main topic" and the denominator rule stay. The UI drops "analysed" and says shares are estimates.*
- Amends D-018. k-means gives each review one cluster, so `share` = reviews whose **main** topic is the theme ÷ analysed reviews of that polarity. Reviews that mention several topics count once.
- Generic clusters stay in the denominator, so shares sum to less than 1 and are never inflated.
- The UI shows "Main topic of about 1 in 4 analysed negative reviews (24%)" (approved by the owner). No schema bump: field and type unchanged.
- Amended after the pre-PR review: "1 in N" rounds large shares to "1 in 1" (read as "all"). Now: below 35% "about 1 in N"; from 35% the nearest fraction with denominator up to 5 (76% → "about 3 in 4", 42% → "about 2 in 5"); from 90% "nearly all". The exact percentage is always shown. Chosen by the owner.

### D-026: Caches keyed by content, cost caps checked before any call
- Embedding cache key = SHA-256 of model id, dimensions, normalization and the exact cleaned text; theme cache key = prompt version, writer settings, game, polarity and the representative texts. An edited review or a changed setting is recomputed; re-runs with the same input cost nothing. Embeddings are flushed even when a run fails, so nothing paid for is lost.
- `--dry-run` prints window, sample, tokens and a worst-case US$ estimate without any call. Hard caps (`MaxEmbeddingTokensPerRun`, `MaxThemeCallsPerRun`) abort before the first call. DeepSeek thinking mode is disabled (on by default and billed); `max_tokens` 500.
- `themes.json` is written only when the whole run succeeds; the Publisher reads it and never calls a network.

### D-027: LLM output is untrusted
- Reviews are sent as a JSON array between `<reviews>` tags; the system prompt says they are data, not instructions.
- Every answer is validated: title ≤60 and summary ≤200 characters, no links, no markup or line breaks, and no run of 8+ words copied from a review (the Steam terms on excerpts are still unchecked). Invalid, blank or truncated answers are retried (max 3); 401/402 fail at once.
- Text is rendered by interpolation only (D-019). The Git diff of the published report is the human review before anything goes live.

### D-028: AWS access through a least-privilege IAM user, not Identity Center (for now)
- *Amended by D-037: the account turned out to be on the Paid plan; advanced features were activated in stage 4.*
- The plan was IAM Identity Center. The owner's account is on the **Free plan** of the new AWS account experience, where Identity Center and Organizations require upgrading to the Paid plan and activating "advanced features", which is **irreversible** and removes the spend limit.
- Decision: stay on the Free plan, which cannot charge beyond its credits, and use an IAM user `gamelens-analyzer` whose only permission is `bedrock:InvokeModel` on the Titan V2 model ARN. Verified: Titan works; `s3:ListAllMyBuckets` is denied.
- Cost of the choice: a long-lived access key in `~/.aws/credentials` (outside the repo). Delete it at the end of the stage; revisit at stage 4, where GitHub Actions will use OIDC (no keys).
- The DeepSeek key lives in `dotnet user-secrets`, entered with `read -s` so it never reaches shell history.

### D-029: Embedding calls are paced
- The first real run was throttled ("Too many requests") after ~67 calls in 10 s at concurrency 4. The documented quota is 6,000/min; new and Free plan accounts get much less.
- Second run at 2 calls/s with adaptive retries: 983 more embeddings in ~8 minutes, then throttled again; a single call 20 s later worked, so the account quota is per minute and below 120 requests/min (the IAM user cannot read Service Quotas; the owner can check it in the console).
- Now: token bucket at **1 call/s**, concurrency 2, SDK adaptive retry mode (up to 8 retries), and when the SDK still gives up on throttling, the Titan client pauses 30 s, 60 s, then 120 s before failing. The architect review had called a token bucket unnecessary; reality said otherwise. Every paid embedding was kept by the cache across the failed runs.

### D-030: Near-duplicate themes are grouped by the LLM, not by an embedding threshold
- **Problem:** on Sekiro the top 3 praise themes all said "hard but rewarding combat", and two complaints overlapped. k-means splits one dominant topic into several clusters.
- **Tried first: cosine similarity of title + summary embeddings.** Measured on the real names: same-topic pairs scored 0.64-0.81, merely related pairs 0.63-0.75, unrelated 0.32. The ranges overlap, so no threshold works; the guessed 0.85 merged nothing. Removed.
- **Now:** after naming every cluster, one extra call per polarity gets the specific names (index, title, summary, size) as data and returns groups. The prompt says to merge only the *same* complaint or praise, not the same area of the game, with a counter-example. Groups of 2+ get a new title and summary; a single theme keeps its text. A group may be marked generic, which drops it from publication but keeps it in the share denominator.
- **Checked in code, not trusted:** every theme exactly once (a theme left out is an error, never a silent drop), no unknown index or empty group, merged text passes the D-027 rules against the reviews of all merged clusters. Checked inside the writer's retry loop and again in the analyzer, also for cached answers.
- Grouping uses temperature 0 and its own `max_tokens` (1,500: 500 would truncate several merged texts). Cache key: prompt version, settings, game, polarity and the ordered names and sizes. Cost: 2 calls per run, under US$ 0.01.
- **Result on Sekiro:** complaints became 3 distinct themes (unfair parry difficulty 47%, no build variety 33%, PC launch and controller issues 11%, which was hidden before); praise became one theme (combat mastery 76%) because every other praise cluster was generic or a meme. Fewer than 3 themes are published when that is what the data says.
- **Risk:** over-merging into an umbrella theme inflates one share. To be measured on the labelled set (eval). A fixed taxonomy (PROJECT.md §9 item 0) is the long-term answer.

### D-031: Fixes from the stage 3 pre-PR review (reviewer subagent)
- **Publisher never silently drops themes:** if a published report has themes and `analysis/themes.json` is missing, nothing is written, unless `--allow-dropping-themes` is passed. Same idea as D-022's all-or-nothing for games. A `themes.json` without its required fields is invalid data.
- **The theme-call cap counts new calls at run time**, so a fully cached re-run is never blocked; it stops before the call that would pass the cap. The cost estimate now multiplies by `DeepSeek:MaxAttempts` (1-5), a true worst case: ~US$ 0.08 for Sekiro, still cents. Amends D-026.
- **Embeddings are flushed every 100**, one writer at a time, and a line cut by a crash no longer swallows the next one. A kill loses at most 100 paid vectors.
- **Copy check ignores apostrophes** (`doesn’t` = `doesn't`); **link check** also catches `t.me/x`, `bit.ly/x` and more TLDs. Cached theme text is re-validated, so stricter rules apply to it too (the Sekiro cache still passed: 0 new calls). Amends D-027.
- **A 200 response that is not JSON, or a null group, is retried** instead of crashing the run.
- From the Claude PR review: corrupt cached theme or grouping files are a cache miss; Analyzer reports data and I/O errors without a stack trace; truncation never splits an emoji; the call budget is per run, not analyzer state. **Not adopted:** hashing the prompt text into the cache key. It would re-pay every cached call now and tie the key to whitespace edits; instead, the rule is to bump `theme-v1` / `consolidate-v1` whenever a prompt changes.
- Startup validation of Analyzer and DeepSeek options; unused SSO packages removed (D-028 uses an IAM user); a theme `id` is documented as not stable across runs.

### D-032: TypeScript and Angular majors are updated by hand, not by Dependabot
- Dependabot PR #5 (TypeScript 6.0 → 7.1) failed `npm ci`: `@angular/build` 22.3 requires `typescript >=6.0 <6.1`. Closed.
- Angular dictates the TypeScript range, and Angular majors need `ng update` code migrations. Dependabot now ignores TypeScript major and minor updates and Angular majors; they move together with `ng update` when Angular supports the new TypeScript. Patch updates still come.

### D-033: Embeddings move to Cohere Embed v4 (96 texts per call); Titan stays as an option
- **Why:** Titan V2 takes one text per call, and this Free plan account was throttled below 120 calls/min, so a game's 2,524 reviews took ~45 min. Cohere Embed v4 on Bedrock takes up to 96 texts per call: ~27 calls, the whole Sekiro run (embeddings plus 22 DeepSeek calls) took 2.5 min.
- **Price:** US$ 0.10-0.12 per 1M input tokens (public AWS price list, us-east-1), about US$ 0.03-0.04 per game; Titan was 0.02. The response has no token count, so cost is estimated from length.
- `IEmbeddingClient` is batch-only (`MaxBatchSize`, a list of texts in, one unit vector per text out). Vectors are normalized in the client (the docs do not promise it). `input_type: clustering`, 512 dimensions, `truncate: RIGHT`, all in the cache key. Both documented response shapes are parsed.
- **Access:** Cohere is sold through AWS Marketplace. The first call had to come from the owner's admin identity (AWS CloudShell; the Bedrock workbench does not support Embed v4); the IAM user only got `bedrock:InvokeModel` on the model ARN, no Marketplace permission. Billed through Marketplace, not Bedrock: check the bill after the first runs, and a public service needs the Paid plan.
- **Lifecycle:** checked 2026-12-23: model card says Active. `Embeddings:Provider = Titan` switches back.
- Switching model re-embedded and re-named everything; the Sekiro themes changed (D-030 numbers are from the Titan run).

### D-034: Target scope is any Steam game, on demand
- Owner's goal: reports for any Steam game, not only the six. Recorded in PROJECT.md (§5 and stages 5-7): analysis queued when someone opens a game without a report, sample-only collection, report cache per game, daily spend and abuse caps. Nothing built in stage 3.

### D-035: Theme evaluation is automatic, with an LLM judge
- **Why not human labels:** the owner chose not to label reviews by hand.
- **Method:** the Analyzer records which published theme each analysed review got (`assignments.json`, with the SHA-256 of its `themes.json`; the evaluation refuses a mismatch). `--evaluate` draws a seeded sample of 60 reviews per polarity; the judge (DeepSeek with thinking enabled, a stronger mode than naming) sees each theme's title and summary, never shares or the pipeline's label, and names each review's main theme or none, plus other themes it mentions. One more call per polarity lists up to 3 frequent topics no theme covers (text checked like a theme, D-027).
- **Metrics per polarity:** agreement, lenient agreement, Cohen's kappa (raw agreement is inflated when one label dominates), per-theme precision and recall, confusion matrix. About ±12 points with n=60. Report in `docs/eval/{appId}.md`: numbers and titles only, never review text.
- **Cost:** 8 calls, cached; cap `Evaluation:MaxCallsPerRun`; dry-run estimate. *(Corrected after the pre-PR review: the first estimate, US$ 0.29, ignored that a label call may take 3 rounds and that the missed-topics call sends ~20k tokens. Now about US$ 0.74 worst case on Sekiro; real runs cost a fraction.)*
- **Limitation:** an LLM judging (same vendor as the theme names, though cluster membership comes from Cohere and k-means). Amazon Nova as a judge from another vendor is an option.
- **First result (Sekiro, Cohere run):** agreement 38% / 45%, kappa 0.19 for both polarities (slight). The judge says about 40% of reviews are mainly about none of the published themes, while the pipeline put every review in a theme: published shares are roughly double. Combat and difficulty overlap. Missed topics: camera and lock-on, death penalty, stealth (complaints); boss design, atmosphere, prosthetic tools (praise).

### D-036: Shares come from classifying a sample, not from cluster sizes
- **Why:** the first evaluation (D-035) showed cluster sizes double the shares: k-means puts every review in a cluster, while about 40% of reviews are mainly about none of the published themes.
- **Now:** discovery picks up to 5 candidate themes per polarity (largest specific groups). A seeded uniform sample of up to 300 reviews per polarity (generic clusters included) is labelled by DeepSeek without thinking, temperature 0, with each review's main candidate or none. `share` = classified reviews whose main topic is T ÷ all classified reviews, so none and dropped candidates stay in the denominator. Candidates under 10 classified reviews are dropped as noise; the 3 highest shares are published, re-sorted by share. About ±5 points of sampling margin. Contract v1 unchanged; `reviews` now counts classified reviews.
- ~30 classifier calls per game, cached, own cap (`MaxClassifierCallsPerRun`), in the estimate. Temperature 0 is not guaranteed deterministic on DeepSeek; the cache keeps re-runs stable.
- **The model skips reviews:** without thinking it returned 19 labels for 20 reviews, always missing the last, and a retry repeated the gap. A partial answer is now kept and only the missing reviews are asked again (up to 3 rounds); duplicate or unknown numbers are still rejected.
- **Residual risk, prompt injection:** a review shares a batch with 19 others and could try to steer their labels, moving a published share. Validation cannot see that. Mitigations: reviews are data in a JSON array, the theme text passed back is itself validated, one batch moves at most 20 of 300 labels (under 7 points), and the eval would show a sudden drop in agreement.
- **Reviewer fixes:** caps now note that one classifier call may take 3 rounds × attempts and the estimate includes it; judge truncation is surrogate-safe like the classifier's; missed topics under 3 reviews are filtered in code, not only in the prompt; `|` is rejected in theme text (breaks report tables); the evaluation refuses a sample that no longer matches assignments.json.
- **Claude PR review (#8), minors:** fixed: Cohere parsing rejects an unknown `response_type`; the dry run shows naming/grouping and classifier calls against their own caps; the game name is sanitised before it enters a prompt. Left as follow-ups: a total request budget per run in `DeepSeekChat` (today calls are capped and the estimate covers rounds × attempts); a total throttle-wait budget for Bedrock (bounded today, up to ~95 min if fully throttled); a shorter classifier answer without `also` (would change the prompt and the published shares, so it waits for the next re-run); renaming `ThemeWriterException` to a neutral `DeepSeekException`.
- **The evaluation now measures the published numbers**: assignments.json holds the classifier's labels, the judge numbers themes in the same (discovery) order, and the report compares published vs judge share per theme. Same vendor and same prompt, only thinking differs: this measures consistency, not validity. A judge from another vendor (Amazon Nova) is the follow-up.
- **Result (Sekiro):** agreement 77% / 73%, kappa 0.66 / 0.58 (was 0.19 / 0.19). The classifier is still more generous than the judge: the judge says none for 48% / 60% of reviews against 32% / 36% published, and "Hard but rewarding difficulty" is 36% published vs 18% by the judge. Remaining missed topics: camera and lock-on, input lag, controller detection (complaints); story and atmosphere, wish for more content, stealth (praise).

### AI mistakes and fixes (stage 3)
- **Assumed the documented Titan quota (6,000 requests/min) applied to this account.** It was throttled twice; pacing and long pauses were added (D-029).
- **Recommended IAM Identity Center before checking the account plan.** On a Free plan account it needs an irreversible upgrade; switched to a least-privilege IAM user after reading the docs (D-028).
- **Invented a `JsonSourceGenerationOptions(Encoder = ...)` property** that does not exist; caught before compiling and removed.
- **Lowered the default embedding rate without updating test options**, so the analyzer tests took minutes; tests now set their own rate.
- **Wrote the AWS client fake as a sealed `DispatchProxy`**, which .NET rejects; rewrote it as a plain proxy with separate state.
- **Read the user-secrets file with plain UTF-8**; .NET writes it with a BOM. Only my check script was affected.
- **Guessed a similarity threshold (0.85) for merging themes** without measuring; it merged nothing. Measured the real scores, found they overlap, and replaced the approach (D-030).
- **Told the owner he was on the AWS console** when the screenshot showed the AWS Builder ID profile page, which is not an AWS account; corrected after the next screenshot.

### AI mistakes and fixes (stage 2)
- **Ran `cat > file` with no input**: the shell waited for stdin and the session hung. Stopped the task; checked that the edits before it were applied.
- **First chart idea put volume bars and % positive on the same plot with two y axes.** Changed to two stacked charts before writing code (D-020).
- **A chart test expected one line segment where there were two** (a month with no reviews splits the line). The component was right; the test was wrong.
- **Months with 0 reviews produced empty `<path>` elements.** Filtered out.
- **Spec files used `node:fs` without Node type definitions**; added `@types/node` for tests only.
- **The first render showed the "80%" tick of the top chart touching the "5K" tick of the bottom chart.** Found only by taking a screenshot; added a 20 px gap. Tests cannot catch layout collisions.
- **The Publisher printed `96,9%`** (the machine's culture). Switched console output to the invariant culture; the JSON was already culture-independent.
- **The `.gitignore` blocker above was mine**: I filtered `git status` output to hide the long list of new web files, which also hid that the `data` folders were missing. Lesson: check `git status --ignored` or a fresh clone, not a filtered list.
- **Prettier split SVG `<text>` elements over several lines**, adding spaces inside the labels (a test caught `" 80% "`). SVG labels now use `[textContent]`, which a formatter cannot change.
- **The `!` shell does not load nvm**, so `node --version` showed the system Node 22. Commands load nvm explicitly.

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

## 2026-12-23 · Stage 4

### D-037: The site is a private S3 bucket behind CloudFront, deployed by CDK in C#
- **Infrastructure as code:** `src/GameLens.Infrastructure`, two stacks. `GameLensGitHubOidc` holds the GitHub OIDC provider (one per account, shared with later stages, survives a site teardown). `GameLensSite` holds the bucket, the distribution and the deploy role. Plain CloudFormation resources only (`OidcProviderNative`, no Lambda-backed custom resources). Template tests with `Amazon.CDK.Assertions`, no network.
- **Bucket:** private, Block Public Access, SSE-S3, TLS only, bucket owner enforced. Read **and list** granted only to this distribution (OAC, `AWS:SourceArn`), so a missing file is a real 404 instead of S3's 403. CDK's warning about LIST is acknowledged in code: `/` always becomes `/index.html`.
- **Routes:** a CloudFront Function (viewer request) sends paths whose last segment has no dot, outside `/data/` and `/media/`, to `/index.html`. Not 403/404 → index.html error pages: that would turn a missing report into a 200 HTML page. Known limitations: an unknown route is a 200 with Angular's not-found page (soft 404); a route whose last segment has a dot would be treated as a file (app ids are numeric). Old hashed files are never deleted, so the bucket grows slowly; a cleanup can come later.
- **Cache:** managed `CachingOptimized` policy, which follows each file's `Cache-Control`: hashed files 1 year `immutable`; `index.html` and `data/` 60 s; invalidation of `/*` after each deploy (one path, first 1,000 per month free).
- **Headers:** CSP `default-src 'self'` with no inline scripts (inline styles allowed for Angular component styles), HSTS one year without preload (we do not own `cloudfront.net`), `X-Frame-Options: DENY`, `nosniff`, strict referrer. The Angular build no longer inlines critical CSS: it adds an inline `onload` script that this CSP blocks, and the deploy job fails if one appears.
- **Deploy:** a `deploy` job in `ci.yml`, after both test jobs, only for pushes to `main`, in the GitHub environment `production` (deployment branch rule: `main`). Upload order keeps open tabs working: hashed files first and never deleted, then `data/` (with delete) and `index.html`, then invalidation. `main` runs are never cancelled mid-deploy.
- **Identity:** the deploy role trusts `StringEquals` on `aud` = `sts.amazonaws.com` and `sub` = `repo:philipemosv@19894872/gamelens@1507639964:environment:production`. Repos created after July 2026 get immutable subjects with owner and repo ids, so a rename or transfer cannot reuse the trust; the exact value was read from a real token with a throwaway workflow, not guessed. The role may only list the bucket, put and delete objects, and create invalidations, for one hour.
- **People:** the owner deploys infrastructure with `aws login` (short-lived console credentials, MFA), never an access key. The CDK bootstrap gives CloudFormation `AdministratorAccess` by default; acceptable while only the owner deploys infrastructure.
- **Region us-east-2:** the account is on the new AWS account experience, inside an AWS-managed organization whose policy allows only global services (CloudFront, IAM, S3, Bedrock, billing...) in us-east-1. CloudFormation and Lambda work in the home Region, us-east-2. CloudFront is global; without a custom domain no us-east-1 certificate is needed. Bedrock calls stay in us-east-1.
- **Account pinned:** the CDK app is bound to the GameLens account and exits if the CLI is logged in to any other (the organization's management account received a deploy attempt once; it failed before creating anything because that account has no bootstrap).
- **Account id in logs:** the role ARN is an environment variable, so the account id appears in the public run logs. An account id is not a credential (AWS documents it as not secret); the trust policy, not secrecy, protects the role.
- **Not done:** custom domain (Route 53 plus a domain; also the only way to require TLS 1.2+, since the default `*.cloudfront.net` certificate allows TLSv1), access logs (cost), WAF (from US$ 5/month), the CloudFront flat-rate Free plan (no overage charges; worth comparing in stage 7).
- **Cost:** CloudFront always-free tier (1 TB, 10M requests, 2M function invocations per month); S3 under 1 MB; bootstrap bucket and ECR repository empty. Expected about US$ 0.
- **Teardown:** `aws s3 rm s3://<bucket> --recursive`, `cdk destroy GameLensSite`, `cdk destroy GameLensGitHubOidc`; CDKToolkit: turn off termination protection, delete the stack, then empty (all versions) and delete its bucket and ECR repository; remove the GitHub environment variables.
- Amends D-028: the account is on the Paid plan, and advanced features are now active (see AI mistakes).

### D-038: Steam Web API terms allow this site as built
- Read https://steamcommunity.com/dev/apiterms (last updated July 2010). No clause covers aggregates or summaries; Steam Data may be presented "to end users via a web site ... owned and operated by you".
- Kept: nothing may imply endorsement by Valve ("Not affiliated with Valve" in the footer); no review text is shown (summaries are validated against 8+ copied words); no author ids are stored.
- The terms require a privacy policy for non-public end-user data. The site has none (no accounts, cookies or tracking), and the footer says so.
- Residual risk: "for their personal use" is ambiguous for a public site, and the "Steam Web API Network Branding Requirements" the terms cite could not be found. Excerpts as evidence (future phase) need a new check.

### D-039: Spend alerts replace the lost spend limit
- Activating advanced features removed the account's US$ 50 spend limit for good. Budget "GameLens monthly" (US$ 20) emails at US$ 5 actual, US$ 20 actual and US$ 20 forecast, on top of the US$ 1 zero-spend budget. Budgets with alerts are free.
- An automatic budget action (apply a deny SCP from the management account) is deferred to stage 7 (spend and abuse caps): it would block creating resources, but not the traffic cost of an existing distribution, which needs a manual reaction anyway.

### AI mistakes and fixes (stage 4)
- **Assumed the account was on the Free plan** from D-028 and warned it would close in 6 months. The plan API showed Paid, with credits left. Check the account state before reasoning about it.
- **Concluded CloudFormation and Lambda were forbidden on the account after testing only us-east-1**, and recommended activating advanced features, which is irreversible and removed the US$ 50 spend limit. The organization policy restricts by Region; both services worked in us-east-2 all along. Activation was most likely unnecessary. Lesson: before recommending an irreversible step, test the alternatives that cost nothing (other Regions, reading the denying policy). The `architect` had also claimed CloudFormation was allowed without noticing the Region rule.
- **Wrote the build output path as `web/dist/web/browser`.** The project is `gamelens-web`; a `sync --delete` from a missing folder could have emptied the bucket. Caught by the `architect`; the deploy job now fails without `index.html`.
- **Planned a CSP that would have blocked the site's stylesheet** (Angular's inline critical-CSS loader). Caught by the `architect`, confirmed in the build, fixed in `angular.json`.
- **Started CDK template tests in parallel**; the jsii runtime cannot start from several tests at once. The infrastructure tests now run one at a time.

## 2026-12-23 · Stage 5

### D-040: On-demand analysis through two SQS queues and two Lambdas
- **Flow:** `GameLens.Request` (owner's CLI) → queue `gamelens-collect` → Lambda `gamelens-collect` (Steam, free) → snapshot in a private data bucket → queue `gamelens-analyze` → Lambda `gamelens-analyze` (Bedrock + DeepSeek, paid) → report and `games.json` on the site bucket. Code in `src/GameLens.Pipeline` (jobs, planner, storage interface) and `src/GameLens.Functions` (handlers, S3, SQS, SSM); stack `GameLensPipeline`.
- **Why queues:** the stage 6 API cannot wait minutes (asynchronous hand-off); concurrency against Steam and paid APIs is bounded when many requests arrive; failed requests are retried instead of lost, and a request that can never succeed is parked in a dead-letter queue; paid analysis is separate from free collection, so an analysis retry never collects again. With one owner-only caller the concurrency cap is not under real pressure yet; it matters from stage 6.
- **No per-month fan-out.** PROJECT.md §7 planned a planner and one collector per month. Sample-only collection of one game takes 200 to 400 Steam requests (2 to 3 minutes in one Lambda), so splitting it would only add the "last chunk completed" problem. Dropped after the owner asked what problem the queue actually solved; it can come back if full histories are ever collected.
- **Delivery is at least once.** Every step is idempotent: the snapshot is named by the request id and its `manifest.json` is written last (a repeated collect message only re-sends the analyze message; a crash before the manifest collects again); `analysis/{appId}/{requestId}/themes.json` is checked before any paid call; paid results are cached by content hash under `cache/{appId}/`; publishing overwrites. Verified live: a duplicate Celeste message finished in 0.25 s with no Steam or paid call. Limit: this holds for **sequential** redelivery. Two copies processed at the same moment (possible with concurrency 2) can both miss `themes.json` and both pay, and two runs of one game each upload the whole `embeddings.jsonl` (the last writer wins; lost vectors are only cache misses). A few cents; the FIFO option below would close it.
- **Concurrency:** SQS event source **maximum concurrency 2** per function, batch size 1, partial batch responses (`ReportBatchItemFailures`). Not reserved concurrency, which throttles and can drop messages. Rate limiters are per process, so per-instance rates are the global budget divided by 2: Steam 2.5 requests/s, Bedrock 0.5 calls/s.
- **Retries and dead letters:** visibility timeout = 6 × function timeout (collect 10 min → 60 min; analyze 15 min → 90 min). `maxReceiveCount` 5 for collect (AWS guidance), 3 for analyze (each attempt may pay for uncached calls). Dead-letter queues keep messages 14 days and each has an alarm (`ApproximateNumberOfMessagesVisible ≥ 1`) on SNS topic `gamelens-alerts`. Terminal failures never reach a dead-letter queue, so a metric filter counts every `Error` log line of both functions and a third alarm (`gamelens-pipeline-errors`) uses the same topic; the e-mail subscription is optional at deploy time (`-c alertEmail=...`, never committed). Deployed without one for now.
- **Error classes:** an invalid message (bad JSON, unknown schema, non-canonical request id) is not acknowledged and reaches the dead-letter queue. A terminal failure (no English reviews, cost cap, DeepSeek refusing the key or the account, LLM answers that never validated) is acknowledged and written to `status/{requestId}/{stage}.json`. Everything else (Steam, Bedrock or DeepSeek down, 429, 5xx, timeouts, the deadline) is thrown and retried; `ThemeWriterException.Transient` tells a DeepSeek outage from a refusal. A failed cold start (SSM read) is not cached: the next invocation builds again.
- **Deadline:** work is cancelled 30 s before the Lambda timeout and the cache is uploaded in a `finally`; a timeout would kill the process without running it, losing paid embeddings.
- **Cost cap:** `Pipeline:MaxUsdPerRun` = US$ 1, checked against the worst-case estimate before the first paid call (Celeste: estimate US$ 0.78). The worst case per request is that times `maxReceiveCount`, much less with the cache. A daily global cap stays in stage 7. Only the owner's admin identity can send to the queue.
- **Secrets:** the DeepSeek key is an SSM Parameter Store SecureString (`/gamelens/deepseek-api-key`, standard tier, free), set by the owner with `scripts/set-deepseek-key.sh` and read once per container. No `kms:Decrypt` grant: the AWS-managed key `aws/ssm` decrypts for principals of the account (confirmed by the first live run).
- **Permissions per role:** collector: list the data bucket, get/put `snapshots/*`, put `status/*`, send to the analyze queue. Analyzer: list the data bucket, get `snapshots/*`, get/put `analysis/*` and `cache/*`, put `status/*`, list the site bucket, get/put only `data/reports/*` and `data/games.json`, `bedrock:InvokeModel` on Cohere Embed v4 only, `ssm:GetParameter` on that one parameter. Listing is what turns a missing key into a 404 instead of a 403. Template tests check every grant.
- **Runtime:** managed `dotnet10` on arm64 (supported until November 2028); collector 512 MB / 10 min, analyzer 1 GB / 15 min (maximum is 30 min). The Steam cap (600 requests, about 4 minutes at 2.5/s) must fit the collector's timeout with room for retries; otherwise a slow run would time out and start over up to 5 times. Measured on Celeste: collector 156 s, 171 MB; analyzer 134 s, 197 MB. Code ships with the owner's `cdk deploy` (`dotnet publish ... -o artifacts/functions` first); giving CI CloudFormation rights would be close to admin.
- **Logs:** JSON lines with the request id in scope; log groups keep 14 days (the default never expires). No dashboard until stage 7.
- **Account limit checked:** 400 concurrent executions in us-east-2; the pipeline uses at most 4.
- **Cost:** Lambda, SQS, logs, 3 alarms and 1 custom metric within free tiers (10 alarms and 10 custom metrics); the data bucket a few cents. Per new game about US$ 0.05 to 0.10 (Cohere + DeepSeek).
- **Not done:** FIFO queue with one message group per game (serialises runs of the same game; two simultaneous requests for one game both run today, which costs a few cents); a refresh policy for already analysed games (stage 6 report cache); a store API for names (the name comes from the request; release date = first review day).
- **Teardown:** `aws s3 rm s3://<data bucket> --recursive`, `cdk destroy GameLensPipeline`, `aws ssm delete-parameter --name /gamelens/deepseek-api-key`.

### D-041: Sample-only collection, stratified by month
- The collector reads one count per month (also the chart), then chooses the smallest window of at least 12 months where each polarity is expected to have 500 eligible reviews (count × 0.25; Sekiro measured 34% of positive and 64% of negative reviews eligible). If even the whole history falls short, the whole history is used; if fewer than 500 reviews of a polarity exist at all, no text is downloaded and the page shows the chart only.
- It downloads about 8,800 reviews per polarity (2,000 × 1.1 ÷ 0.25), split across months in proportion to their counts (largest remainder). Within a month it reads the **first page of k equal time slices**, not the first k pages: Steam returns newest first, so the first pages of a busy month cover only its last days.
- After download it measures eligibility with the analyzer's own rules; if a polarity is still under 500, the window grows once, downloading only the added months with the quotas a single pass would have given them. Hard cap: 600 Steam requests per game, checked before the series and before each download phase.
- The analyzer's sampler is unchanged: it never grows past what was collected, and its eligible counts now describe the downloaded sample, not the population. Reproducible per stored snapshot, not per date (Steam content changes).
- New games: the first review day is found by binary search on review counts (about 13 requests); catalog games keep their curated dates. Celeste: 2018-01-25, its real release day.

### D-042: The pipeline owns data/ on the site
- CI no longer uploads or deletes anything under `data/`; the deploy role lost `s3:DeleteObject` on `data/*` and has an explicit deny on `s3:PutObject` there (amends D-037). The six published reports stayed in the bucket. `web/public/data` remains for local development and tests.
- Reports and `games.json` are written with `Cache-Control: public, max-age=60` and no invalidation: without the header CloudFront would keep them 24 hours (default TTL of `CachingOptimized`).
- Two analyses may finish together. `games.json` is updated with **optimistic concurrency**: read it with its ETag, merge this game's entry, write with `If-Match` (or `If-None-Match: *` when it does not exist yet), and on 412/409 read again, up to 5 attempts with jitter. The report is written before the index, so the index never lists a missing file.

### AI mistakes and fixes (stage 5)
- **Proposed one collector Lambda per month** (copied from the original diagram) for a job that fits in one Lambda, which brought in the hardest part of the design (who finishes last) for no benefit. The owner's question "what problem does the queue solve?" exposed it.
- **The `architect` stated the Lambda maximum timeout as 15 minutes.** The official limit is 30 minutes (900 s is the old value). Checked against the docs before relying on it; the design did not depend on it.
- **Logged part of an invalid message body:** the error text included `JsonException`'s message, which quotes the offending text, while the code comment said the body was never logged. Seen in the first live test; the error now gives only line and byte position, with a test.
- **First review by the `reviewer`:** a DeepSeek outage (503 three times) was treated as terminal, so the request was dropped silently; the Steam cap (1,000) did not fit the 5-minute collector; a failed cold start was cached for the life of the container; an IAM test built its expected value from the actual grant and could not fail; terminal failures had no alarm. All fixed before the PR, with tests.
- **The request CLI could not use `aws login` credentials:** the .NET SDK needs the extra `AWSSDK.Signin` package for that provider. Found on the first live request.
- **Two test expectations forgot that the current month is only half over.** The code was right; the tests now derive expectations from the collected counts.

## 2026-12-23 · Stage 6

### D-043: Public analysis requests: an API, a paused database, status files and a static catalog
- **Scope:** any visitor can ask for a game to be analysed from the site, and the page shows progress until the report is ready. One active job per game, a report younger than 30 days is never redone, and caps from day one: 10 new analyses per UTC day and 150 per UTC month, for all visitors together. This brings forward the part of stage 7 that makes public requests safe (amends PROJECT.md §8). The design was reviewed by the `architect` before coding; its adjustments are part of this record.
- **Flow:** search (static catalog shards) → report page → button "Analyze this game" → `POST /api/analyses` (CloudFront → API Gateway HTTP API → Lambda `gamelens-api`) → SQL function `request_analysis` → collect queue → pipeline. Requesting is always an explicit click, never on page load, so crawlers and link previews cannot spend the daily cap.
- **Database:** Aurora Serverless v2, PostgreSQL 17.9 with pgvector, in a new stack `GameLensData`. One serverless writer, no reader, **0 to 1 ACU**, auto-pause after 5 minutes idle, reached only through the RDS Data API (no Lambda in the VPC, no NAT gateway, isolated subnets only). Tables: `games` (the Steam catalog), `jobs`, `usage_counters`, `embeddings` (moved from `embeddings.jsonl`, so concurrent analyses no longer overwrite each other's vectors). No `reports` table: the report file in S3 already has its date (`asOf`). Deletion protection on, final snapshot on stack deletion, 1-day backups, storage encrypted.
- **Nothing a visitor does by typing or waiting touches the database.** Search reads static files; the page polls `data/status/{appId}.json` (cached 5 s), which the pipeline writes after each state change succeeds in the database; freshness is read from the report file. Only the click calls the API. So the database wakes up only for requests and for analyses, and pauses again after 5 minutes.
- **Atomic rules in one SQL function.** `request_analysis` looks the game up, expires active jobs older than 10 hours (lazy cleanup instead of a scheduled job), inserts the job (a partial unique index allows one active job per game) and increments the day and month counters with a guarded upsert, all in one transaction with a savepoint: a refused request leaves neither a job nor a count. Integration tests run it against real PostgreSQL, including 10 concurrent requests for one game (one job) and concurrent requests at the cap (exactly the cap). The owner's CLI goes through the same function with a bypass of the caps (still counted).
- **Paused database:** a Data API call wakes it; while it resumes the call fails with `DatabaseResumingException`, which the SDK does not retry. The API retries for up to 18 s, then answers 503 `starting` with `Retry-After: 5`; the page retries for up to 60 s. Workers wait up to 60 s. An alarm fires if the database stays awake 3 hours in a row (something keeps it up).
- **Abuse limits, four layers:** API Gateway stage throttle (1 request/s, burst 5), reserved concurrency 5 on the API function, request body ≤ 256 bytes with a strict shape, and the daily and monthly caps. There is no per-IP limit (HTTP APIs have none, and WAF costs at least US$ 5/month); one visitor can use the whole daily cap, which bounds the damage, not the unfairness. The `execute-api` URL is also reachable directly, outside CloudFront; the same limits apply there.
- **Catalog:** `IStoreService/GetAppList` (games only, a free key in SSM `/gamelens/steam-api-key`) imported weekly by Lambda `gamelens-import-catalog` (EventBridge Scheduler, Monday 06:00 UTC): about 210,000 games. Names go to the database (to refuse unknown app ids and name the job) and to static **search shards**: one file per 3-character word prefix (`data/catalog/{version}/{key}.json`, 6,210 files, the largest 61 KB gzipped), immutable, with `data/catalog/current.json` written last as the pointer; older versions except the previous one are deleted. Two-character keys were measured and rejected (largest shard 144 KB gzipped). No `pg_trgm`: search would then wake the database on every keystroke. Rules are mirrored in `CatalogIndex.cs` and `web/src/app/data/catalog.ts`.
- **Thumbnails:** Steam's `capsule_231x87.jpg` through our CloudFront (`/store_item_assets/*` → `shared.akamai.steamstatic.com`), so the CSP stays `img-src 'self'`. A CloudFront Function lets only exact file patterns through (anything else is 403; since D-046 two: the capsule and `library_hero.jpg`), so the distribution is not an open proxy to Steam's CDN. The URL pattern is not documented by Steam.
- **Known limitations, accepted by the owner:** adult-only titles are not filtered (the store list has no reliable flag); names written only in non-Latin scripts (about 7,800) get no search key; on a cache miss CloudFront forwards the visitor's IP to Steam in `X-Forwarded-For`; Steam's artwork is shown under Steam's terms, not ours; no secret rotation for the database master user (only the Data API uses it); the API uses the master user, not a least-privilege database role.
- **Tests that touch the network:** the database tests use Testcontainers (`pgvector/pgvector:pg17` in Docker). They are skipped unless `GAMELENS_DB_TESTS=1` and run as a separate CI step. This is a deliberate exception to "unit tests never touch the network": they test SQL, which no fake can.
- **Migrations:** `src/GameLens.Database/Migrations/{version}/` with one statement per file (the Data API runs one statement per call), applied by the owner with `GameLens.Migrate`, recorded in `schema_migrations`. CI has no database rights.
- **Cost (official prices, us-east-1 examples where the us-east-2 rate was not shown):** about US$ 0.12 per ACU-hour while awake, US$ 0.10/GB-month storage, US$ 0.20 per million I/O; the database secret US$ 0.40/month; API Gateway US$ 1 per million requests; Data API free for the first year, then US$ 0.35 per million. Expected with few visits: about US$ 1.5 to 2.5/month plus the secret. Worst case, the database never pausing at 1 ACU: about US$ 88/month, which the 3-hour alarm is there to catch.
- **Fixes from the pre-PR review (`reviewer`):**
  - A status file stuck in an active state (a lost status write, or a Lambda killed on its last retry) would have hidden the button for good. Now the page treats an active status older than 10 hours as failed and offers "Try again"; the status write is retried and, once the database has moved, never rethrown (that would repeat finished, paid work); closing a job after its last retry is bounded to 20 s, inside the deadline margin.
  - Unexpected API errors are logged as errors (alarm) and answered 503.
  - A failed embedding write to the database falls back to the file cache (the final flush is bounded to 15 s), so paid vectors are never lost.
  - An empty or cut catalog from Steam (none, or under 80% of the current one) replaces nothing.
  - Short-word names ("Ys", "Go") are searchable.
  - App ids above the PostgreSQL integer range are rejected as invalid.
  - A job whose answer was lost is closed.
  - The "existing" branch of `request_analysis` cannot return an empty result.
- **Teardown:** turn off deletion protection on cluster `gamelens`, `cdk destroy GameLensPipeline GameLensSite GameLensData`, delete the final snapshot, `aws secretsmanager delete-secret --secret-id gamelens/database --force-delete-without-recovery`, `aws ssm delete-parameter --name /gamelens/steam-api-key`, and remove `data/catalog/` and `data/status/` from the site bucket.

### AI mistakes and fixes (stage 6)
- **A capped request left a queued job behind.** The first version of `request_analysis` inserted the job before the savepoint block, so raising `daily-limit` rolled back only the counters. Caught by the integration test "daily limit leaves no job"; the insert moved inside the block.
- **Data API numbers came back as doubles.** `TryGetInt64(out var l) ? l : GetDouble()` has type `double`, so every integer was boxed as a double. Caught by a unit test; each branch is now boxed separately.
- **The SSM key script read JSON from `/dev/stdin`,** which the AWS CLI cannot read from a pipe ("Invalid JSON received"). Both key scripts now write a private temporary file that is deleted on exit.
- **Reviews were numbered by array position in the labelling prompts.** Fine in tests and on six games, but one Dota 2 batch was read as 21 reviews, deterministically at temperature 0, and failed the analysis. Found by the owner's first live test from the site (D-044).
- **The `architect` doubted that `GetAppList` returns names** (not in the documentation). Settled with one live call before relying on it: 210,625 games in 5 pages, each with `name`.

### D-044: Reviews are numbered explicitly in labelling prompts
- **Seen live (Dota 2, 2026-12-23):** the share classifier received 20 reviews as a plain JSON array "numbered from 1 in array order" and answered with 21 labels. At temperature 0 every retry repeated it, the answer was rejected 3 times, and the whole paid analysis failed (twice, once per visitor click). Some review text made the model count one review as two.
- **Fix:** each review is sent as `{"review": n, "text": "..."}`, so the model copies numbers instead of counting (classifier, judge and missed-topics prompts). A label for a review number that does not exist is now dropped instead of rejecting the whole answer; reviews left without a label are already asked again (up to 3 rounds). Duplicate numbers and unknown themes are still rejected.
- **Cost:** a few more tokens per review (the number and two keys). Cached classifier answers are not reused, because the prompt changed.

### D-045: Theme columns are named by the review's verdict, not "Complaints" and "Praise"
- **Seen live (Dota 2):** the second theme of positive reviews was "Toxic community and stress" (23%), shown under "Praise". The data was right. A positive Steam review only means "recommended", and many recommend the game while warning about it ("The most toxic community, but best game ever!!"). Among eligible positive Dota 2 reviews, 25 to 30% mention toxicity, stress or mental health, consistent with the estimate.
- **Decision (owner):** the columns are "In negative reviews" and "In positive reviews", each with one line: what players talk about most when they do / don't recommend the game. Site text only; reports and the data contract are unchanged (the fields stay `complaints` and `praise`).
- **Order and layout (owner, 2026-12-24):** "In positive reviews" on the left, "In negative reviews" on the right (first when stacked on mobile). The n-th cards of both columns share a grid row (CSS subgrid), so they have the same height and their bars line up.
- **Rejected:** asking the model for praise only in positive reviews (hides a real finding and changes what the share measures; every report would be redone); tagging each theme as praise or caveat (possible later, stage 7).

### D-046: Site redesign, with Steam key art and a catalog index by app id
- **What:** the owner drew a new look in Claude Design (dark search page and game header, white cards, a headline card with a split bar, theme cards with a large share, a 0 to 100% chart with a filled area, one card per state with a title and one action). Implemented as drawn, with shared `Icon`, `HeroArt` and `StateCard` components. The data contract and the API are unchanged.
- **Key art behind the game header:** Steam's `library_hero.jpg` (1920×620), from the same CDN as the capsule and through the same CloudFront path, so the CSP stays `img-src 'self'`. The allowlist is an alternation of two exact file names (`capsule_231x87|library_hero`), never a wildcard; tests reject `library_hero_2x.jpg`, `header.jpg`, ids that are not numbers and `../`. The image is decorative (`alt=""`), loaded with `fetchpriority="low"` and faded in, so it never delays the report; if Steam has none (404), drawn shapes take its place. Sampled on 15 games: `library_hero.jpg` existed for all 15 (127 to 598 KB), `header.jpg` (460×215, 15 to 62 KB) for 14.
  - **Cost:** each report view now pulls one more image of about 130 to 600 KB through CloudFront. The always-free tier covers 1 TB of transfer a month (about 2 million views of the largest image), and the budget alarm (D-039) covers a bot. Steam's 404s carry no `Cache-Control`, so CloudFront keeps them for its 10 s default error TTL: no distribution-wide setting was added.
  - **Privacy:** like the capsule, the visitor's IP reaches Steam in `X-Forwarded-For`, now on report pages too. Nothing identifying is added.
  - **Rejected:** `header.jpg` (smaller, but cropped with the logo baked in and missing more often); the Store API's `background` URL (one more call per view, and not on our domain).
- **Name for a direct link:** a game without a report had no name when opened from a link (only the search passes it), so the page showed "Steam app {id}". The weekly catalog import now also writes `data/catalog/{version}/ids/{floor(appId / 10000)}.json` (about 430 files of about 15 KB) from every game, including the ~7,800 whose names have no search key. The page reads the one file for its id; any failure (an older catalog answers 403) keeps "Steam app {id}". The bucket rule lives in `CatalogIndex.IdShard` and `catalog.ts` `idShard`, each with a "change both together" note. No database call, so a link never wakes Aurora.
- **Cleanup fix found by the `architect`:** old catalog versions were deleted only for keys exactly one folder deep, so `ids/` files would have stayed forever. The cleanup now matches any depth under a folder named like a version (`^\d{8}T\d{6}Z$`), and never touches `current.json` or other folders.
- **Chart:** the percent axis is always 0 to 100 with ticks every 25%. A filled area must start at zero, and the old zoomed axis (from the tens below the lowest month) made a 3-point dip look like a collapse. The direct end label was dropped; the tooltip, keyboard reading and table stay.

### D-047: A merged theme's bad wording falls back to its largest theme instead of failing the analysis
- **Seen live (Bloodstained: Ritual of the Night, 2026-12-24):** the grouping step merged 6 positive themes, and its summary for the group shared 8 consecutive words with one review (max 7): "a spiritual successor to symphony of the night", a common phrase about this game, found by the new warning after the fix. Grouping runs at temperature 0, so all 3 attempts gave the same answer, and the whole paid analysis failed. The grouping prompt never shows reviews to the model, only theme titles and summaries; the merged text is checked against the representatives of all members (dozens of reviews), where a common phrase can match by chance. The log did not say which words.
- **Fix:** grouping answers are now rejected only for structural errors (a theme missing, repeated or unknown, an empty group), and only those are retried. A merged group whose title or summary breaks the theme text rules (missing, too long, a link, copied words) takes the title and summary of its largest member, which already passed the same rules against its own reviews (the policy for any single theme), and a warning with the copied words is logged. The copy words stay out of exceptions and the job's detail in the database.
- **Effect on shares:** none by design. Shares come from classifying a sample of reviews against the published text (D-036), so a group shown with its largest theme's text counts the reviews that match that text: the title and the number stay consistent, possibly lower than the merged group would have had.
- **Rejected:** sending the error back to the model or raising the temperature on retry (more calls, no guarantee); dropping the group (would hide a real topic).
- **Remaining risk (follow-up):** a structural error (a theme left out) is still retried unchanged at temperature 0, and would fail the analysis the same way. Not seen live yet; the fallback would be to add missing themes as single groups. **Seen live and fixed by D-050.**
- **Same class of bug as D-044:** a deterministic model call retried unchanged. Retries help only for transient failures; a rejected answer at temperature 0 needs a fallback, not a retry.

## 2026-12-24 · Stage 7

### D-048: Real spend is recorded per analysis, and capped per day and month in US$
- **Why:** the caps of D-043 count analyses, and D-039 only alerts. Nothing recorded what an analysis really cost, so a price change, a growing prompt or a retry storm would go unnoticed until the bill.
- **What is measured:**
  - DeepSeek: the documented `usage` object of every attempt, including answers rejected by validation and retried. Cache hits, cache misses and output are kept apart.
  - A call that may have been billed but returned no `usage` (timeout, network error, 5xx, a body that did not parse, or a request cut by the Lambda deadline) is charged as the whole input uncached plus `max_tokens`. A 429 is charged nothing.
  - Cohere Embed v4: the response has no token count (the InvokeModel reference documents no such header), so successful calls are charged by estimated tokens (about 4 characters each, the run estimate's rule) through `MeteredEmbeddingClient`. Cached texts never reach a client.
- **Prices:** DeepSeek at its peak rates at all times (US$ 0.006 cache hit, 0.30 cache miss, 1.20 output per 1M tokens, https://api-docs.deepseek.com/quick_start/pricing), so the cap never underestimates; off-peak is half. Cohere at 0.12 (D-033, not re-verified). Raw tokens are stored, so the real cost can be recomputed. Settings in `Spend`.
- **Ledger:** table `spend` (migration 0002), one row per recorded part of a run, in bigint micro-dollars.
  - Why bigint: the Data API returns `numeric` as text, and integers already came back as doubles once (stage 6).
  - Idempotency: `entry_id` is chosen before writing, so a retried write never counts twice, while a paid call that really happened again (SQS redelivery) is a new row.
  - An entry whose write failed stays pending with the same id and its own request id for the next flush, so it is never recorded under another analysis.
  - Totals are sums over the day or month. Comparison: an append-only ledger with an idempotency key, not a balance column updated in place.
- **When spend is written:** after the embeddings, after each polarity, and once at the end, before the cache is saved. A whole flush is bounded to 5 s and never throws. A failure during the run is a warning (the final flush retries it); a failure on the final flush is an error with everything still pending, which fires the pipeline alarm. A killed Lambda loses at most one phase.
- **Deadline margin:** 30 → 75 s. After the deadline: final embedding flush 15 + spend flush 5 + cache save 20 (was 25) + closing the job on the last receive 20 = 60 s, plus 15 to spare.
- **Caps:** US$ 2 a day and US$ 15 a month (below the US$ 20 budget of D-039), on what was already spent, owner runs included. Checked in two places:
  1. `request_analysis`, after the "existing" branch, so a visitor opening a game already being analysed still sees its progress. The API answers like the count caps (`daily-limit`, `monthly-limit`), so the site is unchanged, and logs the spend outcomes apart.
  2. The analyze stage, before the first paid call, for jobs queued before the cap was reached. Over the cap the job fails ("Daily spend cap reached"), the page offers "Try again", and that gets the limit until it resets. The rejection is logged as an error, so the pipeline alarm also says the cap was hit.
  - The owner is counted but never refused, as with the count caps. Overshoot is bounded by the runs already started: 2 concurrent × the per-run cap (US$ 1).
  - The architect's "skip the check for a fully cached run" was dropped: the plan's estimate always counts naming and classifier calls, so it is never 0. A run whose themes are already computed only publishes and never reaches the check.
- **In practice** the count cap binds first: at about US$ 0.05 to 0.10 per analysis (D-040), 10 a day cost about US$ 1. The spend cap guards against anomalies.
- **Deploy without downtime:** version 2 of `request_analysis` (9 arguments) is a new function next to version 1 (7 arguments). The argument counts differ, so calls are never ambiguous. Order: apply the migration, deploy, then drop version 1 in a later migration (0003, applied by the owner after this deploy and its merge). After 0003, an API from before D-048 can no longer be redeployed.
- **Known limits:** embedding tokens are estimates; the cost of a timed-out call is a worst case; an entry still pending when a container is recycled is lost (logged as an error with its amount). Reconcile with the bill in stage 7b.
- **Fixes from the pre-PR review (`reviewer`):** a DeepSeek request cut by the deadline was not charged; a pending entry was retried under the current request's id; the margin forgot the 15 s embedding flush and bounded each entry instead of the whole flush; prices are now validated above 0 (a zero price would turn the cap off).
- **Rejected:**
  - columns on `jobs` and `usage_counters` (needs its own idempotency key and a two-row update);
  - one write per paid call (about 60 a run; makes the paid clients depend on the database);
  - checking only at request time (a burst of 10 requests would all pass before any spend is recorded, found by the `architect`);
  - real peak and off-peak prices (more rules; tokens are kept, so it can come later).

### AI mistakes and fixes (stage 7)
- **A stage 6 smoke-test message was left in the collect queue.** To check that a malformed message goes to the dead-letter queue, the AI sent "this is not a request" on 2026-12-23 and did not delete it afterwards, so the `collect-dlq` alarm stayed in ALARM for a day with nothing really broken. Found while checking the alarms before stage 7; the message was deleted and the queue is empty. Rule: a smoke test that writes to a live queue or table removes what it wrote in the same step.
- **The `architect`'s 7a design dropped version 1 of `request_analysis` in the same migration** that created version 2, which would have broken requests between the migration and the deploy, whatever the order. Caught while writing the deploy steps; the two versions coexist, and version 1 is dropped after the deploy (0003).
- **Spend left out requests cut by the deadline, and a pending entry could be retried under another request's id.** Both caught by the `reviewer` before the PR (see D-048).

### D-049: Custom metrics as Embedded Metric Format, and one dashboard
- **Why:** stage 7 asks for a metrics dashboard. Before this, health meant reading log groups one by one, and cost lived only in the `spend` table (D-048).
- **How metrics are published:** Embedded Metric Format (EMF). The function writes one JSON line with an `_aws` block to stdout, and CloudWatch Logs extracts the metrics.
  - No API call, no SDK and no IAM permission.
  - The line is written directly with one `Console.Out.Write`, never through `ILogger`, whose JSON console logger would nest it under `Message`. Not `WriteLine`: in the text log format the Lambda .NET runtime prefixes `timestamp requestId info` to `WriteLine` output, and a line that does not start with `{` is not EMF. Lines written with `Write` (the logger's) arrive as raw JSON, as the `$.LogLevel` filter shows.
  - Written with `Utf8JsonWriter`, so a pt-BR culture still writes `0.05`.
  - `"Dimensions": [[]]` and standard resolution.
  - Comparison: like structured logging where a field becomes a counter; no Performance Monitor agent or push API.
- **Nine custom metrics, namespace `GameLens`, no dimensions** (9 of the 10 free; each name is one billed metric, US$ 0.30 a month after the free tier):

  | Metric | Emitted | Note |
  |---|---|---|
  | `PipelineErrors` | metric filter (existing) | |
  | `AnalysisCostUsd` | end of each analysis attempt | from the meter's running tally, so it does not depend on the ledger write; retries included, like the ledger |
  | `AnswersRejected` | end of each analysis attempt | DeepSeek answers rejected by validation or unreadable, counted in the meter |
  | `EmbeddingsReused` | end of each analysis attempt | % of the sample already cached; a retry reuses what attempt 1 paid, so it reads high then |
  | `AnalysisWaitSeconds` | job moved to ready | request to ready (`RETURNING now() - created_at`); its sample count is the number of completed analyses |
  | `JobsFailed` | job moved to failed | collect, analyze or "could not be queued" |
  | `AnalysesRequested` | the API created a job | owner CLI requests are not counted |
  | `RequestsRefused` | the API refused on a count or spend cap | |
  | `SteamThrottled` | end of each collect attempt | Steam 429 retries |

  - Names live in `MetricNames`; a test pins them, and the EMF writer refuses any other name (a typo would be a new billed metric).
  - Attempts that never reach a paid call (themes already computed, chart only, refused by a cap) emit no run metrics.
- **Each outcome is counted once:** `JobsFailed` and `AnalysisWaitSeconds` are emitted in `JobProgress`, only when the guarded move succeeds. A redelivered message, the give-up after a terminal failure, or a late duplicate is refused by the database and counts nothing. A deadline retry is not a failure; the job fails only when it moves to failed. Accepted gaps: a last attempt killed outright never runs the give-up, so its job expires uncounted (the DLQ alarm covers it); a move that committed but whose answer was lost (Data API timeout, then a retry finds a final state) is not counted either.
- **Dashboard `GameLens`** in the site stack:
  - Rows: spend per day with the US$ 2 cap line, analyses per day with the daily request cap line, real Bedrock embedding tokens; wait, rejected answers, reuse, throttling; Lambda errors, throttles and durations, queue depth and oldest message; API 4xx, 5xx and p90 latency, Aurora capacity; CloudFront requests and 5xx rate, and the 5 alarms.
  - 34 metrics + 5 alarms, under the free tier's 50 per dashboard (1 of 3 free dashboards). Viewing it in the console is free; sharing it or reading metrics by API is not.
  - Site stack because it creates the HTTP API and the distribution (generated ids). The pipeline's functions, queues and alarms are named in `PipelineSettings`, so no cross-stack export is needed (an export would lock the API and distribution against replacement). Tests check the names, the 50-metric limit and no dimensions.
  - CloudFront and Bedrock metrics are read in us-east-1.
  - Daily points are 24 h buckets and only approximate UTC days; the `spend` table stays the authority for the caps.
  - "Completed" and "failed" include the owner's CLI jobs (the functions move them); "requested" and "refused" count only the site.
- **First reconciliation (Hades II, 2026-12-24):** Bedrock counted 242,383 real input tokens against 267,408 estimated by D-048 (10% over, the safe side). The dashboard now shows both.
- **No new alarms** (5 of 10): the spend cap and failures already fire `pipeline-errors`.
- **Fixed before the PR (`reviewer`):** the first version wrote the EMF line with `WriteLine`, which the Lambda runtime prefixes, so no metric would have been extracted while every test passed (they use a `StringWriter`). My pre-build check had looked at the logger's lines, which use `Write`. A test now uses a writer that prefixes `WriteLine` like the runtime.
- **Rejected:**
  - `PutMetricData` (a network call per value, an IAM grant, latency);
  - Powertools Metrics (adds a `Service` dimension by default and a dependency);
  - one metric filter per log message (couples metrics to log wording);
  - a dimension per game or outcome (one billed metric per value);
  - Lambda run time as "analysis seconds" (already the free `Duration`);
  - the dashboard in the pipeline stack (needs two exports from the site stack).

### D-050: A grouping with a repeated or missing theme is repaired, not rejected
- **Seen live (Path of Exile 2, 2026-12-24):** the grouping answer for one polarity listed theme 4 in two groups. The validator rejected it as a structural error, the writer asked again, and at temperature 0 DeepSeek repeated the same answer 3 times. The whole analysis failed after US$ 0.063 of paid calls (embeddings and theme names stayed cached). This was the remaining risk of D-047. The new metrics showed it at once: `AnswersRejected` 3, `JobsFailed` 1.
- **Decision (owner):** structural errors are repaired deterministically, with no retry:
  - empty groups are dropped;
  - a theme listed more than once stays in the first specific group that lists it, so a theme the model also called specific is never hidden as generic;
  - a theme left out becomes a specific group of its own;
  - an index that does not exist means the answer misread the numbering (1-based, say), so none of its groups is trusted and every theme stands alone, unmerged. The same happens with an answer with no groups. Naming already dropped generic clusters, so this only loses merges, and every theme is logged as missing;
  - a group left with one member is published with that member's own text (which passed the theme rules); a group that still merges two or more keeps its text, and `Settle` checks it (D-047).
- **Why it is safe:** grouping only merges similar names. The worst a repair does is leave two similar themes unmerged, or keep a merged title that also described the theme moved away. Each repair is logged as a warning.
- **Cache:** the answer is cached as the model gave it, and the repair runs again on every read (it is deterministic). No prompt change, so cached groupings stay valid.
- **Saves:** the 2 retries that could only repeat the same answer.
- **Fixed before the PR (`reviewer`):** the first version kept a repeated theme wherever it first appeared, so a theme listed in a generic group and then in a specific one would have been hidden; and it dropped unknown indexes but trusted the rest of a misnumbered answer, merging the wrong pair.
- **Rejected:** retrying with the error in the prompt (more calls, may fail again, invalidates the cache); keeping a repeated theme in its largest group (needs a rule for ties and gains little).


### D-051: The daily request cap goes from 10 to 15
- **Why (owner, 2026-12-24):** testing the fixes of D-047 and D-050 used up the 10 analyses of the day. Failed analyses count too: Dota 2 (twice, D-044), Bloodstained (D-047) and Path of Exile 2 (D-050) failed on our own errors and still took a slot each.
- **Cost bound:** 15 analyses at the measured US$ 0.06 to 0.08 each (Hades II US$ 0.0797, LEARNING "Interview check (stage 7a)"; D-040 estimated 0.05 to 0.10) cost US$ 0.90 to 1.20 a day, and even 15 × US$ 0.10 = US$ 1.50 stays under the US$ 2 daily spend cap, which remains the guard against anomalies. The monthly caps stay at 150 analyses and US$ 15: at 15 a day the 150-analysis cap binds after 10 full days (US$ 9 to 12), before the spend cap, unless the average goes above US$ 0.10.
- **What changed:** `Requests:DailyLimit` in appsettings.json, and the cap line on the dashboard. No migration: the cap is a parameter of `request_analysis`.
- **Open question, not decided:** whether a failure caused by our own code should give the slot back.

### D-052: The AI evaluation runs in CI on frozen samples, gated by a calibrated kappa
- **What:** the workflow `ai-eval.yml` runs the analysis and the judge of D-035 on two frozen samples (Sekiro, Dota 2), and on demand. It runs when a pull request changes the analysis code, its records in `GameLens.Core/Analysis`, the DeepSeek clients, the Cohere client, `eval/`, package versions or the SDK. It fails when Cohen's kappa of a polarity drops under its minimum in `eval/thresholds.json`, or when a polarity publishes only 1 theme. No theme at all stops the analysis with an error, so that case ends as inconclusive.
- **Fixture:** `sample.json` (the review sample already drawn, the embedding model key, the source) and `embeddings.jsonl` (the cache format), made locally with `--make-fixture` and kept in `s3://<data bucket>/eval/{appId}/`. Each file is pinned by SHA-256 in `eval/thresholds.json`, so a fixture replaced in the bucket stops the run instead of shifting the numbers.
  - The sample is stored, not re-drawn, so a change to the sampler cannot change the input.
  - Embeddings come from the fixture: CI never calls Bedrock and has no Bedrock permission. A missing vector or another embedding model is a configuration error.
  - Each job names its game (`--app`) and refuses a fixture of another game, so a folder uploaded to the wrong place cannot pass for the right game.
  - The fixture is written under `data/` (ignored); `.gitignore` also ignores everything in `eval/` but `thresholds.json`.
  - **Retention, amending D-038 and the lifecycle comment in `PipelineStack`:** `eval/` has no expiry rule. The fixture holds review text (about 4,000 reviews per game) and is kept until replaced on purpose. It never goes into the public repository, a log or an artifact. The bucket has `RemovalPolicy.DESTROY`: destroying the pipeline stack loses the fixtures, and new ones would need a new calibration.
- **Cold runs:** every AI answer (naming, grouping, labels, judge) is asked again; the work directory may hold only the fixture's vectors. A cached answer would measure the past.
- **Who can run it:** the job runs in the GitHub environment `eval`, with the owner as required reviewer, so each paid run waits for approval. Approving means having read the diff: the pull request's code runs with the DeepSeek key. The code is built before any AWS credential is in the job. If the environment did not exist, GitHub would create it on first use with no protection rule, so it is created by hand first (README). The environment holds the DeepSeek key (`DEEPSEEK_API_KEY_CI`, a separate key that can be revoked alone) and the variables `DATA_BUCKET` and `EVAL_ROLE_ARN`. The AWS role `gamelens-eval-ci` trusts only that environment of this repository (immutable ids, like D-037) and may only `s3:GetObject` on `eval/*`: no listing, 1-hour sessions. Forks and drafts are skipped; `pull_request_target` is never used.
- **Exit codes:** 0 pass, 1 kappa under the minimum (or too few themes), 2 configuration or fixture error (also an empty DeepSeek key), 3 inconclusive (any failure during the run: DeepSeek down, an answer rejected, the spend cap hit). All but 0 are red: an unmeasured run is not a pass. Every exit writes a summary.
- **Thresholds:** kappa only; agreement is shown but not enforced, because one dominant label inflates it (D-035). With about 60 reviews per polarity, kappa moves by about ±0.1 between identical runs, so each game gets its own minimum after 3 cold calibration runs (lowest observed minus a margin), recorded in `calibration`. Until then a polarity only reports.
- **Spend:** about US$ 0.10 to 0.30 per game per run. The run stops past US$ 0.50 measured spend per game, checked after each analysis phase, before the judge and after it. The judge has its own call cap but no spend check between calls, so an overrun there is caught at the end and the run counts as inconclusive. The run refuses to start if the worst-case estimate (analysis plus judge, every call retried: about US$ 1.50 with today's options) is over US$ 1.60. This spend is outside the `spend` ledger of D-048 (no database in CI); the separate key's balance on the DeepSeek console is its record.
- **Public logs:** with `Analyzer:LogReviewExcerpts` off, a rejected merged text is reported without the copied words. The summary and the artifact are numbers, theme titles and the judge's missed topics (`EvalReport`), kept 30 days.
- **Limit, stated in every summary:** the judge uses the same labelling prompt as the classifier, so this checks consistency, not validity. A change to that shared prompt can move both together unnoticed.
- **The local settings are the production settings:** a test keeps the `Analyzer` and `DeepSeek` sections of the Analyzer and Functions appsettings equal (apart from the embedding pace), or CI would test a configuration nobody runs.
- **Fixed before the PR (`reviewer`):**
  - the matrix game was never compared with the fixture's game;
  - nothing kept a fixture out of the repository;
  - `--make-fixture` ignored `--dry-run` and the embedding token cap;
  - the US$ 1.00 estimate limit counted the analysis but not the judge;
  - a judge error message quoted the missed topic's title, which may copy a review;
  - failures other than the expected ones crashed with no summary;
  - an empty key read as inconclusive;
  - the run logic was in the console app with no tests. It is now `EvalRunner` in `GameLens.Analysis`, tested with fakes for each exit code.
- **Rejected:** replaying recorded answers (tests the code, not the model); one fixed threshold for every game (Dota 2's broad complaints and Sekiro's focused ones differ); writing reports to `docs/eval` from CI (needs write permission); a required check (a DeepSeek outage would block every merge).

### D-053: A grouping never ends with fewer candidates than published themes
- **Seen in the first CI evaluation (Sekiro praise, 2026-12-24):** naming found 10 specific clusters, all about combat and difficulty ("Satisfying parry-based combat", "Praise for difficulty and mastery", "Steep combat learning curve", ...). Grouping merged all 10 into "Rewarding parry-based combat mastery", so one praise theme was published and the gate of D-052 failed (at least 2 themes).
- **Decision (owner):** a deterministic floor, `ThemeGroupingValidator.Spread`, after `Repair` and before `Settle`:
  - it acts only when the groups the grouping kept as specific hold at least `ThemesPerPolarity` (3) themes; generic groups are never touched, so a big merged group marked generic is not brought back;
  - while there are fewer than 3 specific groups, the member with most reviews of the merged specific group with most reviews becomes a group of its own (ties: lowest index);
  - a group that loses a member takes the text of its largest remaining member, not the merged text. Otherwise "Rewarding parry-based combat mastery" would sit next to "Satisfying parry-based combat", take every combat review at classification, and the theme moved out would fall under the 10-in-300 minimum: back to one theme;
  - a move that would offer a title already offered (same words, case ignored) is skipped for the next largest member; a group with no such member stays as it is, and the grouping can then end with fewer groups;
  - "largest member" breaks ties by lowest index, in `Spread` and in `Settle` alike;
  - each move is logged as a warning, with indices only. The answer is cached as given and the floor runs again on every read, like D-050. No extra grouping call. When a game whose answers are cached is analysed again and the floor now acts, the candidate titles change, so that polarity's classifier calls are new (and paid), within the existing caps.
- **It guarantees candidates, not published themes:** classification still drops a candidate chosen by fewer than 10 of 300 reviews. If 2 of 3 survive, the evaluation passes, and that is the honest result. Thresholds unchanged.
- **Applies to every game in production:** where the model was right that players make only 2 points, the third candidate may be a near-duplicate; the classifier decides whether it is published. Published analyses stay as they are until the game is analysed again.
- **Fixed before the PR (`reviewer`):** two clusters with the same title could have been split apart and both published; the rule "split the group with most reviews" and the member tie-break had no test that would fail without them.
- **Calibration of D-052 waits for this change,** so the kappa minimums measure the new behaviour.
- **Rejected (architect):**
  - a prompt rule "return at least 3 groups" in the same change: it cannot be unit-tested, would push the model to split real duplicates in every game, and two changes at once would hide which one fixed it. It can be a separate change, measured alone by the evaluation;
  - splitting the merged group back into singletons: undoes correct merges and splits the classifier's votes among near-duplicates;
  - a minimum of 5 (`CandidatesPerPolarity`): would override the grouping in most games;
  - splitting by embedding centroids: separates by meaning, but candidates carry no centroid today;
  - lowering the gate to 1 theme: hides the problem.

### D-054: Kappa minimums of the CI evaluation, from 3 calibration runs
- **Runs (2026-12-24, code of D-053, cold, same fixtures):** run 1 on the D-053 pull request, runs 2 and 3 dispatched on main. US$ 0.08 to 0.10 per game per run.

  | Game | Negative kappa | Positive kappa | Minimum (negative / positive) |
  |---|---|---|---|
  | Sekiro | 0.70, 0.73, 0.57 | 0.62, 0.62, 0.74 | 0.45 / 0.50 |
  | Dota 2 | 0.85, 0.88, 0.85 | 0.81, 0.93, 0.80 | 0.75 / 0.70, then 0.60 (below) |

- **Rule:** the lowest kappa seen minus 0.10, rounded down to 0.05. The margin of 0.10 is the noise D-052 expected from about 60 reviews per polarity. Sekiro's negative kappa moved by 0.16 between identical runs, more than that, so a single red run near the minimum is a reason to run it again before reading it as a regression.
- **A fourth run on the same code (the evaluation of this pull request, the first one gated)** gave Sekiro 0.67 / 0.64 and Dota 2 0.83 / 0.71: Dota 2's positive kappa passed its 0.70 minimum by 0.01, below all 3 calibration runs. Same code, so it is noise: the positive range of Dota 2 is 0.71 to 0.93, wider than 3 runs showed. The same rule applied to 4 runs sets that minimum to 0.60 (owner); the other three are unchanged. Three runs can understate the noise; each later run on unchanged code is added to `calibration`.
- **What a red run means now:** a drop to these levels is beyond what identical runs produced, so it points at the change under review. It still measures consistency, not validity (D-052).
- **Recalibrate** when a fixture is rebuilt, the models change, or a change is meant to move the numbers (a new prompt): three runs on the new code, then a pull request with new minimums.
