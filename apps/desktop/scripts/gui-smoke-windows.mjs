// GUI smoke test of the installed Windows app (B11): the real Tauri window with its
// WebView2, the sidecar it starts, login, the live-update connection, and that closing
// the window stops the API. Playwright attaches to WebView2 over the DevTools protocol, so the
// app must be the test build whose window config adds --remote-debugging-port=9333 (Package
// workflow); WEBVIEW2_ADDITIONAL_BROWSER_ARGUMENTS does not reach Tauri's WebView2.
//
//   node scripts/gui-smoke-windows.mjs <littleledger.exe> <data-dir seeded by upgrade-check.mjs>
import { execFileSync, spawn } from "node:child_process";
import { chromium } from "@playwright/test";

const [exe, dataDir] = process.argv.slice(2);
if (!exe || !dataDir) {
  console.error("usage: gui-smoke-windows.mjs <littleledger.exe> <data-dir>");
  process.exit(2);
}
const PORT = 9333;
const sleep = (ms) => new Promise((r) => setTimeout(r, ms));
const serverRunning = () => {
  try {
    return execFileSync("tasklist", ["/FI", "IMAGENAME eq littleledger-server.exe", "/NH"], { encoding: "utf8" }).includes("littleledger-server.exe");
  } catch {
    return false;
  }
};

const app = spawn(exe, [], {
  stdio: "inherit",
  env: { ...process.env, Storage__DataDirectory: dataDir },
});
let browser;
const fail = async (msg) => {
  console.error(`✗ ${msg}`);
  await browser?.close().catch(() => undefined);
  app.kill();
  try { execFileSync("taskkill", ["/F", "/IM", "littleledger-server.exe"]); } catch { /* already gone */ }
  process.exit(1);
};

for (let i = 0; i < 60 && !browser; i++) {
  await sleep(1000);
  browser = await chromium.connectOverCDP(`http://127.0.0.1:${PORT}`).catch(() => undefined);
}
if (!browser) await fail("WebView2 DevTools endpoint did not come up within 60 s");
// The window's page can show up a moment after the DevTools connection.
let page;
for (let i = 0; i < 60 && !page; i++) {
  page = browser.contexts().flatMap((c) => c.pages()).find((p) => !p.url().startsWith("devtools:"));
  if (!page) await sleep(500);
}
if (!page) await fail(`no page in the app window (contexts: ${browser.contexts().length})`);
console.log(`✓ app window open (${await page.title()})`);
const consoleLines = [];
page.on("console", (m) => consoleLines.push(`[${m.type()}] ${m.text()}`));

try {
  await page.getByLabel(/^帳號/).fill("upgrade", { timeout: 60_000 });
  await page.getByLabel(/^密碼/).fill("upgrade-pass-123");
  await page.keyboard.press("Enter");
  await page.locator('footer[data-live="on"]').waitFor({ timeout: 30_000 });
  await page.getByText("已連線").waitFor();
  console.log("✓ logged in through the sidecar; status bar 已連線 and live updates on");
} catch (err) {
  await page.screenshot({ path: "gui-smoke-failure.png" }).catch(() => undefined);
  console.error(consoleLines.join("\n"));
  await fail(`UI check failed: ${err.message}`);
}
await browser.close();

if (!serverRunning()) await fail("littleledger-server.exe is not running while the app is open");
// Without /F taskkill sends WM_CLOSE, like clicking the window's close button.
execFileSync("taskkill", ["/IM", "littleledger.exe"]);
for (let i = 0; i < 20 && serverRunning(); i++) await sleep(500);
if (serverRunning()) await fail("the API kept running 10 s after the window closed");
console.log("✓ closing the window stopped the API");
