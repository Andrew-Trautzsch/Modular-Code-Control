# Modular Code Control

A modular system for running AI agent tools anywhere in the development workflow, then measuring and improving those tools over time. See [PROJECT_CONTEXT.md](PROJECT_CONTEXT.md) for the full design and [docs/adr/](docs/adr/) for recorded decisions.

## Requirements

- .NET 10 SDK
- Git
- [Claude Code](https://code.claude.com/docs/en/setup), logged in, for instances that use the `claude-code` adapter

## Build and test

```sh
dotnet build MCC.slnx
dotnet test --solution MCC.slnx
```

One test calls the real Claude Code and uses your logged-in account. It is skipped by default; run it explicitly with:

```sh
dotnet test --project tests/Mcc.Adapters.Tests -- --explicit only
```

## Using `mcc`

Run it from source:

```sh
dotnet run --project src/Mcc.Cli -- <command>
```

Or install it as a command (re-run both lines after changes):

```sh
dotnet pack src/Mcc.Cli -o artifacts
dotnet tool update --global Mcc.Cli --add-source ./artifacts
```

### Commands

| Command | What it does |
|---|---|
| `mcc run <instance> [--diff <ref>]` | Runs an instance on the current change and prints findings. `--diff HEAD` (default) reviews uncommitted changes; `--diff main` reviews everything since the branch point. `--json` prints machine-readable output. |
| `mcc validate` | Checks every tool, and every instance in `.mcc/instances/` (that its tools exist at the pinned versions and its adapter is available). |
| `mcc tools list` | Lists tools with version, type, and content hash. |

### Where `mcc` looks

| What | Order |
|---|---|
| Tools | `--tools <dir>`, `$MCC_TOOLS`, `<repo>/.mcc/tools`, `<repo>/tools` |
| Instances | a path to a `.yaml` file, or a name looked up in `<repo>/.mcc/instances/` then `~/.mcc/instances/` |
| Telemetry | `--telemetry <dir>`, `$MCC_TELEMETRY_DIR`, `~/.mcc/telemetry` (writes `events.jsonl`) |
| Mock responses | `--mock-responses <dir>`, `$MCC_MOCK_RESPONSES` (`<tool-id>.json` files, for instances with `adapter: mock`) |

### Exit codes

| Code | Meaning |
|---|---|
| 0 | Every tool ran and returned valid output |
| 1 | The run couldn't happen (config, tools, git), or `validate` found problems |
| 2 | The run finished but a tool errored, timed out, or returned invalid output |
| 3 | A gate tool returned `fail` |
| 130 | Cancelled with Ctrl+C |

## Layout

| Path | Contents |
|---|---|
| `src/Mcc.Core` | Shared schemas and types |
| `src/Mcc.Runner` | Pipeline engine |
| `src/Mcc.Adapters` | Agent runtime adapters (Claude Code, mock) |
| `src/Mcc.Cli` | The `mcc` command-line client |
| `tests/` | xUnit test projects |
| `docs/adr/` | Architecture decision records |
