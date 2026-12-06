import { expect, test } from "@playwright/test";

/**
 * B3 驗收: 支出 → 店面租金 → 銀行存款 makes 借 租金支出／貸 銀行存款 and counts as 1 trial record.
 * Runs after the setup wizard spec (admin／admin-pass-123, single user).
 */
test("支出 → 店面租金 → 銀行存款", async ({ page }) => {
  await page.goto("/");
  await page.getByLabel(/^帳號/).fill("admin");
  await page.getByLabel(/^密碼/).fill("admin-pass-123");
  await page.keyboard.press("Enter");
  await expect(page.getByRole("heading", { level: 1, name: "首頁" })).toBeVisible();
  const usedText = await page.getByText(/已用 \d+／20 筆/).first().innerText();
  const used = Number(/已用 (\d+)／20/.exec(usedText)![1]);

  await page.getByRole("button", { name: "＋記支出" }).click();
  await expect(page.getByRole("heading", { level: 1, name: "收支記帳" })).toBeVisible();
  await expect(page.getByRole("radio", { name: "支出" })).toHaveAttribute("aria-checked", "true");

  // Amount on the keypad: 2 5 00 0 → 25000, then ⌫ and 0 again.
  for (const key of ["2", "5", "00", "0", "刪除一位", "0"]) await page.getByRole("button", { name: key, exact: true }).click();
  await expect(page.getByLabel("金額", { exact: true })).toHaveValue("25000");

  await page.getByRole("radio", { name: "店面租金" }).click();
  await page.getByRole("radiogroup", { name: "付款方式" }).getByRole("radio", { name: "銀行存款" }).click();
  const preview = page.getByRole("status", { name: "分錄預覽" });
  await expect(preview).toContainText("借　租金支出NT$ 25,000");
  await expect(preview).toContainText("貸　銀行存款NT$ 25,000");

  await page.getByLabel("對象").fill("房東王先生");
  await page.getByText("有發票").click();
  await page.getByLabel("發票號碼").fill("ab12345678");
  await page.getByLabel("收據附件").setInputFiles({
    name: "receipt.png",
    mimeType: "image/png",
    buffer: Buffer.from([0x89, 0x50, 0x4e, 0x47, 0x0d, 0x0a, 0x1a, 0x0a]),
  });
  await expect(page.getByRole("list", { name: "待上傳的附件" })).toContainText("receipt.png");

  // Enter saves.
  await page.getByLabel("對象").press("Enter");
  await expect(page.getByText(/已記錄 Q\d{10}，傳票 \d{10} 已過帳。/)).toBeVisible();
  await expect(page.getByText(`已用 ${used + 1}／20 筆`)).toBeVisible();
  const row = page.getByRole("row").filter({ hasText: "支出・店面租金（房東王先生）" });
  await expect(row).toContainText("NT$ 25,000");
  await expect(row).toContainText("已過帳");
  await expect(row.getByRole("button", { name: "附件：receipt.png" })).toBeVisible();

  // The generated entry is in 傳票 and did not add a second record.
  await page.getByRole("button", { name: "傳票", exact: true }).click();
  const entry = page.getByRole("row").filter({ hasText: "店面租金（房東王先生）" });
  await expect(entry).toContainText("支出傳票");
  await expect(entry).toContainText("NT$ 25,000");
  await expect(page.getByText(`已用 ${used + 1}／20 筆`)).toBeVisible();
});
