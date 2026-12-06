import { describe, expect, it } from "vitest";
import type { ReportDocument, ReportQuery } from "../../api/types";
import { formatReportAmount } from "../../lib/money";
import { cellText, drillOf, hasCents, reportUrl } from "./model";

const doc = (name: string, amounts: string[]): ReportDocument => ({
  name, title: "", companyName: "", periodText: "", from: "2026-01-01", to: "2026-12-31", landscape: false, balanced: true,
  columns: [{ key: "name", header: "項目", kind: "text" }, { key: "amount", header: "金額", kind: "amount" }],
  rows: amounts.map((a) => ({ cells: [{ text: "x" }, { amount: a }], style: "normal", level: 0 })),
});

const q: ReportQuery = {
  name: "income-statement", from: "2026-01-01", to: "2026-12-31", compare: "previous_year", includeZero: false, accountId: "a", partnerId: null,
};

describe("reports", () => {
  it("formats report figures like the PDF", () => {
    expect(formatReportAmount("-12345.00", false)).toBe("(12,345)");
    expect(formatReportAmount("1234.5", true)).toBe("1,234.50");
    expect(formatReportAmount("0.00", false)).toBe("0");
    expect(hasCents(doc("x", ["1.00", "2.00"]))).toBe(false);
    expect(hasCents(doc("x", ["1.00", "2.50"]))).toBe(true);
    expect(cellText({ amount: "33.33" }, { key: "p", header: "%", kind: "percent" }, false)).toBe("33.33");
  });

  it("builds the query for each report", () => {
    expect(reportUrl("c", q)).toBe("/companies/c/reports/income-statement?from=2026-01-01&to=2026-12-31&compare=previous_year");
    expect(reportUrl("c", { ...q, name: "subsidiary-ledger", includeZero: true }, "pdf")).toBe(
      "/companies/c/reports/subsidiary-ledger?from=2026-01-01&to=2026-12-31&includeZero=true&accountId=a&format=pdf",
    );
    expect(reportUrl("c", { ...q, name: "ar-aging" })).toBe("/companies/c/reports/ar-aging?to=2026-12-31");
  });

  it("drills from a figure to the ledger or the entry", () => {
    const d = doc("trial_balance", ["1.00"]);
    expect(drillOf(d, { ...d.rows[0], accountId: "acc" })).toEqual({
      kind: "ledger", accountId: "acc", partnerId: null, from: "2026-01-01", to: "2026-12-31",
    });
    expect(drillOf(d, { ...d.rows[0], accountId: "acc", drillFrom: "2026-04-01", drillTo: "2026-04-30" })).toMatchObject({ from: "2026-04-01" });
    expect(drillOf(d, { ...d.rows[0], entryId: "e" })).toEqual({ kind: "entry", entryId: "e" });
    expect(drillOf(doc("subsidiary_ledger", ["1.00"]), { ...d.rows[0], accountId: "acc" })).toBeNull();
    expect(drillOf(d, d.rows[0])).toBeNull();
  });
});

describe("report defaults", () => {
  it("leaves dates to the API until the user picks them", async () => {
    const { defaultQuery } = await import("./model");
    expect(reportUrl("c", defaultQuery())).toBe("/companies/c/reports/trial-balance?");
    expect(reportUrl("c", { ...defaultQuery("balance-sheet"), to: "2026-12-31", compare: "previous_period" })).toBe(
      "/companies/c/reports/balance-sheet?to=2026-12-31&compare=previous_period",
    );
  });
});
