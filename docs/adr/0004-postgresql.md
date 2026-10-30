# ADR-0004: PostgreSQL for the dashboard database

- **Status:** Accepted
- **Date:** 2026-10-22

## Context

The dashboard API stores runs, findings, tool versions, and later outcome signals, labels, benchmark results, and experiments. Analytics queries group and filter across these. SQLite was considered for zero-setup local development, with PostgreSQL later; the developer chose PostgreSQL from the start. Docker Desktop is available on the development machine.

## Decision

- **PostgreSQL** in every environment, accessed through **EF Core** with the Npgsql provider and snake_case table/column names.
- Local development runs it with `docker compose up -d` (`docker-compose.yml` at the repo root). Credentials there are for local development only.
- Schema changes go through EF Core migrations, committed under `src/Mcc.Api`.
- Database tests use **Testcontainers** to start a throwaway PostgreSQL container per test run.

## Consequences

- One database engine everywhere: no SQLite/PostgreSQL behavior differences, and PostgreSQL features (JSON columns, arrays, `NULLS NOT DISTINCT`) are available.
- Docker must be running for database tests and for local API development. Non-database tests don't need it.
- Hosting the dashboard later needs a managed PostgreSQL or a container, not a migration from another engine.
