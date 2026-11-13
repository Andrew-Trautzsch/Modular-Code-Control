import "@testing-library/jest-dom/vitest";
import { cleanup } from "@testing-library/react";
import { afterEach, vi } from "vitest";
import type { CodeDiffProps, CodeEditorProps } from "../editor/CodeEditor";

// Browser APIs jsdom lacks that Mantine uses. (Skipped for tests that run in plain Node, such as scripts/.)
if (typeof window !== "undefined") {
  const { getComputedStyle } = window;
  window.getComputedStyle = (element) => getComputedStyle(element);
  window.HTMLElement.prototype.scrollIntoView = () => {};

  Object.defineProperty(window, "matchMedia", {
    writable: true,
    value: vi.fn().mockImplementation((query: string) => ({
      matches: false,
      media: query,
      onchange: null,
      addListener: vi.fn(),
      removeListener: vi.fn(),
      addEventListener: vi.fn(),
      removeEventListener: vi.fn(),
      dispatchEvent: vi.fn(),
    })),
  });

  class ResizeObserver {
    observe() {}
    unobserve() {}
    disconnect() {}
  }
  window.ResizeObserver = ResizeObserver;

  afterEach(() => cleanup());
}

afterEach(() => {
  vi.unstubAllGlobals();
});

// Monaco needs a real browser (workers, layout), so tests get a plain textarea and a two-pane diff instead.
vi.mock("../editor", async () => {
  const { createElement } = await import("react");
  return {
    CodeEditor: ({ label, value, readOnly, onChange }: CodeEditorProps) =>
      createElement("textarea", { "aria-label": label, value, readOnly, onChange: (e: { target: { value: string } }) => onChange?.(e.target.value) }),
    CodeDiff: ({ original, modified, originalLabel, modifiedLabel }: CodeDiffProps) =>
      createElement("div", null, createElement("pre", { "aria-label": originalLabel }, original), createElement("pre", { "aria-label": modifiedLabel }, modified)),
  };
});
