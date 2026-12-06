import Decimal from "decimal.js";
import type { JournalLineDto, JournalTemplate } from "../../api/types";
import { parseAmount, subtract, sum } from "../../lib/money";

/** One editable row of the entry table. Amounts are kept as typed; parsed only when needed. */
export interface LineDraft {
  key: number;
  accountId: string;
  memo: string;
  debit: string;
  credit: string;
  /** 往來對象 (customer on 應收帳款 lines); "" when none. */
  partnerId: string;
}

let nextKey = 0;
export const newLine = (patch: Partial<LineDraft> = {}): LineDraft => ({
  key: ++nextKey,
  accountId: "",
  memo: "",
  debit: "",
  credit: "",
  partnerId: "",
  ...patch,
});

export const isBlank = (l: LineDraft) => !l.accountId && !l.memo.trim() && !l.debit.trim() && !l.credit.trim() && !l.partnerId;

/** Totals of the parsable amounts; the difference is debit − credit. */
export function totals(lines: LineDraft[]) {
  const debit = sum(lines.map((l) => parseAmount(l.debit)));
  const credit = sum(lines.map((l) => parseAmount(l.credit)));
  return { debit, credit, difference: subtract(debit, credit) };
}

/**
 * Ctrl+B 補平差額: put the amount that balances the entry on the given row, on the side that
 * is short. Returns the lines unchanged when already balanced.
 */
export function fillDifference(lines: LineDraft[], index: number): LineDraft[] {
  if (new Decimal(totals(lines).difference).isZero()) return lines;
  const others = totals(lines.filter((_, i) => i !== index));
  const diff = new Decimal(others.difference);
  if (diff.isZero()) return lines;
  const amount = diff.abs().toFixed(2);
  return lines.map((l, i) =>
    i !== index ? l : diff.isPositive() ? { ...l, debit: "", credit: amount } : { ...l, debit: amount, credit: "" },
  );
}

/** F3 複製上一列: account, memo and amounts of the row above. */
export function copyPrevious(lines: LineDraft[], index: number): LineDraft[] {
  if (index <= 0) return lines;
  const { accountId, memo, debit, credit, partnerId } = lines[index - 1];
  return lines.map((l, i) => (i === index ? { ...l, accountId, memo, debit, credit, partnerId } : l));
}

export interface LinePayload {
  accountId: string;
  memo: string | null;
  debit: string;
  credit: string;
  partnerId?: string | null;
}

/**
 * Rows to send (blank rows dropped) or the first problem found, worded for the user. Mirrors
 * the server's JournalEngine.ValidateLines; the server checks again.
 */
export function toPayload(lines: LineDraft[]): { lines: LinePayload[] } | { error: string } {
  const used = lines.map((l, i) => ({ l, n: i + 1 })).filter(({ l }) => !isBlank(l));
  if (used.length < 2) return { error: "一張傳票至少要有 2 列分錄（至少一借一貸）。" };
  const out: LinePayload[] = [];
  for (const { l, n } of used) {
    if (!l.accountId) return { error: `第 ${n} 列請選擇科目。` };
    const d = l.debit.trim() ? parseAmount(l.debit) : null;
    const c = l.credit.trim() ? parseAmount(l.credit) : null;
    if ((l.debit.trim() && !d) || (l.credit.trim() && !c)) return { error: `第 ${n} 列的金額格式不正確，請輸入數字，最多 2 位小數。` };
    if ((d && d.startsWith("-")) || (c && c.startsWith("-"))) return { error: `第 ${n} 列的金額不可為負數。要沖回請把金額放到另一邊。` };
    const dz = !d || new Decimal(d).isZero();
    const cz = !c || new Decimal(c).isZero();
    if (dz === cz) return { error: `第 ${n} 列請在借方或貸方擇一輸入金額。` };
    out.push({ accountId: l.accountId, memo: l.memo.trim() || null, debit: d ?? "0.00", credit: c ?? "0.00", partnerId: l.partnerId || null });
  }
  return { lines: out };
}

/** Lines of a saved entry or template back into editable rows ("0.00" shown as empty). */
export function fromDto(lines: (Pick<JournalLineDto, "accountId" | "memo" | "debit" | "credit"> & { partnerId?: string | null })[]): LineDraft[] {
  const amount = (a: string) => (new Decimal(a).isZero() ? "" : a);
  return lines.map((l) =>
    newLine({ accountId: l.accountId, memo: l.memo ?? "", debit: amount(l.debit), credit: amount(l.credit), partnerId: l.partnerId ?? "" }),
  );
}

/** Template lines may leave amounts open; a template saves whatever rows are filled in. */
export function toTemplateLines(lines: LineDraft[]): { lines: LinePayload[] } | { error: string } {
  const used = lines.map((l, i) => ({ l, n: i + 1 })).filter(({ l }) => !isBlank(l));
  if (used.length === 0) return { error: "範本至少要有 1 列分錄。" };
  const out: LinePayload[] = [];
  for (const { l, n } of used) {
    if (!l.accountId) return { error: `第 ${n} 列請選擇科目。` };
    const d = l.debit.trim() ? parseAmount(l.debit) : "0.00";
    const c = l.credit.trim() ? parseAmount(l.credit) : "0.00";
    if (!d || !c) return { error: `第 ${n} 列的金額格式不正確，請輸入數字，最多 2 位小數。` };
    out.push({ accountId: l.accountId, memo: l.memo.trim() || null, debit: d, credit: c });
  }
  return { lines: out };
}

export function applyTemplate(t: JournalTemplate): LineDraft[] {
  return fromDto(t.lines);
}

export const ENTRY_TYPE_NAMES = {
  receipt: "收入傳票",
  payment: "支出傳票",
  transfer: "轉帳傳票",
  opening: "期初開帳",
  closing: "結轉傳票",
} as const;

export const STATUS_NAMES = { draft: "草稿", pending: "待審核", posted: "已過帳", void: "已作廢" } as const;
