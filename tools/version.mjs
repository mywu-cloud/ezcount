// The app version lives in five files that must agree (the MSI upgrade and the
// API's /health both depend on it):
//
//   node tools/version.mjs check          fail when they differ (CI)
//   node tools/version.mjs set 0.2.0      write the version everywhere
//   node tools/version.mjs get            print it
import { readFileSync, writeFileSync } from "node:fs";
import { dirname, join, resolve } from "node:path";
import { fileURLToPath } from "node:url";

const repo = resolve(dirname(fileURLToPath(import.meta.url)), "..");
const SEMVER = /^\d+\.\d+\.\d+$/;

/** Each place: file, a regex whose group 2 is the version, and a label. */
const PLACES = [
  { file: "apps/desktop/package.json", re: /^(\s*"version":\s*")([^"]+)(")/m },
  { file: "apps/desktop/src-tauri/tauri.conf.json", re: /^(\s*"version":\s*")([^"]+)(")/m },
  { file: "apps/desktop/src-tauri/Cargo.toml", re: /^(\[package\][^[]*?\nversion\s*=\s*")([^"]+)(")/m },
  { file: "apps/desktop/src-tauri/Cargo.lock", re: /^(name = "littleledger"\r?\nversion = ")([^"]+)(")/m },
  { file: "server/src/LittleLedger.Core/ProductInfo.cs", re: /^(\s*public const string Version = ")([^"]+)(")/m },
];

function read() {
  return PLACES.map((p) => {
    const path = join(repo, p.file);
    const text = readFileSync(path, "utf8");
    const m = p.re.exec(text);
    if (!m) throw new Error(`version not found in ${p.file}`);
    return { ...p, path, text, version: m[2] };
  });
}

const [command, arg] = process.argv.slice(2);
const places = read();

if (command === "get") {
  console.log(places[0].version);
} else if (command === "check") {
  const versions = new Set(places.map((p) => p.version));
  if (versions.size !== 1 || !SEMVER.test(places[0].version)) {
    for (const p of places) console.error(`  ${p.version.padEnd(10)} ${p.file}`);
    console.error("✗ versions differ or are not x.y.z; run: node tools/version.mjs set <x.y.z>");
    process.exit(1);
  }
  console.log(`✓ version ${places[0].version} in ${places.length} files`);
} else if (command === "set" && arg && SEMVER.test(arg)) {
  for (const p of places) writeFileSync(p.path, p.text.replace(p.re, `$1${arg}$3`));
  console.log(`✓ version set to ${arg}`);
} else {
  console.error("usage: node tools/version.mjs check | get | set <x.y.z>");
  process.exit(2);
}
