/**
 * 民國日期 (06-taiwan-compliance.md 民國日期輸入): accepts 1151205, 115/12/05, 115-12-05,
 * 2026/12/05 and 2026-12-05; the API always receives ISO dates.
 */
const ROC_OFFSET = 1911;

function iso(year: number, month: number, day: number): string | null {
  if (month < 1 || month > 12 || day < 1) return null;
  const d = new Date(Date.UTC(year, month - 1, day));
  if (d.getUTCFullYear() !== year || d.getUTCMonth() !== month - 1 || d.getUTCDate() !== day) return null;
  return `${String(year).padStart(4, "0")}-${String(month).padStart(2, "0")}-${String(day).padStart(2, "0")}`;
}

/** Year as typed: 3 digits or fewer = 民國, 4 digits = 西元. */
function toAd(year: string): number {
  const y = Number(year);
  return year.length === 4 ? y : y + ROC_OFFSET;
}

export function parseDateInput(input: string): string | null {
  const s = input.trim();
  let m = /^(\d{2,3})(\d{2})(\d{2})$/.exec(s);
  if (m && s.length === 7) return iso(Number(m[1]) + ROC_OFFSET, Number(m[2]), Number(m[3]));
  m = /^(\d{1,4})[/-](\d{1,2})[/-](\d{1,2})$/.exec(s);
  if (m) return iso(toAd(m[1]), Number(m[2]), Number(m[3]));
  return null;
}

/** "2026-12-05" → "115/12/05" */
export function formatRoc(isoDate: string): string {
  const [y, m, d] = isoDate.split("-");
  return `${Number(y) - ROC_OFFSET}/${m}/${d}`;
}

/** Month input for the start period: 115/01, 11501, 2026-01, 2026/01 → "2026-01". */
export function parseMonthInput(input: string): string | null {
  const s = input.trim();
  let m = /^(\d{3})(\d{2})$/.exec(s);
  if (!m) m = /^(\d{1,4})[/-](\d{1,2})$/.exec(s);
  if (!m) return null;
  const year = m[1].length === 4 ? Number(m[1]) : Number(m[1]) + ROC_OFFSET;
  const month = Number(m[2]);
  if (month < 1 || month > 12 || year < 1912) return null;
  return `${year}-${String(month).padStart(2, "0")}`;
}

/** "2026-01" → "115/01" */
export function formatRocMonth(isoMonth: string): string {
  const [y, m] = isoMonth.split("-");
  return `${Number(y) - ROC_OFFSET}/${m}`;
}

/** An instant (ISO 8601 with offset) in local time: "115/12/05 14:03". */
export function formatRocDateTime(isoInstant: string): string {
  const d = new Date(isoInstant);
  const p = (n: number) => String(n).padStart(2, "0");
  return `${d.getFullYear() - ROC_OFFSET}/${p(d.getMonth() + 1)}/${p(d.getDate())} ${p(d.getHours())}:${p(d.getMinutes())}`;
}
