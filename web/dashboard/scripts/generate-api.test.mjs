// @vitest-environment node
import { readFile } from "node:fs/promises";
import { expect, test } from "vitest";
import { generate, schemaPath } from "./generate-api.mjs";

test("src/api/schema.d.ts is up to date with openapi.json (run `npm run api:generate` if not)", async () => {
  const committed = (await readFile(schemaPath, "utf8")).replaceAll("\r\n", "\n");
  expect(committed === (await generate())).toBe(true);
});
