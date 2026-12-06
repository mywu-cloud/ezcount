import Decimal from "decimal.js";

/**
 * Money on the client (CLAUDE.md rule 1): strings on the wire, decimal.js for arithmetic,
 * never JS numbers.
 */
Decimal.set({ rounding: Decimal.ROUND_HALF_UP });

/** "12,345.5" → "12345.50"; null when not a valid amount with at most 2 decimals. */
export function parseAmount(input: string): string | null {
  const s = input.trim().replace(/,/g, "");
  if (s === "") return null;
  if (!/^-?\d+(\.\d{1,2})?$/.test(s)) return null;
  return new Decimal(s).toFixed(2);
}

export function sum(amounts: (string | null | undefined)[]): string {
  return amounts.reduce<Decimal>((acc, a) => (a ? acc.plus(a) : acc), new Decimal(0)).toFixed(2);
}

export function subtract(a: string, b: string): string {
  return new Decimal(a).minus(b).toFixed(2);
}

export function isZero(a: string): boolean {
  return new Decimal(a).isZero();
}

/** NT$ 12,345 / NT$ 1,234.50 / NT$ (12,345) — negatives in parentheses, never red. */
export function formatNtd(amount: string): string {
  const d = new Decimal(amount);
  const abs = d.abs();
  const [int, frac] = abs.toFixed(2).split(".");
  const grouped = int.replace(/\B(?=(\d{3})+(?!\d))/g, ",");
  const text = frac === "00" ? grouped : `${grouped}.${frac}`;
  return d.isNegative() && !d.isZero() ? `NT$ (${text})` : `NT$ ${text}`;
}

/** Report figures (單位：新台幣元): 12,345 or 12,345.50, negatives (12,345); no NT$. */
export function formatReportAmount(amount: string, cents: boolean): string {
  const d = new Decimal(amount);
  const [int, frac] = d.abs().toFixed(cents ? 2 : 0).split(".");
  const grouped = int.replace(/\B(?=(\d{3})+(?!\d))/g, ",");
  const text = frac ? `${grouped}.${frac}` : grouped;
  return d.isNegative() && !d.isZero() ? `(${text})` : text;
}

/** Whether any amount has cents (then the whole report shows 2 places, as the PDF and Excel do). */
export function anyCents(amounts: string[]): boolean {
  return amounts.some((a) => !new Decimal(a).isInteger());
}
