// Fails when a package's line coverage in a Cobertura report is below the threshold.
//   node tools/check-coverage.mjs <coverage.cobertura.xml> <package> <min-percent>
import { readFileSync } from "node:fs";

const [file, pkg, min] = process.argv.slice(2);
const xml = readFileSync(file, "utf8");
const escaped = pkg.replace(/[.*+?^${}()|[\]\\]/g, "\\$&");
const match = new RegExp(`<package name="${escaped}" line-rate="([\\d.]+)"`).exec(xml);
if (!match) {
  console.error(`✗ package ${pkg} not found in ${file}`);
  process.exit(1);
}
const percent = Math.round(Number(match[1]) * 1000) / 10;
if (!(percent >= Number(min))) {
  console.error(`✗ ${pkg} line coverage ${percent}% is below ${min}%`);
  process.exit(1);
}
console.log(`✓ ${pkg} line coverage ${percent}% (minimum ${min}%)`);
