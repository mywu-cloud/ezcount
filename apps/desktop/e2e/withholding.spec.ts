import { expect, test } from "@playwright/test";

/** B6: a 9A payment with tax and NHI supplement withheld. Runs after the setup wizard spec. */
test("付款給會計師並扣繳", async ({ page }) => {
  await page.goto("/");
  await page.getByLabel(/^帳號/).fill("admin");
  await page.getByLabel(/^密碼/).fill("admin-pass-123");
  await page.keyboard.press("Enter");
  await page.getByRole("button", { name: "扣繳與補充保費" }).click();

  await page.getByLabel(/^所得類別/).selectOption("professional");
  await page.getByLabel(/^所得人姓名/).fill("林會計師");
  await page.getByLabel(/^身分證統一編號/).fill("a123456789");
  await page.getByLabel(/^地址/).fill("臺北市中正區重慶南路一段 2 號");
  await page.getByLabel(/^給付總額/).fill("30000");
  const calc = page.getByRole("complementary", { name: "扣繳試算" });
  await expect(calc).toContainText("NT$ 3,000");
  await expect(calc).toContainText("NT$ 633");
  await expect(calc).toContainText("NT$ 26,367");
  await expect(page.getByRole("status", { name: "傳票預覽" })).toContainText("貸　代扣所得稅NT$ 3,000");

  // 9A needs the 業別代號 for the 扣繳憑單.
  await page.getByRole("button", { name: "付款並記錄" }).click();
  await expect(page.getByText("請選擇業別代號。")).toBeVisible();
  await page.getByLabel(/^業別代號/).selectOption("11");
  await page.getByRole("button", { name: "付款並記錄" }).click();
  await expect(page.getByText(/已記錄 P\d{10}：實付 NT\$ 26,367/)).toBeVisible();
  const row = page.getByRole("table", { name: "扣繳紀錄" }).getByRole("row").filter({ hasText: "林會計師" }).first();
  await expect(row).toContainText("A12****789");
  await expect(row).not.toContainText("A123456789");
  await expect(row).toContainText("9A");

  // Year-end media file: the wizard company's address is longer than the 26 characters the file allows,
  // so the problems are listed instead of a broken file.
  const media = page.getByRole("form", { name: "年度扣繳媒體檔" });
  await media.getByLabel(/^稽徵機關/).selectOption("E02");
  await media.getByLabel(/^聯絡人/).fill("陳會計");
  await media.getByLabel(/^聯絡電話/).fill("07-1234567");
  await media.getByRole("button", { name: "下載媒體檔" }).click();
  await expect(media).toContainText("申報單位地址最多 26 個字");
});
