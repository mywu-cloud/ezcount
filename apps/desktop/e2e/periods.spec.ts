import { expect, test } from "@playwright/test";

/**
 * B7: close the first month (115/01, the start month set by the setup wizard spec) and reopen it.
 * Other specs write dated today, so closing January does not get in their way.
 */
test("月結關帳與反關帳", async ({ page }) => {
  await page.goto("/");
  await page.getByLabel(/^帳號/).fill("admin");
  await page.getByLabel(/^密碼/).fill("admin-pass-123");
  await page.keyboard.press("Enter");
  await page.getByRole("button", { name: "月結關帳" }).click();

  const table = page.getByRole("table", { name: "會計期間" });
  const jan = table.getByRole("row").filter({ has: page.getByRole("rowheader", { name: /^115\/01/ }) });
  await expect(jan).toContainText("未關帳");
  await jan.getByRole("button", { name: "關帳" }).click();
  await jan.getByRole("button", { name: "確定關帳" }).click();
  await expect(page.getByText("115/01 已關帳。")).toBeVisible();
  await expect(jan).toContainText("已關帳");
  await expect(jan).toContainText(/\d{3}\/\d{2}\/\d{2} \d{2}:\d{2}/); // who closed it, and when

  await jan.getByRole("button", { name: "反關帳" }).click();
  const confirm = jan.getByRole("button", { name: "確定反關帳" });
  await expect(confirm).toBeDisabled();
  await jan.getByLabel("反關帳原因").fill("補登 1 月漏記的發票");
  await confirm.click();
  await expect(page.getByText("115/01 已反關帳")).toBeVisible();
  await expect(jan).toContainText("未關帳");
  await expect(jan).toContainText("補登 1 月漏記的發票");
});
