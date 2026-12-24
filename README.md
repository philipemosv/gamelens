# GameLens

AI-powered summary of what players praise and complain about in Steam reviews. .NET, Angular and AWS.

> Work in progress. Stage 5 of 7: reports are online at **https://d3bhob97dpzqz6.cloudfront.net**; any game can be analysed on demand through SQS and Lambda (owner-triggered until the API of stage 6).
> See [PROJECT.md](PROJECT.md) for the goal, architecture and stages.

## Build and test

Requires the .NET 10 SDK.

```bash
dotnet build
dotnet test
```

## Collect reviews

```bash
dotnet run --project src/GameLens.Collector -c Release -- --app 814380   # Sekiro
```

Collects every month in parallel (6 at a time, 5 requests/s shared, retries with backoff) into `data/{appId}/`:
`raw/{yyyy-MM}.jsonl` (reviews), `manifest.json` (status per month) and `monthly.json` (chart series).
Interrupt with Ctrl+C and run again to resume. `data/` is not committed.

For the chart only, `--series-only --app all` reads one review per month to get the monthly counts (games with a full collection are skipped).

## Analyse themes (AI)

```bash
dotnet run --project src/GameLens.Analyzer -- --app 814380 --dry-run   # what it would call and cost
dotnet run --project src/GameLens.Analyzer -- --app 814380             # writes data/{appId}/analysis/themes.json
dotnet run --project src/GameLens.Analyzer -- --app 814380 --evaluate  # LLM judge → docs/eval/{appId}.md
```

Samples up to 2,000 reviews per polarity (window grows from 12 months until each side has 500),
embeds them with Cohere Embed v4 on Amazon Bedrock (96 texts per call), clusters them with k-means,
and asks DeepSeek to name the clusters and group names that describe the same complaint or praise.
Shares come from DeepSeek labelling a random sample of 300 reviews per polarity with their main theme or none.
`--evaluate` has a second DeepSeek mode (with thinking) label another sample and writes agreement, Cohen's kappa
and topics no theme covers; no review text is written.
Every paid result is cached under `data/{appId}/analysis/cache/`; a re-run with the same input costs nothing.
`--dry-run` prints the worst-case price first (every call retried); a real first run on Sekiro costs a few cents.
`Embeddings:Provider` = `Titan` switches back to Titan Text Embeddings V2.
Design and limits: [DECISIONS.md](docs/DECISIONS.md) D-023 to D-036.

The same evaluation runs in CI (`.github/workflows/ai-eval.yml`) on frozen samples of Sekiro and Dota 2
whenever a pull request changes the analysis, after the owner approves the run. It fails when kappa drops
under the calibrated minimum in `eval/thresholds.json` (D-052). The samples are built locally with
`--make-fixture` and kept in the private data bucket, never in the repository.

One-time setup, by the owner:

1. In GitHub, Settings → Environments, create `eval` with yourself as required reviewer, before the first run. Otherwise GitHub creates it unprotected.
2. Create a separate DeepSeek key and store it in a real terminal: `gh secret set DEEPSEEK_API_KEY_CI --env eval`.
3. Add the environment variables `DATA_BUCKET` and `EVAL_ROLE_ARN`, from the `DataBucketName` and `EvalRoleArn` outputs of `GameLensPipeline`, after deploying it.
4. Build each fixture into the ignored `data/` folder:
   `dotnet run --project src/GameLens.Analyzer -- --make-fixture --app 814380 --out data/fixtures/814380`
   (add `--dry-run` first to see the embedding cost).
5. Copy the printed SHA-256 values into `eval/thresholds.json`.
6. Upload both files to `s3://<data bucket>/eval/{appId}/`.

Credentials are never in the repo. Configure them yourself, in a real terminal:

- **AWS:** a profile named `gamelens` (`aws configure --profile gamelens`, region `us-east-1`) whose
  only permission is `bedrock:InvokeModel` on the foundation-model ARNs of `cohere.embed-v4:0`
  (and `amazon.titan-embed-text-v2:0` if you use Titan). Override with `AWS_PROFILE`.
  Cohere is sold through AWS Marketplace: the first call must come from an identity that may subscribe
  (the account admin, for example in CloudShell); the restricted user cannot.
- **DeepSeek:** `read -rs K`, paste the key, then
  `dotnet user-secrets set DeepSeek:ApiKey "$K" --project src/GameLens.Analyzer; unset K`
  (or the environment variable `DeepSeek__ApiKey`).

The Publisher adds the themes to the report when `analysis/themes.json` exists; otherwise the report is partial (`analysis: null`).

## Publish and view

```bash
dotnet run --project src/GameLens.Publisher     # data/ → web/public/data (contract v1, see contracts/)
cd web && nvm use && npm ci && npx ng serve     # http://localhost:4200
```

`web/public/data` holds only aggregates and is committed. It is for local development: CI no longer deploys it, and the live `data/` is written by the pipeline (D-042). A rebuilt site bucket starts without reports until they are uploaded once or requested again. See [`web/README.md`](web/README.md).

## Infrastructure (AWS CDK, C#)

`src/GameLens.Infrastructure` describes the site: a private S3 bucket behind CloudFront (Origin Access Control,
security headers, a CloudFront Function for Angular routes) and the role GitHub Actions uses through OIDC.
Pushes to `main` publish `web/` automatically after CI passes (job `deploy`, environment `production`). See D-037.

The owner deploys infrastructure changes with short-lived credentials, never an access key (Node and the AWS CLI required):

```bash
aws login --profile gamelens-admin --region us-east-2
cd src/GameLens.Infrastructure
export AWS_PROFILE=gamelens-admin CDK_DEFAULT_ACCOUNT=$(aws sts get-caller-identity --query Account --output text)   # must end in 0335; the app refuses any other account
npx aws-cdk@2.1152.0 diff     # what would change
npx aws-cdk@2.1152.0 deploy GameLensGitHubOidc GameLensSite
```

Stacks live in us-east-2: the account's organization policy allows only global services in us-east-1.
Teardown steps are in D-037.

GitHub side (done once, by hand): environment `production` with a deployment branch rule allowing only `main`,
and its variables `DEPLOY_ROLE_ARN`, `SITE_BUCKET`, `SITE_DISTRIBUTION_ID` and `SITE_URL` (values from the `GameLensSite` stack outputs; none is secret).
The branch rule matters: the role trusts the environment, not a branch, so without the rule any branch could deploy.

## Pipeline (SQS + Lambda)

Request → queue `gamelens-collect` → Lambda collector (Steam sample, free) → queue `gamelens-analyze` → Lambda analyzer
(Bedrock + DeepSeek) → report on the site. Each queue has a dead-letter queue with an alarm. See D-040 to D-042.

First time only, the owner stores the DeepSeek key in SSM (in a real terminal; it is read without echo):

```bash
scripts/set-deepseek-key.sh
```

Deploy (the functions are published first, then shipped by CDK):

```bash
dotnet publish src/GameLens.Functions -c Release -r linux-arm64 -o artifacts/functions
cd src/GameLens.Infrastructure
npx aws-cdk@2.1152.0 deploy GameLensSite GameLensPipeline   # optional: -c alertEmail=you@example.com
```

Analyse a game as the owner (no caps; goes through the same database rules; `--name` is needed when the game is not in the imported catalog):

```bash
export AWS_PROFILE=gamelens-admin AWS_REGION=us-east-2
dotnet run --project src/GameLens.Request -- --app 504230 --name "Celeste"
dotnet run --project src/GameLens.Request -- --status <request id>
aws logs tail /aws/lambda/gamelens-analyze --follow
```

## Public requests, database and catalog (stage 6)

Visitors search the whole Steam catalog (static shards, with thumbnails) and can ask for an analysis from a game's page;
the page follows the job through `data/status/{appId}.json`. Requests go through `POST /api/analyses`
(CloudFront → API Gateway → Lambda) and the SQL function `request_analysis` on Aurora Serverless v2 (Data API, pauses when idle).
Caps: 15 new analyses per UTC day (D-051) and 150 per month, plus US$ 2 a day and US$ 15 a month of measured spend (D-048). See D-043.

First time only, the owner stores a Steam Web API key (in a real terminal):

```bash
scripts/set-steam-key.sh
```

Deploy order (the database first, then its schema, then what uses it):

```bash
dotnet publish src/GameLens.Functions -c Release -r linux-arm64 -o artifacts/functions
cd src/GameLens.Infrastructure
npx aws-cdk@2.1152.0 deploy GameLensData
cd ../..
AWS_PROFILE=gamelens-admin AWS_REGION=us-east-2 dotnet run --project src/GameLens.Migrate
cd src/GameLens.Infrastructure
npx aws-cdk@2.1152.0 deploy GameLensSite GameLensPipeline
aws lambda invoke --function-name gamelens-import-catalog /dev/null   # first catalog import; then weekly
```

Database integration tests (Docker required):

```bash
GAMELENS_DB_TESTS=1 dotnet test --project tests/GameLens.Database.Tests
```

Teardown steps are in D-043 (deletion protection, final snapshot, secret and parameters).

## How this project is built

Every change goes through a branch and a Pull Request: CI (build, format check, tests) plus an automated Claude Code review through the Claude GitHub App.
Design and review subagents live in [`.claude/agents/`](.claude/agents/). Decisions, including AI mistakes and how they were fixed, are in [`docs/DECISIONS.md`](docs/DECISIONS.md).

Public Steam data. Not affiliated with Valve.
