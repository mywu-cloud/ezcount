import { expect, test, type Page } from "@playwright/test";

/**
 * A7 驗收: walk the whole setup wizard against a fresh API and land on the home page;
 * a 7-digit 統一編號 shows the specified message.
 */
async function next(page: Page, name: string | RegExp = "下一步") {
  await page.getByRole("button", { name }).click();
}

async function expectStep(page: Page, n: number, title: string) {
  await expect(page.getByRole("heading", { level: 1 })).toHaveText(`第 ${n} 步：${title}`);
}

test("完成啟用精靈並登入首頁", async ({ page }) => {
  await page.goto("/");

  // 1 安裝並選模式 — trial explains the limits, mode fixed to 單機
  await expectStep(page, 1, "安裝並選模式");
  await expect(page.getByText(/20 筆交易紀錄/)).toBeVisible();
  await expect(page.getByRole("radio", { name: /^單機/ })).toBeChecked();
  await expect(page.getByRole("radio", { name: /多人連線/ })).toBeDisabled();
  await next(page, "開始設定");

  // 2 建立系統管理員
  await expectStep(page, 2, "建立系統管理員");
  await page.getByLabel(/^帳號/).fill("admin");
  await page.getByLabel(/^姓名/).fill("王小明");
  await page.getByLabel(/^密碼/).fill("admin-pass-123");
  await page.getByLabel(/^再輸入一次密碼/).fill("admin-pass-123");
  await next(page, "建立管理員");

  // 3 建立公司行號 — 7 digits shows the message from 05-ui-spec.md
  await expectStep(page, 3, "建立公司行號");
  await page.getByLabel(/^公司名稱/).fill("小明工作室有限公司");
  await page.getByLabel(/^簡稱/).fill("小明工作室");
  const taxId = page.getByLabel(/^統一編號/);
  await taxId.fill("2209913");
  await taxId.blur();
  await expect(page.getByText("統一編號應為 8 碼數字，目前只有 7 碼")).toBeVisible();
  await next(page);
  await expectStep(page, 3, "建立公司行號"); // blocked until fixed
  await taxId.fill("22099131");
  await taxId.blur();
  await expect(page.getByText("統一編號應為 8 碼數字，目前只有 7 碼")).toBeHidden();
  await page.getByLabel(/^負責人/).fill("王小明");
  await next(page);

  // 4 會計基本設定 — ROC month input and the single-user question
  await expectStep(page, 4, "會計基本設定");
  await page.getByLabel(/^啟用月份/).fill("11501");
  await page.getByLabel(/^啟用月份/).blur();
  await expect(page.getByLabel(/^啟用月份/)).toHaveValue("115/01");
  await page.getByRole("radio", { name: /是，只有我一個人/ }).check();
  await next(page, "建立公司");

  // 5 版本與科目表
  await expectStep(page, 5, "版本與科目表");
  await expect(page.getByText("試用版", { exact: true })).toBeVisible();
  await page.getByRole("radio", { name: /^公司／商號/ }).check();
  await next(page, "套用科目表");

  // 6 期初開帳 — unbalanced first, then balanced and posted
  await expectStep(page, 6, "期初開帳");
  await expect(page.getByText("115/01/01")).toBeVisible();
  await page.getByLabel("第 1 列科目").selectOption({ label: "1111 現金" });
  await page.getByLabel("第 1 列借方").fill("50,000");
  await page.getByLabel("第 2 列科目").selectOption({ label: "3111 資本（股本）" });
  await page.getByLabel("第 2 列貸方").fill("40000");
  await expect(page.getByText("借貸差額 NT$ 10,000，平衡後才能儲存。")).toBeVisible();
  await page.getByLabel("第 2 列貸方").fill("50000");
  await expect(page.getByText("借貸平衡，可以儲存。")).toBeVisible();
  await next(page, "儲存期初並繼續");

  // 7 建立使用者 — trial allows 3 people
  await expectStep(page, 7, "建立使用者");
  await expect(page.getByText(/還可新增 2 位/)).toBeVisible();
  await page.getByLabel(/^帳號/).fill("mei");
  await page.getByLabel(/^姓名/).fill("陳美玲");
  await page.getByLabel(/^臨時密碼/).fill("temp-pass-123");
  await page.getByRole("button", { name: "＋ 新增使用者" }).click();
  await expect(page.getByText(/已建立「陳美玲」/)).toBeVisible();
  await expect(page.getByText(/還可新增 1 位/)).toBeVisible();
  await next(page);

  // 8 指派資料範圍
  await expectStep(page, 8, "指派資料範圍");
  await page.getByLabel("陳美玲 的角色").selectOption({ label: "會計人員" });
  await page.getByLabel("陳美玲 的單筆審核上限").fill("100000");
  await next(page, "完成設定");

  // 首頁 with the status bar
  await expect(page.getByRole("heading", { level: 1, name: "首頁" })).toBeVisible();
  await expect(page.getByText("帳套：小明工作室")).toBeVisible();
  await expect(page.getByRole("contentinfo").getByText(/試用版\s*已用 0／20 筆/)).toBeVisible();
  await expect(page.getByText(/法規參數：builtin-/)).toBeVisible();

  // Sign out and back in: lands on the home page directly
  await page.getByRole("button", { name: "登出" }).click();
  await page.getByLabel(/^帳號/).fill("admin");
  await page.getByLabel(/^密碼/).fill("admin-pass-123");
  await page.getByRole("button", { name: /登入/ }).click();
  await expect(page.getByRole("heading", { level: 1, name: "首頁" })).toBeVisible();

  // The new colleague must change the temporary password first
  await page.getByRole("button", { name: "登出" }).click();
  await page.getByLabel(/^帳號/).fill("mei");
  await page.getByLabel(/^密碼/).fill("temp-pass-123");
  await page.getByRole("button", { name: /登入/ }).click();
  await expect(page.getByRole("heading", { name: "請設定新密碼" })).toBeVisible();
  await page.getByLabel(/^臨時密碼/).fill("temp-pass-123");
  await page.getByLabel(/^新密碼/).fill("mei-own-pass-1");
  await page.getByLabel(/^再輸入一次新密碼/).fill("mei-own-pass-1");
  await page.getByRole("button", { name: "儲存新密碼" }).click();
  await expect(page.getByRole("heading", { level: 1, name: "首頁" })).toBeVisible();
});
