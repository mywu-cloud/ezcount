import type { ReportCell, ReportColumn, ReportDocument, ReportName, ReportQuery, ReportRow } from "../../api/types";
import { anyCents, formatReportAmount } from "../../lib/money";

export const REPORT_GROUPS: { title: string; reports: { name: ReportName; label: string }[] }[] = [
  {
    title: "財務報表",
    reports: [
      { name: "trial-balance", label: "試算表" },
      { name: "balance-sheet", label: "資產負債表" },
      { name: "income-statement", label: "綜合損益表" },
    ],
  },
  {
    title: "帳簿",
    reports: [
      { name: "general-ledger", label: "總分類帳" },
      { name: "subsidiary-ledger", label: "明細分類帳" },
    ],
  },
  { title: "管理報表", reports: [{ name: "ar-aging", label: "應收帳款帳齡" }] },
];

/** Reports that can show a comparison column. */
export const canCompare = (name: ReportName) => name === "balance-sheet" || name === "income-statement";
/** Reports filtered by an account. */
export const usesAccount = (name: ReportName) => name === "general-ledger" || name === "subsidiary-ledger";
/** Reports that are a single date rather than a range (the balance sheet still uses from for 上期). */
export const isPointInTime = (name: ReportName) => name === "balance-sheet" || name === "ar-aging";

export const defaultQuery = (name: ReportName = "trial-balance"): ReportQuery => ({
  name, from: "", to: "", compare: "none", includeZero: false, accountId: null, partnerId: null,
});

export function reportUrl(companyId: string, q: ReportQuery, format?: "pdf" | "xlsx"): string {
  const p = new URLSearchParams();
  if (q.from && q.name !== "ar-aging") p.set("from", q.from);
  if (q.to) p.set("to", q.to);
  if (canCompare(q.name) && q.compare !== "none") p.set("compare", q.compare);
  if (q.includeZero) p.set("includeZero", "true");
  if (usesAccount(q.name) && q.accountId) p.set("accountId", q.accountId);
  if (usesAccount(q.name) && q.partnerId) p.set("partnerId", q.partnerId);
  if (format) p.set("format", format);
  return `/companies/${companyId}/reports/${q.name}?${p.toString()}`;
}

export function hasCents(doc: ReportDocument): boolean {
  const amounts = doc.rows.flatMap((r) =>
    r.cells.filter((c, i) => doc.columns[i]?.kind === "amount" && c.amount != null).map((c) => c.amount as string),
  );
  return anyCents(amounts);
}

export function cellText(cell: ReportCell, column: ReportColumn, cents: boolean): string {
  if (cell.amount != null) {
    return column.kind === "percent" ? formatReportAmount(cell.amount, true) : formatReportAmount(cell.amount, cents);
  }
  return cell.text ?? "";
}

/** Where a click on a row goes: a 傳票, or a 明細分類帳 for an account or a customer. */
export type Drill =
  | { kind: "entry"; entryId: string }
  | { kind: "ledger"; accountId: string | null; partnerId: string | null; from: string; to: string };

export function drillOf(doc: ReportDocument, row: ReportRow): Drill | null {
  if (row.entryId) return { kind: "entry", entryId: row.entryId };
  if (doc.name === "subsidiary_ledger") return null;
  if (row.accountId) {
    return { kind: "ledger", accountId: row.accountId, partnerId: null, from: row.drillFrom ?? doc.from, to: row.drillTo ?? doc.to };
  }
  if (row.partnerId) {
    // 帳齡 → that customer's lines up to the aging date, from the start of the fiscal year (the API's default).
    return { kind: "ledger", accountId: null, partnerId: row.partnerId, from: row.drillFrom ?? "", to: doc.to };
  }
  return null;
}
