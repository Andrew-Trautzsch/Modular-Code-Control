/** Shown wherever usage or cost wasn't reported (PROJECT_CONTEXT rule: usage is optional everywhere). */
export const notAvailable = "n/a";

/** "850 ms", "24.3 s", "3 min 05 s", "1 h 02 min". */
export function formatDuration(ms: number | null | undefined): string {
  if (ms === null || ms === undefined) {
    return notAvailable;
  }

  if (ms < 1000) {
    return `${Math.round(ms)} ms`;
  }

  const seconds = ms / 1000;
  if (seconds < 60) {
    return `${seconds.toFixed(1)} s`;
  }

  const totalSeconds = Math.round(seconds);
  const minutes = Math.floor(totalSeconds / 60);
  if (minutes < 60) {
    return `${minutes} min ${String(totalSeconds % 60).padStart(2, "0")} s`;
  }

  return `${Math.floor(minutes / 60)} h ${String(minutes % 60).padStart(2, "0")} min`;
}

/** "$0.40", "$0.0031" (small amounts keep two significant digits), or n/a. */
export function formatCost(usd: number | null | undefined): string {
  if (usd === null || usd === undefined) {
    return notAvailable;
  }

  if (usd !== 0 && Math.abs(usd) < 0.01) {
    return `$${usd.toPrecision(2)}`;
  }

  return `$${usd.toFixed(2)}`;
}

/** "120k", "2.9k", "850", or n/a. */
export function formatTokens(tokens: number | null | undefined): string {
  if (tokens === null || tokens === undefined) {
    return notAvailable;
  }

  if (tokens >= 1_000_000) {
    return `${(tokens / 1_000_000).toFixed(1)}M`;
  }

  if (tokens >= 10_000) {
    return `${Math.round(tokens / 1000)}k`;
  }

  if (tokens >= 1000) {
    return `${(tokens / 1000).toFixed(1)}k`;
  }

  return String(tokens);
}

export function plural(count: number, word: string, pluralWord = `${word}s`): string {
  return `${count} ${count === 1 ? word : pluralWord}`;
}

/** The first 7 characters of a commit SHA. */
export function shortSha(sha: string): string {
  return sha.slice(0, 7);
}

/** The first block of a UUID, enough to tell runs apart on screen. */
export function shortId(id: string): string {
  return id.split("-")[0] ?? id;
}
