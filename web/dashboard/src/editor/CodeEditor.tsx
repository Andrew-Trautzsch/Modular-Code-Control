import { useComputedColorScheme } from "@mantine/core";
import { DiffEditor, Editor } from "@monaco-editor/react";
import type { editor } from "monaco-editor";
import "./monaco";

const shared: editor.IEditorOptions = {
  minimap: { enabled: false },
  fontSize: 13,
  scrollBeyondLastLine: false,
  automaticLayout: true,
  wordWrap: "on",
};

function useTheme() {
  return useComputedColorScheme("light") === "dark" ? "vs-dark" : "light";
}

export interface CodeEditorProps {
  /** Distinguishes editors (and their undo history) by file. */
  path: string;
  value: string;
  language: string;
  label: string;
  readOnly?: boolean;
  height?: string | number;
  onChange?: (value: string) => void;
}

/** Monaco editor for one file. Default export so it can be lazy-loaded. */
export default function CodeEditor({ path, value, language, label, readOnly = false, height = "60vh", onChange }: CodeEditorProps) {
  return (
    <Editor
      path={path}
      value={value}
      language={language}
      theme={useTheme()}
      height={height}
      options={{ ...shared, readOnly, domReadOnly: readOnly, ariaLabel: label }}
      onChange={(next) => onChange?.(next ?? "")}
    />
  );
}

export interface CodeDiffProps {
  original: string;
  modified: string;
  language: string;
  originalLabel: string;
  modifiedLabel: string;
  height?: string | number;
}

/** Side-by-side (or inline, when narrow) read-only diff of two versions of a file. */
export function CodeDiff({ original, modified, language, height = "60vh" }: CodeDiffProps) {
  return (
    <DiffEditor
      original={original}
      modified={modified}
      language={language}
      theme={useTheme()}
      height={height}
      options={{ ...shared, readOnly: true, originalEditable: false, renderSideBySideInlineBreakpoint: 900, useInlineViewWhenSpaceIsLimited: true }}
    />
  );
}
