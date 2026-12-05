// Smoke test for a built or installed sidecar binary:
//   node scripts/smoke-sidecar.mjs <path-to-littleledger-server>
// Checks: ready line on stdout, health 200 with the token, 401 without it,
// and a clean exit after "shutdown" is written to stdin.
import { spawn } from "node:child_process";
import { mkdtempSync, rmSync } from "node:fs";
import { tmpdir } from "node:os";
import { join } from "node:path";
import { createInterface } from "node:readline";

const exe = process.argv[2];
if (!exe) {
  console.error("usage: smoke-sidecar.mjs <path-to-littleledger-server>");
  process.exit(2);
}

const fail = (msg) => {
  console.error(`✗ ${msg}`);
  child.kill();
  process.exit(1);
};

// Use a throwaway data directory so the check never touches real books.
const dataDir = mkdtempSync(join(tmpdir(), "ll-smoke-"));
const child = spawn(exe, ["--sidecar"], {
  stdio: ["pipe", "pipe", "inherit"],
  env: { ...process.env, Storage__DataDirectory: dataDir },
});
const exited = new Promise((resolve) => child.on("exit", (code) => resolve(code)));
const timer = setTimeout(() => fail("no ready line within 30 s"), 30_000);

const lines = createInterface({ input: child.stdout });
const ready = await new Promise((resolve) => {
  lines.on("line", (line) => {
    if (line.startsWith("LITTLELEDGER_READY ")) resolve(JSON.parse(line.slice("LITTLELEDGER_READY ".length)));
  });
});
clearTimeout(timer);
console.log(`✓ ready on 127.0.0.1:${ready.port}`);

const url = `http://127.0.0.1:${ready.port}/api/v1/health`;
const ok = await fetch(url, { headers: { "X-LittleLedger-Token": ready.token } });
if (ok.status !== 200) fail(`health with token returned ${ok.status}`);
const body = await ok.json();
if (body.status !== "ok") fail(`unexpected health body ${JSON.stringify(body)}`);
console.log(`✓ health ok (${body.product} ${body.version})`);

const setup = await fetch(`http://127.0.0.1:${ready.port}/api/v1/setup/status`, {
  headers: { "X-LittleLedger-Token": ready.token },
});
if (setup.status !== 200) fail(`setup status returned ${setup.status}`);
const status = await setup.json();
if (status.needsAdmin !== true || status.edition !== "trial") fail(`unexpected setup status ${JSON.stringify(status)}`);
console.log("✓ system database migrated (setup status: needs admin, trial)");

// End to end through an encrypted company book with the platform key store
// (DPAPI on Windows, Keychain on macOS): setup → company → chart → backup → sandbox.
let access = "";
async function api(method, path, body) {
  const headers = { "X-LittleLedger-Token": ready.token, "Content-Type": "application/json" };
  if (access) headers.Authorization = `Bearer ${access}`;
  const res = await fetch(`http://127.0.0.1:${ready.port}/api/v1${path}`, {
    method,
    headers,
    body: body === undefined ? undefined : JSON.stringify(body),
  });
  const text = await res.text();
  if (!res.ok) fail(`${method} ${path} returned ${res.status}: ${text}`);
  return text ? JSON.parse(text) : null;
}
const admin = await api("POST", "/setup/admin", { username: "smoke", displayName: "Smoke", password: "smoke-pass-123" });
access = admin.accessToken;
const company = await api("POST", "/companies", {
  name: "煙霧測試有限公司", shortName: "煙霧", taxId: "22099131", orgType: "company", vatType: "general_401", startPeriod: "2026-01",
});
const imported = await api("POST", `/companies/${company.id}/accounts/import-template`, { template: "company" });
await api("PUT", `/companies/${company.id}/backup-settings`, { password: "backup-pass-123" });
const backup = await api("POST", `/companies/${company.id}/backups`, {});
const sandbox = await api("POST", `/companies/${company.id}/backups/${backup.id}/restore-sandbox`, {});
const sandboxAccounts = await api("GET", `/companies/${sandbox.sandboxCompanyId}/accounts`);
if (sandboxAccounts.length !== imported.imported) fail(`sandbox has ${sandboxAccounts.length} accounts, expected ${imported.imported}`);
console.log(`✓ encrypted book, backup and sandbox restore work (${imported.imported} accounts)`);
access = "";

const denied = await fetch(url);
if (denied.status !== 401) fail(`health without token returned ${denied.status}`);
console.log("✓ request without token rejected (401)");

child.stdin.write("shutdown\n");
const code = await Promise.race([exited, new Promise((r) => setTimeout(() => r("timeout"), 10_000))]);
if (code === "timeout") fail("sidecar did not exit within 10 s of shutdown");
if (code !== 0) fail(`sidecar exited with code ${code}`);
console.log("✓ sidecar exited cleanly after shutdown");
rmSync(dataDir, { recursive: true, force: true });
