# ADR-0003: Python for benchmark tooling

- **Status:** Accepted
- **Date:** 2026-10-22

## Context

The benchmark needs two data generators. The mutation injector plants known defects (off-by-one, removed null checks, inverted conditions, and so on) into copies of repositories. The SZZ miner finds bug-fixing commits and traces them back to the commits that introduced the bugs. The company's repositories are mainly .NET (C#), React (JavaScript/TypeScript), and Java, so the injector has to parse all three. Everything else in MCC is .NET (ADR-0001).

## Decision

Write both generators in **Python**, under `benchmark/`:

- **PyDriller** for history mining. It includes an SZZ implementation (`get_commits_last_modified_lines`) and commit/diff traversal.
- **tree-sitter** (with the C#, JavaScript/TypeScript, and Java grammars) for mutations, so one implementation handles all three languages and mutated code can be checked to still parse.

The generators share only a file format with the .NET code: benchmark cases written as JSON lines (defined in `benchmark/`, mirrored by a C# type when the evaluation harness needs it).

## Consequences

- A second language and toolchain (Python 3, a virtual environment, `requirements.txt`). It stays isolated in `benchmark/`; the pipeline, CLI, and API don't depend on it.
- Much less work than writing SZZ and multi-language parsing in C#, where the equivalent libraries are weaker (Roslyn covers C# only).
- The case format is the contract, so it needs its own tests on both sides.
