import { describe, expect, test } from "vitest";
import { formatCost, formatDuration, formatTokens, plural, shortId, shortSha } from "./format";

describe("format", () => {
  test.each([
    [null, "n/a"],
    [850, "850 ms"],
    [24_300, "24.3 s"],
    [185_000, "3 min 05 s"],
    [3_720_000, "1 h 02 min"],
  ])("duration %s ms is %s", (ms, expected) => {
    expect(formatDuration(ms)).toBe(expected);
  });

  test.each([
    [null, "n/a"],
    [undefined, "n/a"],
    [0, "$0.00"],
    [0.4, "$0.40"],
    [12.345, "$12.35"],
    [0.0031, "$0.0031"],
  ])("cost %s is %s", (usd, expected) => {
    expect(formatCost(usd)).toBe(expected);
  });

  test.each([
    [null, "n/a"],
    [850, "850"],
    [2_900, "2.9k"],
    [120_000, "120k"],
    [1_500_000, "1.5M"],
  ])("tokens %s is %s", (tokens, expected) => {
    expect(formatTokens(tokens)).toBe(expected);
  });

  test("plural, short ids", () => {
    expect(plural(1, "run")).toBe("1 run");
    expect(plural(0, "run")).toBe("0 runs");
    expect(shortSha("abc1234def5678")).toBe("abc1234");
    expect(shortId("01a1a98d-82c3-7fb0-bd84-d0a2f341ea4d")).toBe("01a1a98d");
  });
});
