// Signs tax-parameter update packages for 小帳房 (Ed25519, see LittleLedger.Core.TaxParams.TaxParamPackage).
//
//   node tools/tax-params/sign.mjs keygen <dir>
//       Creates <dir>/tax-params-signing.pem (PRIVATE — keep offline, never commit) and prints
//       the key id and public key to paste into TaxParamSigningKeys.Production.
//   node tools/tax-params/sign.mjs sign <payload.json> <private.pem> <keyId> <out.lltax>
//       payload.json: {"packageId","issuedAt","description","params":[{key,value,effectiveFrom,effectiveTo?,source}]}
//       Values must be JSON strings for numbers ("0.05"), never JSON numbers.
import { createPrivateKey, createPublicKey, generateKeyPairSync, sign } from "node:crypto";
import { mkdirSync, readFileSync, writeFileSync } from "node:fs";
import { join } from "node:path";

const [command, ...args] = process.argv.slice(2);

function rawPublicKey(publicKey) {
  return Buffer.from(publicKey.export({ format: "jwk" }).x, "base64url");
}

if (command === "keygen") {
  const [dir] = args;
  if (!dir) throw new Error("usage: keygen <dir>");
  mkdirSync(dir, { recursive: true });
  const { privateKey, publicKey } = generateKeyPairSync("ed25519");
  const path = join(dir, "tax-params-signing.pem");
  writeFileSync(path, privateKey.export({ format: "pem", type: "pkcs8" }), { mode: 0o600, flag: "wx" });
  const raw = rawPublicKey(publicKey);
  console.log(`Private key: ${path} (keep it offline)`);
  console.log(`Key id (suggested): tw-${new Date().getFullYear()}`);
  console.log(`Public key (base64): ${raw.toString("base64")}`);
} else if (command === "sign") {
  const [payloadPath, keyPath, keyId, outPath] = args;
  if (!outPath) throw new Error("usage: sign <payload.json> <private.pem> <keyId> <out.lltax>");
  const payload = readFileSync(payloadPath);
  const parsed = JSON.parse(payload.toString("utf8"));
  for (const p of parsed.params ?? []) {
    if (typeof p.value === "number") throw new Error(`${p.key}: write numbers as strings, e.g. "0.05"`);
  }
  const privateKey = createPrivateKey(readFileSync(keyPath));
  const signature = sign(null, payload, privateKey);
  const envelope = { keyId, payload: payload.toString("base64"), signature: signature.toString("base64") };
  writeFileSync(outPath, JSON.stringify(envelope, null, 2) + "\n");
  console.log(`Signed ${parsed.packageId} → ${outPath}`);
  console.log(`Public key (base64): ${rawPublicKey(createPublicKey(privateKey)).toString("base64")}`);
} else {
  console.error("usage: sign.mjs keygen <dir> | sign <payload.json> <private.pem> <keyId> <out.lltax>");
  process.exit(2);
}
