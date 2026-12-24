# GameLens: what players complain about and praise

- Repository: `gamelens`. Display name: GameLens.
- Repository description: `AI-powered summary of what players praise and complain about in Steam reviews. .NET, Angular and AWS.`

This file is the project's starting point. Read it in full before proposing anything.
It is the English version of the original Portuguese brief (first commit), updated with the corrections reviewed in stage 0 (see `docs/DECISIONS.md`).

## 1. Goal

A person types a game's name, sees suggestions while typing, and opens a report with the themes players most **complain about** and **praise** in Steam reviews.

It is also a portfolio project for job interviews. It needs an online demo and must show AI, cloud, messaging, concurrency and a database designed with performance in mind.

## 2. Who is developing

- Philipe, senior .NET developer (C#, ASP.NET Core, Angular, EF Core, SQL Server).
- Knows very little about cloud. Has only done a basic deploy on Azure.
- Messaging: has debugged event flows and used RabbitMQ in a personal project.

## 3. How to work with me (applies to every stage)

1. One stage at a time. Do not start the next one until I ask.
2. **Before coding**, explain the stage's new concepts in plain language: what it is, what problem it solves, why we chose it and what the alternative would be. Compare with what I already know (.NET, SQL Server, RabbitMQ).
3. Show the plan and wait for my approval.
4. Small steps. Before each command that creates something on AWS, say what it creates, how much it may cost and how to delete it.
5. **After coding**, ask me 3 to 5 questions the way an interviewer would, and correct my answers.
6. Record what was explained in `docs/LEARNING.md` and decisions in `docs/DECISIONS.md`, including when the AI was wrong and how it was fixed.
7. If unsure about a service, limit or price, check the official documentation. Do not guess.
8. Never put keys or passwords in code or in the chat. I configure credentials myself.

Conversation is in Portuguese; everything written to the repository (code, docs, names, commits) is in English.

## 4. AI-assisted development flow

Issue → architecture → implementation → code review → change record → CI → deploy.

- Short `CLAUDE.md` at the root: standards, build and test commands, and the rules from section 3.
- Versioned subagents in `.claude/agents/`:
  - `architect` (model: opus, read-only: no edit, write or shell tools): evaluates the design before implementation.
  - `reviewer` (model: sonnet, no edit/write tools; has shell to run `git diff` and tests, so read-only is enforced by instructions, not by a hard lock): looks for bugs, security flaws, missing tests and hidden cost.
- All work on a branch with a Pull Request, even as a solo developer.
- Automatic review on every PR with Claude Code GitHub Actions (`/install-github-app`). Costs tokens per PR.
- **Change record:** the PR description, plus an entry in `docs/DECISIONS.md` whenever a decision was made. No separate changelog.
- The product's AI has its own evaluation, automatic: a stronger LLM judges a seeded sample of reviews against the published themes (D-035). The owner chose not to label reviews by hand.

## 5. Screens

One accent color (#2447D8), text #111827 and #4B5563, Space Grotesk for headings and Inter for body text. Since D-046: dark bands (#0B1020) for the search page and the top of each game page, light (#F3F5FB) content below, white cards. Negative themes use #A8430A.

1. **Search:** dark page, title "What do players think?", one line of explanation and a single text field.
2. **Typing:** suggestions appear below the field, with the game's Steam thumbnail, its name and total reviews, or "No report yet" for any other Steam game (from 3 letters on; games with a report first, then the closest names). A game without a thumbnail shows its initials.
3. **Report:** for a game without a report, a card with its thumbnail and name (from the catalog's id index for a direct link, D-046), a button "Analyze this game" and then the progress (waiting, reading reviews, finding themes) until the report appears; limits and errors each have their own card with a title and one action. Otherwise: the game's Steam key art behind a dark header with its name, totals and a card with the percentage of positive reviews and a split bar, two columns ("In positive reviews" on the left and "In negative reviews" on the right, D-045) with three themes each, and a notice when the report is still partial. Below, a **chart of the positive percentage over time**, per month, to see whether the game launched badly and improved.
4. Footer: "Public Steam data. Not affiliated with Valve."

Initial games: Elden Ring, Hollow Knight, Sekiro, Hades, Dead Cells, Lies of P (about 2.7 million reviews in total; start with English reviews only).

**Target scope (decided in stage 3, D-034): any Steam game, on demand.** The six games are the starting set, not the limit. When someone opens a game that has no report, the analysis is queued and runs in a few minutes; the result is stored and refreshed later. Nothing is precomputed for the whole catalogue (most games have too few reviews for themes). Themes need only a recent sample of reviews, so on-demand collection stops when the sample is reached; the full history is needed only for the monthly chart, which has a light mode (one review per month). Because a visitor can trigger paid work, on-demand analysis needs daily spend and abuse caps.

## 6. Steam API (verified with live calls on 2026-12-22)

`GET https://api.steampowered.com/IUserReviewsService/GetAppReviews/v1/?input_json=...` (URL-encode the whole JSON: cursors contain `+ / =`).

- Parameters: `appid`, `languages` (list; empty = English), `purchase_type` (1 = all), `filter` (0 helpful, 1 recent, 2 updated), `review_type` (0 all, 1 positive, 2 negative), `num_per_page` (max 100), `cursor` (`*` for the first page), `date_range_start` and `date_range_end` (both together; Unix seconds; **end is inclusive**), `filter_offtopic_activity` (1 or omitted = exclude flagged review-bomb periods; 0 = include them).
- Response is wrapped in `{"response": {...}}`: `query_summary` (first page only; counts for the whole queried range), `reviews` (**omitted entirely** for an empty range), `cursor`, `total_matching`.
- The key is optional on this endpoint. HTTP 429 = limit reached. The exact limit was not found. Stage 1 ran 1,179 calls at 5 requests/s without a single 429.
- Measured: 4,000 recent Sekiro reviews in 22 s in sequence. Partitioned by month (6 partitions in parallel), 3,740 in 4.1 s, no duplicates. Full Sekiro (English, 103,883 reviews) in 3 min 56 s at 5 requests/s.
- Steam's `query_summary` count can be off by one from what paging returns (June 2019: 1,566 vs 1,565).
- Quality: 43% of reviews have fewer than 30 characters; 28% have 100 or more. Filter before spending on AI.
- Terms: https://steamcommunity.com/dev/apiterms (100,000 calls per day). No clause about storing review text locally; **displaying excerpts publicly must be checked before stage 4**.
- Chart over time: the first page of each month's collection returns positive and negative counts for that month in `query_summary`, so the series costs **no extra calls**. The undocumented `appreviewhistogram` was dropped: its counts match neither the English nor the all-language totals (Sekiro, April 2019: 5,262 vs 2,553 / 7,269).
- Stored per review: id, created and updated dates, language, voted up, hours played at review, helpful votes, primarily Steam Deck, text. **Never the author's Steam id** or anything else that identifies the person.
- Early access counts: Hades and Dead Cells have thousands of reviews before their official release, so each game has a `reviewsSince` date.
- Game list: `IStoreService/GetAppList` requires a free key. For the six initial games, a static `games.json` is enough.

## 7. Target architecture on AWS (stages 4-6 built)

```
Browser → CloudFront + S3 (site and finished reports)                                   [stage 4, built]
        → static catalog shards + status files on the site bucket (search, progress)      [stage 6, built]
        → API Gateway + Lambda (requests an analysis: caps, one job per game)             [stage 6, built]
             → SQS gamelens-collect + dead-letter queue → collector Lambda (max. 2)      [stage 5, built]
                  → Steam API: monthly counts + a sample stratified by month → S3 snapshot
             → SQS gamelens-analyze + dead-letter queue → analyzer Lambda (max. 2)      [stage 5, built]
                  → embeddings (Bedrock, Cohere Embed v4) + themes (DeepSeek) → report on the site bucket
             → Aurora Serverless v2 (PostgreSQL + pgvector, Data API, pauses): catalog, jobs, caps, embeddings [stage 6, built]
```

The original per-month planner and "last chunk completed" step were dropped in stage 5: a sample of one game fits in one Lambda (D-040).

Decisions to keep cost down: Lambdas outside a VPC (no NAT Gateway), database through the RDS Data API, database pauses when idle (scales to 0 ACU; resuming takes up to ~15 s, so callers need retry logic), no Redis. Infrastructure in CDK with C#. CloudWatch for logs and metrics.

Open design points (to be settled with the `architect` before the relevant stage):

- **"Last chunk completed":** no longer needed; collection is one message per game (D-040).
- **Concurrency limit:** SQS event source maximum concurrency (2 per function), not reserved concurrency (D-040).
- **Cost estimate:** the original guess was US$ 5 to 7 per month with few visits. It is **not yet sourced**. Build a per-service estimate from official prices before stage 3. Embedding ~2.7 million reviews is the biggest risk; filtering and sampling are mandatory.
- **Theme writer:** DeepSeek API (`deepseek-flash`) behind `IThemeWriter`, decided in stage 3 (D-023). The model id each response reports is recorded. A Bedrock implementation stays an option.
- **AWS access for humans:** the owner deploys with `aws login` (short-lived console credentials); CI uses GitHub OIDC; the stage 3 IAM user is only for Bedrock (D-028, D-037).
- **Regions:** the AWS-managed organization allows only global services in us-east-1, so stacks and Lambdas live in the home Region **us-east-2**; Bedrock stays in us-east-1 (D-037).

Stack: .NET 10 (Lambda managed runtime `dotnet10`, available since 2026-01-08), Angular, xUnit v3, GitHub Actions with AWS access through OIDC (no long-lived keys; from stage 4 on).

## 8. Stages

Each stage ends with something that can be demonstrated.

| # | Deliverable | What I will learn |
|---|---|---|
| 0 | Repository, .NET solution, tests, CI, `CLAUDE.md` and subagents | AI-assisted flow |
| 1 | Collector running on my machine for 1 game, in parallel by month, saving JSON, plus the monthly series for the chart | Concurrency, cursor pagination, rate limits, retry with backoff |
| 2 | Angular screens reading local JSON files, with the chart over time | Separating ready-made data from processing |
| 3 | AWS account with MFA and a budget alert. Filter, embeddings and themes for 1 game, running locally: embeddings on Bedrock, themes from an LLM API (DeepSeek) | Permissions (IAM), embeddings, clustering, LLM, evaluation |
| 4 | Site and report published (**first online demo**) | S3, CloudFront, CDK |
| 5 | Collection and analysis through queues and Lambdas, triggered on demand for any game (sample-only collection) | SQS, dead-letter queue, idempotency, retries, maximum concurrency |
| 6 | Public requests from the site: API, Aurora and pgvector, search over the Steam catalog, "analysis in progress" state, daily and monthly caps (brought forward from stage 7, D-043) | API Gateway, serverless database, indexes |
| 7 | Daily spend cap, metrics dashboard, AI evaluation in CI, README with the diagram | Observability, cost |

## 9. Future phase (after stage 7, do not start earlier)

0. **Fixed theme taxonomy (prerequisite for items 1, 3 and 4).** Today themes are rediscovered by clustering on every run, so ids are not stable and `share` means "main topic of" (D-025). Two phases instead: (a) **discover** themes with the current clustering, reviewed by a human into a fixed list of categories per game (or per genre); (b) **classify** every review into that list, several categories allowed, with a cheap model. Gives stable ids over time and a real "mentions" share. Requested by the owner in stage 3; fits the AI evaluation of stage 7 or the start of this phase.
1. **Before and after an update:** which themes rose or fell, marking the dates on the chart.
2. **Ask the reviews:** "does it run well on Steam Deck?", with real excerpts as evidence (vector search). Check the Steam terms on displaying review text first.
3. **Alerts:** follow a game and be notified when a new complaint appears.
4. **Compare games** theme by theme.
