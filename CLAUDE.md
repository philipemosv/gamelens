# GameLens

AI-powered summary of what players praise and complain about in Steam reviews.
Full brief, architecture and stages: [PROJECT.md](PROJECT.md). Read it before proposing anything.

## Commands

```bash
dotnet build                          # warnings are errors
dotnet test                           # xUnit v3 on Microsoft.Testing.Platform
dotnet format --verify-no-changes     # CI fails on formatting drift
```

## Layout

- `src/` production code, `tests/` one test project per production project.
- `.claude/agents/` versioned subagents: `architect`, `reviewer`.
- `docs/LEARNING.md` concepts explained; `docs/DECISIONS.md` decisions, including AI mistakes and fixes.

## Code standards

- English only: code, comments, docs, commits, branch names.
- C#: nullable on, no warnings, async all the way, `CancellationToken` on every I/O call.
- Steam, Bedrock and other external services sit behind interfaces; unit tests never touch the network.
- One test per business rule. Test names: `Method_Scenario[_Expected]`.
- Package versions only in `Directory.Packages.props`.

## Workflow

Issue → architecture → implementation → code review → change record → CI → deploy.

- Every change on a branch (`stage-N/short-name`) with a Pull Request. Never commit to `main`.
- Before implementing a design change, run the `architect` subagent.
- Before opening a PR, run the `reviewer` subagent.
- Change record: PR description, plus an entry in `docs/DECISIONS.md` when a decision was made.

## Rules for working with Philipe (all stages)

1. One stage at a time. Do not start the next one until asked.
2. Before coding, explain new concepts in plain Portuguese: what, which problem it solves, why chosen, the alternative. Compare with .NET, SQL Server, RabbitMQ.
3. Show the plan and wait for approval.
4. Small steps. Before any command that creates something on AWS, say what it creates, what it may cost, and how to delete it.
5. After coding, ask 3 to 5 interview-style questions and correct the answers.
6. Record explanations in `docs/LEARNING.md` and decisions in `docs/DECISIONS.md`.
7. Not sure about a service, limit or price? Check the official docs. Do not guess.
8. Never put keys or passwords in code or chat. Philipe configures all credentials.

Conversation with Philipe is in Portuguese; everything written to the repo is in English.
