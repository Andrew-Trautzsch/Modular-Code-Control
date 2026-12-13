import createClient from "openapi-fetch";
import type { components, paths } from "./schema";

/** Every shape the API sends or accepts, generated from its OpenAPI description (`npm run api:generate`). */
export type Schemas = components["schemas"];

/**
 * The typed API client. Paths, parameters, bodies, and responses are all checked against the API's OpenAPI
 * description. Requests go to the dashboard's own origin; the dev server forwards them to the API with its token.
 */
export const api = createClient<paths>({
  baseUrl: globalThis.location?.origin ?? "",
  // Looked up on every call (not captured once), so tests can replace fetch.
  fetch: (request: Request) => globalThis.fetch(request),
});

/** A request the API refused or couldn't answer, with its message and per-field problems when it sent them. */
export class ApiRequestError extends Error {
  readonly status: number;
  readonly problems: Schemas["ApiError"][];

  constructor(status: number, message: string, problems: Schemas["ApiError"][] = []) {
    super(message);
    this.name = "ApiRequestError";
    this.status = status;
    this.problems = problems;
  }
}

export const unreachableMessage = "Can't reach the MCC API. Is it running? Start it with .\\dev-start.ps1.";

function describe(status: number): string {
  switch (status) {
    case 401:
      return "The API refused the dashboard's token. Check MCC_API_TOKEN where the dashboard was started.";
    case 403:
      return "The request was refused.";
    case 404:
      return "Not found.";
    case 500:
    case 502:
    case 503:
    case 504:
      return unreachableMessage;
    default:
      return `The API answered ${status}.`;
  }
}

interface Result<T> {
  data?: T;
  error?: unknown;
  response: Response;
}

/** The response's data, or an {@link ApiRequestError} with the API's explanation. */
export async function unwrap<T>(request: Promise<Result<T>>): Promise<T> {
  let result: Result<T>;
  try {
    result = await request;
  } catch {
    throw new ApiRequestError(0, unreachableMessage);
  }

  const { data, error, response } = result;
  if (response.ok && data !== undefined) {
    return data;
  }

  throw problemOf(response, error);
}

/** For requests answered with no content (204): nothing, or an {@link ApiRequestError} with the API's explanation. */
export async function unwrapEmpty(request: Promise<Result<unknown>>): Promise<void> {
  let result: Result<unknown>;
  try {
    result = await request;
  } catch {
    throw new ApiRequestError(0, unreachableMessage);
  }

  if (!result.response.ok) {
    throw problemOf(result.response, result.error);
  }
}

function problemOf(response: Response, error: unknown): ApiRequestError {
  const problem = (typeof error === "object" && error !== null ? error : {}) as Partial<Schemas["ApiProblem"]>;
  return new ApiRequestError(response.status, problem.title ?? describe(response.status), problem.errors ?? []);
}
