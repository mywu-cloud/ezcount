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
