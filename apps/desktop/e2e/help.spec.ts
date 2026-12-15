import { expect, test } from "@playwright/test";

/** 使用說明與常見問題: menu page with search, F1 over the current screen, and a step's shortcut. */
test("使用說明與常見問題", async ({ page }) => {
  await page.goto("/");
  await page.getByLabel(/^帳號/).fill("admin");
  await page.getByLabel(/^密碼/).fill("admin-pass-123");
  await page.keyboard.press("Enter");
  await expect(page.locator(".shell-logo img")).toBeVisible();

  await page.getByRole("navigation", { name: "主選單" }).getByRole("button", { name: "使用說明", exact: true }).click();
  await expect(page.getByRole("heading", { name: "使用說明與常見問題" })).toBeVisible();
  await page.getByLabel("搜尋說明").fill("Ctrl+B");
  await expect(page.locator(".help-search [role=status]")).toContainText("找到 1 個步驟");
  await expect(page.getByRole("heading", { name: "需要時改用傳票" })).toBeVisible();

  await page.getByLabel("搜尋說明").fill("20 筆");
  await expect(page.getByText("記滿 20 筆後資料會不見嗎？")).toBeVisible();
  await expect(page.getByText("查詢、列印、匯出、修改草稿")).toBeVisible(); // answers open while searching

  // F1 opens help on top of another screen; Esc closes it and the screen is still there.
  await page.getByRole("navigation", { name: "主選單" }).getByRole("button", { name: "報表", exact: true }).click();
  await page.keyboard.press("F1");
  const dialog = page.getByRole("dialog", { name: "使用說明與常見問題" });
  await expect(dialog).toBeVisible();
  await page.keyboard.press("Escape");
  await expect(dialog).toBeHidden();
  await expect(page.getByRole("navigation", { name: "主選單" }).getByRole("button", { name: "報表", exact: true })).toHaveAttribute("aria-current", "page");

  // A step's button goes to that screen.
  await page.getByRole("button", { name: "說明", exact: true }).click();
  await dialog.getByRole("button", { name: "到銀行對帳" }).click();
  await expect(dialog).toBeHidden();
  await expect(page.getByRole("navigation", { name: "主選單" }).getByRole("button", { name: "銀行對帳", exact: true })).toHaveAttribute("aria-current", "page");
});
