# 00 決策紀錄

## 已定案（2026-12-05）

| 項目 | 決定 | 影響 |
| --- | --- | --- |
| 產品名稱 | 暫定「小帳房」（LittleLedger）；備選「易計通」（ezcount） | 商標、網域、App 名稱尚待檢索。ezcount 與以色列開票軟體 EZCount 撞名 |
| Logo | 尚未決定；候選「小帳房 B 算盤」與「易計通 C 計算格」 | 程式內先用臨時圖示，集中放在 `apps/desktop/src/assets/brand/`，日後一次替換 |
| 收費模式 | 買斷＋年度法規更新費，與訂閱制並行 | 授權檔需同時支援永久與到期制 |
| 首發平台 | Windows＋macOS 同步 | macOS 需 Apple 公證；測試矩陣加倍 |
| 雲端同步版 | 提供（第 4 階段） | 架構採本地優先；試用版不含 |
| 電子發票 | 介接層同時支援加值中心與自建 Turnkey；先串加值中心，自建之後再決定 | 第 2 階段；試用版不含 |
| 操作介面 | 圖形化介面＋版面頁面設計 | 見 `05-ui-spec.md` |
| 先開發試用版 | 功能同個人版 MVP，每帳套 20 筆交易紀錄上限 | 見 `01-product-and-trial.md` |

## 試用版規格中由規劃者先行假設的部分（可調整）

以下為撰寫規格時依常理補上的細節，產品負責人尚未逐條確認；若要調整，改這裡與 `01-product-and-trial.md`：

- 「20 筆」指交易紀錄（傳票、簡易記帳、單據），主檔與期初開帳不計
- 試用版不限時間；最多 3 位使用者、1 個公司帳套、只有單機模式
- 草稿也計入，刪除草稿釋放名額；作廢不釋放
- 試用版 PDF 加浮水印

## 未定案

- [ ] 傳票、單據號碼編碼規則（每月重編或全年連號）
- [ ] 台灣會計科目範本的來源與代號版本
- [ ] 加值中心選商
- [ ] 報表是否需符合特定格式（稅務簽證、銀行貸款用）
- [ ] 正式授權的線上換發服務放在哪裡、離線啟用碼流程
- [ ] 試用版下載與官網

## 開發中提出的問題

（Claude Code 或工程師遇到規格沒寫清楚的地方，在此新增一行：日期、問題、暫定做法。）

- 2026-12-05｜A1：「.NET LTS」指哪一版？｜採 .NET 10（2025-11 發佈的 LTS），以 `server/global.json` 鎖定 SDK 10.0.1xx。
- 2026-12-05｜A1：規格未定義健康檢查端點｜暫定 `GET /api/v1/health`，不需登入，回 `{status, product, version}`；A2 的 sidecar 啟動檢查用這個端點。
- 2026-12-05｜A1：Logo 未定案｜`apps/desktop/assets/app-icon.png` 為暫用圖示，定案後以 `pnpm tauri icon <新圖>` 重新產生 `src-tauri/icons/`。
- 2026-12-05｜A2：一次性權杖放哪個標頭？｜用 `X-LittleLedger-Token`，與日後登入的 `Authorization: Bearer` 存取權杖分開；兩者都需要。
- 2026-12-05｜A2：Tauri 怎麼通知 API 優雅結束？｜stdin 寫入 `shutdown`，5 秒寬限後才強制終止；stdin 關閉亦視為結束訊號。
- 2026-12-05｜A2：macOS 安裝檔架構｜CI 的 macos-latest 為 Apple Silicon，暫時只出 arm64 DMG；Intel／universal 版待確認需求。
- 2026-12-05｜A2：macOS 公證｜.NET self-contained sidecar 在 hardened runtime 下需要 `allow-jit` 等 entitlements（見 `src-tauri/Entitlements.plist`）；尚無 Apple 憑證，簽章與公證流程要等有憑證後實測。
- 2026-12-05｜A2：「安裝後開啟」的自動驗證範圍｜CI 實際安裝 MSI／掛載 DMG，並對安裝後的 API 執行檔做健康檢查與 shutdown 測試；「關閉視窗後 API 結束」在 Linux 以 `tauri dev` 實測通過，Windows／macOS 的 GUI 端對端測試併入 B11（Playwright）。
- 2026-12-05｜A3：角色維護端點（`POST /roles`、`PUT /roles/{id}/permissions`）沒有分配到任務｜A3 只做 `GET /roles`；產品負責人同意併入 A5，已實作。
- 2026-12-05｜A3：權限矩陣沒有「系統」欄｜`system.*` 全部給系統管理員；產品負責人決定查帳者加 `system.view`（可查詢稽核日誌，A5 已加入種子資料）；其他 5 個角色沒有系統權限。
- 2026-12-05｜A3：A3 的端點還沒有登入與權限檢查｜A4 加登入、A5 加權限，已全部補上。
- 2026-12-05｜A3：SQLite 的金額欄位型別｜SQLite 存 TEXT（`"50000.00"`）。若宣告 `NUMERIC(18,2)`，SQLite 會把它轉成浮點數 REAL，違反守則第 1 條；因此金額加總要在 C# 以 `decimal` 計算，不在 SQL 內 SUM。PostgreSQL 提供者加入時用 `NUMERIC(18,2)`。
- 2026-12-05｜A3：試用版 3 位使用者是否含停用帳號｜含。停用不釋放名額，避免「停用再新增」繞過限制（比照作廢不釋放）。
- 2026-12-05｜A3：規格沒有列的錯誤碼｜新增 404 `NOT_FOUND`、428 `IF_MATCH_REQUIRED`（修改時缺少 If-Match）；帳號重複用 400 `VALIDATION_FAILED`（`errors.username`），不另立代碼。
- 2026-12-05｜A3：建立使用者時就需要存密碼｜A3 先以 Argon2id（m=19 MiB、t=2、p=1，PHC 格式）雜湊；初始密碼至少 8 字元且不得等於帳號，`must_change_password = true`。完整密碼政策、登入、鎖定、TOTP 在 A4。
- 2026-12-05｜A3：統一編號何時必填｜公司、商號必填；執行業務、個人可空（03-data-model：「自由工作者可空」）。
- 2026-12-05｜A3：一位使用者在同一家公司可否有多個角色｜不行。`user_company_roles` 主鍵為 (user_id, company_id)，每家公司一個角色。
- 2026-12-05｜A3：稽核日誌何時開始寫｜守則第 5 條要求每次新增修改都要記，所以 A3 已寫入雜湊鏈並以觸發器禁止 UPDATE／DELETE；A6 補 `GET /audit-log/verify` 與查詢。登入前 `user_id` 為空，`device` 暫為 API 主機的電腦名稱。
- 2026-12-05｜A3：帳套檔與系統庫加密｜`companies.db_location` 先填 `books/{id}.llbook`，檔案由後續任務建立（SQLCipher）。規格只要求帳套檔加密，`system.db` 暫不加密，待確認。
- 2026-12-05｜A4：存取權杖用 JWT 還是不透明權杖？｜不透明亂數權杖＋`auth_sessions` 表（只存雜湊）。每次請求查表，登出、停用、改密碼、強制登出（`session.revoked`）可立即生效，符合「每次請求重新檢查」。
- 2026-12-05｜A4：更新權杖怎麼換發｜每次 refresh 同時換新存取與更新權杖；8 小時從登入起算，不因換發延長。重送已換掉的舊更新權杖視為被盜用，整個 session 作廢並寫稽核。
- 2026-12-05｜A4：精靈第 2 步「建立系統管理員」時還沒有人能登入｜新增 `GET /setup/status`、`POST /setup/admin`，只在系統沒有任何使用者時可用（之後回 409 `SETUP_COMPLETED`），建立後直接登入；此帳號密碼由本人設定，不強制改密碼。建立公司的人自動被指派為該公司的「系統管理員」。
- 2026-12-05｜A4：規格未列的登入錯誤碼｜401 `INVALID_CREDENTIALS`（帳號不存在與密碼錯誤回同樣訊息，避免探測帳號）、423 `ACCOUNT_LOCKED`、403 `ACCOUNT_DISABLED`／`ACCOUNT_EXPIRED`（只在密碼正確後才揭露）、403 `PASSWORD_CHANGE_REQUIRED`、401 `INVALID_TOTP`、401 `TOTP_CHALLENGE_EXPIRED`。
- 2026-12-05｜A4：哪些失敗算入 5 次鎖定｜密碼錯、TOTP 錯、變更密碼時目前密碼錯都算；登入成功歸零；鎖定期間的嘗試不再計數也不延長鎖定。
- 2026-12-05｜A4：TOTP 啟用流程端點規格未列｜新增 `POST /auth/totp/setup`（回金鑰與 otpauth URI）、`/auth/totp/enable`（輸入一次驗證碼確認）、`/auth/totp/disable`（需輸入密碼）。登入第二步的挑戰與防重放狀態放在記憶體，API 重啟後需重新輸入帳密。
- 2026-12-05｜A4：管理員重設他人密碼、提前解除鎖定｜產品負責人同意在 A5 加入：`POST /users/{id}/reset-password`（設臨時密碼、強制改密碼、登出所有 session、解除鎖定）與 `POST /users/{id}/unlock`，需 `system.update`。
- 2026-12-05｜A4：欄位加密金鑰放哪裡｜暫放資料夾 `keys/field.key`（權限 600）。它只防「單獨外流資料庫檔」；A9 備份要決定是否連金鑰一起備份，日後可改存 OS 金鑰圈（Windows DPAPI／macOS Keychain）。
- 2026-12-05｜A5：角色是「每家公司」指派，系統資源（使用者、角色）該看哪家公司的權限？｜在任一家公司擁有該權限即可（`AnyCompany`）；但「指派某公司的角色」、「修改某公司」只看該公司的權限（`RouteCompany`），避免 A 公司管理員把自己加進 B 公司。
- 2026-12-05｜A5：精靈第 3 步建立第一家公司時，還沒有人有任何角色｜系統裡沒有任何公司時，已登入者可以建立公司（此時只可能是精靈建立的第一位管理員）；之後建立公司需要 `system.update`。
- 2026-12-05｜A5：04-api 寫 `GET /companies` 也要 `system.update`，但一般使用者登入後必須選公司｜改為：已登入即可，只列出自己有角色的公司；有 `system.view` 者（系統管理員、查帳者）看全部。`GET /companies/{cid}` 同理，看不到的公司回 403。`GET /users`、`GET /roles` 照規格要 `system.update`。
- 2026-12-05｜A5：預設角色能否修改權限｜不能（409 `BUILTIN_ROLE_READONLY`），避免改壞預設矩陣；需要不同組合時新增自訂角色。角色名稱不分大小寫不得重複。
- 2026-12-05｜A5：避免把自己鎖在門外｜停用使用者、改指派角色、修改自訂角色權限時，若會讓某家公司沒有任何「啟用中且有 `system.update`」的使用者，回 409 `LAST_ADMINISTRATOR`。
- 2026-12-05｜A5：資料範圍、金額上限、職能分離目前沒有可套用的端點｜規則寫在 `AccessPolicy`（含單元測試），由 B 系列單據端點套用。職能分離「可關閉」的開關存在哪裡規格未定，暫定 B 系列在公司設定加欄位，預設開啟。
- 2026-12-05｜A6：稽核日誌誰能看哪些｜需 `system.view`；只列出自己有 `system.view` 的公司的紀錄，加上不屬於任何公司的系統紀錄（登入、使用者帳號等）。`verify` 檢查整條鏈（跨公司），只回報筆數與斷點，不回傳內容。
- 2026-12-05｜A6：`verify` 回報方式｜從第 1 筆依序重算，停在第一個斷點：`hash_mismatch`（該筆內容被改）、`prev_hash_mismatch`（與前一筆不相連：前面有刪除、插入或改寫後重算雜湊）、`missing_entries`（id 不連續＝被刪除）。斷點之後的紀錄一律視為無法確認。
- 2026-12-05｜A6：查詢條件｜`entity`、`entityId`、`user`、`from`／`to`（YYYY-MM-DD，以台灣日曆日計算、含首尾），新到舊排序，`limit` 預設 100、最多 500，以 `beforeId` 翻頁。查詢與驗證本身不寫稽核；稽核日誌匯出尚未實作（守則第 5 條要求匯出要記錄，做匯出時一併處理）。
