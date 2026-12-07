# 小帳房 LittleLedger

> Repo 名稱 `ezcount` 沿用備選品牌「易計通」；產品目前的工作名稱為「小帳房」。品牌定案前，程式內的產品名稱集中放在一個設定常數，日後一次替換。

台灣中小企業、微型企業與自由工作者用的桌面會計軟體。單一安裝檔，Windows 與 macOS 同步推出，資料預設存在使用者自己的電腦，可多人在區網共用，另提供雲端同步版。

> **目前階段：試用版（Trial Edition）開發。** 試用版功能等同個人版 MVP，限制每個帳套最多 **20 筆交易紀錄**。完整規則見 [docs/01-product-and-trial.md](docs/01-product-and-trial.md)。

## 給 Claude Code 的閱讀順序

1. [CLAUDE.md](CLAUDE.md)：開發守則與不可違反的規則（先讀）
2. [docs/01-product-and-trial.md](docs/01-product-and-trial.md)：產品定位、版本、**試用版 20 筆限制規格**
3. [docs/02-architecture.md](docs/02-architecture.md)：系統架構、部署模式、技術選型、repo 結構
4. [docs/03-data-model.md](docs/03-data-model.md)：資料表定義
5. [docs/04-api.md](docs/04-api.md)：API 清單與即時通知事件
6. [docs/05-ui-spec.md](docs/05-ui-spec.md)：畫面清單、版面、介面規範（設計 tokens 在 [design/tokens.json](design/tokens.json)）
7. [docs/06-taiwan-compliance.md](docs/06-taiwan-compliance.md)：台灣法規、稅務參數與格式驗證
8. [docs/07-tasks-trial.md](docs/07-tasks-trial.md)：**試用版開發工作清單**（依序實作，每項有驗收條件）
9. [docs/00-decisions.md](docs/00-decisions.md)：已定案與未定案的決策紀錄
10. [docs/08-closed-beta.md](docs/08-closed-beta.md)：封閉測試手冊（安裝、升級、檢查清單、回報方式、發版）

## 試用版一句話規格

單機模式（SQLite）、1 個公司帳套、最多 3 位使用者；具備啟用精靈、使用者與權限、會計科目、傳票、簡易記帳、應收收款、銀行、扣繳、月結、基本報表、備份；**每個帳套交易紀錄上限 20 筆**，達上限後只能查詢與匯出，輸入正式授權序號即解除限制、資料完整保留。

## 技術選型摘要

| 層 | 技術 |
| --- | --- |
| 桌面用戶端 | Tauri 2 + React + TypeScript |
| 應用伺服器 | ASP.NET Core（.NET LTS），以 Tauri sidecar 方式隨程式啟動 |
| 資料庫 | 試用版／單機：SQLite（WAL）；多人版：PostgreSQL |
| 報表輸出 | QuestPDF（PDF）、ClosedXML（Excel） |
| 測試 | xUnit（後端）、Vitest（前端）、Playwright（端對端） |

## 設計來源（Claude 產出的原始文件，僅供人閱讀）

- 系統架構規劃：https://claude.ai/artifact/HVYWLH98dLGkmxywgf1gjC
- 技術規格 v0.1：https://claude.ai/artifact/My3TXMQTYhCbuFPuMUzYcU
- 介面設計稿（畫布）：https://claude.ai/artifact/LAMMzHPMQUxW9ex7V2WfmF
- 介面規範（Design System）：https://claude.ai/artifact/Dv8wzMkrqSKVVv3TH8SU5j

以上連結需要登入原作者帳號才能開啟；本 repo 的 `docs/` 已包含實作所需的全部內容，不依賴這些連結。

## 授權

尚未決定（私有專案）。
