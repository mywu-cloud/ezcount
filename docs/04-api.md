# 04 API 規格

## 共通慣例

- REST over HTTPS，前綴 `/api/v1`；公司範圍資源一律在 `/api/v1/companies/{cid}/` 之下（下表的「系統」組直接接在 `/api/v1`）。
- 驗證：登入取得 15 分鐘存取權杖＋8 小時更新權杖；每次請求由伺服器重新檢查角色、資料範圍、試用版限制。
- 錯誤：RFC 9457 `application/problem+json`，`detail` 為繁體中文、說明如何修正，`code` 供程式判斷。
- 樂觀鎖定：修改請求帶 `If-Match: <version>`，不符回 `409 Conflict`。
- 權限欄寫「模組.動作」，對應 `role_permissions`。

### 常用狀態碼

| 狀態碼 | code | 時機 |
| --- | --- | --- |
| 400 | `VALIDATION_FAILED` | 欄位格式錯誤（附 `errors` 欄位清單） |
| 401 | `UNAUTHENTICATED` | 未登入或權杖過期 |
| 402 | `TRIAL_LIMIT_REACHED` | 試用版已達 20 筆 |
| 403 | `FORBIDDEN` | 角色或資料範圍不允許 |
| 409 | `VERSION_CONFLICT`、`DOCUMENT_LOCKED`、`PERIOD_CLOSED` | 版本衝突、單據被別人編輯、期間已關帳 |
| 422 | `UNBALANCED_ENTRY` | 借貸不平衡 |

## 端點清單

| 模組 | 方法與路徑 | 用途 | 權限 | 試用版 |
| --- | --- | --- | --- | --- |
| 系統 | `POST /auth/login`、`/auth/totp`、`/auth/refresh`、`/auth/logout` | 登入、雙因素、換發、登出 | 無 | ✓ |
| 系統 | `POST /auth/change-password` | 變更密碼 | 本人 | ✓ |
| 系統 | `GET` `POST /companies`、`GET` `PUT /companies/{cid}` | 公司清單、建立、修改 | system.update | ✓（限 1 家） |
| 系統 | `GET` `POST /users`、`PUT /users/{id}`、`PUT /users/{id}/companies/{cid}` | 使用者、公司授權、資料範圍 | system.update | ✓（限 3 人） |
| 系統 | `GET` `POST /roles`、`PUT /roles/{id}/permissions` | 角色與權限矩陣 | system.update | ✓ |
| 系統 | `GET /license`、`POST /license/activate`（multipart `file`，匯入授權檔） | 授權狀態、匯入授權檔（序號線上換發另案） | GET system.view；activate system.update | ✓ |
| 試用版 | `GET /companies/{cid}/trial-status` | `{edition, used, limit, remaining}` | 登入即可 | ✓ |
| 科目與期間 | `GET` `POST /accounts`、`PUT /accounts/{id}`、`POST /accounts/import-template` | 科目維護、套用台灣科目範本 | gl.update | ✓ |
| 科目與期間 | `GET /periods`、`POST /periods/{ym}/close`、`/reopen` | 月結關帳、反關帳 | gl.post（反關帳限系統管理員） | ✓ |
| 期初開帳 | `POST /opening-balances` | 期初科目餘額、應收未沖 | gl.create | ✓（不計筆數） |
| 傳票 | `GET /journal-entries?from&to&status`、`POST`、`PUT /{id}`、`DELETE /{id}`（限草稿） | 查詢、新增、修改、刪除草稿 | gl.view／create／update／delete | ✓ |
| 傳票 | `POST /journal-entries/{id}/submit`、`/approve`、`/post`、`/void` | 送審、審核、過帳、作廢 | gl.approve／post | ✓ |
| 簡易記帳 | `POST /quick-entries` | 一筆收支卡片，同時產生單據與傳票 | cashbook.create | ✓ |
| 單據 | `GET` `POST /documents?type=`、`PUT /{id}`、`DELETE /{id}`（限草稿） | 收付款單（試用版）、進銷貨（商務版） | 依單據類別 | ✓（收付款） |
| 單據 | `POST /documents/{id}/lock`、`DELETE /documents/{id}/lock` | 取得與釋放編輯鎖 | 該單據 update | ✓ |
| 單據 | `POST /documents/{id}/submit`、`/approve`、`/post`、`/void` | 狀態流轉，過帳時拋轉傳票 | 該單據 approve／post | ✓ |
| 主檔 | `GET` `POST` `PUT /partners`、`/departments` | 客戶廠商、部門 | 對應模組 update | ✓ |
| 銀行 | `GET` `POST /bank-accounts`、`POST /bank-accounts/{id}/statements`、`POST /bank-accounts/{id}/match` | 銀行帳戶、匯入對帳單 CSV、配對 | cashbook.update | ✓ |
| 扣繳 | `GET` `POST /withholdings`、`POST /withholdings/calculate`、`GET /withholdings/summary?year`、`GET /withholdings/codes`、`PUT /withholdings/{id}/filing-info`、`POST /withholdings/media-file` | 扣繳與補充保費、年度彙總、申報代號表、更正申報資料、年度扣繳媒體檔（.U8） | cashbook.view／create／update；彙總 report.view；媒體檔 report.export | ✓ |
| 報表 | `GET /reports/{name}?from&to&compare&dept&accountId&partnerId&includeZero&format=json\|pdf\|xlsx` | trial-balance、balance-sheet、income-statement、general-ledger、subsidiary-ledger、ar-aging | report.view／export | ✓（PDF 浮水印） |
| 附件 | `GET\|POST /{quick-entries\|receipts\|journal-entries}/{id}/attachments`、`GET …/attachments/{aid}?inline` | 上傳、清單、下載／預覽 | 依所屬單據（create／view） | ✓ |
| 備份 | `GET｜PUT /backup-settings`、`POST /backups`、`GET /backups`、`GET /backups/{id}/file`、`POST /backups/import`、`POST /companies/import`（從備份檔建立公司）、`POST /backups/{id}/restore-sandbox`、`POST /backups/{id}/restore` | 備份、還原 | system.update | ✓ |
| 稽核 | `GET /audit-log?entity&action&user&from&to`（`action` 可逗號分隔）、`GET /audit-log/verify` | 查詢、驗證雜湊鏈 | system.view | ✓ |
| 主檔 | `/items`、`/warehouses`、`/stock/*` | 商品、倉庫、庫存 | inventory.* | 商務版 |
| 營業稅 | `GET /vat/{period}/401`、`/media-file` | 申報書、媒體申報檔 | report.export | 商務版 |
| 電子發票 | `POST /einvoices`、`/{id}/void`、`/{id}/allowances`、`GET /{id}/status` | 開立、作廢、折讓、上傳狀態 | einvoice.* | 商務版 |
| 同步 | `POST /sync/push`、`GET /sync/pull?since` | 雲端同步 | 裝置已核准 | 雲端版 |

## 會計資料的建立流程（含試用版檢查）

```
POST /journal-entries
 └─ 驗證權杖 → 檢查 gl.create 與資料範圍
     └─ BEGIN IMMEDIATE（SQLite）／SERIALIZABLE（PostgreSQL）
         ├─ TrialGuard.EnsureCanCreate(companyId)   ← 試用版且 used >= 20 → 402
         ├─ 檢查日期所在期間未關帳                  ← 否則 409 PERIOD_CLOSED
         ├─ 寫入 journal_entries（counts_toward_trial = true）與分錄
         ├─ 寫入 audit_log
     └─ COMMIT
 └─ 廣播 document.changed
```

## 即時通知事件（SignalR `/hubs/notify`，依公司分群組）

| 事件 | 觸發時機 | 用戶端反應 |
| --- | --- | --- |
| `document.locked`／`document.unlocked` | 有人開始或結束編輯 | 顯示「某某編輯中」，開啟時唯讀 |
| `document.changed` | 單據或傳票被修改、過帳 | 已開啟者看到「已有新版本，重新載入」 |
| `period.closing`／`period.closed` | 準備關帳、關帳完成 | 提醒儲存；關帳後該期間唯讀 |
| `trial.updated` | 試用版筆數變動 | 更新狀態列「已用 N／20 筆」 |
| `session.revoked` | 管理員強制登出或停用帳號 | 立即登出 |
