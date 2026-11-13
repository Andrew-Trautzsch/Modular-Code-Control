import { loader } from "@monaco-editor/react";
// The editor core plus only the languages tool files use (YAML, Markdown, JSON), instead of the ~80 languages
// `monaco-editor` registers by default. The core itself is most of the ~3.3 MB (850 kB gzipped) chunk, which only
// loads on pages that show code.
import * as monaco from "monaco-editor/esm/vs/editor/editor.api";
import "monaco-editor/esm/vs/editor/edcore.main";
import "monaco-editor/esm/vs/basic-languages/markdown/markdown.contribution";
import "monaco-editor/esm/vs/basic-languages/yaml/yaml.contribution";
import "monaco-editor/esm/vs/language/json/monaco.contribution";
import EditorWorker from "monaco-editor/esm/vs/editor/editor.worker?worker";
import JsonWorker from "monaco-editor/esm/vs/language/json/json.worker?worker";

// Monaco is bundled with the dashboard instead of fetched from a CDN at runtime (@monaco-editor/react's default), so
// the editor works offline and loads no third-party code. Only the JSON language needs its own worker; YAML and
// Markdown are highlighting only.
self.MonacoEnvironment = {
  getWorker: (_workerId: string, label: string) => (label === "json" ? new JsonWorker() : new EditorWorker()),
};

loader.config({ monaco });
