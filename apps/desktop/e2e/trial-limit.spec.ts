import { createPrivateKey, sign } from "node:crypto";
import { expect, test, type APIRequestContext } from "@playwright/test";

/** Signs a licence file with this run's key (playwright.config.ts), as tools/license/license.mjs does. */
function licenceFile(): Buffer {
  const payload = Buffer.from(
    JSON.stringify({
      licenseId: "LL-E2E-0001", edition: "business", licensee: "e2e 測試", taxId: null, seats: 5, books: 2,
      issuedAt: new Date().toISOString(), expiresAt: null, updatesUntil: null,
    }),
  );
  const signature = sign(null, payload, createPrivateKey(process.env.LL_E2E_LICENSE_KEY!));
  return Buffer.from(JSON.stringify({ keyId: "e2e", payload: payload.toString("base64"), signature: signature.toString("base64") }));
}

async function api(request: APIRequestContext) {
  const login = await (await request.post("/api/v1/auth/login", { data: { username: "admin", password: "admin-pass-123" } })).json();
  const headers = { Authorization: `Bearer ${login.accessToken}` };
  const [company] = await (await request.get("/api/v1/companies", { headers })).json();
  const accounts: { id: string; code: string }[] = await (await request.get(`/api/v1/companies/${company.id}/accounts`, { headers })).json();
  const code = (c: string) => accounts.find((a) => a.code === c)!.id;
  const used = async () => (await (await request.get(`/api/v1/companies/${company.id}/trial-status`, { headers })).json()).used as number;
  const addDraft = async () => {
    const r = await request.post(`/api/v1/companies/${company.id}/journal-entries`, {
      headers,
      data: { entryDate: new Date().toISOString().slice(0, 10), entryType: "payment", memo: "試用版上限測試",
        lines: [{ accountId: code("6252"), debit: "1.00" }, { accountId: code("1111"), credit: "1.00" }] },
    });
    expect(r.status()).toBe(201);
  };
  return { used, addDraft };
}

/**
 * T3 驗收: after 20 records, an add button opens the upgrade dialog. Also: the 16–19 light notice,
 * 「稍後再說」, and importing a licence file from the dialog lifts the limit (T2 in the app).
 */
test("試用版已滿時新增會開啟升級對話框，匯入授權檔後解除", async ({ page, request }) => {
  const { used, addDraft } = await api(request);
  while ((await used()) < 15) await addDraft();

  await page.goto("/");
  await page.getByLabel(/^帳號/).fill("admin");
  await page.getByLabel(/^密碼/).fill("admin-pass-123");
  await page.keyboard.press("Enter");
  await expect(page.getByRole("contentinfo").getByText("試用版　已用 15／20 筆")).toBeVisible();

  // 16th record: the light notice (pushed over SignalR, so the page did not create it itself).
  await expect(page.getByRole("contentinfo")).toHaveAttribute("data-live", "on");
  await addDraft();
  await expect(page.locator(".trial-toast")).toHaveText("還可以新增 4 筆");

  while ((await used()) < 20) await addDraft();
  await expect(page.getByText(/已用 20／20 筆（已達上限）/)).toBeVisible();

  await page.getByRole("button", { name: "＋記支出" }).click();
  const dialog = page.getByRole("dialog", { name: "升級為正式版" });
  await expect(dialog).toBeVisible();
  await expect(dialog).toContainText("已達上限");
  await expect(dialog).toContainText("您的資料不會遺失");
  await dialog.getByRole("button", { name: "稍後再說" }).click();
  await expect(dialog).toHaveCount(0);
  await expect(page.getByRole("heading", { level: 1, name: "首頁" })).toBeVisible();

  // From the status bar this time; import the licence.
  await page.getByRole("contentinfo").getByRole("button", { name: "升級" }).click();
  await dialog.getByLabel("選擇授權檔").setInputFiles({ name: "license.lllic", mimeType: "application/octet-stream", buffer: licenceFile() });
  await expect(dialog).toContainText("已升級為商務版（授權給 e2e 測試）");
  await dialog.getByRole("button", { name: "開始使用" }).click();
  await expect(page.getByRole("contentinfo").getByText(/試用版　已用/)).toHaveCount(0);

  await page.getByRole("button", { name: "＋記支出" }).click();
  await expect(page.getByRole("dialog")).toHaveCount(0);
  await expect(page.getByRole("button", { name: "儲存並再記一筆" })).toBeVisible();
});
