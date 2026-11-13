import type { IncomingMessage } from "node:http";
import react from "@vitejs/plugin-react";
import { defineConfig, type Plugin } from "vitest/config";

// The dev server forwards /api and /health to the MCC API and adds the API token on the way, so the token never
// reaches browser code. Override with MCC_API_URL / MCC_API_TOKEN (the same variables `mcc` uses).
const apiUrl = process.env.MCC_API_URL ?? "http://localhost:5191";
const apiToken = process.env.MCC_API_TOKEN ?? "mcc-dev-token";
const port = 5173;
const ownOrigins = new Set([`http://localhost:${port}`, `http://127.0.0.1:${port}`]);

/** A request another website's page made (it would otherwise get the token added by the proxy). */
function isCrossSite(req: IncomingMessage): boolean {
  const site = req.headers["sec-fetch-site"];
  if (typeof site === "string" && site !== "same-origin" && site !== "none") {
    return true;
  }

  const origin = req.headers.origin;
  return typeof origin === "string" && !ownOrigins.has(origin);
}

/** Refuses cross-site requests to the API before they reach the proxy. */
function sameSiteApiOnly(): Plugin {
  const guard = (req: IncomingMessage, res: import("node:http").ServerResponse, next: () => void) => {
    if (req.url?.startsWith("/api") && isCrossSite(req)) {
      res.statusCode = 403;
      res.setHeader("Content-Type", "application/json");
      res.end(JSON.stringify({ title: "cross-site requests to the MCC API are refused", errors: [] }));
      return;
    }

    next();
  };

  return {
    name: "mcc-same-site-api-only",
    configureServer: (server) => void server.middlewares.use(guard),
    configurePreviewServer: (server) => void server.middlewares.use(guard),
  };
}

const proxy = {
  "/api": { target: apiUrl, changeOrigin: true, headers: { Authorization: `Bearer ${apiToken}` } },
  "/health": { target: apiUrl, changeOrigin: true },
};

export default defineConfig({
  plugins: [react(), sameSiteApiOnly()],
  server: { port, strictPort: true, proxy },
  preview: { port, strictPort: true, proxy },
  build: {
    rollupOptions: {
      // Libraries in their own files: they rarely change, so the browser keeps them cached between dashboard builds.
      output: {
        manualChunks: {
          react: ["react", "react-dom", "react-router"],
          mantine: ["@mantine/core", "@mantine/hooks"],
          query: ["@tanstack/react-query", "openapi-fetch"],
        },
      },
    },
  },
  test: {
    environment: "jsdom",
    setupFiles: ["./src/test/setup.ts"],
    css: false,
  },
});
