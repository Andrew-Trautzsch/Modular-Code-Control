import { screen, within } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { describe, expect, test } from "vitest";
import type { Schemas } from "../api/client";
import { healthy } from "../test/fixtures";
import { mockApi, renderApp } from "../test/render";

const wait = { timeout: 3000 };

const noClaude: Schemas["ClaudeSettings"] = { configured: false, kind: null, hint: null, label: null, updated_at: null };

const signedOut: Schemas["GitHubSettings"] = {
  client_id: null,
  signed_in: false,
  login: null,
  name: null,
  avatar_url: null,
  scopes: [],
  origin: "none",
  signed_in_at: null,
};

const repositories: Schemas["GitHubRepositorySummary"][] = [
  { full_name: "octo/app", owner: "octo", name: "app", private: true, can_push: true, default_branch: "main", pushed_at: new Date().toISOString(), url: "https://github.com/octo/app" },
  { full_name: "acme/site", owner: "acme", name: "site", private: false, can_push: false, default_branch: "trunk", pushed_at: null, url: "https://github.com/acme/site" },
];

/** A fake API that keeps the settings it's given, like the real one. */
function settingsApi(initial: { claude?: Schemas["ClaudeSettings"]; github?: Schemas["GitHubSettings"]; polls?: Schemas["GitHubSignInPoll"][] } = {}) {
  let claude = initial.claude ?? noClaude;
  let github = initial.github ?? signedOut;
  const polls = [...(initial.polls ?? [])];
  const sent: { method: string; path: string; body: unknown }[] = [];
  const record = async (request: Request) => {
    const body = request.method === "GET" || request.method === "DELETE" ? null : await request.json().catch(() => null);
    sent.push({ method: request.method, path: new URL(request.url).pathname, body });
    return body as Record<string, string> | null;
  };

  mockApi({
    "/health": healthy,
    "/api/settings/claude": async (request: Request) => {
      const body = await record(request);
      if (request.method === "PUT") {
        if (!body?.token?.startsWith("sk-ant-")) {
          return Response.json({ title: "that isn't a Claude token or API key", errors: [{ path: "token", message: "expected sk-ant-…" }] }, { status: 400 });
        }
        claude = { configured: true, kind: "oauth_token", hint: `${body.token.slice(0, 10)}…${body.token.slice(-4)}`, label: body.label ?? null, updated_at: new Date().toISOString() };
      }
      if (request.method === "DELETE") claude = noClaude;
      return claude;
    },
    "/api/settings/claude/check": async (request: Request) => {
      await record(request);
      return { ok: true, model: "claude-test-model", duration_ms: 1200, cost_usd: 0.0004, error: null };
    },
    "/api/settings/github": () => github,
    "/api/settings/github/client-id": async (request: Request) => {
      const body = await record(request);
      github = { ...github, client_id: body!.client_id! };
      return github;
    },
    "/api/settings/github/sign-in": async (request: Request) => {
      await record(request);
      if (request.method === "DELETE") {
        github = { ...github, signed_in: false, login: null, name: null, origin: "none", scopes: [] };
        return github;
      }
      return { flow_id: "flow-1", user_code: "WDJB-MJHT", verification_uri: "https://github.com/login/device", expires_at: new Date(Date.now() + 900_000).toISOString(), interval_seconds: 0 };
    },
    "/api/settings/github/sign-in/flow-1": async (request: Request) => {
      await record(request);
      const poll = polls.shift() ?? { status: "pending", interval_seconds: 0, login: null, message: null };
      if (poll.status === "signed_in") {
        github = { ...github, signed_in: true, login: poll.login, name: "Octo Cat", origin: "sign_in", scopes: ["repo"], signed_in_at: new Date().toISOString() };
      }
      return poll;
    },
    "/api/github/repositories": repositories,
  });

  return { sent };
}

const claudeSave = () => within(screen.getByLabelText(/Token or API key/).closest("form")!).getByRole("button", { name: "Save" });

describe("settings", () => {
  test("stores a Claude account, checks it, and removes it", async () => {
    const api = settingsApi();
    const { router } = renderApp("/instances");

    await userEvent.click(await screen.findByRole("link", { name: "Settings" }));
    expect(router.state.location.pathname).toBe("/settings");

    await userEvent.type(await screen.findByLabelText("Name (optional)"), "Work account");
    await userEvent.type(screen.getByLabelText(/Token or API key/), "sk-ant-oat01-TESTtoken-1234");
    await userEvent.click(claudeSave());

    expect(await screen.findByText("Work account")).toBeInTheDocument();
    expect(screen.getByText("Claude subscription token")).toBeInTheDocument();
    expect(screen.getByText("sk-ant-oat…1234")).toBeInTheDocument();
    expect(api.sent).toContainEqual({ method: "PUT", path: "/api/settings/claude", body: { token: "sk-ant-oat01-TESTtoken-1234", label: "Work account" } });

    await userEvent.click(screen.getByRole("button", { name: "Check" }));
    expect(await screen.findByText(/It works: answered with claude-test-model/)).toBeInTheDocument();

    await userEvent.click(screen.getByRole("button", { name: "Remove" }));
    await userEvent.click(within(await screen.findByRole("dialog")).getByRole("button", { name: "Remove" }));
    expect(await screen.findByLabelText(/Token or API key/)).toBeInTheDocument();
  });

  test("explains a token it refuses", async () => {
    settingsApi();
    renderApp("/settings");

    await userEvent.type(await screen.findByLabelText(/Token or API key/), "not-a-token");
    await userEvent.click(claudeSave());

    expect(await screen.findByText("that isn't a Claude token or API key")).toBeInTheDocument();
  });

  test("walks through setting up the OAuth app, then signs in with a code", async () => {
    const api = settingsApi({
      polls: [
        { status: "pending", interval_seconds: 1, login: null, message: null }, // keeps the code on screen for a second
        { status: "signed_in", interval_seconds: 0, login: "octo", message: null },
      ],
    });
    renderApp("/settings");

    expect(await screen.findByText(/Enable Device Flow/)).toBeInTheDocument();
    await userEvent.type(screen.getByLabelText("Client ID"), "Ov23liTestClient");
    await userEvent.click(within(screen.getByText(/Enable Device Flow/).closest("form")!).getByRole("button", { name: "Save" }));
    expect(api.sent).toContainEqual({ method: "PUT", path: "/api/settings/github/client-id", body: { client_id: "Ov23liTestClient" } });

    await userEvent.click(await screen.findByRole("button", { name: "Sign in with GitHub" }));
    const dialog = await screen.findByRole("dialog");
    expect(within(dialog).getByLabelText("Your code")).toHaveTextContent("WDJB-MJHT");
    expect(within(dialog).getByRole("link", { name: /github\.com\/login\/device/ })).toHaveAttribute("href", "https://github.com/login/device");

    expect(await within(dialog).findByText("octo", {}, wait)).toBeInTheDocument();
    expect(api.sent.filter((c) => c.path === "/api/settings/github/sign-in/flow-1")).toHaveLength(2);
  });

  test("a signed-in account shows its repositories", async () => {
    settingsApi({
      github: { ...signedOut, client_id: "Ov23liTestClient", signed_in: true, login: "octo", name: "Octo Cat", origin: "sign_in", scopes: ["repo"] },
    });
    renderApp("/settings");

    expect(await screen.findByText("Signed in as octo (Octo Cat)")).toBeInTheDocument();
    expect(screen.getByText(/Access granted: repo/)).toBeInTheDocument();
    const row = (await screen.findByRole("link", { name: /octo\/app/ })).closest("tr")!;
    expect(within(row).getByText("private")).toBeInTheDocument();
    expect(within(row).getByText("can push")).toBeInTheDocument();

    await userEvent.type(screen.getByLabelText("Search repositories"), "acme");
    expect(screen.queryByRole("link", { name: /octo\/app/ })).not.toBeInTheDocument();
    expect(screen.getByRole("link", { name: /acme\/site/ })).toBeInTheDocument();
  });

  test("says when the old user-secrets token is in use", async () => {
    settingsApi({ github: { ...signedOut, client_id: "Ov23liTestClient", origin: "configuration" } });
    renderApp("/settings");

    expect(await screen.findByText(/Using the token stored with/)).toBeInTheDocument();
    expect(screen.getByRole("button", { name: "Sign in with GitHub" })).toBeInTheDocument();
  });
});
