# AGENTS.md

碳衡（Carbon Balance）：可維護、可稽核、可重現的產品碳足跡盤查與計算系統。本文件是人員與 AI 代理共用的工作規則。

## 專案目標

- 正確表達產品生命週期、PCR、盤查資料、排放係數、分配與計算關係。
- 保存完整來源、版本、證據與稽核軌跡。
- 舊版資料或公式須經驗證才能匯入正式模型，不得默認為正確。
- 優先採用受支援、易維護的版本與標準功能，避免不必要的框架與微服務。

## 先讀哪些文件

| 工作 | 文件 |
|---|---|
| 產品行為、驗收條件 | `docs/04_PRODUCT_REQUIREMENTS.md` |
| 模組責任、資料流 | `docs/05_ARCHITECTURE.md`、`docs/adr/` |
| 資料表、PCR、送審檢查規則 | `docs/data-model/` |
| 公式、資料品質、封存包 | `docs/architecture/` |
| 畫面 | `DESIGN.md` |
| 部署、遷移、儲存、維運命令 | `docs/runbooks/` |
| 目前完成度與缺口 | `docs/IMPLEMENTATION_STATUS.md`、`docs/release/RELEASE_READINESS.md` |
| 待領域或外部決定 | `docs/DECISIONS_NEEDED.md` |

`docs/planning-baseline/` 與 `docs/history/` 是歷史紀錄，不是規格，也不更新內容。完整索引見 `docs/README.md`。

### 權威順序

衝突時依序採用：

1. 現行法律、主管機關規則與已確認有效的 PCR。
2. ISO 14067、ISO 14040、ISO 14044、ISO/TS 14027 的適用要求。
3. 已核准 ADR。
4. `docs/04_PRODUCT_REQUIREMENTS.md` 與領域規則文件。
5. GitHub Issue／驗收標準。
6. 舊專題報告、試算表與舊程式碼：只提供歷史線索，不是規格來源。

## 程式結構

| 位置 | 責任 |
|---|---|
| `src/CarbonFootprint.Domain` | 領域規則與計算，不依賴 Web、資料庫、檔案系統或外部 API |
| `src/CarbonFootprint.Application` | 用例契約、匯入匯出，不依賴 Web 或 Infrastructure |
| `src/CarbonFootprint.Infrastructure` | EF Core、物件儲存、掃描、郵件、操作實作 |
| `src/CarbonFootprint.Web` | Razor Pages 與維運命令入口 |
| `tests/` | Unit、Integration、Security、Architecture、Contract、GoldenCases、E2E |
| `tools/CarbonFootprint.LegacyImporter` | 舊資料匯入工具 |

## 開發原則

- 使用 C#、ASP.NET Core 10 LTS、PostgreSQL 18。
- 採模組化單體；沒有量測證據不得拆成微服務。
- 所有資料表使用穩定 ID；名稱、地址、產品名稱不可作為關聯鍵。
- 碳排、活動量、係數與比例使用 `decimal`／PostgreSQL `numeric`，並保存原始精度。
- 單位使用受控代碼與明確換算規則，不可只存文字。
- 排放係數、PCR、公式與 GWP 必須版本化。
- Calculation Run 是不可變快照；修正資料後建立新版本，不覆寫歷史結果。
- 外部輸入在邊界驗證；SQL 一律參數化；授權在後端執行。
- 密碼使用框架安全機制，不自行設計雜湊或驗證流程。
- GET、畫面讀取與報表查詢不得更新資料。

## 行動與核准邊界

- 「分析、檢查、說明、規劃」：讀取資料並回報，不修改程式。
- 「建立、修正、實作」：直接進行範圍內的修改與非破壞性驗證，並依[自動提交與合併](#自動提交pr修正與合併)完成交付。
- 下列操作須先取得明確核准：部署正式環境、刪除資料、旋轉正式憑證、改動正式資料庫、產生費用、擴大需求範圍、建立 tag 或 release，以及自動流程以外的外部寫入。
- 法律、PCR、公式或資料語意有重大歧義時，停止該項領域決策並提出問題；不受影響的工作繼續進行。

## 實作流程

1. 讀取 Issue、相關需求、ADR 與領域規則。
2. 確認會變更的模組、資料結構、風險與驗收條件。
3. 以最小且完整的垂直切片實作。
4. 新增或更新對應測試。
5. 執行[必要驗證](#必要驗證)。
6. 更新受影響文件與 ADR。
7. 依自動流程提交、開 PR、修正並合併，再依[完成回報格式](#完成回報格式)回報。

## 必要驗證

一般變更：

```text
dotnet tool restore
dotnet restore --locked-mode
dotnet format --verify-no-changes --no-restore
dotnet build --configuration Release --no-restore
dotnet test --configuration Release --no-build
```

`Integration` 與 `Security` 需要 PostgreSQL 18：先設定 `CARBON_TEST_DB_CONNECTION` 與 `ConnectionStrings__Database` 指向拋棄式資料庫，再以 Web 專案的 `--migrate` 建立 schema。不得指向既有業務資料庫。SDK 版本由 `global.json` 固定。

| 變更範圍 | 另需驗證 |
|---|---|
| 資料庫 | 全新資料庫套用所有 migration；由前一版本升級；依風險演練 rollback／recovery |
| 計算 | 至少一組手算或受控試算表 Golden Case；單位換算、四捨五入位置、分配、切斷、負值與零值；明細、階段與產品總和一致；舊 run 不因係數更新而改變 |
| 畫面或登入流程 | `tests/E2E` 瀏覽器流程；桌面與手機寬度 |
| 只有文件 | 連結有效、`git diff --check` 通過；免跑 .NET 測試，仍以 PR 的 CI 為準 |

## 自動提交、PR、修正與合併

使用者已授權代理對本 repository 的實作與文件工作，自動完成下列步驟，不需逐次詢問：

1. **提交**：從最新 `main` 建立短生命分支。驗證通過後只提交相關檔案，訊息使用 `feat:`、`fix:`、`docs:` 或 `chore:` 加簡短說明。
2. **開 PR**：推送分支並依 PR 範本開啟可供審查的 PR，base 為 `main`；依賴未合併的 PR 時，以該 PR 的分支為 base 並在說明中註明。
3. **修正**：CI 失敗時找出根本原因，修正後推送到同一分支。與 base 衝突時把 base 合併進來。審查意見視為待評估的回饋，合理的才修改。
4. **合併**：PR 沒有衝突、沒有未處理的審查意見，且最新 commit 的所有 CI 檢查通過後，以 merge commit 合併。疊加的 PR 由底層依序合併，再把上層的 base 改為 `main` 並等待 CI 重跑。
5. **收尾**：確認 `main` 的 CI 通過，移除自己建立的分支與 worktree。

界線：

- 只合併代理為使用者的工作所開的 PR。其他人或 Dependabot 的 PR 須由使用者指定。
- 不 force push、不改寫已推送的歷史、不直接推送 `main`、不略過或停用檢查。
- 工具或平台的權限檢查拒絕某個步驟時，停下並回報，不改用其他方式繞過。
- 同一個失敗修正三次仍未通過時，停下並回報原因。

## 完成回報格式

1. 結論。
2. 修改檔案與模組。
3. 已執行的驗證及結果。
4. 資料／相容性／安全影響。
5. 尚未完成或需領域確認的項目。
6. commit、PR 與合併狀態。

不要以「應該可行」取代實際驗證。

## 禁止事項

- 不得為了通過測試而刪除或弱化測試。
- 不得把資料庫、轉換或計算錯誤吞掉後回傳成功。
- 不得以 UI 隱藏取代後端授權。
- 不得直接複製舊版登入、SQL、資料表或 Google Maps Key。
- 不得提交 secrets、實際客戶資料、授權不明係數或受著作權保護的完整 ISO 內容。
- 不得聲稱系統、報告或計算「通過 ISO 認證」；除非有明確、有效且適用的證明。
