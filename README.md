# GameLens

AI-powered summary of what players praise and complain about in Steam reviews. .NET, Angular and AWS.

> Work in progress. Stage 3 of 7: collector, AI themes and web screens running locally.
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
```

Samples up to 2,000 reviews per polarity (window grows from 12 months until each side has 500),
embeds them with Amazon Titan Text Embeddings V2 (Bedrock), clusters them with k-means, and asks
DeepSeek to name the clusters and group names that describe the same complaint or praise.
Every paid result is cached under `data/{appId}/analysis/cache/`; a re-run with the same input costs nothing.
Sekiro: about US$ 0.03 for a first run. Design and limits: [DECISIONS.md](docs/DECISIONS.md) D-023 to D-030.

Credentials are never in the repo. Configure them yourself, in a real terminal:

- **AWS:** a profile named `gamelens` (`aws configure --profile gamelens`, region `us-east-1`) whose
  only permission is `bedrock:InvokeModel` on `amazon.titan-embed-text-v2:0`. Override with `AWS_PROFILE`.
- **DeepSeek:** `read -rs K`, paste the key, then
  `dotnet user-secrets set DeepSeek:ApiKey "$K" --project src/GameLens.Analyzer; unset K`
  (or the environment variable `DeepSeek__ApiKey`).

The Publisher adds the themes to the report when `analysis/themes.json` exists; otherwise the report is partial (`analysis: null`).

## Publish and view

```bash
dotnet run --project src/GameLens.Publisher     # data/ → web/public/data (contract v1, see contracts/)
cd web && nvm use && npm ci && npx ng serve     # http://localhost:4200
```

`web/public/data` holds only aggregates and is committed. See [`web/README.md`](web/README.md).

## How this project is built

Every change goes through a branch and a Pull Request: CI (build, format check, tests) plus an automated Claude Code review through the Claude GitHub App.
Design and review subagents live in [`.claude/agents/`](.claude/agents/). Decisions, including AI mistakes and how they were fixed, are in [`docs/DECISIONS.md`](docs/DECISIONS.md).

Public Steam data. Not affiliated with Valve.
