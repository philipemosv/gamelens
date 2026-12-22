# GameLens

AI-powered summary of what players praise and complain about in Steam reviews. .NET, Angular and AWS.

> Work in progress. Stage 1 of 7: review collector running locally.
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

## How this project is built

Every change goes through a branch and a Pull Request: CI (build, format check, tests) plus an automated Claude Code review through the Claude GitHub App.
Design and review subagents live in [`.claude/agents/`](.claude/agents/). Decisions, including AI mistakes and how they were fixed, are in [`docs/DECISIONS.md`](docs/DECISIONS.md).

Public Steam data. Not affiliated with Valve.
