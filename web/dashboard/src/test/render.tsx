import { QueryClient } from "@tanstack/react-query";
import { render } from "@testing-library/react";
import { createMemoryRouter, RouterProvider } from "react-router";
import { vi } from "vitest";
import { AppProviders, routes } from "../App";

type Handler = (request: Request) => unknown;

/**
 * Replaces fetch with canned API responses by path. A handler returns (or resolves to) a body, sent as JSON with 200,
 * or a Response for anything else. Unknown paths get 404.
 */
export function mockApi(handlers: Record<string, Handler | object>) {
  const fetch = vi.fn(async (input: Request) => {
    const handler = handlers[new URL(input.url).pathname];
    if (handler === undefined) {
      return Response.json({ title: "no such test route", errors: [] }, { status: 404 });
    }

    const result = typeof handler === "function" ? await (handler as Handler)(input) : handler;
    return result instanceof Response ? result : Response.json(result);
  });
  vi.stubGlobal("fetch", fetch);
  return fetch;
}

/** Renders the whole app at a path, with a fresh query cache and no retries. */
export function renderApp(path = "/") {
  const queryClient = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  const router = createMemoryRouter(routes, { initialEntries: [path] });
  return {
    router,
    ...render(
      <AppProviders queryClient={queryClient} env="test">
        <RouterProvider router={router} />
      </AppProviders>,
    ),
  };
}
