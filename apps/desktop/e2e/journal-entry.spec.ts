import { expect, test, type Page } from "@playwright/test";

/**
 * B2 驗收: a 3-line entry entered and submitted with the keyboard only, plus templates.
 * Runs after the setup wizard spec (admin／admin-pass-123, single user, start 115/01).
 */
async function signIn(page: Page) {
  await page.goto("/");
  await page.getByLabel(/^帳號/).fill("admin");
  await page.getByLabel(/^密碼/).fill("admin-pass-123");
  await page.keyboard.press("Enter");
  await expect(page.getByRole("heading", { level: 1, name: "首頁" })).toBeVisible();
}

async function tabTo(page: Page, name: string) {
  for (let i = 0; i < 30; i++) {
    await page.keyboard.press("Tab");
    const text = await page.evaluate(() => document.activeElement?.textContent ?? "");
    if (text.trim() === name) return;
  }
  throw new Error(`Tab never reached 「${name}」`);
}

const focused = (page: Page) => page.evaluate(() => (document.activeElement as HTMLElement | null)?.dataset.nav ?? "");

test("只用鍵盤完成一張 3 列傳票並送出", async ({ page }) => {
  await signIn(page);
  await tabTo(page, "＋傳票");
  await page.keyboard.press("Enter");
  await expect(page.getByRole("heading", { level: 1, name: "新增傳票" })).toBeVisible();

  // Starts on the entry type (支出); Enter walks the header.
  await expect.poll(() => focused(page)).toBe("type");
  await page.keyboard.press("Enter");
  await expect.poll(() => focused(page)).toBe("date");
  await page.keyboard.press("ControlOrMeta+a");
  await page.keyboard.type("1151205");
  await page.keyboard.press("Enter");
  await page.keyboard.type("12 月房租與郵電");
  await page.keyboard.press("Enter");

  // Row 1: account by code, ↓ in the list, Enter confirms and moves on.
  await expect.poll(() => focused(page)).toBe("acct-0");
  await page.keyboard.type("625");
  await expect(page.getByRole("listbox")).toBeVisible();
  await page.keyboard.press("ArrowDown"); // 6251 → 6252
  await page.keyboard.press("Enter");
  await expect(page.getByLabel("第 1 列科目")).toHaveValue("6252 租金支出");
  await expect.poll(() => focused(page)).toBe("memo-0");
  await page.keyboard.type("12 月房租");
  await page.keyboard.press("Enter");
  await page.keyboard.type("25000");
  await page.keyboard.press("Enter"); // debit filled → skips credit
  await expect.poll(() => focused(page)).toBe("acct-1");

  // Row 2: F3 copies row 1, then change the account and the amount.
  await page.keyboard.press("F3");
  await expect(page.getByLabel("第 2 列科目")).toHaveValue("6252 租金支出");
  await page.keyboard.type("郵電");
  await page.keyboard.press("Enter");
  await expect(page.getByLabel("第 2 列科目")).toHaveValue("6256 郵電費");
  await expect.poll(() => focused(page)).toBe("memo-1");
  await page.keyboard.press("ControlOrMeta+a");
  await page.keyboard.type("電話費");
  await page.keyboard.press("Enter");
  await expect.poll(() => focused(page)).toBe("debit-1");
  await page.keyboard.press("ControlOrMeta+a");
  await page.keyboard.type("1,234.5");
  await page.keyboard.press("Enter");

  // Row 3: cash, then Ctrl+B balances it on the credit side.
  await expect.poll(() => focused(page)).toBe("acct-2");
  await page.keyboard.type("1111");
  await page.keyboard.press("Enter");
  await page.keyboard.press("Enter"); // memo
  await expect(page.getByRole("status").filter({ hasText: "借貸差額 NT$ 26,234.50（借方多）" })).toBeVisible();
  await page.keyboard.press("Control+b");
  await expect(page.getByLabel("第 3 列貸方")).toHaveValue("26234.50");
  await expect(page.getByText("借貸平衡。")).toBeVisible();

  // Ctrl+S saves a draft, then Tab to 送出審核.
  await page.keyboard.press("Control+s");
  await expect(page.getByText("已儲存草稿。")).toBeVisible();
  await expect(page.getByText("草稿", { exact: true })).toBeVisible();
  await tabTo(page, "送出審核");
  await page.keyboard.press("Enter");
  await expect(page.getByText("已送出審核。")).toBeVisible();
  await expect(page.getByText("待審核", { exact: true })).toBeVisible();

  // One person: approve and post (keyboard as well).
  await tabTo(page, "審核");
  await page.keyboard.press("Enter");
  await expect(page.getByText("已審核，可以過帳。")).toBeVisible();
  await tabTo(page, "過帳");
  await page.keyboard.press("Enter");
  // Other specs may have posted December entries first: take the number from the message.
  const posted = page.getByText(/已過帳，傳票號碼 2026120\d{3}/);
  await expect(posted).toBeVisible();
  const entryNo = /2026120\d{3}/.exec(await posted.innerText())![0];
  await expect(page.getByRole("contentinfo").getByText(/試用版\s*已用 \d+／20 筆/)).toBeVisible();

  // It is in the list.
  await page.getByRole("button", { name: "回傳票清單" }).click();
  await expect(page.getByRole("button", { name: entryNo })).toBeVisible();
  await expect(page.getByRole("cell", { name: "NT$ 26,234.50" })).toBeVisible();
});

test("存成常用範本並套用", async ({ page }) => {
  await signIn(page);
  await page.getByRole("button", { name: "傳票", exact: true }).click();
  await page.getByRole("button", { name: "＋ 新增傳票" }).click();

  await page.getByLabel("第 1 列科目").fill("6252");
  await page.getByRole("option", { name: /6252 租金支出/ }).click();
  await page.getByLabel("第 1 列借方").fill("25000");
  await page.getByLabel("第 2 列科目").fill("1111");
  await expect(page.getByRole("option", { name: /^1111 / }).first()).toBeVisible();
  await page.keyboard.press("Enter");
  await expect(page.getByLabel("第 2 列科目")).toHaveValue(/^1111 /);
  await page.getByRole("button", { name: "存為範本" }).click();
  await page.getByLabel("範本名稱").fill("每月房租");
  await page.getByRole("button", { name: "儲存範本" }).click();
  await expect(page.getByText("已存成範本「每月房租」。")).toBeVisible();

  await page.getByRole("button", { name: "回傳票清單" }).click();
  await page.getByRole("button", { name: "＋ 新增傳票" }).click();
  await page.getByLabel("常用範本").selectOption({ label: "每月房租" });
  await expect(page.getByLabel("第 1 列科目")).toHaveValue("6252 租金支出");
  await expect(page.getByLabel("第 1 列借方")).toHaveValue("25000.00");
  await expect(page.getByLabel("第 2 列科目")).toHaveValue("1111 現金");
  await expect(page.getByText(/借貸差額 NT\$ 25,000/)).toBeVisible();
  await expect(page.getByRole("button", { name: "送出審核" })).toBeDisabled();
});
