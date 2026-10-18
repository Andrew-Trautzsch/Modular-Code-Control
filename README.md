# Modular Code Control

A modular system for running AI agent tools anywhere in the development workflow, then measuring and improving those tools over time. See [PROJECT_CONTEXT.md](PROJECT_CONTEXT.md) for the full design and [docs/adr/](docs/adr/) for recorded decisions.

## Requirements

- .NET 10 SDK

## Build and test

```sh
dotnet build MCC.slnx
dotnet test --solution MCC.slnx
dotnet run --project src/Mcc.Cli
```

One test calls the real Claude Code and uses your logged-in account. It is skipped by default; run it explicitly with:

```sh
dotnet test --project tests/Mcc.Adapters.Tests -- --explicit only
```

## Layout

| Path | Contents |
|---|---|
| `src/Mcc.Core` | Shared schemas and types |
| `src/Mcc.Runner` | Pipeline engine |
| `src/Mcc.Adapters` | Agent runtime adapters |
| `src/Mcc.Cli` | The `mcc` command-line client |
| `tests/` | xUnit test projects |
| `docs/adr/` | Architecture decision records |
