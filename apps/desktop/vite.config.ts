/// <reference types="vitest/config" />
import { defineConfig } from "vite";
import react from "@vitejs/plugin-react";

const host = process.env.TAURI_DEV_HOST;

// Browser development and e2e tests: with VITE_API_URL="" the page calls its own origin and
// these paths are forwarded to the API (the API itself has no CORS outside sidecar mode).
const apiTarget = process.env.LL_API_PROXY ?? "http://127.0.0.1:5012";
const proxy = {
  "/api": { target: apiTarget, changeOrigin: true },
  "/hubs": { target: apiTarget, changeOrigin: true, ws: true },
};

// https://v2.tauri.app/start/frontend/vite/
export default defineConfig({
  plugins: [react()],
  clearScreen: false,
  server: {
    port: 1420,
    strictPort: true,
    host: host || false,
    hmr: host ? { protocol: "ws", host, port: 1421 } : undefined,
    watch: { ignored: ["**/src-tauri/**"] },
    proxy,
  },
  preview: { port: 1420, strictPort: true, proxy },
  envPrefix: ["VITE_", "TAURI_ENV_*"],
  build: {
    target: process.env.TAURI_ENV_PLATFORM === "windows" ? "chrome105" : "safari13",
    minify: !process.env.TAURI_ENV_DEBUG,
    sourcemap: !!process.env.TAURI_ENV_DEBUG,
  },
  test: {
    globals: true,
    environment: "jsdom",
    setupFiles: ["./src/test/setup.ts"],
    include: ["src/**/*.test.{ts,tsx}"],
    exclude: ["e2e/**", "node_modules/**"],
  },
});
