import { defineConfig, devices } from "@playwright/test";
import { generateKeyPairSync } from "node:crypto";
import { mkdtempSync } from "node:fs";
import { tmpdir } from "node:os";
import { join } from "node:path";

/**
 * End-to-end tests in a browser against the real API (A7 驗收). Each run starts the API with
 * an empty data folder and serves the front end through Vite, which proxies /api and /hubs.
 * Locally without the bundled Chromium, set PW_CHANNEL=chrome to use an installed Chrome.
 */
const apiPort = Number(process.env.LL_E2E_API_PORT ?? 5199);
const dataDir = process.env.LL_E2E_DATA_DIR ?? mkdtempSync(join(tmpdir(), "littleledger-e2e-"));

// A throw-away licence key for this run (T3): the API (a Debug build) trusts its public half through
// Licensing__DevelopmentPublicKey, and trial-limit.spec.ts signs a licence file with the private half.
// Set once in the environment so the test workers, started after this file is read, use the same key.
if (!process.env.LL_E2E_LICENSE_KEY) {
  const { privateKey, publicKey } = generateKeyPairSync("ed25519");
  process.env.LL_E2E_LICENSE_KEY = privateKey.export({ format: "pem", type: "pkcs8" }).toString();
  process.env.LL_E2E_LICENSE_PUBLIC = Buffer.from(publicKey.export({ format: "jwk" }).x!, "base64url").toString("base64");
}

export default defineConfig({
  testDir: "./e2e",
  timeout: 120_000,
  expect: { timeout: 15_000 },
  fullyParallel: false,
  workers: 1,
  retries: process.env.CI ? 1 : 0,
  reporter: process.env.CI ? [["list"], ["html", { open: "never" }]] : "list",
  use: {
    baseURL: "http://127.0.0.1:1420",
    locale: "zh-TW",
    timezoneId: "Asia/Taipei",
    viewport: { width: 1280, height: 800 },
    trace: "retain-on-failure",
    screenshot: "only-on-failure",
  },
  // The setup wizard runs first on the empty data folder; the other specs use the admin and
  // company it creates (admin／admin-pass-123, one person, so no separation of duties).
  projects: [
    { name: "setup", testMatch: /setup-wizard\.spec\.ts/, use: { ...devices["Desktop Chrome"], channel: process.env.PW_CHANNEL || undefined } },
    {
      name: "chromium",
      testIgnore: [/setup-wizard\.spec\.ts/, /trial-limit\.spec\.ts/],
      dependencies: ["setup"],
      use: { ...devices["Desktop Chrome"], channel: process.env.PW_CHANNEL || undefined },
    },
    // Fills the trial to 20 and upgrades it, so it runs after everything else.
    {
      name: "trial-limit",
      testMatch: /trial-limit\.spec\.ts/,
      dependencies: ["chromium"],
      use: { ...devices["Desktop Chrome"], channel: process.env.PW_CHANNEL || undefined },
    },
  ],
  webServer: [
    {
      command: `dotnet run --project ../../server/src/LittleLedger.Api --no-launch-profile --urls http://127.0.0.1:${apiPort}`,
      url: `http://127.0.0.1:${apiPort}/api/v1/health`,
      timeout: 300_000,
      reuseExistingServer: false,
      stdout: "ignore",
      stderr: "pipe",
      env: {
        Storage__DataDirectory: dataDir,
        Storage__KeyStore: "file",
        Backup__SchedulerEnabled: "false",
        ASPNETCORE_ENVIRONMENT: "Development",
        Licensing__DevelopmentPublicKey: `e2e:${process.env.LL_E2E_LICENSE_PUBLIC}`,
      },
    },
    {
      command: "pnpm exec vite --host 127.0.0.1 --port 1420 --strictPort",
      url: "http://127.0.0.1:1420",
      timeout: 120_000,
      reuseExistingServer: false,
      env: { VITE_API_URL: "", LL_API_PROXY: `http://127.0.0.1:${apiPort}` },
    },
  ],
});
