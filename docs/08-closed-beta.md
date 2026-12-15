# 封閉測試手冊（B11）

給參與試用版封閉測試的人。自動化測試（CI 與 `Package` 工作流程）已涵蓋的項目列在最後，測試時把時間花在機器沒辦法代勞的地方。

## 系統需求

| | Windows | Mac |
| --- | --- | --- |
| 作業系統 | **Windows 11**（建議）；Windows 10 22H2 多半可執行但不在 .NET 10 官方支援範圍，不保證 | **macOS 15 Sequoia 以上**；更舊的系統安裝檔會直接拒絕開啟 |
| 處理器 | x64（Intel／AMD）；ARM 版 Windows 11 以模擬執行，未測試 | Apple 晶片（M1 以後）或 Intel，各有一個安裝檔 |
| 其他 | 需要 WebView2（Windows 11 內建；少數沒有的 Windows 10 安裝時會連網下載，離線會失敗） | Intel Mac 需是能升級到 macOS 15 的機型（大約 2018 年以後） |

依據：後端內建 .NET 10，其官方支援清單見 https://github.com/dotnet/core/blob/main/release-notes/10.0/supported-os.md 。

## 取得安裝檔

- 維護者在 GitHub Actions 手動執行 `Package` 工作流程，或推送 `v*` 標籤；完成後在該次執行的 Artifacts 下載：
  - `littleledger-windows-x64`：Windows（`小帳房_x.y.z_x64_zh-TW.msi`）
  - `littleledger-macos-apple-silicon`：M1 以後的 Mac（`小帳房_x.y.z_aarch64.dmg`）
  - `littleledger-macos-intel`：Intel Mac（`小帳房_x.y.z_x64.dmg`）
- 不確定 Mac 是哪一種：點左上角蘋果選單 →「關於這台 Mac」，「晶片」寫 Apple M 開頭就是 Apple 晶片，「處理器」寫 Intel 就是 Intel。裝錯版本時 Apple 晶片的 Mac 會用 Rosetta 執行 Intel 版（較慢），Intel Mac 則打不開 Apple 晶片版。
- 目前**尚未簽章**（簽章 secrets 設定後才會簽章與公證）：
  - Windows 會出現 SmartScreen「Windows 已保護您的電腦」，按「其他資訊」→「仍要執行」。
  - macOS 第一次開啟會被 Gatekeeper 擋下：在「系統設定 → 隱私權與安全性」按「強制打開」，或在 Finder 對 App 按右鍵選「打開」。
  - 2026-12-15 以前的 Mac 安裝檔沒有任何簽章，會顯示「已損毀，無法打開」：請改用新的安裝檔；或在終端機執行 `xattr -cr /Applications/小帳房.app` 後再開啟。
  - 這兩個提示請在回報時註明有沒有出現，簽章後要再測一次確認消失。

## 測試授權（筆數不限、有期限）

封閉測試發給每位測試者一份授權檔，匯入後就沒有 20 筆限制，到期自動回到試用版（資料保留，只是不能再新增）。

- 簽發者（維護者）在自己的電腦，用保管在 repo 外的私鑰 `license-signing.pem`（Key id `dev-2026-12-15`）簽發：
  ```
  node license.mjs issue ~/.littleledger-keys/beta/license-signing.pem dev-2026-12-15 \
    --licensee "測試者姓名" --seats 3 --books 1 --expires 2027-03-31 \
    --id LL-BETA-0001 --out ~/Desktop/beta-0001.lllic
  ```
  每份授權用不同的 `--id`（LL-BETA-0001、0002…），稽核日誌的 `license_activated` 會記下是哪一份。
- 測試者：登入後按狀態列「升級」→「匯入授權檔」選 `.lllic`（需系統管理員）。狀態列不再顯示筆數即成功。
- `license.mjs` 只要 Node.js 22 以上，可從 repo 的 `tools/license/` 單獨下載使用。
- 私鑰遺失就無法再簽發，需重新產生金鑰並重建安裝檔，已發出的授權也會失效；請另外備份到離線位置，不要放雲端硬碟。

## 測試前

- 請用**測試資料**，不要輸入真實的身分證號、銀行帳號或客戶資料。
- 資料位置：Windows `%APPDATA%\LittleLedger`、macOS `~/Library/Application Support/LittleLedger`。重新測試啟用精靈時，先關閉 App 再整個資料夾改名（不要直接刪，回報問題時可能需要）。
- 帳套金鑰存在 Windows DPAPI 或 macOS 鑰匙圈（服務名稱 `tw.littleledger`）；只搬資料夾到另一台電腦是打不開帳套的，要用備份檔（`.llbak`）加備份密碼還原。

## 檢查清單

每項標「通過／失敗／不適用」，失敗請附螢幕截圖。

### 安裝、升級、移除

1. 全新安裝後開啟：出現啟用精靈，狀態列顯示「已連線」。
2. 關閉視窗後，工作管理員／活動監視器裡沒有殘留的 `littleledger-server`。
3. 升級：先裝舊版並建立資料（公司、幾筆記帳、附件），再直接安裝新版（Windows 執行新的 MSI；macOS 把新 App 拖進「應用程式」並取代）。開啟後資料都在、可以登入、可以再記一筆；Windows「設定 → 應用程式」只有一個「小帳房」。
4. 移除：Windows 從「設定 → 應用程式」解除安裝、macOS 把 App 丟到垃圾桶，資料夾仍保留（不會誤刪帳）。
5. 有防毒軟體或公司管理的電腦上，安裝與開啟是否被攔截。

### 桌面版才有的行為（瀏覽器測試涵蓋不到）

6. 報表匯出 PDF、Excel，附件下載，年度扣繳媒體檔：檔案存到哪裡、中文檔名是否正確（例如「綜合損益表-1150101-1151207.pdf」）。若存檔位置不明或檔名變成亂碼，請記下系統版本（見 00-decisions B8 的待確認事項）。
7. 附件預覽 PDF、圖片（含 iPhone 的 HEIC）。
8. 視窗縮放到最小尺寸（1280×720）、Windows 顯示比例 125%／150%、macOS Retina：版面不重疊、文字不截斷。
9. 只用鍵盤完成：登入 → 記一筆傳票（Enter 換欄、Ctrl+B 補平、F3 複製上一列）→ 送審。
10. 輸入法：注音、倉頡、拼音在科目、摘要、客戶名稱欄位選字時，Enter 不會被當成「跳下一欄」。
11. 電腦睡眠喚醒、網路斷線再連線後，狀態列回到「已連線」，可繼續操作。

### 帳務流程（請以實際工作的方式操作）

12. 簡易記帳 → 傳票 → 收款單 → 月結關帳 → 報表，數字是否和自己算的一致。
13. 記到第 16 筆起狀態列變色、第 20 筆後出現升級對話框，已記的資料仍可查詢、匯出。
14. 扣繳：產生年度媒體檔後，匯入財政部「各類所得憑單資料電子申報系統」檢核，把檢核結果（含錯誤代碼）回報（規格見 `docs/specs/withholding-u8-114.md`）。
15. 備份與還原：設定備份密碼、手動備份、還原到沙盒，沙盒內容正確且唯讀；下載備份檔，在另一台電腦（或另一個使用者帳號）安裝後，於啟用精靈第 3 步「從備份檔還原」，公司資料與帳都回來。

## 回報問題

用 Google 表單「小帳房｜問題回報、意見回饋與詢問」：程式裡的「使用說明」頁上方按「回報問題或意見」，或直接開 https://docs.google.com/forms/d/e/1FAIpQLSd8YC5sOm7AWvikAImnzg4hoWjhX6GI80rgCvMMZJ3CzCuNJg/viewform 。選「問題回報」後填寫：

- 作業系統、App 版本（登入後狀態列的「版本」）。
- 發生在哪個畫面、操作步驟、預期與實際結果、錯誤訊息全文（畫面上的紅色提示可以直接複製）。
- 截圖請先遮蔽個人與金額資料，上傳到雲端後貼分享連結。
- **不要附上**帳套檔（`books/*.llbook`）、金鑰（`keys/`）、備份檔或備份密碼，也不要填身分證號、銀行帳號。

回覆會進到維護者的 Google 試算表；建議、購買與授權的詢問也用同一張表單。

## 自動化已涵蓋（不必重複手測）

- `CI`（每次推送，Windows 與 macOS）：後端單元與 API 測試（含每個端點的權限）、前端單元測試、Playwright 端到端（啟用精靈、簡易記帳、傳票、收款、銀行、扣繳、月結、報表、附件、儀表板、20 筆上限與升級）、sidecar 煙霧測試、版本號一致（`node tools/version.mjs check`）。
- `Package`（手動或標籤）：建置 MSI 與兩種 DMG（Apple 晶片在 Apple 晶片機器、Intel 在 Intel 機器上建置與測試），確認 Mac 版的最低系統為 15.0、執行檔架構正確，實際安裝後執行 sidecar 煙霧測試；以下一個修訂版號再建一次，安裝在舊版上，確認資料、加密帳套、附件、稽核雜湊鏈都在且可寫入（`scripts/upgrade-check.mjs`）；Windows 用 Playwright 接上 WebView2 實際登入並確認即時連線，再關閉視窗確認 API 結束（`scripts/gui-smoke-windows.mjs`）；macOS 確認 App 啟動 sidecar、只聽 127.0.0.1、無權杖回 401、結束 App 後 API 結束（`scripts/gui-smoke-macos.sh`）。

## 發版

1. `node tools/version.mjs set x.y.z`（同時改桌面、Rust、API 的版本號），commit。
2. 推送 `vx.y.z` 標籤，或在 GitHub › Actions › Package › Run workflow 填「要發佈的版本標籤」`vx.y.z`。`Package` 產出安裝檔、跑完上述安裝與升級測試，再建立公開的 GitHub Release（固定檔名，官網 ezcount.pages.dev 的下載按鈕自動指向最新版）。
