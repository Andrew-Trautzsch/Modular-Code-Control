# ADR-0009: Automatic runs from the dashboard (watches)

- **Status:** Accepted (2026-12-13, the developer chose this option)
- **Builds on:** [ADR-0005](0005-ci-telemetry-via-artifacts.md) (the dashboard runs on the developer's machine), [ADR-0007](0007-accounts-in-the-dashboard.md) (the GitHub sign-in and Claude account on the Settings page), and milestone 5 step 8 (runs started from the dashboard).

## Context

Milestone 6 is "run pipeline X when Y happens in repository Z", pull requests first. The MCC repository stays private (decided 2026-12-06), and GitHub only lets a workflow use an action from a private repository when both repositories have the same owner. So:

- **The developer's own repositories** already work: BlochSphereAR's workflow uses `Andrew-Trautzsch/Modular-Code-Control@main`.
- **Repositories someone else owns**, such as a company organization's, can't use the action.

Three ways around that were considered:

| Option | Trade-offs |
|---|---|
| **A. The dashboard watches repositories.** The API, running on the developer's machine, checks GitHub for pull request activity and runs pipelines itself. | MCC stays private and nothing is added to the watched repositories. Runs only happen while the dashboard is running; comments come from the developer's account. |
| B. The workflow fetches MCC with a token stored in the watched repository. | Runs in GitHub Actions, but anyone who can edit that repository's workflows can read MCC through the token. One-click setup would need a new encryption library to store the secret. |
| C. A copy of MCC in the other organization. | Simple, but the copy has to be kept up to date. |

## Decision

**Option A, with the Action kept as it is for the developer's own repositories.**

**A watch** is a pipeline plus a repository (`owner/name`). It's stored in the database (`watches`), created and changed through `/api/watches`, and shown in the dashboard.

**How activity is found: polling, not webhooks.**
- GitHub can't reach a dashboard on localhost, and polling needs no setup in the watched repository.
- Every `Watches:IntervalSeconds` (60 by default, at least 15), `PullRequestWatcher` lists each enabled watch's open pull requests with the GitHub sign-in (the user-secrets token is the fallback).
- The request is conditional (`If-None-Match` with the last ETag). An unchanged list costs a 304, which doesn't count against GitHub's rate limit.

**What counts as an event.** The new list is compared with the pull requests seen before, and the events are named like GitHub's, so a pipeline's `triggers.repo.pull_request` applies as written:

| Event | When |
|---|---|
| `opened` | A pull request it hasn't seen before. |
| `synchronize` | The head commit changed (a new push). |
| `reopened` | A pull request it saw close is open again. |
| `ready_for_review` | A draft is no longer a draft. |

- **A pipeline without triggers** runs on all four.
- **Drafts never run.** Events on drafts are recorded as `draft`, and the pull request runs when it's marked ready, the same rule as the Action's example workflow.
- **Events the pipeline doesn't trigger on** are recorded as `not_triggered`.

**What's already open doesn't run.**
- A watch's first check only notes the pull requests that are already open. So does the first check after a paused watch is resumed.
- So turning a watch on never starts a burst of runs.

**Every event is recorded** (`watch_events`) with what was done about it, and later with the run it started. The dashboard shows that history.

**Posting is a choice per watch, off by default.**
- **Off:** runs are local mode, and results appear only in the dashboard.
- **On:** runs are repo mode and post the pipeline's approved outputs (comments, commit statuses) on the pull request with the GitHub sign-in, so they appear as the developer.
- The pipeline must allow the mode: `repo` in its `modes` to post, `local` otherwise.

**Pipelines that need a task can't be watched.** An automatic run has no one to write a task.

## Consequences

- MCC stays private and works for any repository the GitHub sign-in can read, without adding anything to that repository.
- Runs only happen while the dashboard's API is running. Activity while it's stopped is seen at the next check, as one event per pull request (only the latest push).
- Posted comments come from the developer's GitHub account, not a bot. That's why posting is opt-in per watch.
- Automatic runs spend the Claude account's usage, so they're limited (step 2, below).
- If the dashboard is ever hosted, a GitHub App with webhooks can replace polling. The events and the history stay the same.
- **Dropped from the earlier draft of milestone 6:**
  - one-click setup of the Action in a repository (the workflow file plus a repository secret, which needs an encryption library);
  - version tags for the Action (`@v1`).

  Both can come back if the Action is ever used beyond the developer's own repositories.

## Decisions made in step 2

**How a run starts.**
- A watch's runs go through the same queue as the Run button (`RunLauncher`), one run at a time, in a temporary checkout that's deleted afterwards.
- The pull request's base branch comes from the list the watch already has, so starting a run costs no extra GitHub call.
- The trigger is `pull_request.<event>`, as in the Action. The actor is the pull request's author.

**When posting is on**, the commit the run actually checked out is the one comments attach to. If someone pushed between the check and the checkout, the run reviews the newer code, and the publisher puts line comments in the summary rather than on lines of a commit it didn't review.

**One run per pull request in the queue.**
- A newer event on a pull request replaces its queued run, if that run hasn't started. The older event becomes `superseded`, and its run never happens.
- A run that has already started finishes; the newer one waits behind it.
- So a burst of pushes costs one or two runs, not one per push.

**A daily cap per watch.** `Watches:DailyRunLimit` (default 20) counts the runs a watch started in the last 24 hours. Events over the cap are `limit_reached`.

**Failures to start are recorded, not hidden.** For example, the Claude account isn't set, or the pipeline was changed to need a task. The event becomes `not_started` with the reason. The queue lives in memory, so runs queued when the API stopped are marked `not_started` when it starts again.
