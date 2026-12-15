// Development licence files for 小帳房 (T2, see LittleLedger.Core.Licensing.LicenseFile).
//
//   node tools/license/license.mjs keygen <dir outside the repository>
//       Creates <dir>/license-signing.pem (PRIVATE — never commit, never share) and prints the
//       setting that makes a Debug build trust it:
//         Licensing__DevelopmentPublicKey=<keyId>:<base64 public key>
//       Release builds ignore that setting; only keys compiled into LicenseSigningKeys.Production
//       unlock a shipped app, and those are made by the publisher on an offline machine.
//
//   node tools/license/license.mjs issue <private.pem> <keyId> --licensee <name> [--edition business]
//       [--seats 5] [--books 1] [--tax-id 12345678] [--expires 2027-12-31] [--updates-until 2027-12-31]
//       [--id LL-DEV-0001] --out <file.lllic>
//       --expires omitted = 買斷制 (perpetual).
import { createPrivateKey, generateKeyPairSync, sign } from "node:crypto";
import { existsSync, mkdirSync, readFileSync, writeFileSync } from "node:fs";
import { dirname, join, relative, resolve } from "node:path";
import { fileURLToPath } from "node:url";

// The repository is two levels up only when this file sits in a git checkout; a copy downloaded on
// its own (e.g. to ~/Downloads) has no repository to protect.
const candidate = resolve(dirname(fileURLToPath(import.meta.url)), "..", "..");
const repoRoot = existsSync(join(candidate, ".git")) ? candidate : null;
const insideRepo = (path) => {
  if (!repoRoot) return false;
  const rel = relative(repoRoot, resolve(path));
  return rel === "" || (!rel.startsWith("..") && !rel.startsWith("/") && !/^[A-Za-z]:/.test(rel));
};

const [command, ...args] = process.argv.slice(2);

function option(name, fallback) {
  const i = args.indexOf(`--${name}`);
  if (i < 0) return fallback;
  const value = args[i + 1];
  if (value === undefined || value.startsWith("--")) throw new Error(`--${name} needs a value`);
  return value;
}

const isDate = (s) => /^\d{4}-\d{2}-\d{2}$/.test(s);

if (command === "keygen") {
  const [dir] = args;
  if (!dir) throw new Error("usage: keygen <dir outside the repository>");
  if (insideRepo(dir)) throw new Error("Keep signing keys outside the repository (e.g. ~/.littleledger-keys).");
  mkdirSync(dir, { recursive: true });
  const path = join(dir, "license-signing.pem");
  if (existsSync(path)) throw new Error(`${path} already exists; not overwriting it.`);
  const { privateKey, publicKey } = generateKeyPairSync("ed25519");
  writeFileSync(path, privateKey.export({ format: "pem", type: "pkcs8" }), { mode: 0o600, flag: "wx" });
  const raw = Buffer.from(publicKey.export({ format: "jwk" }).x, "base64url").toString("base64");
  const keyId = `dev-${new Date().toISOString().slice(0, 10)}`;
  console.log(`Private key: ${path} (keep it to yourself)`);
  console.log(`Key id: ${keyId}`);
  console.log("For a Debug build, set:");
  console.log(`  Licensing__DevelopmentPublicKey=${keyId}:${raw}`);
} else if (command === "issue") {
  const [keyPath, keyId] = args;
  if (!keyPath || !keyId || keyId.startsWith("--")) throw new Error("usage: issue <private.pem> <keyId> --licensee <name> --out <file.lllic> [options]");
  const out = option("out");
  const licensee = option("licensee");
  if (!out || !licensee) throw new Error("--out and --licensee are required");
  if (insideRepo(out)) throw new Error("Write licence files outside the repository.");
  const edition = option("edition", "business");
  if (!["personal", "business", "pro"].includes(edition)) throw new Error("--edition must be personal, business or pro");
  const seats = Number(option("seats", "5"));
  const books = Number(option("books", "1"));
  if (!Number.isInteger(seats) || seats < 1 || !Number.isInteger(books) || books < 1) throw new Error("--seats and --books must be whole numbers ≥ 1");
  const expiresAt = option("expires", null);
  const updatesUntil = option("updates-until", null);
  for (const d of [expiresAt, updatesUntil]) if (d !== null && !isDate(d)) throw new Error(`dates are YYYY-MM-DD: ${d}`);
  const taxId = option("tax-id", null);
  const payload = Buffer.from(
    JSON.stringify({
      licenseId: option("id", `LL-DEV-${Date.now()}`),
      edition,
      licensee,
      taxId,
      seats,
      books,
      issuedAt: new Date().toISOString(),
      expiresAt,
      updatesUntil,
    }),
    "utf8",
  );
  const signature = sign(null, payload, createPrivateKey(readFileSync(keyPath)));
  const envelope = { keyId, payload: payload.toString("base64"), signature: signature.toString("base64") };
  writeFileSync(out, JSON.stringify(envelope));
  console.log(`Wrote ${out} (${edition}, ${seats} seats, ${books} books${expiresAt ? `, expires ${expiresAt}` : ", perpetual"})`);
} else {
  console.log("usage: license.mjs keygen <dir> | issue <private.pem> <keyId> --licensee <name> --out <file.lllic> [options]");
  process.exit(command ? 1 : 0);
}
