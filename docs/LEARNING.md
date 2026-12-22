# Learning log

Concepts explained while building GameLens, stage by stage, compared with what I already knew (.NET, SQL Server, RabbitMQ).

## Stage 0: repository, CI and AI-assisted workflow

### .NET solution layout
- **`.slnx`**: the new XML solution format, default in .NET 10. Same role as `.sln`, but readable and merge-friendly.
- **`global.json`**: pins the SDK version (here 10.0.1xx, rolling forward to the latest feature band) so my machine and CI build with the same SDK. It also opts `dotnet test` into Microsoft.Testing.Platform.
- **`Directory.Build.props`**: MSBuild settings shared by every project (target framework, nullable, warnings as errors). Avoids repeating them in each `.csproj`.
- **`Directory.Packages.props`** (Central Package Management): package versions live in one file; projects reference packages without versions. Prevents two projects using different versions of the same library.

### Microsoft.Testing.Platform (MTP) and xUnit v3
- The .NET 10 SDK no longer runs xUnit v3 through the old VSTest pipeline; `dotnet test` must opt in to MTP (done in `global.json`). With MTP, each test project is an executable (`OutputType=Exe`) and the `Microsoft.NET.Test.Sdk` / `xunit.runner.visualstudio` packages are no longer needed.
- xUnit v3 is the current major version of xUnit; `dotnet new xunit` still generates v2.

### Continuous Integration (CI)
- **What:** on every push and Pull Request, a GitHub-hosted machine restores, checks formatting, builds and runs the tests. A red result blocks confidence in the PR.
- **Problem it solves:** "works on my machine". The build is reproduced from a clean checkout every time.
- **Compared with what I know:** like an Azure DevOps build pipeline. Here it is a YAML file in `.github/workflows/`.
- **Details worth knowing:** `permissions: contents: read` (least privilege for the workflow token), `concurrency` cancels outdated runs, `timeout-minutes` caps a stuck job.
- **Alternative:** Azure Pipelines. GitHub Actions was chosen because it lives next to the code and is free for public repositories.

### Branch + Pull Request as a solo developer
- Every change goes through a PR so CI and reviews run before `main` changes. The PR history doubles as evidence of how I work.

### CLAUDE.md
- A short file Claude Code reads at the start of every session: commands, standards and working rules. Without it, every session starts from zero.

### Subagents
- Specialized assistants defined as Markdown files with YAML front matter in `.claude/agents/`: their own model, instructions and allowed tools. They run in a separate context and return only their conclusion.
- `architect` (Opus): no edit, write or shell tools, so it is truly read-only. Has web access to check official docs.
- `reviewer` (Sonnet): edit/write tools are disallowed, but it has shell access to run `git diff` and tests. Shell could write files, so its read-only behavior relies on instructions. Trade-off accepted so it can run the tests.
- Versioned in git: the AI workflow itself is code that can be reviewed.

### Automated PR review (Claude Code GitHub Actions)
- The Claude GitHub App plus a workflow that reviews every PR. Requires a secret in the repository (configured by me, never in code). Each review consumes tokens.
