# ADR-0001: Tech stack — .NET 10 backend, React frontend

- **Status:** Accepted
- **Date:** 2026-10-05

## Context

MCC has four kinds of code: a pipeline runner and CLI that drive agent runtimes, a GitHub integration, a dashboard API with a relational database, and a web UI with a drag-and-drop editor and charts. The first draft of PROJECT_CONTEXT.md proposed TypeScript for everything (pnpm monorepo, Zod, Next.js). That was a placeholder. The developer works mainly in React and .NET and is not familiar with JavaScript monorepo tooling, and the project timeline (about 10 weeks to final delivery) leaves little room to learn a new toolchain.

## Decision

- **.NET 10 (C#)** for the runner, CLI, adapters, GitHub integration, outcome tracker and API, in one solution (`MCC.slnx`).
- **`Mcc.Core`** is the single source of truth for schemas (C# records). Tool output schemas stay as JSON Schema files, validated with JsonSchema.Net.
- **React + TypeScript (Vite)** for the dashboard UI, with React Flow and Recharts. TypeScript types are generated from the API's OpenAPI spec rather than written by hand.
- **xUnit v3** on Microsoft Testing Platform for tests. **Central package management** (`Directory.Packages.props`) pins every NuGet version in one place. Shared build settings live in `Directory.Build.props`.
- The CLI is packaged as a **.NET tool** (`mcc`) so the GitHub Action and developers install it the same way.
- **ASP.NET Core + EF Core** for the API (PostgreSQL in production, SQLite for local development), starting in week 8.

## Consequences

- Schemas exist in two forms: C# records and JSON Schema (for tool outputs and for the UI via OpenAPI). C# is authoritative; the others are generated or validated against it.
- Running agents means starting external processes (e.g. `claude -p`) from C#. That is straightforward with `System.Diagnostics.Process`, and doesn't depend on any one vendor's SDK language.
- Running the CLI in GitHub Actions needs the .NET SDK on the runner (`actions/setup-dotnet`), which adds a few seconds per run.
- The benchmark's history mining may still use Python (PyDriller) if it saves significant time. That is decided separately and stays isolated in `benchmark/`.
- Treating warnings as errors keeps the codebase clean but means new analyzer warnings will break the build until fixed.
