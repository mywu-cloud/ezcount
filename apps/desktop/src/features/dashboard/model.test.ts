import { beforeEach, describe, expect, it } from "vitest";
import { loadMode, saveMode, todoText, trendBars } from "./model";

describe("dashboard", () => {
  it("words the reminders and where they lead", () => {
    expect(todoText({ kind: "to_approve", count: 2 })).toEqual({ text: "2 張傳票或單據等待審核", target: "journal", action: "去審核" });
    expect(todoText({ kind: "receivables_overdue", count: 1, amount: "52500.00" }).text).toBe("1 位客戶有逾期應收 NT$ 52,500");
    expect(todoText({ kind: "periods_open", count: 1, period: "2026-11" }).text).toBe("115/11 尚未關帳");
    expect(todoText({ kind: "periods_open", count: 3, period: "2026-09" }).text).toBe("3 個月尚未關帳（最早 115/09）");
    expect(todoText({ kind: "statement_lines_unmatched", count: 4 }).target).toBe("bank");
  });

  it("scales the trend bars to the largest amount", () => {
    const bars = trendBars([
      { month: "2026-11", income: "8000.00", expense: "2000.00", net: "6000.00" },
      { month: "2026-12", income: "0.00", expense: "-50.00", net: "50.00" },
    ]);
    expect(bars[0]).toMatchObject({ label: "11 月", incomeRatio: 1, expenseRatio: 0.25 });
    expect(bars[1]).toMatchObject({ incomeRatio: 0, expenseRatio: 0 });
    expect(trendBars([{ month: "2026-01", income: "0.00", expense: "0.00", net: "0.00" }])[0].incomeRatio).toBe(0);
  });

  describe("mode", () => {
    beforeEach(() => localStorage.clear());
    it("defaults to 專業 and is remembered per user", () => {
      expect(loadMode("u1")).toBe("pro");
      saveMode("u1", "simple");
      expect(loadMode("u1")).toBe("simple");
      expect(loadMode("u2")).toBe("pro");
      expect(loadMode(undefined)).toBe("pro");
    });
  });
});
