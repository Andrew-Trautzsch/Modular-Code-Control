import { Center, Loader } from "@mantine/core";
import { lazy, Suspense } from "react";
import type { CodeDiffProps, CodeEditorProps } from "./CodeEditor";

// Monaco is several megabytes, so it loads only when a page shows code, not with the rest of the dashboard.
const LazyEditor = lazy(() => import("./CodeEditor"));
const LazyDiff = lazy(() => import("./CodeEditor").then((m) => ({ default: m.CodeDiff })));

const fallback = (
  <Center h={200}>
    <Loader aria-label="Loading the editor" />
  </Center>
);

export function CodeEditor(props: CodeEditorProps) {
  return (
    <Suspense fallback={fallback}>
      <LazyEditor {...props} />
    </Suspense>
  );
}

export function CodeDiff(props: CodeDiffProps) {
  return (
    <Suspense fallback={fallback}>
      <LazyDiff {...props} />
    </Suspense>
  );
}

export type { CodeDiffProps, CodeEditorProps };
