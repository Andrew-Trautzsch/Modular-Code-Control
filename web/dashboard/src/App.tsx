import { Center, Loader, MantineProvider } from "@mantine/core";
import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { lazy, type ReactNode, Suspense } from "react";
import { Navigate, type RouteObject } from "react-router";
import { AppLayout } from "./layout/AppLayout";
import { InstanceDetailPage } from "./pages/InstanceDetailPage";
import { InstancesPage } from "./pages/InstancesPage";
import { NotFoundPage } from "./pages/NotFoundPage";
import { RunDetailPage } from "./pages/RunDetailPage";
import { SettingsPage } from "./pages/SettingsPage";
import { ToolDetailPage } from "./pages/ToolDetailPage";
import { ToolEditorPage } from "./pages/ToolEditorPage";
import { ToolsPage } from "./pages/ToolsPage";
import { theme } from "./theme";

// The instance editor brings its own libraries (YAML, drag and drop), so it loads only when opened.
const EditInstancePage = lazy(() => import("./pages/instanceEditor/InstanceEditorPage").then((m) => ({ default: m.EditInstancePage })));
const NewInstancePage = lazy(() => import("./pages/instanceEditor/InstanceEditorPage").then((m) => ({ default: m.NewInstancePage })));

function Lazy({ children }: { children: ReactNode }) {
  return (
    <Suspense
      fallback={
        <Center py="xl">
          <Loader aria-label="Loading" />
        </Center>
      }
    >
      {children}
    </Suspense>
  );
}

/** Every page, inside the shared layout. Used by the browser router and by tests (with a memory router). */
export const routes: RouteObject[] = [
  {
    path: "/",
    element: <AppLayout />,
    children: [
      { index: true, element: <Navigate to="/instances" replace /> },
      { path: "instances", element: <InstancesPage /> },
      { path: "instances/new", element: <Lazy><NewInstancePage /></Lazy> },
      { path: "instances/:id", element: <InstanceDetailPage /> },
      { path: "instances/:id/edit", element: <Lazy><EditInstancePage /></Lazy> },
      { path: "runs/:id", element: <RunDetailPage /> },
      { path: "tools", element: <ToolsPage /> },
      { path: "tools/:id", element: <ToolDetailPage /> },
      { path: "tools/:id/edit", element: <ToolEditorPage /> },
      { path: "settings", element: <SettingsPage /> },
      { path: "*", element: <NotFoundPage /> },
    ],
  },
];

export function createQueryClient() {
  return new QueryClient({
    defaultOptions: {
      queries: { staleTime: 10_000, refetchOnWindowFocus: true, retry: 1 },
    },
  });
}

interface AppProvidersProps {
  queryClient: QueryClient;
  /** "test" turns off Mantine's transitions. */
  env?: "default" | "test";
  children: ReactNode;
}

export function AppProviders({ queryClient, env = "default", children }: AppProvidersProps) {
  return (
    <MantineProvider theme={theme} defaultColorScheme="auto" env={env}>
      <QueryClientProvider client={queryClient}>{children}</QueryClientProvider>
    </MantineProvider>
  );
}
