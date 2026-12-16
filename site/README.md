# ezcount.pages.dev 官網

純靜態頁（沒有建置步驟）：`index.html`、`site.css`、`site.js`、`_headers`（Cloudflare Pages 的安全標頭與 CSP）、`og.png`（分享預覽圖）。

## 部署到 Cloudflare Pages（一次設定）

1. Cloudflare 主控台 › Workers & Pages › 建立 › Pages › 連結 Git，選 `mywu-cloud/ezcount`。
2. 專案名稱 `ezcount`（`ezacc` 已被他人使用；網址 ezcount.pages.dev），正式分支 `main`。
3. 架構預設「None」，建置指令留空，**建置輸出目錄填 `site`**。
4. 設定 › 建置 › 建置監看路徑（Build watch paths）加入 `site/*`，只有改到官網才重新部署。

## 下載連結

下載按鈕連到 `https://github.com/mywu-cloud/ezcount/releases/latest/download/LittleLedger-…`。推 `v*` 標籤，或在 GitHub › Actions › Package › Run workflow 填「要發佈的版本標籤」（例如 `v0.1.0`，須與程式版本號一致）時，`Package` 工作流程的 `release` 工作會建立 GitHub Release，並用固定檔名上傳三個安裝檔與 `SHA256SUMS.txt`，所以官網不必跟著版本號修改。

## 修改內容

- 文字與程式內「使用說明」一致；只寫這一版做得到的事。
- 線上體驗（`site.js`）：記一筆、紀錄（作廢、範例資料）、傳票、損益表四個頁籤，資料只在記憶體、20 筆上限同試用版（範例資料標「範例」、不佔額度；載入範例只取代舊範例，保留自己記的；範例在時第一次自己記會問「清除範例／保留一起算」）。類別、付款方式與科目對照要和 `Core.Accounting.QuickEntryRules` 一致；單號 `Q`＋西元年月＋4 碼、傳票號同 `JournalEngine.NextEntryNumber`；金額用 BigInt，負數用括號。
- CSP 不允許行內 `style` 屬性與行內腳本：樣式寫在 `site.css`，動態樣式用 `element.style`。
