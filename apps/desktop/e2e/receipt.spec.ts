import { expect, test, type Page } from "@playwright/test";

/**
 * B4 驗收: a 收款單 posts and generates its journal entry, and the whole receipt flow counts as
 * 1 trial record. Runs after the setup wizard spec (admin／admin-pass-123, single user).
 */
const used = async (page: Page) => Number(/已用 (\d+)／20/.exec(await page.getByText(/已用 \d+／20 筆/).first().innerText())![1]);

test("收款單過帳後拋轉傳票，整個流程只計 1 筆", async ({ page }) => {
  await page.goto("/");
  await page.getByLabel(/^帳號/).fill("admin");
  await page.getByLabel(/^密碼/).fill("admin-pass-123");
  await page.keyboard.press("Enter");
  await expect(page.getByRole("heading", { level: 1, name: "首頁" })).toBeVisible();

  // Customer master (not a record).
  const start = await used(page);
  await page.getByRole("button", { name: "客戶與廠商" }).click();
  await page.getByRole("button", { name: "＋ 新增客戶" }).click();
  await page.getByLabel(/^名稱/).fill("大成商行");
  const taxId = page.getByLabel(/^統一編號/);
  await taxId.fill("0459525");
  await page.getByRole("button", { name: "儲存" }).click();
  await expect(page.getByText("統一編號應為 8 碼數字，目前只有 7 碼")).toBeVisible();
  await taxId.fill("04595257");
  await page.getByRole("button", { name: "儲存" }).click();
  await expect(page.getByText("已儲存「大成商行」。")).toBeVisible();
  expect(await used(page)).toBe(start);

  // A sale on account: 借 應收帳款（大成商行）／貸 銷貨收入.
  await page.getByRole("button", { name: "傳票", exact: true }).click();
  await page.getByRole("button", { name: "＋ 新增傳票" }).click();
  await page.getByRole("radio", { name: "轉帳傳票" }).check();
  await page.getByLabel("摘要", { exact: true }).fill("11 月貨款");
  await page.getByLabel("第 1 列科目").fill("1141");
  await expect(page.getByRole("option", { name: /^1141 / }).first()).toBeVisible();
  await page.keyboard.press("Enter");
  await expect(page.getByLabel("第 1 列科目")).toHaveValue(/^1141 /);
  await page.getByLabel("第 1 列客戶").selectOption({ label: "大成商行" });
  await page.getByLabel("第 1 列借方").fill("30000");
  await page.getByLabel("第 2 列科目").fill("4111");
  await expect(page.getByRole("option", { name: /^4111 / }).first()).toBeVisible();
  await page.keyboard.press("Enter");
  await expect(page.getByLabel("第 2 列科目")).toHaveValue(/^4111 /);
  await page.getByLabel("第 2 列貸方").fill("30000");
  await page.getByRole("button", { name: "送出審核" }).click();
  await page.getByRole("button", { name: "審核", exact: true }).click();
  await page.getByRole("button", { name: "過帳", exact: true }).click();
  await expect(page.getByText(/已過帳，傳票號碼/)).toBeVisible();
  const beforeReceipt = await used(page);

  // The receipt.
  await page.getByRole("button", { name: "收款單", exact: true }).click();
  await page.getByRole("button", { name: "＋ 新增收款單" }).click();
  await page.getByLabel("客戶").selectOption({ label: "大成商行" });
  const row = page.getByRole("row").filter({ hasText: "11 月貨款" });
  await expect(row).toContainText("NT$ 30,000");
  await row.getByRole("checkbox").check();
  await expect(page.getByLabel("收款合計")).toHaveText("NT$ 30,000");
  const preview = page.getByRole("status", { name: "傳票預覽" });
  await expect(preview).toContainText("借　銀行存款NT$ 30,000");
  await expect(preview).toContainText("貸　應收帳款NT$ 30,000");

  await page.getByRole("button", { name: "儲存草稿" }).click();
  await expect(page.getByText(/已儲存收款單 R\d{10}。/)).toBeVisible();
  await expect(page.getByText("這張單據由你編輯中，閒置 15 分鐘後會自動釋放給其他人。")).toBeVisible();
  expect(await used(page)).toBe(beforeReceipt + 1);

  await page.getByRole("button", { name: "送出審核" }).click();
  await expect(page.getByText("已送出審核。")).toBeVisible();
  await page.getByRole("button", { name: "審核", exact: true }).click();
  await expect(page.getByText("已審核，可以過帳。")).toBeVisible();
  await page.getByRole("button", { name: "過帳", exact: true }).click();
  await expect(page.getByText(/已過帳，拋轉傳票 \d{10}。/)).toBeVisible();
  expect(await used(page)).toBe(beforeReceipt + 1);

  // Nothing left to collect.
  await page.getByRole("button", { name: "應收帳齡" }).click();
  await expect(page.getByText(/沒有未收的應收帳款/)).toBeVisible();

  // The generated entry is in 傳票 and did not count.
  await page.getByRole("button", { name: "傳票", exact: true }).click();
  await expect(page.getByRole("row").filter({ hasText: "收款 大成商行" })).toContainText("收入傳票");
  expect(await used(page)).toBe(beforeReceipt + 1);
});
