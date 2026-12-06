# 03 資料模型

## 基準

| 項目 | 規定 |
| --- | --- |
| 主鍵 | UUID v7；SQLite 存 TEXT。給使用者看的單號另外編碼 |
| 金額 | `NUMERIC(18,2)`；單價、數量 `NUMERIC(18,4)` |
| 時間 | 日期 `DATE`；時間戳記 `TIMESTAMPTZ`（SQLite 存 ISO 8601 UTC） |
| 共通欄位 | 每張業務表都有 `created_by`、`created_at`、`updated_by`、`updated_at`、`version`（樂觀鎖定） |
| 試用版欄位 | 會計資料表（journal_entries、documents）加 `counts_toward_trial BOOLEAN NOT NULL DEFAULT false` |
| 刪除 | 已過帳不實體刪除，改 `status = void`；草稿可刪除並寫稽核日誌 |

系統庫（全系統一個）存使用者、權限、公司清單與授權；每家公司另有一個帳套庫存帳務。

## 系統庫

### companies 公司

| 欄位 | 型別 | 說明 |
| --- | --- | --- |
| id | UUID PK | |
| name / short_name | VARCHAR(100) / VARCHAR(20) | 公司全名、簡稱 |
| tax_id | CHAR(8) NULL | 統一編號，含檢查碼驗證；自由工作者可空 |
| tax_reg_no | CHAR(9) NULL | 稅籍編號 |
| org_type | ENUM | company／firm（商號）／professional（執行業務）／individual |
| vat_type | ENUM | general_401／mixed_403／small／exempt |
| owner_name / phone / address | VARCHAR | 負責人、電話、營業地址 |
| fiscal_start_month | SMALLINT | 會計年度起始月，預設 1 |
| start_period | CHAR(7) | 啟用月份 YYYY-MM，之前的期間不可輸入 |
| edition | ENUM | trial／personal／business／pro（由授權決定，這裡存快取） |
| db_location | TEXT | 帳套庫位置 |
| logo_blob / seal_blob | TEXT NULL | 公司 Logo、印鑑圖檔路徑 |

### users 使用者

| 欄位 | 型別 | 說明 |
| --- | --- | --- |
| id | UUID PK | |
| username | VARCHAR(50) UNIQUE | 登入帳號 |
| display_name / email | VARCHAR(50) / VARCHAR(200) | |
| password_hash | TEXT | Argon2id |
| totp_secret_enc | TEXT NULL | 雙因素驗證金鑰，欄位級加密 |
| must_change_password | BOOLEAN | 首次登入強制改密碼 |
| status / expires_at | ENUM / DATE NULL | active／disabled；外部查帳者可設到期日 |
| failed_logins / locked_until | SMALLINT / TIMESTAMPTZ NULL | 錯誤 5 次鎖定 |

### roles 角色、role_permissions 角色權限

roles：`id`、`name`、`is_builtin`、`description`。

role_permissions：

| 欄位 | 型別 | 說明 |
| --- | --- | --- |
| role_id | UUID FK | |
| module | VARCHAR(30) | gl／cashbook／sales／purchase／inventory／einvoice／payroll／report／system |
| action | ENUM | view／create／update／delete／approve／post／export |
| PK | (role_id, module, action) | 有列即代表有權限 |

### user_company_roles 使用者公司授權

| 欄位 | 型別 | 說明 |
| --- | --- | --- |
| user_id / company_id / role_id | UUID FK | 同一人在不同公司可有不同角色 |
| dept_scope / warehouse_scope | JSON NULL | 可存取的部門、倉庫 id 清單；NULL = 全部 |
| approve_limit | NUMERIC(18,2) NULL | 單筆審核上限；NULL = 不限 |
| can_view_sensitive | BOOLEAN | 可看薪資、身分證字號 |

### licenses 授權

| 欄位 | 型別 | 說明 |
| --- | --- | --- |
| id | UUID PK | |
| license_blob | TEXT | 簽章授權檔原文 |
| edition | ENUM | personal／business／pro |
| model | ENUM | perpetual（買斷）／subscription（訂閱） |
| seats / max_companies | SMALLINT | 同時連線人數、帳套數 |
| expires_at | DATE NULL | 訂閱到期日；買斷為 NULL |
| updates_until | DATE NULL | 法規更新到期日 |
| last_verified_at | TIMESTAMPTZ | 訂閱每 30 天連線驗證，寬限 14 天 |

### audit_log 稽核日誌（只新增）

| 欄位 | 型別 | 說明 |
| --- | --- | --- |
| id | BIGINT PK | 遞增 |
| company_id / user_id | UUID | |
| at / device | TIMESTAMPTZ / VARCHAR(100) | 時間、電腦名稱 |
| action / entity / entity_id | VARCHAR | 例如 post／journal_entry／id |
| before / after | JSON NULL | 修改前後值 |
| prev_hash / hash | CHAR(64) | SHA-256 雜湊鏈 |

## 公司帳套庫

### accounts 會計科目

| 欄位 | 型別 | 說明 |
| --- | --- | --- |
| id | UUID PK | |
| code / name | VARCHAR(10) UNIQUE / VARCHAR(50) | 科目代號、名稱 |
| category | ENUM | asset／liability／equity／revenue／expense |
| parent_id | UUID NULL | 上層科目 |
| is_postable | BOOLEAN | 只有明細科目可入帳 |
| normal_side | ENUM | debit／credit |
| is_active | BOOLEAN | |

### periods 會計期間

`id`、`year`、`month`、`status`（open／closed）、`closed_by`、`closed_at`、`reopened_by`、`reopened_at`、`reopen_reason`（最後一次反關帳）、`closing_entry_id`（年度最後一個月關帳時產生的年結結轉傳票）。沒有紀錄的月份視為未關帳。

### journal_entries 傳票

| 欄位 | 型別 | 說明 |
| --- | --- | --- |
| id | UUID PK | |
| entry_no | VARCHAR(20) UNIQUE NULL | 過帳前取號，由伺服器在交易內產生 |
| temp_no | VARCHAR(20) NULL | 雲端版離線時的暫編號 |
| entry_date | DATE | 需落在未關帳期間 |
| entry_type | ENUM | receipt／payment／transfer／opening／closing |
| memo | VARCHAR(200) | |
| status | ENUM | draft／pending／posted／void |
| source_type / source_id | VARCHAR(30) / UUID NULL | 由單據拋轉時記錄來源 |
| approved_by / posted_at | UUID / TIMESTAMPTZ NULL | |
| counts_toward_trial | BOOLEAN | 手動傳票為 true；拋轉、期初、結轉為 false |

### journal_lines 傳票分錄

| 欄位 | 型別 | 說明 |
| --- | --- | --- |
| id | UUID PK | |
| entry_id / line_no | UUID FK / SMALLINT | |
| account_id | UUID FK | 必須是 is_postable 科目 |
| dept_id / project_id / partner_id | UUID NULL | 部門、專案、往來對象 |
| memo | VARCHAR(200) | |
| debit / credit | NUMERIC(18,2) | CHECK：其中一個為 0；整張傳票借貸合計相等才能送審 |

### documents 單據、document_lines 單據明細

documents：

| 欄位 | 型別 | 說明 |
| --- | --- | --- |
| id | UUID PK | |
| doc_type | ENUM | receipt／payment／quick_entry（試用版）；sales／sales_return／purchase／purchase_return（商務版） |
| doc_no / doc_date | VARCHAR(20) / DATE | |
| partner_id / warehouse_id / dept_id | UUID NULL | |
| category_code | VARCHAR(30) NULL | 簡易記帳的類別（例如 rent、utilities） |
| payment_method | ENUM NULL | cash／bank／credit_card |
| status | ENUM | 同傳票 |
| subtotal / tax / total | NUMERIC(18,2) | |
| einvoice_id / entry_id | UUID NULL | 關聯發票、拋轉的傳票 |
| lock_user_id / lock_expires_at | UUID / TIMESTAMPTZ NULL | 單據編輯鎖 |
| counts_toward_trial | BOOLEAN | 使用者建立的單據為 true |

document_lines：`id`、`document_id`、`line_no`、`item_id NULL`、`description`、`qty NUMERIC(18,4)`、`unit_price NUMERIC(18,4)`、`tax_type`（taxable／zero／exempt）、`amount NUMERIC(18,2)`。

### partners 往來對象

`id`、`kind`（customer／vendor／both）、`name`、`tax_id CHAR(8) NULL`、`contact`、`phone`、`email`、`address`、`payment_terms_days`、`is_active`。

### bank_accounts 銀行帳戶、bank_statement_lines 對帳單明細

bank_accounts：`id`、`name`、`bank_code`、`account_no_enc`（欄位級加密，畫面遮罩）、`account_id`（對應會計科目）、`is_active`。

bank_statement_lines：`id`、`bank_account_id`、`txn_date`、`description`、`amount`（正收負支）、`balance`、`matched_document_id NULL`、`import_batch_id`。

### withholdings 扣繳紀錄

`id`、`document_id`、`payee_name`、`payee_id_enc`、`income_type`（salary／professional／rent／interest…）、`gross_amount`、`withholding_tax`、`nhi_supplement`（二代健保補充保費）、`pay_date`。

### tax_params 法規參數

`id`、`key`（例如 `vat_rate`、`min_wage_monthly`、`nhi_supplement_rate`）、`value JSON`、`effective_from DATE`、`effective_to DATE NULL`、`source`（公告來源說明）。

### attachments 附件

`id`、`entity`（`document`／`journal_entry`）、`entity_id`、`file_name`、`sha256`、`mime`、`size`、`uploaded_by`、`uploaded_at`。檔案內容存在帳套庫的 `attachment_blobs`（`sha256` 主鍵、`content`、`size`、`created_at`），同一內容只存一份（B10）。

### 後續階段才實作

| 資料表 | 用途 | 階段 |
| --- | --- | --- |
| items、warehouses、stock_moves | 商品、倉庫、庫存異動與月加權平均成本 | 2 |
| einvoices、einvoice_tracks | 電子發票、字軌 | 2 |
| employees、payroll_runs、payroll_lines | 薪資 | 3 |
| fixed_assets、depreciation_runs | 固定資產與折舊 | 3 |
| sync_outbox、sync_inbox | 雲端同步 | 4 |

## 試用版計數查詢（參考）

```sql
SELECT
  (SELECT COUNT(*) FROM journal_entries WHERE counts_toward_trial = 1)
+ (SELECT COUNT(*) FROM documents       WHERE counts_toward_trial = 1) AS used;
```

草稿刪除時列直接消失，自然釋放名額；作廢只改 `status`，仍被計入。
