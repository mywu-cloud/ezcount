import { expect, test } from "@playwright/test";

/** 備份與還原 (A9): password, manual backup, download, sandbox round trip, production restore. */
test("備份與還原", async ({ page }) => {
  await page.goto("/");
  await page.getByLabel(/^帳號/).fill("admin");
  await page.getByLabel(/^密碼/).fill("admin-pass-123");
  await page.keyboard.press("Enter");
  const menu = page.getByRole("navigation", { name: "主選單" });
  await menu.getByRole("button", { name: "備份與還原", exact: true }).click();
  await expect(page.getByRole("heading", { name: "備份與還原" })).toBeVisible();

  // First visit: no password yet, so the form is shown and mismatches are caught before sending.
  await expect(page.getByText("尚未設定（設定後才能備份）")).toBeVisible();
  await page.getByLabel("備份密碼", { exact: true }).fill("backup-pass-123");
  await page.getByLabel("再輸入一次").fill("backup-pass-999");
  await page.getByRole("button", { name: "儲存備份密碼" }).click();
  await expect(page.getByText("兩次輸入的備份密碼不一致。")).toBeVisible();
  await page.getByLabel("再輸入一次").fill("backup-pass-123");
  await page.getByRole("button", { name: "儲存備份密碼" }).click();
  await expect(page.getByText("備份密碼已設定。")).toBeVisible();

  await page.getByRole("button", { name: "立即備份" }).click();
  await expect(page.getByText(/^備份完成：/)).toBeVisible();
  const list = page.getByRole("table", { name: "備份清單" });
  await expect(list.getByRole("row")).toHaveCount(2);
  await expect(list.getByRole("cell", { name: "手動" })).toBeVisible();
  const manual = list.getByRole("row", { name: /手動/ });

  const [download] = await Promise.all([page.waitForEvent("download"), manual.getByRole("button", { name: "下載" }).click()]);
  expect(download.suggestedFilename()).toMatch(/\.llbak$/);
  const downloaded = await download.path();

  // 從檔案還原: a wrong password is caught; the right one adds the file to the list.
  await page.getByRole("button", { name: "選擇備份檔…" }).click();
  const importForm = page.getByRole("group", { name: "從備份檔還原" });
  await importForm.getByLabel("備份檔（.llbak）").setInputFiles(downloaded);
  await importForm.getByLabel("建立這份備份時的備份密碼").fill("wrong-password");
  await importForm.getByRole("button", { name: "加入備份清單" }).click();
  await expect(importForm.getByText(/備份密碼不正確/)).toBeVisible();
  await importForm.getByLabel("建立這份備份時的備份密碼").fill("backup-pass-123");
  await importForm.getByRole("button", { name: "加入備份清單" }).click();
  await expect(page.getByText(/已加入 .* 的備份（來自「/)).toBeVisible();
  await expect(list.getByRole("cell", { name: "從檔案匯入" })).toBeVisible();

  // Sandbox: opens a read-only copy with a banner, and the banner leads back.
  await manual.getByRole("button", { name: "還原到沙盒" }).click();
  await page.getByRole("button", { name: "開啟沙盒帳套" }).click();
  await expect(page.getByText(/你正在查看從備份還原出來的沙盒帳套/)).toBeVisible();
  await expect(page.locator(".shell-statusbar")).toContainText("帳套：沙盒");
  await page.getByRole("button", { name: "回到正式帳套" }).click();
  await expect(page.getByText(/你正在查看從備份還原出來的沙盒帳套/)).toBeHidden();
  await expect(page.locator(".shell-statusbar")).not.toContainText("帳套：沙盒");

  // Production restore needs the explicit checkbox, and leaves a 還原前自動備份.
  await menu.getByRole("button", { name: "備份與還原", exact: true }).click();
  await list.getByRole("row", { name: /手動/ }).getByRole("button", { name: "正式還原" }).click();
  const restore = page.getByRole("button", { name: "確定還原" });
  await expect(restore).toBeDisabled();
  await page.getByLabel("我了解目前的資料會被取代").check();
  await restore.click();
  await expect(page.getByText(/已用 .* 的備份還原正式帳套/)).toBeVisible();
  await expect(list.getByRole("cell", { name: "還原前自動備份" })).toBeVisible();
});
