# GameLens

AI-powered summary of what players praise and complain about in Steam reviews. .NET, Angular and AWS.

> Work in progress. Stage 0 of 7: repository, solution, tests, CI and AI-assisted workflow.
> See [PROJECT.md](PROJECT.md) for the goal, architecture and stages.

## Build and test

Requires the .NET 10 SDK.

```bash
dotnet build
dotnet test
```

## How this project is built

Every change goes through a branch and a Pull Request: CI (build, format check, tests) plus an automated Claude Code review through the Claude GitHub App.
Design and review subagents live in [`.claude/agents/`](.claude/agents/). Decisions, including AI mistakes and how they were fixed, are in [`docs/DECISIONS.md`](docs/DECISIONS.md).

Public Steam data. Not affiliated with Valve.
