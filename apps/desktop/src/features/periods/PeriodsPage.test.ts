import { describe, expect, it } from "vitest";
import type { AccountingPeriod } from "../../api/types";
import { periodNoticeText } from "../../app/AppShell";
import { lastClosed, nextToClose } from "./PeriodsPage";

const p = (period: string, status: "open" | "closed"): AccountingPeriod => ({
  period, status, isFiscalYearEnd: period.endsWith("-12"), closedAt: null, closedByName: null, reopenedAt: null,
  reopenedByName: null, reopenReason: null, closingEntryId: null, closingEntryNo: null, unpostedEntries: 0, unpostedDocuments: 0,
});

describe("periods", () => {
  // The API lists the newest month first.
  const list = [p("2026-11", "open"), p("2026-10", "open"), p("2026-09", "closed"), p("2026-08", "closed")];

  it("closes the oldest open month next and reopens the newest closed month", () => {
    expect(nextToClose(list)?.period).toBe("2026-10");
    expect(lastClosed(list)?.period).toBe("2026-09");
    expect(nextToClose([p("2026-01", "closed")])).toBeUndefined();
    expect(lastClosed([p("2026-01", "open")])).toBeUndefined();
  });

  it("words the close broadcast in 民國 months", () => {
    const e = { period: "2026-11", userId: "u", displayName: "陳會計" };
    expect(periodNoticeText("closing", e)).toContain("陳會計 正在關帳 115/11");
    expect(periodNoticeText("closed", e)).toBe("115/11 已由 陳會計 關帳，這個月的資料改為唯讀。");
    expect(periodNoticeText("reopened", e)).toContain("反關帳");
  });
});
