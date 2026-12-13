import type { Schemas } from "../api/client";

const events: Record<string, string> = {
  opened: "Opened",
  synchronize: "New push",
  reopened: "Reopened",
  ready_for_review: "Marked ready for review",
};

/** What happened to a pull request, in words: GitHub's event names (`synchronize`) are what pipelines' triggers use. */
export function eventText(event: string): string {
  return events[event] ?? event;
}

/** A pipeline's trigger list in words, e.g. "Opened, New push". */
export function triggersText(triggers: string[]): string {
  return triggers.map(eventText).join(", ");
}

/** What a watch did about an event. */
export const outcomes: Record<Schemas["WatchEventOutcome"], { label: string; color: string }> = {
  started: { label: "Run started", color: "blue" },
  not_triggered: { label: "Not a trigger", color: "gray" },
  draft: { label: "Draft", color: "gray" },
  superseded: { label: "Replaced by a newer push", color: "gray" },
  limit_reached: { label: "Daily limit reached", color: "orange" },
  not_started: { label: "Couldn't start", color: "red" },
  detected: { label: "Noted (before watches ran pipelines)", color: "gray" },
};
