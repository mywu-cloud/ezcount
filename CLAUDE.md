# CLAUDE.md — 小帳房開發守則

這份檔案給接手寫程式的 Claude Code 與工程師。動手前先讀 `README.md` 的閱讀順序，實作依 `docs/07-tasks-trial.md` 的編號進行。

## 不可違反的規則

1. **金額永遠用十進位**：C# 用 `decimal`，TypeScript 用字串傳輸並以 decimal 函式庫（例如 `decimal.js`）計算，資料庫用 `NUMERIC(18,2)`（單價、數量 `NUMERIC(18,4)`）。禁止 `float`、`double`、JS `number` 參與金額運算。
2. **傳票借貸必須平衡**：任何寫入總帳的路徑（手動傳票、單據拋轉、簡易記帳）都經過同一個會計引擎 `LittleLedger.Core`，在交易內檢查借貸合計相等，不平衡就拒絕。
3. **用戶端不直接碰資料庫**：所有讀寫都經過 API；權限、資料範圍、試用版筆數限制一律在伺服器端檢查，前端的檢查只是提示。
4. **已過帳資料不刪除**：只能作廢（`status = void`）或以調整傳票更正；已關帳期間拒絕任何寫入。
5. **稽核日誌只新增**：每次新增、修改、刪除、過帳、登入、匯出都寫入 `audit_log`，含前一筆雜湊，任何人都不能改。
6. **試用版限制在伺服器端強制**：規則見 `docs/01-product-and-trial.md`。不得只在前端隱藏按鈕。
7. **法規數字不寫死**：稅率、級距、門檻都從 `tax_params` 依生效日讀取。
8. **四捨五入集中管理**：營業稅、發票、薪資的進位規則只寫在 `RoundingRules` 一處。

## 語言與在地化

- 介面文字：繁體中文（台灣用語）。例如「傳票」「過帳」「銷項稅額」，不用「憑證」「記賬」。
- 日期：畫面預設民國年 `115/12/05`，API 與資料庫一律 ISO 8601。
- 金額顯示：`NT$ 12,345`，負數 `(12,345)`，**不用紅字表示負數**。
- 程式碼、識別字、commit 訊息用英文；給使用者看的錯誤訊息用繁體中文並說明如何修正。

## 專案結構（目標）

```
apps/desktop/            Tauri 2 + React + TypeScript 用戶端
server/src/LittleLedger.Api/      ASP.NET Core API（REST + SignalR）
server/src/LittleLedger.Core/     會計引擎、規則引擎、試用版限制（不依賴資料庫）
server/src/LittleLedger.Data/     EF Core、遷移、SQLite／PostgreSQL 提供者
server/tests/                     xUnit 測試
design/tokens.json                設計 tokens（色彩、字級、間距、圓角）
docs/                             規格文件
```

## 常用指令

需要 .NET SDK 10（見 `server/global.json`）、Node 22＋pnpm 10、Rust stable；Linux 另需 Tauri 的系統套件（`libwebkit2gtk-4.1-dev` 等）。

- 後端：`dotnet build server/LittleLedger.sln`、`dotnet test server/LittleLedger.sln`
- 單獨啟動 API：`dotnet run --project server/src/LittleLedger.Api`（健康檢查 `GET /api/v1/health`）
- 資料位置：預設 Windows `%APPDATA%\LittleLedger`、macOS `~/Library/Application Support/LittleLedger`、Linux `~/.local/share/LittleLedger`；以設定 `Storage:DataDirectory`（環境變數 `Storage__DataDirectory`）覆寫。API 啟動時自動套用遷移並切到 WAL
- 新增系統庫遷移：`dotnet tool restore` 後 `dotnet ef migrations add <名稱> -p server/src/LittleLedger.Data -o SystemDb/Migrations --context SystemDbContext`（測試會檢查模型與遷移一致）
- 前端安裝：`pnpm --dir apps/desktop install`
- 建置 API sidecar：`pnpm --dir apps/desktop sidecar`（Release 加 `--release`；放到 `src-tauri/binaries/`，`tauri dev`／`tauri build` 會自動執行）。非標準平台可用 `LL_DOTNET_RID` 指定 .NET RID
- Sidecar 煙霧測試：`pnpm --dir apps/desktop sidecar:smoke <littleledger-server 路徑>`
- 桌面開發：`pnpm --dir apps/desktop tauri dev`（開啟主視窗，自動啟動 API sidecar；狀態列顯示連線狀態）
- 前端測試：`pnpm --dir apps/desktop test`
- 端到端測試：`pnpm --dir apps/desktop exec playwright install chromium` 後 `pnpm --dir apps/desktop e2e`（自動以空資料夾啟動 API 與 Vite；本機沒有內建 Chromium 時可設 `PW_CHANNEL=chrome` 改用已安裝的 Chrome）
- 瀏覽器開發：API 用 `dotnet run` 啟動後，`VITE_API_URL= pnpm --dir apps/desktop dev`（空字串表示同源，由 Vite 代理 `/api`、`/hubs`；目標用 `LL_API_PROXY` 指定，預設 `http://127.0.0.1:5012`）
- 設計 tokens：改 `design/tokens.json` 後執行 `pnpm --dir apps/desktop tokens` 重新產生 `src/styles/tokens.css`（CI 會檢查）
- 版本號：`node tools/version.mjs set x.y.z`（桌面、Rust、API 共 5 個檔案），`check` 在 CI 檢查一致
- 桌面打包：`pnpm --dir apps/desktop tauri build`；CI 的 `Package` 工作流程（手動觸發或推 `v*` 標籤）產出 MSI／DMG，有簽章 secrets 才簽章與公證（清單見 `.github/workflows/package.yml` 開頭）

## 單機模式 sidecar 協定

- Tauri 以 `littleledger-server --sidecar` 啟動 API；API 只聽 `127.0.0.1` 隨機埠，產生一次性權杖。
- API 就緒後在 stdout 輸出一行 `LITTLELEDGER_READY {"port":…,"token":"…"}`；其他日誌一律走 stderr。
- 前端以 `invoke("api_endpoint")` 取得端點，每個請求帶 `X-LittleLedger-Token` 標頭，沒有或錯誤回 401。
- 關閉 App 時 Tauri 對 stdin 寫入 `shutdown`，API 正常結束（日後會在此完成寫入與 WAL checkpoint）；5 秒內未結束才強制終止。stdin 關閉（主程式異常結束）時 API 也會自行結束。

## API 慣例（已實作）

- 金額在 JSON 一律是字串（`"50000.00"`），傳數字回 400；列舉值用 snake_case（`general_401`）。
- 修改需帶 `If-Match`（回應的 `ETag`），缺少回 428 `IF_MATCH_REQUIRED`，版本不符回 409 `VERSION_CONFLICT`。
- 錯誤一律經 `ApiErrors`（`server/src/LittleLedger.Api/Infrastructure/ApiErrors.cs`）轉成 problem+json；欄位錯誤用 `Validator` 收集。
- 寫入系統庫的動作都包在 `InWriteTransactionAsync`（SQLite `BEGIN IMMEDIATE`），試用版計數、寫入與 `AuditWriter.AppendAsync` 在同一個交易內。

## 登入（A4）

- 除 `GET /health`、`/setup/*`、`/auth/login`、`/auth/totp`、`/auth/refresh` 外，所有端點都要 `Authorization: Bearer <accessToken>`（預設授權政策）；不需登入的端點必須明確 `AllowAnonymous()`。
- 權杖是不透明亂數，`auth_sessions` 只存 SHA-256；每次請求都查 session 與使用者狀態，所以登出、停用、改密碼立即生效。
- 系統還沒有任何使用者時，`POST /setup/admin` 建立第一位系統管理員（精靈第 2 步）；建立公司的人自動成為該公司的系統管理員。
- `must_change_password` 為真時，只有 `/auth/change-password`、`/auth/logout` 可用，其他回 403 `PASSWORD_CHANGE_REQUIRED`（`PasswordChangeGate`）。
- 規則常數（5 次鎖 15 分鐘、15 分鐘／8 小時權杖、密碼政策）集中在 `LittleLedger.Core.Security.AccountPolicy`。
- 敏感欄位用 `FieldProtector`（AES-256-GCM，金鑰在資料夾的 `keys/field.key`）。測試用 `ApiFactory.Clock`（FakeTimeProvider）控制時間，`CreateAdminClientAsync()` 取得已登入的管理員。

## 權限（A5）

- 每個端點都必須宣告呼叫資格，三選一：`AllowAnonymous()`、`RequireSignedIn()`（只動自己的帳號／session）、`RequirePermission(模組, 動作, 範圍)`。`PermissionTests` 會列舉所有端點，漏標就失敗；新增受保護端點時，也要加進 `PermissionTests.ProtectedEndpoints` 的 403 測試清單。
- 範圍：公司資源用 `PermissionScope.RouteCompany`（路由要有 `{cid}`，只看該公司的角色）；系統資源（使用者、角色）用 `AnyCompany`（任一家公司有該權限即可）。
- 不存在或沒權限的公司一律回 403，不回 404，避免探測。
- 資料範圍、單筆審核上限、職能分離的判斷在 `LittleLedger.Core.Security.AccessPolicy`；B 系列單據端點要在交易內呼叫它。
- 前端 `features/admin/AdminPage.tsx`（選單「使用者與權限」）：頁籤 `UsersTab`、`RolesTab`（矩陣純函式在 `model.ts`）、`AuditTab`（`mode` 為 `login` 時以 `GET /audit-log?action=…` 只列登入相關）。新增稽核動作或資料類別時，在 `model.ts` 的 `ACTION_LABEL`／`ENTITY_LABEL` 補中文名稱。
- 7 個預設角色不能改（409 `BUILTIN_ROLE_READONLY`），要調整就新增自訂角色。任何讓公司失去最後一位有 `system.update` 的啟用使用者的變更都回 409 `LAST_ADMINISTRATOR`（`AdministratorGuard`）。

## 公司帳套庫（A8 起）

- 每家公司一個 SQLite 檔（`companies.db_location`，預設資料夾 `books/{id}.llbook`），以 SQLCipher 加密，模型是 `CompanyDbContext`；由 `CompanyBooks.OpenAsync(cid, location)` 開啟，第一次開啟時自動建立、加密並套用遷移（A8 留下的未加密檔會自動轉成加密）。
- SQLite 用 SQLCipher 版（`SQLitePCLRaw.bundle_e_sqlcipher`），不要再引用 `Microsoft.EntityFrameworkCore.Sqlite`（它會帶入一般版 SQLite）；直接建立連線前先呼叫 `SqliteSetup.EnsureInitialized()`。
- 金鑰（帳套金鑰、欄位加密金鑰、備份金鑰）一律經 `IKeyStore`：Windows DPAPI、macOS 鑰匙圈、其他平台權限 600 的檔案；`Storage:KeyStore=file` 可強制用檔案（測試即如此）。
- 新增帳套庫遷移：`dotnet ef migrations add <名稱> -p server/src/LittleLedger.Data -o CompanyDb/Migrations --context CompanyDbContext`。
- 同時寫帳套庫與系統庫（稽核）時，固定「先系統庫、後帳套庫」開交易，稽核在帳套庫 commit 前寫入（見 `AccountEndpoints.InBothTransactionsAsync`）。
- 科目範本在 `LittleLedger.Core.Accounting.ChartTemplates`（以縮排表示階層）；分錄只能用明細科目，入帳前呼叫 `AccountRules.EnsurePostable`（違反時回 422）。
- JSON 設定集中在 `LittleLedger.Core.Serialization.LedgerJson`，API 與稽核日誌共用。

## 備份（A9）

- 端點在 `/companies/{cid}/backup-settings`、`/companies/{cid}/backups`（system.update）。沒有設定備份密碼不能備份（409 `BACKUP_PASSWORD_NOT_SET`）。
- 備份檔 `.llbak`（`BackupArchive`）：gzip 後以 AES-256-GCM 分段加密，金鑰由備份密碼經 PBKDF2-SHA256 60 萬次推導，檔頭含 salt，所以只要有密碼就能在別台電腦解開。
- 排程 `ScheduledBackupService` 每小時檢查一次、每天一份；保留規則在 `Core.Backup.BackupPolicy`（只刪排程備份）。測試以 `Backup:SchedulerEnabled=false` 關閉背景排程，直接呼叫 `RunDueAsync`。
- 沙盒帳套是 `companies.sandbox_of` 不為空的公司：唯讀（409 `SANDBOX_READONLY`，寫入端點要呼叫 `CompanyGuard.EnsureWritableAsync`）、不計入試用版公司數、同一家公司只保留一個。
- 還原正式帳套前會自動做一份 `pre_restore` 備份，可用它復原。
- `GET /backups/{id}/file` 下載仍加密的 `.llbak`（稽核 `export`）。從檔案還原：`POST /backups/import`（加入清單，種類 `imported`）與 `POST /companies/import`（新電腦，依備份裡的公司資料建立公司；啟用精靈第 3 步）；兩者都是 multipart `file`、`password`，邏輯在 `BackupService.CheckUpload`。公司資料以 `llbak_company` 表放在備份的暫存副本裡（`WriteProfile`／`ReadAndStripProfile`），任何還原路徑都要先刪掉它再使用帳套。前端共用 `features/backup/ImportBackupForm.tsx`。前端 `features/backup/BackupPage.tsx`（選單「備份與還原」）；開啟沙盒時 `App` 以 `onOpenCompany` 切換公司（`AppShell` 以公司 id 為 key 重建），沙盒時頂部顯示唯讀提示與「回到正式帳套」。

## 法規參數（A10）

- 程式裡需要稅率、基本工資等數字時，一律用 `TaxParamService.GetDecimalAsync(key, 日期)`；找不到回 422 `TAX_PARAM_MISSING`，不得用預設值代替。鍵名常數在 `Core.TaxParams.TaxParamKeys`。
- 參數值是 JSON：數字一律寫成字串（`"0.05"`）。
- 內建參數在 `Core.TaxParams.BuiltInTaxParams`（套件 id `builtin-…`），API 啟動時安裝一次。改內建值要換新的套件 id，否則已安裝的資料庫不會更新。
- 年度更新包（`.lltax`）用 `tools/tax-params/sign.mjs` 以 Ed25519 簽章，公鑰放在 `TaxParamSigningKeys.Production`；`POST /tax-params/packages` 驗章後匯入（system.update）。私鑰（`*.pem`）絕不進 repo。

## 會計引擎（B1）

- 所有寫入總帳的路徑（手動傳票、B3 簡易記帳、單據拋轉）都要用 `Core.Accounting.JournalEngine`：`ValidateLines`（每列一邊、正數、最多 2 位小數、啟用中明細科目）、`EnsureBalanced`（送審、審核、過帳前；不平衡 422 `UNBALANCED_ENTRY`）、`Transition`（狀態流程）、`EnsurePeriodOpen`（啟用月份與關帳，關帳 409 `PERIOD_CLOSED`）、`NextEntryNumber`（過帳時取號）。
- 流程：draft →submit→ pending →approve→ pending（已審核）→post→ posted →void→ void；pending 可 `return` 退回草稿。只有草稿能改、能刪；已過帳只能作廢（保留原號）。
- `AccountingRuleException` 的 `Kind`：`Invalid` → 422、`Conflict` → 409。
- 四捨五入只能用 `Core.Accounting.RoundingRules`（四捨五入、不用銀行家捨入）；金額顯示 `RoundingRules.Display`。
- 客戶端產生 Guid 主鍵的子資料（例如分錄）要用 `DbSet.AddRange` 明確加入，否則 EF 會當成既有列更新。
- 查詢參數的列舉值用 `SnakeCase.TryParse` 自行解析（minimal API 的列舉綁定區分大小寫）。

## 試用版計數（T1）

- 建立任何「交易紀錄」（手動傳票、B3 簡易記帳、B4 起的單據）時，在帳套庫的寫入交易內先呼叫 `TrialGuard.EnsureCanCreate(edition, await TrialCounter.CountAsync(book))`，超過回 402 `TRIAL_LIMIT_REACHED`。新增計入的資料表時，要把它加進 `TrialCounter`。
- 計數即時查詢 `counts_toward_trial = true`，不存計數器；刪除草稿釋放名額、作廢不釋放。
- 筆數變動後呼叫 `Notifier.TrialUpdatedAsync` 廣播 `trial.updated`。
- SignalR 中樞在 `/hubs/notify`：連線後呼叫 `JoinCompany(cid)`（伺服器檢查成員資格）。瀏覽器的 WebSocket 不能帶標頭，所以 `/hubs` 路徑可用查詢字串 `access_token`、`sidecar_token` 帶權杖。
- 前端狀態列元件 `TrialIndicator`（一般／16–19 筆提醒色／已滿），登入流程完成後（A7）接到 `AppShell`。

## 前端與啟用精靈（A7）

- 啟動流程在 `App.tsx`：`GET /setup/status` 沒有使用者 → 啟用精靈；否則登入（含 TOTP、強制改密碼）→ 有未完成的精靈進度就接續 → 選公司 → 首頁 `AppShell`。
- 權杖只放記憶體（`session/session.tsx`，過期時以 refresh token 換一次），不寫 localStorage；精靈進度（`features/setup/progress.ts`）存在 localStorage，不含密碼與權杖。
- 呼叫 API 一律經 `api/http.ts` 的 `request` 或 `useSession().call`；錯誤是 `ApiError`（`title`、`detail`、`field(name)`）。
- 前端金額用 `lib/money.ts`（decimal.js，字串進出）、民國日期 `lib/rocDate.ts`、統編 `lib/taxId.ts`（訊息與 API 相同）。
- 共用表單元件在 `ui/Form.tsx`（`TextField`、`SelectField`、`Notice`），樣式用 tokens。

## 傳票輸入（B2）

- 畫面在 `features/journal/`：`JournalList`（清單）、`JournalEditor`（輸入與送審、審核、過帳、作廢）、`AccountCombobox`（科目自動完成）；分錄的純函式（合計、Ctrl+B 補平、F3 複製、轉成 API 格式）在 `model.ts`，有單元測試。
- 鍵盤：可輸入欄位都標 `data-nav`，Enter 依畫面順序跳下一欄（借方有金額就跳過貸方，最後一欄再按 Enter 新增一列）；新增欄位時也要標 `data-nav`，否則 Enter 會略過它。
- 常用分錄範本：`/companies/{cid}/journal-templates`（GET gl.view；POST、DELETE gl.create），存在帳套庫 `journal_templates`，規則在 `Core.Accounting.JournalTemplateRules`；範本不是傳票，不計試用版筆數、可不平衡、金額可空白。
- 端到端測試分兩個 Playwright 專案：`setup`（啟用精靈）先跑，其他規格檔沿用它建立的管理員與公司（`admin`／`admin-pass-123`）。

## 簡易記帳（B3）

- 端點 `/companies/{cid}/quick-entries`（cashbook 模組）：`GET /setup`（類別與付款方式對應到的科目）、`GET`、`POST`、`DELETE /{id}`（尚未過帳才能刪，釋放試用名額）、`POST /{id}/void`（另需 gl.post）、`POST /{id}/attachments`（multipart 欄位 `file`）、`GET /{id}/attachments/{aid}`。
- 類別、付款方式與分錄規則在 `Core.Accounting.QuickEntryRules`（06-taiwan-compliance 對照表），依「啟用中明細科目的名稱」找科目；找不到回 422 `QUICK_ENTRY_ACCOUNT_MISSING`。
- 一張卡片＝一筆 `documents`（`doc_type = quick_entry`，單號 `Q`＋年月＋4 碼，計試用版 1 筆）＋一張傳票（`source_type = document`，不計筆數）。建立者可自行審核（有 gl.approve、gl.post，未開職能分離且在審核上限內）就直接過帳，否則送審等待審核。
- 單據狀態跟著傳票：在「傳票」審核、過帳、作廢時同步更新單據（`JournalEntryEndpoints.ActAsync`）；單據產生的傳票不能退回草稿（409 `ENTRY_FROM_DOCUMENT`）。新增其他會計入帳的單據時沿用 `source_type`／`source_id` 與這個同步。
- 附件存在帳套庫（加密、跟著備份），規則與做法見下方「附件（B10）」。
- 前端 `features/quick/`：`QuickEntryCard`（卡片、數字鍵盤、分錄預覽、最近記錄）與 `model.ts`（預覽與鍵盤的純函式）。`request` 支援 `form`（multipart）與 `asBlob`（下載）。

## 應收與收款（B4）

- 往來對象 `/companies/{cid}/partners`（GET sales.view；POST、PUT sales.update），不刪除只停用，不計試用版。統編檢查與訊息同公司資料。
- 應收帳款來自總帳：已過帳、借記「應收帳款」類科目（`ReceivableRules.IsReceivableAccount`：借方科目且名稱以「應收帳款」開頭）並帶 `partner_id` 的分錄列。`GET /receivables?partnerId&exceptReceipt` 列出未收，`GET /receivables/aging?asOf` 是帳齡（入帳日＋客戶收款天數後逾期天數分組）。傳票分錄的 `partnerId` 由 API 檢查存在且啟用。
- 收款單 `/companies/{cid}/receipts`（sales 模組）：`documents.doc_type = receipt`、單號 `R`＋年月＋4 碼（`Core.Accounting.DocumentNumbers`），沖帳明細在 `document_allocations`（對應分錄列）。流程同傳票（submit／return／approve／post／void），過帳時拋轉一張已過帳的收入傳票（借 現金／銀行存款、貸 應收帳款，都帶客戶），只有收款單計 1 筆。
- 未作廢的收款單（含草稿）都會佔用應收帳款的未收金額，避免兩張草稿重複沖同一筆；送審、過帳時再檢查一次。
- 單據編輯鎖：`POST /receipts/{id}/lock` 取得或續約（15 分鐘），`DELETE` 釋放；建立收款單的人自動持有。修改草稿必須持有鎖（409 `LOCK_REQUIRED`），他人持有時回 409 `DOCUMENT_LOCKED` 並寫出姓名。事件 `document.locked／unlocked／changed` 經 `Notifier.DocumentAsync` 廣播。前端 `ReceiptEditor` 開啟時取鎖、使用者有操作時每 4 分鐘續約、關閉時釋放。
- 前端 `features/receivables/`：`CustomerList`、`ReceiptList`、`ReceiptEditor`、`AgingReport`；傳票輸入在應收帳款列多一個客戶欄（`data-nav="partner-N"`）。

## 銀行帳戶與對帳單（B5）

- 端點 `/companies/{cid}/bank-accounts`（cashbook 模組；讀取 view，其餘 update）：帳戶 CRUD、`POST /{id}/statements`（multipart `file`，CSV）、`GET /{id}/statement-lines?from&to&unmatched`、`POST /{id}/match`（自動配對）、`POST|DELETE /{id}/statement-lines/{lid}/match`（手動配對、取消）。
- 帳號用 `FieldProtector` 加密存 `account_no_enc`，另存末 4 碼供遮罩；清單一律遮罩，`GET /{id}` 只對「可看敏感欄位」的角色回完整帳號；稽核日誌不記完整帳號。
- CSV 解析在 `Core.Banking.BankStatementCsv`（依標題名找欄位、民國／西元日期 `Core.Validation.RocDate`、UTF-8 或 Big5、有問題的列略過並回報列號）；配對在 `Core.Banking.BankMatching`（金額與方向相同、日期差 ≤ 3 天、一對一、取日期最近者）。重複匯入時，帳上已有的相同明細（日期、金額、摘要、餘額）略過。
- 對帳單明細不計試用版筆數。由明細建立：`POST /quick-entries` 或 `POST /receipts` 帶 `bankAccountId` 與 `statementLineId`，伺服器在同一交易內檢查金額方向一致並配對（`Features/Banking/BankLinks`）。單據指定銀行帳戶時，拋轉傳票的銀行存款改記該帳戶的會計科目。
- 前端 `features/banking/BankAccounts.tsx`；`QuickEntryCard`、`ReceiptEditor` 接受 `fromStatement` 預填，並在用到銀行時可選銀行帳戶。

## 扣繳與二代健保補充保費（B6）

- 規則在 `Core.Withholding.WithholdingRules`（本國居住個人：50 非固定薪資、9A、9B、51、5A、91、92），數字全部來自法規參數（`withholding_*`、`nhi_supplement_*`、`min_wage_monthly`），由 `WithholdingEndpoints.ParamsAsync` 依給付日讀取；進位在 `RoundingRules.WithholdingTax`（無條件捨去）與 `NhiSupplement`（四捨五入）。
- 端點 `/companies/{cid}/withholdings`：`POST /calculate`（試算，cashbook.view）、`GET`、`POST`（cashbook.create）、`DELETE /{id}`（未過帳）、`POST /{id}/void`（另需 gl.post）、`GET /summary?year`（report.view，依所得人彙總，排除作廢）。
- 一筆扣繳付款＝`documents.doc_type = payment`（單號 `P`＋年月＋4 碼，計 1 筆；`subtotal` 給付總額、`tax` 代扣合計、`total` 實付）＋`withholdings` 一列＋一張付款傳票（借 費用、貸 代扣所得稅／代扣二代健保補充保費／現金或銀行存款）。所得人身分證號加密，畫面與稽核日誌只有遮罩。
- 年度扣繳媒體檔 `POST /withholdings/media-file`（report.export）：`Core.Withholding.WithholdingMediaFile.Build`（純函式，有問題時回 `Problems`，端點轉成 422 `WITHHOLDING_MEDIA_INVALID` 與 `problems` 清單）；代號表在 `WithholdingCodes`（稽徵機關、業別、98／99、92 給付項目、第 11 欄檢查）。格式依 `docs/specs/withholding-u8-114.md`，該文件標示尚未逐字核對原文；改格式時先改規格文件再改程式與 `WithholdingMediaFileTests` 的逐行比對。
- 第 11 欄（`detail_code`）建立時依格式檢查；已過帳後用 `PUT /withholdings/{id}/filing-info` 更正（作廢或關帳期間拒絕）。前端的同一套檢查在 `features/withholding/model.ts`，錯誤 body 的擴充欄位在 `ApiError.extra`。

## 月結與關帳（B7）

- 端點 `/companies/{cid}/periods`：`GET`（gl.view，啟用月份到上個月，新到舊）、`POST /{ym}/close`（gl.post）、`POST /{ym}/reopen`（system.update，body `reason` 必填）；`ym` 是 `YYYY-MM`。
- 規則在 `Core.Accounting.PeriodRules`（`YearMonth`、依序關帳／反關帳、有未過帳資料不能關帳、會計年度最後一個月、年結結轉分錄）。`PeriodStatus` 放在 Core（JSON 列舉轉換只處理 `LittleLedger.Core` 命名空間的列舉）。
- 所有寫入路徑在交易內呼叫 `JournalEntryEndpoints.EnsurePeriodOpenAsync(ctx, 日期)`（新日期與原日期都要查）；新增寫入總帳或修改單據的端點也必須呼叫，否則關帳擋不住。
- 年度最後一個月關帳時產生 `closing` 傳票（`source_type = period`，不計試用版），收入、費用結清轉「累積盈虧」；反關帳作廢它。報表（B8）的損益要排除 `closing` 傳票。
- 已有關帳月份時，公司的啟用月份、會計年度起始月不能改（409 `PERIOD_SETTINGS_LOCKED`）。
- 廣播 `period.closing／closed／reopened`（`Notifier.PeriodAsync`）；前端 `features/periods/PeriodsPage.tsx`，`AppShell` 顯示其他使用者的關帳提示。
- 傳票 DTO 的金額一律補到 2 位小數（SQLite 讀回可能是 `80000.0`）。

## 報表（B8）

- 端點 `GET /companies/{cid}/reports/{name}`：`trial-balance`、`balance-sheet`、`income-statement`、`general-ledger`、`subsidiary-ledger`、`ar-aging`；參數 `from`、`to`（預設本會計年度到今天）、`compare`（`previous_period`／`previous_year`）、`dept`、`accountId`（可給上層科目）、`partnerId`、`includeZero`、`format`（`json`／`pdf`／`xlsx`）。json 需 report.view，pdf、xlsx 另需 report.export 並寫稽核日誌 `export`。
- 報表邏輯全部在 `Core.Reports.ReportBuilder`（純函式，輸入科目與已過帳分錄列），輸出統一的 `ReportDocument`（欄位、列、儲存格、`balanced`、展開目標 `accountId`／`entryId`／`partnerId`／`drillFrom`／`drillTo`）。不要在 SQL 裡加總金額。
- PDF（`ReportPdf`，QuestPDF，啟動時設定 Community 授權與系統字型）與 Excel（`ReportExcel`，ClosedXML）都只吃 `ReportDocument`，所以三種格式數字一致；格式規則在 `ReportFormat`（千分位、負數括號、有角分才顯示 2 位小數）。
- 試用版 PDF 的浮水印（T4）：`ReportPdf.Render` 的 `watermark` 參數，端點依 `IEditionProvider` 為 Trial 時傳 `ReportPdf.TrialWatermark`，畫在頁尾上方；測試用 PdfPig 讀回文字（先做 NFKC，字型會把「小」對成康熙部首）。
- 應收帳齡的計算在 `ReceiptEndpoints.AgingRowsAsync`，`/receivables/aging` 與報表共用。
- 前端 `features/reports/`：`ReportsPage`（左側報表、條件列、仿紙本預覽、匯出）、`model.ts`（網址、格式、展開）；查詢條件存在 `AppShell` 的 view，從傳票返回時保留。下載用 `lib/download.ts`。

## 首頁儀表板（B9）

- 端點 `GET /companies/{cid}/dashboard?month=YYYY-MM`（report.view）：本月收入／支出／淨利、應收未收（含逾期）、本期營業稅預估（401／403 才有）、近 6 個月趨勢、待辦（`TodoKind`）。數字的計算在 `Core.Reports.DashboardBuilder`，口徑與綜合損益表、帳齡表相同，測試會比對兩者。
- 前端 `features/dashboard/`：`Dashboard`（試用版時第 4 張卡改為筆數）、`model.ts`（待辦文字與去處、趨勢長條比例、簡易／專業模式存 localStorage）。簡易模式只隱藏 `MENU` 裡標 `pro` 的項目，不影響權限。
- 只給螢幕閱讀器的文字用共用的 `.visually-hidden`（`ui/ui.css`）。

## 附件（B10）

- 共用邏輯在 `Features/Attachments/AttachmentStore`（讀表單、加連結、清單、下載／`?inline=true` 預覽、刪草稿時清除），規則在 `Core.Attachments.AttachmentRules`（10 MB、每筆 5 個、以檔頭判斷 JPEG／PNG／WebP／HEIC／PDF、SHA-256、檔名清理）。上傳端點自行讀取表單，不綁 `IFormFile`，讓權限檢查先於表單解析。
- 端點掛在各單據底下（權限依所屬單據）：簡易記帳在 `QuickEntryEndpoints`，收款單與傳票在 `AttachmentEndpoints`。新增可附檔的單據時，在交易內先檢查不是作廢、期間未關帳，再呼叫 `AttachmentStore.AddAsync`；刪除草稿時呼叫 `RemoveAllAsync`。
- 內容存在 `attachment_blobs`（每本帳套同一內容一份），`attachments` 只存連結；同一檔案再傳到同一筆單據回 200 與原附件。
- 前端 `features/attachments/`：`AttachmentPanel`（清單、拖放上傳、預覽）、`AttachmentPreview`、`model.ts`。型別檢查用 `pnpm --dir apps/desktop typecheck`（`tsc -p .` 不會檢查任何檔案）。

## 授權與升級（T2）

- 版本來自 `Features/Licensing/LicenseService`（實作 `IEditionProvider`）：讀資料夾的 `license.lllic`，以 `Core.Licensing.LicenseFile.Open` 驗 Ed25519 簽章（封套格式同法規參數更新包），無檔、驗章失敗或訂閱到期都是試用版；壞檔經 `LicenseAuditQueue` 由背景寫入稽核 `license_invalid`。
- 端點 `GET /api/v1/license`（system.view，AnyCompany）、`POST /api/v1/license/activate`（system.update，multipart `file`）：驗章、拒絕過期或人數／帳套不足的授權，寫稽核 `license_activated`，替每家公司廣播 `trial.updated`。
- 正式版的席次與帳套數用 `LicenseGuard`（與 `TrialGuard` 一起在建立使用者、公司的交易內呼叫）；`IEditionProvider.GetLimitsAsync` 提供上限。
- 公鑰：`LicenseSigningKeys.Production`（已有封閉測試用的 `dev-2026-12-15`；只新增不替換，移除會讓它簽的授權全部失效）；Debug 建置另信任設定 `Licensing:DevelopmentPublicKey`。開發用授權檔：`node tools/license/license.mjs keygen <repo 外的資料夾>`，再 `issue <pem> <keyId> --licensee 名稱 --out <repo 外>/x.lllic`。`*.pem`、`*.lllic` 不進 repo。
- 測試：`new ApiFactory { RealLicensing = true }` 改用真的授權檔，`ApiFactory.SignLicense(payload)` 以測試金鑰簽章。

## 升級對話框與提示（T3）

- `app/UpgradeDialog.tsx`（原生 `<dialog>`，Esc／「稍後再說」關閉）：說明上限、資料不會遺失、正式版差異、匯入授權檔（非管理員只看到請洽管理員）。版本名稱用 `EDITION_LABEL`（商務版等，與精靈一致）。
- 開啟時機都在 `AppShell`：狀態列「升級」、`setView` 遇到試用版已滿且 `isNewRecord(view)`、`TRIAL_LIMIT_EVENT`（`api/http.ts` 收到 402 `TRIAL_LIMIT_REACHED` 時發出）。新增會建立記錄的畫面時，要讓 `isNewRecord` 認得它。
- 筆數一律經 `updateTrial` 更新（API 與 SignalR 都是），16–19 筆增加時顯示 `trialToast` 輕提示。
- 端到端：`trial-limit` 專案最後跑（會填滿 20 筆並升級）；`playwright.config.ts` 每次產生一組臨時授權金鑰，公鑰經 `Licensing__DevelopmentPublicKey` 給 API。

## 封閉測試與安裝驗證（B11）

- 手冊在 `docs/08-closed-beta.md`（取得安裝檔、檢查清單、回報方式、發版步驟）。
- `Package` 工作流程：建置要發佈的安裝檔後，另以下一個修訂版號再建一次做升級測試；腳本在 `apps/desktop/scripts/`：`upgrade-check.mjs seed|verify`（資料跨版本）、`gui-smoke-windows.mjs`（Playwright 經 WebView2 DevTools）、`gui-smoke-macos.sh`。上傳的 artifact 是第一次建置的安裝檔。
- 系統需求：macOS 15 以上（`minimumSystemVersion`，隨 .NET 的支援清單調整）、Windows 11 建議；Mac 出 Apple 晶片與 Intel 兩個 DMG（單一檔案的 sidecar 不能用 `lipo` 合併成通用版）。
- 改了登入、狀態列（`已連線`、`data-live`）或 sidecar 協定時，記得一併看這些腳本。

## Logo 與使用說明

- 標誌：`apps/desktop/src/assets/logo-mark.svg`（算盤，品牌圖檔，顏色不走 tokens）；畫面上一律用 `ui/Logo.tsx`。換標誌時同步更新 `public/logo-mark.svg`、`assets/app-icon.png`，再以 `pnpm tauri icon` 重產 `src-tauri/icons/`。
- 使用說明與常見問題：內容在 `features/help/content.ts`（`GUIDE` 步驟可帶 `go` 前往畫面、`FAQ`），搜尋在 `model.ts`；選單「使用說明」、頂部列「說明」、F1（對話框，不離開目前畫面）。說明頁的「回報問題或意見」開 Google 表單：網址在 `lib/links.ts` 與 `src-tauri/src/links.rs`（`open_feedback_form`，前端不能傳入網址），兩處要一致。只寫這一版做得到的事，新增或改變功能時一併更新說明。

## 測試要求

- `LittleLedger.Core` 單元測試覆蓋率 90% 以上：借貸平衡、取號、過帳、作廢、關帳、試用版計數、四捨五入。
- 每個 API 端點至少一個權限測試（無權限回 403）。
- 試用版限制要有專屬測試（見 `docs/07-tasks-trial.md` 的 T 系列驗收條件）。
- 同一組測試資料在 SQLite 與 PostgreSQL 產出的報表必須逐元一致。

## 設計

- 介面依 `docs/05-ui-spec.md` 與 `design/tokens.json`；顏色、字級、間距一律用 tokens，不在元件內寫死色碼。
- 點擊範圍至少 44×44px，文字對比至少 4.5:1，所有操作可用鍵盤完成。

## 不確定時

規格沒寫到的地方，選最保守、最不會造成帳務錯誤的做法，並在 `docs/00-decisions.md` 的「開發中提出的問題」區新增一行，不要自行擴大範圍。
