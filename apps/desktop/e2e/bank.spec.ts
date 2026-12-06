import { expect, test, type Page } from "@playwright/test";

/**
 * B5 驗收: imported statement lines do not count toward the trial; a record created from a line
 * does. Runs after the setup wizard spec (admin／admin-pass-123, single user).
 */
const used = async (page: Page) => Number(/已用 (\d+)／20/.exec(await page.getByText(/已用 \d+／20 筆/).first().innerText())![1]);

test("匯入對帳單不計筆數，由明細建立的記錄計入", async ({ page }) => {
  await page.goto("/");
  await page.getByLabel(/^帳號/).fill("admin");
  await page.getByLabel(/^密碼/).fill("admin-pass-123");
  await page.keyboard.press("Enter");
  await expect(page.getByRole("heading", { level: 1, name: "首頁" })).toBeVisible();

  await page.getByRole("button", { name: "銀行對帳" }).click();
  await page.getByRole("button", { name: "＋ 新增銀行帳戶" }).click();
  await page.getByLabel(/^帳戶名稱/).fill("台銀活存");
  await page.getByLabel(/^銀行代碼/).fill("004");
  await page.getByLabel(/^帳號/).fill("123-45-678901");
  await page.getByRole("button", { name: "儲存" }).click();
  await expect(page.getByText("已儲存「台銀活存」（****8901）。")).toBeVisible();
  await expect(page.getByRole("table", { name: "銀行帳戶" })).toContainText("****8901");
  await expect(page.getByRole("table", { name: "銀行帳戶" })).not.toContainText("678901");

  const before = await used(page);
  const csv = "交易日期,摘要,支出金額,存入金額,餘額\n115/12/01,手續費,15,,\"99,985\"\n115/12/02,利息,,\"12\",\"99,997\"\n";
  await page.getByLabel("對帳單 CSV").setInputFiles({ name: "statement.csv", mimeType: "text/csv", buffer: Buffer.from(csv) });
  await expect(page.getByText(/匯入 2 筆，自動配對 0 筆。對帳單明細不計入試用版筆數。/)).toBeVisible();
  expect(await used(page)).toBe(before);

  const fee = page.getByRole("row").filter({ hasText: "手續費" });
  await expect(fee).toContainText("NT$ 15");
  await fee.getByRole("button", { name: "記一筆支出" }).click();
  await expect(page.getByRole("heading", { level: 1, name: "收支記帳" })).toBeVisible();
  await expect(page.getByText(/由對帳單建立：115\/12\/01　手續費/)).toBeVisible();
  await expect(page.getByLabel("金額", { exact: true })).toHaveValue("15.00");
  await page.getByRole("radio", { name: "其他" }).click();
  await expect(page.getByRole("status", { name: "分錄預覽" })).toContainText("貸　銀行存款NT$ 15");
  await page.getByRole("button", { name: "儲存（Enter）" }).click();

  // Back on the statement: the line is matched, the record counted once.
  await expect(page.getByRole("heading", { level: 1, name: "銀行帳戶與對帳" })).toBeVisible();
  await expect(page.getByRole("row").filter({ hasText: "手續費" })).toHaveCount(0);
  await expect(page.getByRole("row").filter({ hasText: "利息" })).toBeVisible();
  expect(await used(page)).toBe(before + 1);
  await page.getByLabel("只看未配對").uncheck();
  await expect(page.getByRole("row").filter({ hasText: "手續費" })).toContainText(/收支記錄 Q\d{10}/);
});
