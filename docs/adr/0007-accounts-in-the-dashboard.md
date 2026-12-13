# ADR-0007: Accounts are set up in the dashboard (GitHub device sign-in, a separate Claude account)

- **Status:** Accepted
- **Date:** 2026-12-06

## Context

Setting MCC up meant several manual steps:
- creating a fine-grained GitHub token on github.com and storing it with `dotnet user-secrets`;
- copying a Claude token into each repository's secrets by hand;
- and, to review a repository at all, cloning it and adding config files to it.

The developer wants setup to be as easy as the editor extensions that simply use the logins they already have. He also wants the app to run on one Claude account (work) while he develops MCC with another (personal).

The dashboard runs locally (milestone 3 decision), so GitHub can't redirect a browser back to it the way a hosted web app's sign-in would.

## Decision

- **GitHub: OAuth device flow.**
  - The developer registers one OAuth app on github.com (public client ID only, no client secret) and pastes its client ID on the Settings page.
  - "Sign in with GitHub" shows a short code to approve at github.com/login/device. The API polls GitHub, never faster than GitHub allows, and the device code never leaves the server.
  - The scope is `repo`: read repositories and open pull requests in them.
  - The signed-in token takes priority. `GitHub:Token` in user-secrets still works as a fallback.
  - A GitHub App (fine-grained permissions, webhooks) remains the option for when the dashboard is hosted.
- **Claude: a stored credential, used only by runs the dashboard starts.**
  - Either a `claude setup-token` token (`CLAUDE_CODE_OAUTH_TOKEN`, uses that account's subscription) or an Anthropic API key (`ANTHROPIC_API_KEY`).
  - Runs started from the dashboard pass it to Claude Code with the other credential variable removed, and with `CLAUDE_CONFIG_DIR` pointing at a folder of MCC's own. So the login of whoever uses the machine is never picked up instead. This was verified: a fake token is refused rather than silently replaced by the local login.
  - `mcc` in a terminal keeps using the Claude Code login.
- **Storage.**
  - Both secrets live in the `app_settings` table, encrypted with ASP.NET Core Data Protection.
  - The keys are kept on the machine (`%LOCALAPPDATA%\MCC\keys`, protected with DPAPI on Windows), not in the database.
  - The API never returns a secret, only a hint (first characters and last four) and a label.

## Consequences

- One-time setup is now: register an OAuth app (about two minutes), sign in, and paste a Claude token. No command line.
- The `repo` scope is broader than the old per-repository token: it covers every repository the account can reach. This is acceptable for a local, single-user dashboard; a hosted one should use a GitHub App.
- Organizations that restrict OAuth apps must approve this one before their repositories appear.
- Losing the key folder makes stored secrets unreadable. The settings then read as unset, and the developer signs in and pastes the token again; nothing else is lost.
- The MCC repository stays private, so the GitHub Action keeps working only for repositories owned by the same account. Repositories owned by others, such as a company organization, use on-demand runs (next step) or a private copy of the action inside that organization.
