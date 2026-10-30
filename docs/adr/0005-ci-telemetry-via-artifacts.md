# ADR-0005: CI telemetry via workflow artifacts, until the dashboard is hosted

- **Status:** Accepted
- **Date:** 2026-10-22
- **Revisit:** before the pilot (weeks 10–11), when the dashboard hosting decision is made.

## Context

In repo mode, MCC runs in GitHub Actions on GitHub's servers. Its telemetry has to reach the dashboard API, which for now runs only on the developer's machine and isn't reachable from the internet. The options were: save telemetry as a workflow artifact and import it; host the API now; or expose the local API through a tunnel.

## Decision

- The GitHub Action uploads the run's `events.jsonl` as a **workflow artifact**.
- `mcc telemetry import` loads artifact files (or downloaded workflow runs) into the API. Import is idempotent: events already stored are skipped by `event_id`.
- `mcc` itself always writes telemetry locally first and uploads to an API only when one is configured and reachable, so moving to a hosted API later is configuration, not code.

## Consequences

- No hosting cost and nothing exposed to the internet during development.
- CI telemetry reaches the database only after a manual import, so dashboard data from CI lags until someone imports it.
- Hosting the API (with a public endpoint, token auth, and secret redaction already in place) replaces the manual step before the pilot.
