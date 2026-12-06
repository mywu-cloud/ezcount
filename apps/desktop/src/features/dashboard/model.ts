import Decimal from "decimal.js";
import type { MonthFigures, Todo } from "../../api/types";
import { formatNtd } from "../../lib/money";
import { formatRocMonth } from "../../lib/rocDate";

/** Where a 待辦 takes the user. */
export type TodoTarget = "journal" | "receipts" | "aging" | "bank" | "periods";

export function todoText(t: Todo): { text: string; target: TodoTarget; action: string } {
  switch (t.kind) {
    case "to_approve":
      return { text: `${t.count} 張傳票或單據等待審核`, target: "journal", action: "去審核" };
    case "to_post":
      return { text: `${t.count} 張已審核、尚未過帳`, target: "journal", action: "去過帳" };
    case "drafts":
      return { text: `${t.count} 張草稿尚未送出`, target: "journal", action: "查看草稿" };
    case "receivables_overdue":
      return { text: `${t.count} 位客戶有逾期應收 ${formatNtd(t.amount ?? "0")}`, target: "aging", action: "查看帳齡" };
    case "statement_lines_unmatched":
      return { text: `${t.count} 筆銀行對帳單明細尚未配對`, target: "bank", action: "去對帳" };
    case "periods_open":
      return {
        text: t.count === 1 ? `${formatRocMonth(t.period ?? "")} 尚未關帳` : `${t.count} 個月尚未關帳（最早 ${formatRocMonth(t.period ?? "")}）`,
        target: "periods",
        action: "去關帳",
      };
  }
}

export interface Bar {
  month: string;
  label: string;
  income: string;
  expense: string;
  /** Bar heights as a share of the tallest bar, 0–1 (only for drawing). */
  incomeRatio: number;
  expenseRatio: number;
}

/** Scales the 收支趨勢 bars; amounts stay decimal strings, only the drawing ratio becomes a number. */
export function trendBars(trend: MonthFigures[]): Bar[] {
  const max = Decimal.max(1, ...trend.flatMap((m) => [new Decimal(m.income).abs(), new Decimal(m.expense).abs()]));
  return trend.map((m) => ({
    month: m.month,
    label: `${Number(m.month.slice(5))} 月`,
    income: m.income,
    expense: m.expense,
    incomeRatio: Decimal.max(0, new Decimal(m.income)).div(max).toNumber(),
    expenseRatio: Decimal.max(0, new Decimal(m.expense)).div(max).toNumber(),
  }));
}

export type Mode = "simple" | "pro";

const modeKey = (userId: string) => `ll.mode.${userId}`;

/** 簡易／專業模式 is a per-user display preference on this computer; it changes menus, not permissions. */
export function loadMode(userId: string | undefined): Mode {
  if (!userId) return "pro";
  try {
    return localStorage.getItem(modeKey(userId)) === "simple" ? "simple" : "pro";
  } catch {
    return "pro";
  }
}

export function saveMode(userId: string | undefined, mode: Mode): void {
  if (!userId) return;
  try {
    localStorage.setItem(modeKey(userId), mode);
  } catch {
    // Storage may be unavailable; the choice then lasts until the app closes.
  }
}
