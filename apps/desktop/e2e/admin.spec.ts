import { expect, test } from "@playwright/test";

/** 使用者與權限: add a user, custom role from a built-in one, 職能分離, 登入紀錄 and 稽核日誌. */
test("使用者與權限", async ({ page }) => {
  await page.goto("/");
  await page.getByLabel(/^帳號/).fill("admin");
  await page.getByLabel(/^密碼/).fill("admin-pass-123");
  await page.keyboard.press("Enter");
  await page.getByRole("navigation", { name: "主選單" }).getByRole("button", { name: "使用者與權限", exact: true }).click();
  await expect(page.getByRole("heading", { level: 1, name: "使用者與權限" })).toBeVisible();

  // 使用者: the wizard made 陳美玲 (會計人員, 100,000); add the third and last trial seat.
  const users = page.getByRole("table", { name: "使用者" });
  await expect(users.getByRole("row", { name: /mei/ })).toContainText("會計人員");
  await expect(users.getByRole("row", { name: /mei/ })).toContainText("NT$ 100,000");
  await page.getByRole("button", { name: "＋ 新增使用者" }).click();
  const add = page.getByRole("form", { name: "新增使用者" });
  await add.getByLabel(/^登入帳號/).fill("audit");
  await add.getByLabel(/^顯示名稱/).fill("王查帳");
  await add.getByLabel(/^臨時密碼/).fill("temp-pass-456");
  await add.getByLabel(/^角色/).selectOption({ label: "查帳者（唯讀）" });
  await add.getByRole("button", { name: "新增" }).click();
  await expect(page.getByText(/已新增「王查帳」/)).toBeVisible();
  await expect(users.getByRole("row", { name: /audit/ })).toContainText("待改密碼");

  // Edit: approval limit and disable.
  await users.getByRole("row", { name: /audit/ }).getByRole("button", { name: "編輯" }).click();
  const edit = page.getByRole("group", { name: "編輯 王查帳" });
  await edit.getByLabel(/^單筆審核上限/).fill("5000");
  await edit.getByLabel("帳號啟用").uncheck();
  await edit.getByRole("button", { name: "儲存" }).click();
  await expect(page.getByText(/已更新「王查帳」。帳號已停用/)).toBeVisible();
  await expect(users.getByRole("row", { name: /audit/ })).toContainText("停用");
  await expect(users.getByRole("row", { name: /audit/ })).toContainText("NT$ 5,000");

  // 角色與權限: built-ins are read-only; copy one and change it.
  await page.getByRole("tab", { name: "角色與權限" }).click();
  await page.getByRole("navigation", { name: "角色清單" }).getByRole("button", { name: /會計人員/ }).click();
  await expect(page.getByRole("checkbox", { name: "總帳傳票 查詢" })).toBeDisabled();
  await expect(page.getByRole("checkbox", { name: "總帳傳票 查詢" })).toBeChecked();
  await page.getByRole("button", { name: "以此角色為範本新增" }).click();
  await page.getByLabel(/^新角色名稱/).fill("記帳助理");
  await page.getByRole("button", { name: "新增角色" }).click();
  await expect(page.getByText(/已新增自訂角色「記帳助理」/)).toBeVisible();
  await expect(page.getByRole("heading", { name: "記帳助理" })).toBeVisible();
  const exportReports = page.getByRole("checkbox", { name: "報表 匯出" });
  await expect(exportReports).toBeChecked();
  await exportReports.uncheck();
  await page.getByRole("button", { name: "儲存權限" }).click();
  await expect(page.getByText(/已更新「記帳助理」的權限/)).toBeVisible();
  await expect(exportReports).not.toBeChecked();

  // 職能分離 on and back off (other tests expect the wizard's setting).
  const sod = page.getByLabel(/^職能分離/);
  await expect(sod).not.toBeChecked(); // the wizard's 1–2 person default
  await sod.check();
  await expect(page.getByText(/已開啟職能分離/)).toBeVisible();
  await sod.uncheck();
  await expect(page.getByText(/已關閉職能分離/)).toBeVisible();

  // 登入紀錄 and 稽核日誌.
  await page.getByRole("tab", { name: "登入紀錄" }).click();
  await expect(page.getByRole("table", { name: "登入紀錄" }).getByText("登入").first()).toBeVisible();
  await page.getByRole("tab", { name: "稽核日誌" }).click();
  await page.getByLabel("資料類別").selectOption({ label: "角色" });
  await page.getByRole("button", { name: "查詢" }).click();
  const log = page.getByRole("table", { name: "稽核日誌" });
  await expect(log.getByRole("row")).toHaveCount(3); // header + create + update
  await log.getByText("變更內容").first().click();
  await expect(log.getByText("記帳助理").first()).toBeVisible();
  await page.getByRole("button", { name: "驗證日誌完整性" }).click();
  await expect(page.getByText(/稽核日誌完整，共驗證 \d+ 筆/)).toBeVisible();
});
