import { expect, test } from "@playwright/test";

// A 1×1 PNG, so the preview really draws.
const PNG = Buffer.from(
  "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNk+M9QDwADhgGAWjR9awAAAABJRU5ErkJggg==",
  "base64",
);

/** B10: attach a receipt to a 傳票, add the same file again (kept once), and preview it. */
test("傳票附件上傳、去重與預覽", async ({ page }) => {
  await page.goto("/");
  await page.getByLabel(/^帳號/).fill("admin");
  await page.getByLabel(/^密碼/).fill("admin-pass-123");
  await page.keyboard.press("Enter");
  await page.getByRole("navigation", { name: "主選單" }).getByRole("button", { name: "傳票", exact: true }).click();
  await page.getByRole("button", { name: /^\d{10}$/ }).first().click();

  const panel = page.getByRole("region", { name: /^附件/ });
  await expect(panel).toContainText("還沒有附件");
  const input = panel.getByLabel("上傳附件");
  await input.setInputFiles({ name: "發票.png", mimeType: "image/png", buffer: PNG });
  await expect(panel.getByRole("button", { name: "發票.png" })).toBeVisible();
  await expect(panel.getByRole("heading")).toHaveText("附件（1／5）");

  await input.setInputFiles({ name: "發票-複本.png", mimeType: "image/png", buffer: PNG });
  await expect(panel.getByText("相同的檔案已經在這筆記錄的附件裡")).toBeVisible();
  await expect(panel.getByRole("heading")).toHaveText("附件（1／5）");

  await panel.getByRole("button", { name: "發票.png" }).click();
  const preview = page.getByRole("region", { name: "預覽：發票.png" });
  await expect(preview.getByRole("img", { name: "發票.png" })).toBeVisible();
  await expect.poll(() => preview.getByRole("img").evaluate((img: HTMLImageElement) => img.naturalWidth)).toBe(1);
  await preview.getByRole("button", { name: "關閉預覽" }).click();
  await expect(preview).toHaveCount(0);
});
