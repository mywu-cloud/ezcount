// Upgrade check for installed builds (B11): data written by the old version must open
// unchanged in the new one — system database, encrypted company book (platform key
// store), attachments and the audit hash chain.
//
//   node scripts/upgrade-check.mjs seed   <littleledger-server> <data-dir>
//   node scripts/upgrade-check.mjs verify <littleledger-server> <data-dir> <expected-version>
//
// The data directory is left in place between the two runs (that is the point);
// delete it yourself afterwards.
import { spawn } from "node:child_process";
import { createInterface } from "node:readline";

const [mode, exe, dataDir, expectedVersion] = process.argv.slice(2);
if (!["seed", "verify"].includes(mode) || !exe || !dataDir || (mode === "verify" && !expectedVersion)) {
  console.error("usage: upgrade-check.mjs seed <server> <data-dir> | verify <server> <data-dir> <version>");
  process.exit(2);
}

const USER = { username: "upgrade", password: "upgrade-pass-123" };
const PDF = new TextEncoder().encode("%PDF-1.4\n% LittleLedger upgrade check\n%%EOF\n");

const child = spawn(exe, ["--sidecar"], { stdio: ["pipe", "pipe", "inherit"], env: { ...process.env, Storage__DataDirectory: dataDir } });
const exited = new Promise((resolve) => child.on("exit", (code) => resolve(code)));
const fail = (msg) => {
  console.error(`✗ ${msg}`);
  child.kill();
  process.exit(1);
};
const timer = setTimeout(() => fail("no ready line within 60 s"), 60_000);
const ready = await new Promise((resolve) => {
  createInterface({ input: child.stdout }).on("line", (line) => {
    if (line.startsWith("LITTLELEDGER_READY ")) resolve(JSON.parse(line.slice("LITTLELEDGER_READY ".length)));
  });
});
clearTimeout(timer);
const base = `http://127.0.0.1:${ready.port}/api/v1`;
let access = "";

async function api(method, path, body, { form, raw } = {}) {
  const headers = { "X-LittleLedger-Token": ready.token };
  if (access) headers.Authorization = `Bearer ${access}`;
  if (body !== undefined) headers["Content-Type"] = "application/json";
  const res = await fetch(base + path, { method, headers, body: form ?? (body === undefined ? undefined : JSON.stringify(body)) });
  if (!res.ok) fail(`${method} ${path} returned ${res.status}: ${await res.text()}`);
  if (raw) return new Uint8Array(await res.arrayBuffer());
  const text = await res.text();
  return text ? JSON.parse(text) : null;
}

const health = await api("GET", "/health");
console.log(`✓ ${mode}: ${health.product} ${health.version} on 127.0.0.1:${ready.port}`);
const today = new Date().toISOString().slice(0, 10);

if (mode === "seed") {
  const status = await api("GET", "/setup/status");
  if (status.needsAdmin !== true) fail("seed needs an empty data directory");
  access = (await api("POST", "/setup/admin", { ...USER, displayName: "Upgrade" })).accessToken;
  const company = await api("POST", "/companies", {
    name: "升級測試有限公司", shortName: "升級", taxId: "22099131", orgType: "company", vatType: "general_401", startPeriod: "2026-01",
  });
  await api("POST", `/companies/${company.id}/accounts/import-template`, { template: "company" });
  const entry = await api("POST", `/companies/${company.id}/quick-entries`, {
    kind: "expense", date: today, categoryCode: "rent", paymentMethod: "bank", amount: "25000.00", counterpartyName: "房東", note: "升級前",
  });
  const form = new FormData();
  form.append("file", new Blob([PDF], { type: "application/pdf" }), "租約.pdf");
  await api("POST", `/companies/${company.id}/quick-entries/${entry.id}/attachments`, undefined, { form });
  console.log(`✓ seeded company, quick entry ${entry.docNo} and an attachment`);
} else {
  if (health.version !== expectedVersion) fail(`API reports ${health.version}, expected ${expectedVersion}`);
  const status = await api("GET", "/setup/status");
  if (status.needsAdmin !== false) fail("the upgraded app lost the users (setup wizard would run again)");
  access = (await api("POST", "/auth/login", USER)).accessToken;
  const companies = await api("GET", "/companies");
  const company = companies.find((c) => c.name === "升級測試有限公司");
  if (!company) fail(`company missing after upgrade: ${JSON.stringify(companies)}`);
  const entries = await api("GET", `/companies/${company.id}/quick-entries`);
  const list = Array.isArray(entries) ? entries : entries.items;
  const entry = list?.find((e) => e.note === "升級前");
  if (!entry || entry.amount !== "25000.00") fail(`quick entry missing or changed: ${JSON.stringify(entries)}`);
  const { attachments } = await api("GET", `/companies/${company.id}/quick-entries/${entry.id}`);
  if (attachments.length !== 1) fail(`expected 1 attachment, got ${attachments.length}`);
  const content = await api("GET", `/companies/${company.id}/quick-entries/${entry.id}/attachments/${attachments[0].id}`, undefined, { raw: true });
  if (Buffer.compare(Buffer.from(content), Buffer.from(PDF)) !== 0) fail("attachment content changed");
  const trial = await api("GET", `/companies/${company.id}/trial-status`);
  if (trial.used !== 1) fail(`trial count is ${trial.used}, expected 1`);
  const audit = await api("GET", "/audit-log/verify");
  if (!audit.valid) fail(`audit chain broken after upgrade: ${audit.message}`);
  // The book is still writable with the new version.
  await api("POST", `/companies/${company.id}/quick-entries`, {
    kind: "expense", date: today, categoryCode: "rent", paymentMethod: "bank", amount: "100.00", note: "升級後",
  });
  console.log(`✓ verified: login, company book, ${entry.docNo}, attachment, trial count, audit chain (${audit.checked}), new write`);
}

child.stdin.write("shutdown\n");
const code = await Promise.race([exited, new Promise((r) => setTimeout(() => r("timeout"), 15_000))]);
if (code !== 0) fail(`sidecar did not exit cleanly (${code})`);
