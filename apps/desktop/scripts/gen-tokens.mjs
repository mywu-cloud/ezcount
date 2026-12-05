// Generates src/styles/tokens.css from design/tokens.json.
// Run: pnpm tokens   (CI checks the committed file is up to date)
import { readFileSync, writeFileSync } from "node:fs";
import { dirname, resolve } from "node:path";
import { fileURLToPath } from "node:url";

const here = dirname(fileURLToPath(import.meta.url));
const src = resolve(here, "../../../design/tokens.json");
const out = resolve(here, "../src/styles/tokens.css");
const tokens = JSON.parse(readFileSync(src, "utf8"));

const ref = (v) => (typeof v === "string" ? v.replace(/^\{(.+)\}$/, "var(--color-$1)") : v);
const light = [];
const dark = [];
for (const t of tokens.color.tokens) {
  if (typeof t.value === "string") {
    light.push(`  --color-${t.name}: ${ref(t.value)};`);
  } else {
    light.push(`  --color-${t.name}: ${t.value.light};`);
    dark.push(`  --color-${t.name}: ${t.value.dark};`);
  }
}
const misc = [];
for (const [fam, value] of Object.entries(tokens.type.families)) misc.push(`  --font-${fam}: ${value};`);
for (const group of tokens.type.groups)
  for (const s of group.styles) {
    misc.push(`  --text-${s.name}-size: ${s.fontSize};`);
    misc.push(`  --text-${s.name}-line: ${s.lineHeight};`);
    misc.push(`  --text-${s.name}-weight: ${s.fontWeight};`);
  }
for (const t of tokens.spacing.tokens) misc.push(`  --${t.name}: ${t.value};`);
for (const t of tokens.radius.tokens) misc.push(`  --${t.name}: ${t.value};`);

const css = `/* Generated from design/tokens.json by scripts/gen-tokens.mjs. Do not edit by hand. */
:root,
[data-theme="light"] {
${light.join("\n")}
}

[data-theme="dark"] {
${dark.join("\n")}
}

:root {
${misc.join("\n")}
}
`;
if (process.argv.includes("--check")) {
  const current = readFileSync(out, "utf8").replace(/\r\n/g, "\n");
  if (current !== css) {
    console.error("tokens.css is out of date. Run `pnpm tokens`.");
    process.exit(1);
  }
} else {
  writeFileSync(out, css);
  console.log(`Wrote ${out}`);
}
