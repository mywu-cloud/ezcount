import { expect, test } from "@playwright/test";

/** B9: the home dashboard shows the cards, trend and reminders, and 簡易模式 trims the menu. */
test("首頁儀表板與模式切換", async ({ page }) => {
  await page.goto("/");
  await page.getByLabel(/^帳號/).fill("admin");
  await page.getByLabel(/^密碼/).fill("admin-pass-123");
  await page.keyboard.press("Enter");
  await expect(page.getByRole("heading", { level: 1, name: "首頁" })).toBeVisible();

  const cards = page.getByRole("region", { name: "金額摘要" });
  await expect(cards).toContainText("本月收入");
  await expect(cards).toContainText("應收未收");
  await expect(cards).toContainText(/已用 \d+／20 筆/); // the 4th card in the trial edition
  await expect(page.getByRole("heading", { name: "收支趨勢（近 6 個月）" })).toBeVisible();
  await expect(page.getByRole("heading", { name: "待辦提醒" })).toBeVisible();

  const menu = page.getByRole("navigation");
  await expect(menu.getByRole("button", { name: "傳票", exact: true })).toBeVisible();
  await page.getByRole("radio", { name: "簡易模式" }).check();
  await expect(menu.getByRole("button", { name: "傳票", exact: true })).toHaveCount(0);
  await expect(page.getByRole("button", { name: "＋傳票" })).toHaveCount(0);
  await page.getByRole("radio", { name: "專業模式" }).check();
  await expect(menu.getByRole("button", { name: "傳票", exact: true })).toBeVisible();
});
