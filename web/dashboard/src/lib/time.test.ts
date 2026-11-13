import { expect, test } from "vitest";
import { timeAgo } from "./time";

const now = Date.parse("2026-11-09T12:00:00Z");

test.each([
  ["2026-11-09T11:59:30Z", "just now"],
  ["2026-11-09T11:55:00Z", "5 minutes ago"],
  ["2026-11-09T09:00:00Z", "3 hours ago"],
  ["2026-11-08T12:00:00Z", "yesterday"],
  ["2026-10-26T12:00:00Z", "2 weeks ago"],
])("%s is %s", (iso, expected) => {
  expect(timeAgo(iso, now)).toBe(expected);
});
