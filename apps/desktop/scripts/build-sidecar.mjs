// Publishes the .NET API as a self-contained single file and places it where Tauri
// expects the sidecar: src-tauri/binaries/littleledger-server-<target-triple>[.exe]
//
//   pnpm sidecar            Debug build (used by `tauri dev`)
//   pnpm sidecar --release  Release build (used by `tauri build`)
//
// Env overrides: TAURI_TARGET_TRIPLE (cross builds), LL_DOTNET_RID (non-standard RIDs).
import { execFileSync } from "node:child_process";
import { copyFileSync, chmodSync, mkdirSync, mkdtempSync, rmSync } from "node:fs";
import { tmpdir } from "node:os";
import { dirname, join, resolve } from "node:path";
import { fileURLToPath } from "node:url";

const here = dirname(fileURLToPath(import.meta.url));
const repo = resolve(here, "../../..");
const project = join(repo, "server/src/LittleLedger.Api/LittleLedger.Api.csproj");
const binDir = resolve(here, "../src-tauri/binaries");
const release = process.argv.includes("--release");

const RIDS = {
  "x86_64-pc-windows-msvc": "win-x64",
  "aarch64-pc-windows-msvc": "win-arm64",
  "x86_64-apple-darwin": "osx-x64",
  "aarch64-apple-darwin": "osx-arm64",
  "x86_64-unknown-linux-gnu": "linux-x64",
  "aarch64-unknown-linux-gnu": "linux-arm64",
};

const triple =
  process.env.TAURI_TARGET_TRIPLE ||
  /host: (\S+)/.exec(execFileSync("rustc", ["-vV"], { encoding: "utf8" }))?.[1];
if (!triple) throw new Error("Could not determine the Rust target triple.");
const rid = process.env.LL_DOTNET_RID || RIDS[triple];
if (!rid) throw new Error(`No .NET runtime identifier for ${triple}; set LL_DOTNET_RID.`);

const exe = triple.includes("windows") ? ".exe" : "";
const out = mkdtempSync(join(tmpdir(), "ll-sidecar-"));
try {
  console.log(`Publishing littleledger-server (${release ? "Release" : "Debug"}, ${rid})…`);
  execFileSync(
    "dotnet",
    [
      "publish", project,
      "-c", release ? "Release" : "Debug",
      "-r", rid,
      "-p:SidecarPublish=true",
      "-o", out,
      "--nologo",
    ],
    { stdio: "inherit" },
  );
  mkdirSync(binDir, { recursive: true });
  const target = join(binDir, `littleledger-server-${triple}${exe}`);
  copyFileSync(join(out, `littleledger-server${exe}`), target);
  if (!exe) chmodSync(target, 0o755);
  console.log(`Sidecar ready: ${target}`);
} finally {
  rmSync(out, { recursive: true, force: true });
}
