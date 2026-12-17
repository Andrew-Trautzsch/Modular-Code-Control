import { keepPreviousData, useInfiniteQuery, useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { api, ApiRequestError, unreachableMessage, unwrap, unwrapEmpty, type Schemas } from "./client";

/** Query keys, in one place so screens that change data can refresh what depends on it. */
export const keys = {
  health: ["health"] as const,
  instances: ["instances"] as const,
  instance: (id: string) => ["instances", id] as const,
  instanceRuns: (id: string) => ["instances", id, "runs"] as const,
  instanceVersions: (id: string) => ["instances", id, "versions"] as const,
  instanceVersion: (id: string, number: number) => ["instances", id, "versions", number] as const,
  run: (id: string) => ["runs", id] as const,
  launch: (id: string) => ["runs", id, "launch"] as const,
  tools: ["tools"] as const,
  tool: (id: string) => ["tools", id] as const,
  toolVersion: (id: string, versionId: string) => ["tools", id, "versions", versionId] as const,
  toolPipelines: (id: string) => ["tools", id, "pipelines"] as const,
  toolFiles: (id: string, versionId: string) => ["tools", id, "versions", versionId, "files"] as const,
  toolCheck: (id: string, files: Schemas["ToolFileDto"][]) => ["tool-check", id, files] as const,
  delivery: ["delivery"] as const,
  instanceCheck: (yaml: string) => ["instance-check", yaml] as const,
  claudeSettings: ["settings", "claude"] as const,
  gitHubSettings: ["settings", "github"] as const,
  gitHubRepositories: ["github", "repositories"] as const,
  allWatches: ["watches"] as const,
  watches: (instanceId?: string) => ["watches", "list", instanceId ?? "all"] as const,
  watch: (id: string) => ["watches", "one", id] as const,
  evaluations: ["evaluations"] as const,
  evaluationList: ["evaluations", "list"] as const,
  evaluationSuites: ["evaluations", "suites"] as const,
  evaluationResults: ["evaluations", "results"] as const,
};

/** How often pages refresh while a run they show is still in progress. */
export const runningRefreshMs = 5_000;

const isRunning = (run: { status?: Schemas["RunStatus"] | null }) => !run.status;

export type ApiHealth =
  | { state: "healthy" }
  | { state: "database-unreachable" }
  | { state: "unreachable"; message: string };

/** Whether the API and its database are up, checked every 15 seconds. */
export function useHealth() {
  return useQuery({
    queryKey: keys.health,
    queryFn: async (): Promise<ApiHealth> => {
      try {
        const { data, error } = await api.GET("/health");
        const health: Schemas["HealthStatus"] | undefined = data ?? error;
        if (health?.status === "healthy") {
          return { state: "healthy" };
        }

        return health ? { state: "database-unreachable" } : { state: "unreachable", message: unreachableMessage };
      } catch {
        return { state: "unreachable", message: unreachableMessage };
      }
    },
    refetchInterval: 15_000,
    retry: false,
  });
}

export function useInstances() {
  return useQuery({
    queryKey: keys.instances,
    queryFn: () => unwrap(api.GET("/api/instances")),
  });
}

/** One instance: run counts by outcome, totals, and its latest config version. */
export function useInstance(id: string) {
  return useQuery({
    queryKey: keys.instance(id),
    queryFn: () => unwrap(api.GET("/api/instances/{id}", { params: { path: { id } } })),
    refetchInterval: (query) => (query.state.data && query.state.data.runs.running > 0 ? runningRefreshMs : false),
  });
}

export const runsPageSize = 50;

/** An instance's runs, newest first, a page at a time (the next page starts before the last run shown). */
export function useInstanceRuns(id: string) {
  return useInfiniteQuery({
    queryKey: keys.instanceRuns(id),
    initialPageParam: undefined as string | undefined,
    queryFn: ({ pageParam }) =>
      unwrap(api.GET("/api/runs", { params: { query: { instance_id: id, limit: runsPageSize, before: pageParam } } })),
    getNextPageParam: (last) => (last.length < runsPageSize ? undefined : last[last.length - 1]?.started_at),
    refetchInterval: (query) =>
      query.state.data?.pages.some((page) => page.some(isRunning)) ? runningRefreshMs : false,
  });
}

export function useInstanceVersions(id: string) {
  return useQuery({
    queryKey: keys.instanceVersions(id),
    queryFn: () => unwrap(api.GET("/api/instances/{id}/versions", { params: { path: { id } } })),
  });
}

/** A config version with its YAML. Versions never change once saved, so this is never refetched. */
export function useInstanceVersion(id: string, number: number | null) {
  return useQuery({
    queryKey: keys.instanceVersion(id, number ?? 0),
    queryFn: () => unwrap(api.GET("/api/instances/{id}/versions/{number}", { params: { path: { id, number: number! } } })),
    enabled: number !== null,
    staleTime: Infinity,
  });
}

/** How often a run started from the dashboard is checked while it starts (queued, getting the repository). */
export const startingRefreshMs = 1_500;

/**
 * One run with its tool runs, skipped tools, findings, and outputs; refreshed while it's in progress. With
 * `starting`, a run the API doesn't have yet (just started from the dashboard) is checked again until it appears.
 */
export function useRun(id: string, starting = false) {
  return useQuery({
    queryKey: keys.run(id),
    queryFn: () => unwrap(api.GET("/api/runs/{id}", { params: { path: { id } } })),
    retry: false,
    refetchInterval: (query) =>
      query.state.data && isRunning(query.state.data.run)
        ? runningRefreshMs
        : !query.state.data && starting
          ? startingRefreshMs
          : false,
  });
}

const launchDone = (state: Schemas["LaunchState"]) => state === "finished" || state === "failed" || state === "superseded";

/** Where a run started from the dashboard is (queued, preparing, running, ...); 404 for other runs. */
export function useLaunch(id: string) {
  return useQuery({
    queryKey: keys.launch(id),
    queryFn: () => unwrap(api.GET("/api/runs/{id}/launch", { params: { path: { id } } })),
    retry: false,
    refetchInterval: (query) => (query.state.data && !launchDone(query.state.data.state) ? startingRefreshMs : false),
  });
}

/** Runs a saved pipeline now, from the dashboard. */
export function useStartRun(instanceId: string) {
  const client = useQueryClient();
  return useMutation({
    mutationFn: (request: Omit<Schemas["StartRunRequest"], "instance_id">) =>
      unwrap(api.POST("/api/runs", { body: { ...request, instance_id: instanceId } })),
    onSuccess: () =>
      Promise.all([client.invalidateQueries({ queryKey: keys.instance(instanceId) }), client.invalidateQueries({ queryKey: keys.instanceRuns(instanceId) })]),
  });
}

export function useTools() {
  return useQuery({
    queryKey: keys.tools,
    queryFn: () => unwrap(api.GET("/api/tools")),
  });
}

export { ApiRequestError };

/** One tool with every version's content and usage, newest first. */
export function useTool(id: string) {
  return useQuery({
    queryKey: keys.tool(id),
    queryFn: () => unwrap(api.GET("/api/tools/{toolId}", { params: { path: { toolId: id } } })),
  });
}

/** The published pipelines that use a tool. */
export function useToolPipelines(id: string) {
  return useQuery({
    queryKey: keys.toolPipelines(id),
    queryFn: () => unwrap(api.GET("/api/tools/{toolId}/pipelines", { params: { path: { toolId: id } } })),
  });
}

/** One version's recent runs. */
export function useToolVersion(id: string, versionId: string) {
  return useQuery({
    queryKey: keys.toolVersion(id, versionId),
    queryFn: () => unwrap(api.GET("/api/tools/{toolId}/versions/{versionId}", { params: { path: { toolId: id, versionId } } })),
  });
}

/** Every file of a version. A version's content never changes, so this is never refetched. */
export function useToolFiles(id: string, versionId: string | null | undefined) {
  return useQuery({
    queryKey: keys.toolFiles(id, versionId ?? ""),
    queryFn: () =>
      unwrap(api.GET("/api/tools/{toolId}/versions/{versionId}/files", { params: { path: { toolId: id, versionId: versionId! } } })),
    enabled: !!versionId,
    staleTime: Infinity,
  });
}

/** Validates an edit on the server (the same checks as `mcc validate`), keeping the last result while a new one loads. */
export function useToolCheck(id: string, files: Schemas["ToolFileDto"][], enabled = true) {
  return useQuery({
    queryKey: keys.toolCheck(id, files),
    queryFn: () => unwrap(api.POST("/api/tools/validate", { params: { query: { toolId: id } }, body: { files } })),
    enabled,
    placeholderData: keepPreviousData,
    staleTime: Infinity,
  });
}

/** Whether promoting a tool opens a pull request, and where. */
export function useDelivery() {
  return useQuery({ queryKey: keys.delivery, queryFn: () => unwrap(api.GET("/api/delivery")), staleTime: 60_000 });
}

function useRefreshTool(id: string) {
  const client = useQueryClient();
  return () => Promise.all([client.invalidateQueries({ queryKey: keys.tool(id) }), client.invalidateQueries({ queryKey: keys.tools, exact: true })]);
}

export function useSaveCandidate(id: string) {
  const refresh = useRefreshTool(id);
  return useMutation({
    mutationFn: (request: Schemas["SaveCandidateRequest"]) =>
      unwrap(api.POST("/api/tools/{toolId}/candidates", { params: { path: { toolId: id } }, body: request })),
    onSuccess: refresh,
  });
}

export function usePromote(id: string) {
  const refresh = useRefreshTool(id);
  return useMutation({
    mutationFn: (versionId: string) =>
      unwrap(api.POST("/api/tools/{toolId}/versions/{versionId}/promote", { params: { path: { toolId: id, versionId } } })),
    onSuccess: refresh,
  });
}

export function useRetire(id: string) {
  const refresh = useRefreshTool(id);
  return useMutation({
    mutationFn: (versionId: string) =>
      unwrap(api.POST("/api/tools/{toolId}/versions/{versionId}/retire", { params: { path: { toolId: id, versionId } } })),
    onSuccess: refresh,
  });
}

/** Validates an instance config on the server: errors, plus warnings about tools the API can't provide. */
export function useInstanceConfigCheck(yaml: string, enabled = true) {
  return useQuery({
    queryKey: keys.instanceCheck(yaml),
    queryFn: () => unwrap(api.POST("/api/instance-configs/validate", { body: { yaml } })),
    enabled,
    placeholderData: keepPreviousData,
    staleTime: 30_000,
  });
}

/** Saves a config as the instance's next version; with GitHub configured, opens or updates its pull request first. */
export function useSaveInstanceConfig() {
  const client = useQueryClient();
  return useMutation({
    mutationFn: (request: Schemas["SaveInstanceRequest"]) => unwrap(api.POST("/api/instance-configs", { body: request })),
    onSuccess: () => client.invalidateQueries({ queryKey: keys.instances }),
  });
}

/** The Claude account runs started by the dashboard use (only a hint of it: the API never returns the token). */
export function useClaudeSettings() {
  return useQuery({ queryKey: keys.claudeSettings, queryFn: () => unwrap(api.GET("/api/settings/claude")) });
}

export function useSaveClaudeCredential() {
  const client = useQueryClient();
  return useMutation({
    mutationFn: (request: Schemas["SaveClaudeCredentialRequest"]) => unwrap(api.PUT("/api/settings/claude", { body: request })),
    onSuccess: (settings) => client.setQueryData(keys.claudeSettings, settings),
  });
}

export function useRemoveClaudeCredential() {
  const client = useQueryClient();
  return useMutation({
    mutationFn: () => unwrap(api.DELETE("/api/settings/claude")),
    onSuccess: (settings) => client.setQueryData(keys.claudeSettings, settings),
  });
}

/** One tiny request with the stored account, to show whether it works (uses a little of its usage). */
export function useCheckClaudeCredential() {
  return useMutation({ mutationFn: () => unwrap(api.POST("/api/settings/claude/check")) });
}

export function useGitHubSettings() {
  return useQuery({ queryKey: keys.gitHubSettings, queryFn: () => unwrap(api.GET("/api/settings/github")) });
}

/** Signing in or out changes whether promoting and saving open pull requests, so those queries refresh too. */
function useGitHubChanged() {
  const client = useQueryClient();
  return (settings: Schemas["GitHubSettings"]) => {
    client.setQueryData(keys.gitHubSettings, settings);
    void client.invalidateQueries({ queryKey: keys.delivery });
    void client.invalidateQueries({ queryKey: keys.gitHubRepositories });
  };
}

export function useSetGitHubClientId() {
  const changed = useGitHubChanged();
  return useMutation({
    mutationFn: (clientId: string) => unwrap(api.PUT("/api/settings/github/client-id", { body: { client_id: clientId } })),
    onSuccess: changed,
  });
}

export function useStartGitHubSignIn() {
  return useMutation({ mutationFn: () => unwrap(api.POST("/api/settings/github/sign-in")) });
}

/** Asks once whether the person approved the sign-in on github.com. */
export function usePollGitHubSignIn() {
  const client = useQueryClient();
  return useMutation({
    mutationFn: (flowId: string) => unwrap(api.POST("/api/settings/github/sign-in/{flowId}", { params: { path: { flowId } } })),
    onSuccess: (poll) => {
      if (poll.status === "signed_in") {
        void client.invalidateQueries({ queryKey: keys.gitHubSettings });
        void client.invalidateQueries({ queryKey: keys.delivery });
        void client.invalidateQueries({ queryKey: keys.gitHubRepositories });
      }
    },
  });
}

export function useSignOutGitHub() {
  const changed = useGitHubChanged();
  return useMutation({ mutationFn: () => unwrap(api.DELETE("/api/settings/github/sign-in")), onSuccess: changed });
}

/** Repositories the signed-in account can access, most recently updated first. */
export function useGitHubRepositories(enabled: boolean) {
  return useQuery({
    queryKey: keys.gitHubRepositories,
    queryFn: () => unwrap(api.GET("/api/github/repositories")),
    enabled,
    staleTime: 60_000,
  });
}

/** How often watch pages refresh: watches check GitHub every minute, so new events can appear at any time. */
export const watchRefreshMs = 15_000;

/** The repositories pipelines watch; one pipeline's with `instanceId`. */
export function useWatches(instanceId?: string) {
  return useQuery({
    queryKey: keys.watches(instanceId),
    queryFn: () => unwrap(api.GET("/api/watches", { params: { query: { instance_id: instanceId } } })),
    refetchInterval: watchRefreshMs,
  });
}

/** One watch, its pull requests, and its latest events; refreshed faster while one of its runs is in progress. */
export function useWatch(id: string) {
  return useQuery({
    queryKey: keys.watch(id),
    queryFn: () => unwrap(api.GET("/api/watches/{id}", { params: { path: { id } } })),
    refetchInterval: (query) =>
      query.state.data?.events.some((e) => e.run_id && !e.run_status) ? runningRefreshMs : watchRefreshMs,
  });
}

function useWatchesChanged() {
  const client = useQueryClient();
  return () => client.invalidateQueries({ queryKey: keys.allWatches });
}

/** Starts watching a repository with a pipeline; the API checks it once right away. */
export function useCreateWatch() {
  const changed = useWatchesChanged();
  return useMutation({
    mutationFn: (request: Schemas["CreateWatchRequest"]) => unwrap(api.POST("/api/watches", { body: request })),
    onSuccess: changed,
  });
}

/** Pauses or resumes a watch, or turns posting on or off. */
export function useUpdateWatch(id: string) {
  const changed = useWatchesChanged();
  return useMutation({
    mutationFn: (request: Schemas["UpdateWatchRequest"]) => unwrap(api.PATCH("/api/watches/{id}", { params: { path: { id } }, body: request })),
    onSuccess: changed,
  });
}

/** Checks the repository now instead of waiting for the next regular check. */
export function useCheckWatch(id: string) {
  const changed = useWatchesChanged();
  return useMutation({
    mutationFn: () => unwrap(api.POST("/api/watches/{id}/check", { params: { path: { id } } })),
    onSuccess: changed,
  });
}

export function useDeleteWatch(id: string) {
  const client = useQueryClient();
  return useMutation({
    mutationFn: () => unwrapEmpty(api.DELETE("/api/watches/{id}", { params: { path: { id } } })),
    onSuccess: () => {
      client.removeQueries({ queryKey: keys.watch(id) });
      return client.invalidateQueries({ queryKey: keys.allWatches });
    },
  });
}

const evaluationActive = (s: Schemas["EvaluationStatus"]) => s.state === "queued" || s.state === "running" || s.state === "paused";

/** The test suites, with their cases per group. */
export function useEvaluationSuites() {
  return useQuery({ queryKey: keys.evaluationSuites, queryFn: () => unwrap(api.GET("/api/evaluations/suites")) });
}

/** Evaluations since the API started; refreshed every few seconds while one is going, for live progress and usage. */
export function useEvaluations() {
  return useQuery({
    queryKey: keys.evaluationList,
    queryFn: () => unwrap(api.GET("/api/evaluations")),
    refetchInterval: (query) => (query.state.data?.some(evaluationActive) ? 3_000 : 15_000),
  });
}

/** Every evaluated tool version's results so far. */
export function useEvaluationResults(active: boolean) {
  return useQuery({
    queryKey: keys.evaluationResults,
    queryFn: () => unwrap(api.GET("/api/evaluations/results")),
    refetchInterval: active ? 10_000 : false,
  });
}

export function useStartEvaluation() {
  const client = useQueryClient();
  return useMutation({
    mutationFn: (request: Schemas["StartEvaluationRequest"]) => unwrap(api.POST("/api/evaluations", { body: request })),
    onSuccess: () => client.invalidateQueries({ queryKey: keys.evaluations }),
  });
}

export function useStopEvaluation() {
  const client = useQueryClient();
  return useMutation({
    mutationFn: (id: string) => unwrapEmpty(api.POST("/api/evaluations/{id}/stop", { params: { path: { id } } })),
    onSuccess: () => client.invalidateQueries({ queryKey: keys.evaluations }),
  });
}

/** A tool version's report cards (one per group, with 95% intervals), computed from the results files. */
export function useEvaluationReport(suite: string | null, version: { tool: string; version: string } | null) {
  return useQuery({
    queryKey: ["evaluations", "report", suite, version?.tool, version?.version],
    queryFn: () =>
      unwrap(
        api.GET("/api/evaluations/reports/{suite}/{toolId}/{version}", {
          params: { path: { suite: suite!, toolId: version!.tool, version: version!.version } },
        }),
      ),
    enabled: !!suite && !!version,
  });
}

/** B against A on the same cases of a group (paired, with 95% intervals). */
export function useEvaluationComparison(suite: string | null, a: string | null, b: string | null, group: string) {
  return useQuery({
    queryKey: ["evaluations", "compare", suite, a, b, group],
    queryFn: () => unwrap(api.GET("/api/evaluations/compare", { params: { query: { suite: suite!, a: a!, b: b!, group } } })),
    enabled: !!suite && !!a && !!b,
  });
}

/** One case: the planted bug and every run of it by a tool version, with each finding judged. */
export function useEvaluationCase(suite: string | null, caseId: string | null, version: { tool: string; version: string } | null) {
  return useQuery({
    queryKey: ["evaluations", "case", suite, caseId, version?.tool, version?.version],
    queryFn: () =>
      unwrap(
        api.GET("/api/evaluations/cases/{suite}/{caseId}", {
          params: { path: { suite: suite!, caseId: caseId! }, query: { tool: version!.tool, version: version!.version } },
        }),
      ),
    enabled: !!suite && !!caseId && !!version,
  });
}

const experimentActive = (e: Schemas["Experiment"]) => e.state === "queued" || e.state === "improving" || e.state === "evaluating";

/** The improvement loop's rounds, newest first; refreshed every few seconds while one is going. */
export function useExperiments() {
  return useQuery({
    queryKey: ["experiments"],
    queryFn: () => unwrap(api.GET("/api/experiments")),
    refetchInterval: (query) => (query.state.data?.some(experimentActive) ? 3_000 : 30_000),
  });
}

export function useExperiment(id: string) {
  return useQuery({
    queryKey: ["experiments", id],
    queryFn: () => unwrap(api.GET("/api/experiments/{id}", { params: { path: { id } } })),
    refetchInterval: (query) => (query.state.data && experimentActive(query.state.data) ? 3_000 : false),
  });
}

/** What the improver was shown (only fetched when asked for: it's long). */
export function useExperimentPrompt(id: string, enabled: boolean) {
  return useQuery({
    queryKey: ["experiments", id, "prompt"],
    queryFn: () => unwrap(api.GET("/api/experiments/{id}/prompt", { params: { path: { id } } })),
    enabled,
  });
}

export function useStartExperiment() {
  const client = useQueryClient();
  return useMutation({
    mutationFn: (request: Schemas["StartExperimentRequest"]) => unwrap(api.POST("/api/experiments", { body: request })),
    onSuccess: () => {
      client.invalidateQueries({ queryKey: ["experiments"] });
      client.invalidateQueries({ queryKey: keys.evaluations });
    },
  });
}

/** Promote (makes the candidate live; may open a PR), reject (retires it), or resume (scores a failed round's candidate again). */
export function useDecideExperiment(id: string) {
  const client = useQueryClient();
  return useMutation({
    mutationFn: (decision: "promote" | "reject" | "resume") =>
      unwrap(
        decision === "promote"
          ? api.POST("/api/experiments/{id}/promote", { params: { path: { id } } })
          : decision === "reject"
            ? api.POST("/api/experiments/{id}/reject", { params: { path: { id } } })
            : api.POST("/api/experiments/{id}/resume", { params: { path: { id } } }),
      ),
    onSuccess: () => {
      client.invalidateQueries({ queryKey: ["experiments"] });
      client.invalidateQueries({ queryKey: keys.tools });
    },
  });
}

const improvementGoing = (s: Schemas["ImprovementSession"]) =>
  ["queued", "writing_tests", "scoring_current", "improving", "final_check"].includes(s.state) ||
  s.compared.some((c) => c.state === "queued" || c.state === "scoring");

const improvementKeys = {
  all: ["improvements"] as const,
  one: (id: string) => ["improvements", id] as const,
  answers: (id: string, testId: string) => ["improvements", id, "answers", testId] as const,
  prompt: (id: string, name: string) => ["improvements", id, "prompts", name] as const,
};

/** Every guided improvement session, newest first; refreshed every few seconds while one is going. */
export function useImprovements() {
  return useQuery({
    queryKey: improvementKeys.all,
    queryFn: () => unwrap(api.GET("/api/improvements")),
    refetchInterval: (query) => (query.state.data?.some(improvementGoing) ? 3_000 : 30_000),
  });
}

/** A session with its tests and scores. */
export function useImprovement(id: string) {
  return useQuery({
    queryKey: improvementKeys.one(id),
    queryFn: () => unwrap(api.GET("/api/improvements/{id}", { params: { path: { id } } })),
    refetchInterval: (query) => (query.state.data && improvementGoing(query.state.data.session) ? 3_000 : false),
  });
}

/** Every version's answers to one test, with the verdicts. */
export function useImprovementAnswers(id: string, testId: string) {
  return useQuery({
    queryKey: improvementKeys.answers(id, testId),
    queryFn: () => unwrap(api.GET("/api/improvements/{id}/tests/{testId}/answers", { params: { path: { id, testId } } })),
  });
}

/** What the test writer ("writer") or the improver ("attempt-1", …) was told. Only fetched when asked for: it's long. */
export function useImprovementPrompt(id: string, name: string, enabled: boolean) {
  return useQuery({
    queryKey: improvementKeys.prompt(id, name),
    queryFn: () => unwrap(api.GET("/api/improvements/{id}/prompts/{name}", { params: { path: { id, name } } })),
    enabled,
  });
}

export function useStartImprovement() {
  const client = useQueryClient();
  return useMutation({
    mutationFn: (request: Schemas["StartImprovementRequest"]) => unwrap(api.POST("/api/improvements", { body: request })),
    onSuccess: () => client.invalidateQueries({ queryKey: improvementKeys.all }),
  });
}

/** Replaces the tests while they wait for approval. */
export function useSaveImprovementTests(id: string) {
  const client = useQueryClient();
  return useMutation({
    mutationFn: (tests: Schemas["GuidedTestSet"]) => unwrap(api.PUT("/api/improvements/{id}/tests", { params: { path: { id } }, body: tests })),
    onSuccess: (detail) => client.setQueryData(improvementKeys.one(id), detail),
  });
}

/** Locks the tests and starts, with the ids of the new permissions the person allows. */
export function useApproveTests(id: string) {
  const client = useQueryClient();
  return useMutation({
    mutationFn: (permissions: string[]) => unwrap(api.POST("/api/improvements/{id}/approve", { params: { path: { id } }, body: { permissions } })),
    onSuccess: () => client.invalidateQueries({ queryKey: improvementKeys.all }),
  });
}

export type ImprovementAction = "resume" | "stop" | "promote" | "reject";

/** Stop, resume, promote (may open a PR), or reject (retires the session's candidates). */
export function useImprovementAction(id: string) {
  const client = useQueryClient();
  return useMutation({
    mutationFn: (action: ImprovementAction) => {
      const params = { params: { path: { id } } };
      switch (action) {
        case "resume":
          return unwrap(api.POST("/api/improvements/{id}/resume", params));
        case "stop":
          return unwrap(api.POST("/api/improvements/{id}/stop", params));
        case "promote":
          return unwrap(api.POST("/api/improvements/{id}/promote", params));
        case "reject":
          return unwrap(api.POST("/api/improvements/{id}/reject", params));
      }
    },
    onSuccess: (_, action) =>
      Promise.all([
        client.invalidateQueries({ queryKey: improvementKeys.all }),
        action === "promote" || action === "reject" ? client.invalidateQueries({ queryKey: keys.tools }) : undefined,
      ]),
  });
}

/** Corrects one verdict; the result is worked out again. */
export function useOverrule(id: string, testId: string) {
  const client = useQueryClient();
  return useMutation({
    mutationFn: (request: Schemas["OverruleRequest"]) => unwrap(api.POST("/api/improvements/{id}/overrule", { params: { path: { id } }, body: request })),
    onSuccess: (detail) => {
      client.setQueryData(improvementKeys.one(id), detail);
      return client.invalidateQueries({ queryKey: improvementKeys.answers(id, testId) });
    },
  });
}

/** Scores another version on the session's tests, for comparison. */
export function useScoreVersion(id: string) {
  const client = useQueryClient();
  return useMutation({
    mutationFn: (request: Schemas["ScoreVersionRequest"]) => unwrap(api.POST("/api/improvements/{id}/versions", { params: { path: { id } }, body: request })),
    onSuccess: () => client.invalidateQueries({ queryKey: improvementKeys.all }),
  });
}
