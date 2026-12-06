import { readFileSync, statSync } from "node:fs";
import { expect, test } from "@playwright/test";

/**
 * B8: 報表中心 — the trial balance balances, a figure drills into its 明細分類帳 and on to the
 * 傳票, and coming back keeps the report; Excel and PDF download. Uses what the earlier specs posted.
 */
test("報表查詢、展開明細與匯出", async ({ page }) => {
  await page.goto("/");
  await page.getByLabel(/^帳號/).fill("admin");
  await page.getByLabel(/^密碼/).fill("admin-pass-123");
  await page.keyboard.press("Enter");
  await page.getByRole("button", { name: "報表", exact: true }).click();

  const tb = page.getByRole("table", { name: "試算表內容" });
  await expect(tb).toBeVisible();
  await expect(tb.getByRole("row").last()).toContainText("合計");
  await expect(page.getByText("借貸不平衡")).toHaveCount(0);

  // A figure in the trial balance opens that account's 明細分類帳 …
  await tb.getByTitle("展開明細分類帳").first().click();
  const ledger = page.getByRole("table", { name: "明細分類帳內容" });
  await expect(ledger).toBeVisible();
  await expect(page.getByRole("button", { name: "明細分類帳" })).toHaveAttribute("aria-current", "page");

  // … and an entry number there opens the 傳票; closing it comes back to the ledger.
  await ledger.getByTitle("開啟傳票").first().click();
  await expect(page.getByRole("heading", { name: /\d{10}/ })).toBeVisible();
  await expect(page.getByRole("button", { name: "報表", exact: true })).toHaveAttribute("aria-current", "page");
  await page.getByRole("button", { name: "回報表" }).click();
  await expect(page.getByRole("table", { name: "明細分類帳內容" })).toBeVisible();

  // Statements.
  await page.getByRole("button", { name: "資產負債表" }).click();
  await expect(page.getByRole("table", { name: "資產負債表內容" })).toContainText("負債及權益總計");
  await page.getByLabel("比較").selectOption("previous_year");
  await expect(page.getByRole("table", { name: "資產負債表內容" }).getByRole("columnheader")).toHaveCount(6);

  // Downloads.
  const [xlsx] = await Promise.all([page.waitForEvent("download"), page.getByRole("button", { name: "匯出 Excel" }).click()]);
  // (Headless Chromium drops non-ASCII download names; the API's file name is checked in ReportTests.)
  expect(statSync((await xlsx.path())!).size).toBeGreaterThan(1000);
  const [pdf] = await Promise.all([page.waitForEvent("download"), page.getByRole("button", { name: "匯出 PDF" }).click()]);
  const head = readFileSync((await pdf.path())!).subarray(0, 4).toString("ascii");
  expect(head).toBe("%PDF");
});
