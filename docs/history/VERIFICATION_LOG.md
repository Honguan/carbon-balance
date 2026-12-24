# 工程驗證紀錄

各項變更完成當時的驗證結果，依日期新到舊排列，內容不再更新；提到的 Issue 狀態以[發布閘門](../release/RELEASE_READINESS.md)為準。2026-10-03 之後的驗證證據記錄於對應 PR。

## Issue #51：獨立官方係數同步（2026-10-03）

- `--migrate` 只處理 schema 與必要靜態種子；`--sync-factors` 及獨立 Compose 工作處理同步，不阻擋 Web 啟動。部署停用旗標只影響 `--deployment`，操作人員可在 migration 完成後以 `run --rm --no-deps factor-sync --sync-factors` 重試。
- 系統稽核保存批次、每次嘗試、來源版本、輸入紀錄指紋集合 hash、結果及受控錯誤碼。暫時性下載錯誤最多三次、退避 1／2 秒；格式與套用錯誤直接失敗，保留最後已發布版本與歷史 run。
- locked restore、Release build（0 warning／error）、format、165 項測試通過：Unit 107、Integration 25、Security 25、Architecture 3、Contract 1、GoldenCases 4。管理者測試限定自身稽核事件的讀取／清理，原本精確斷言保留，避免與新同步稽核互相干擾。
- PostgreSQL 18.4 空庫套用 20 筆 migration；同一映像在 internal-only Docker network 完成空庫及既有組織 migration（組織 1、係數 0），實際外部連線被阻擋。來源中斷時明確同步命令回傳非零並記錄三次失敗，容器內 `/health/ready` 回傳 200（internal network 不發布主機 port）；停用部署同步正常退出。Compose 安全檢查與 actionlint 通過。CI 增加同樣的斷網 CLI 驗證；遠端 CI 尚待 PR 確認。
- 不改 schema、碳足跡公式、manifest 或歷史結果；全球主目錄與並行草稿治理分別仍屬 #27／#55。

## Issue #50：計算結果有效性查詢與核准前驗證（2026-10-02）

- 計算頁只對目前選定盤查重建 canonical manifest；不再逐一重建整個組織的快照，也不新增容易漏更新的 dirty marker。既有全組織清單載入與分頁仍由 #49 處理。
- 頁面、送審與核准共用目前輸入／完整雜湊比對，另重用 PCR 規則與係數有效性驗證，防止係數／PCR 撤回後仍核准舊結果。退回補正不受此限制；GET 不寫入或重算結果。
- PostgreSQL 18.4、每筆盤查各有五階段宣告、一筆活動與已持久化 run：修正前 1／100 筆盤查為 22／517 次查詢；修正後（含新增治理驗證）固定 27／27 次。單次暖機後量測為 156.08／95.08 ms，僅作回歸觀察，不宣稱 P95 或硬體無關效能保證。
- 可重現：設定獨立測試資料庫 `CARBON_TEST_DB_CONNECTION`，執行 `dotnet test tests/Integration/CarbonFootprint.Integration.Tests.csproj --configuration Release --filter FullyQualifiedName~CalculationFreshness --logger "console;verbosity=detailed"`。涵蓋 100 筆盤查、選取切換、17 類輸入／依賴變更、送審／核准拒絕及補正／正常核准路徑。
- locked restore、Release build（0 warning／error）、完整 format 檢查及 159 個測試通過（Integration 24）；新增的毀損快照案例同時驗證頁面、送審、核准與匯出拒絕，不更改舊 run 原文或雜湊。
- 不改 schema、計算公式、manifest 格式或歷史結果。現有報表匯出仍依凍結快照驗證原始雜湊；完整查驗封存包仍屬 #30，並行寫入控制屬 #55，不能以本項取代。

## Issue #53：CSV 匯出安全（2026-10-02）

- 盤查清冊與證據索引共用試算表安全編碼；公式、前置空白／控制字元及全形公式符號加上文字前綴，真正的數值維持數值。
- 新增 25 個編碼案例，並以 PostgreSQL 匯出流程驗證盤查 metadata、證據檔名、報表小數位數及 manifest 原始位元組／hash 不變。
- 本機 .NET 10.0.302：locked restore、Release build（0 warning／error）、format、158 個測試全部通過（Unit 107、Integration 23、Security 20、Architecture 3、Contract 1、GoldenCases 4）；獨立 PostgreSQL 18.4 空庫套用 20 筆 migration。本次未改資料表、公式或既有快照。
- 以 Excel 16.0 預設 CSV 匯入實測 12 組公式／空白／控制字元／引號／逗號／Unicode 輸入，均為非公式，負數維持數值；未轉義的 `=1+1` 正向對照確實算出 2。可用 `pwsh -File scripts/verify-csv-excel.ps1` 重現（Windows、Excel、PowerShell 7／.NET 10 及 Release build）。另以隔離 LibreOffice 24.2.7.2 的預設 headless CSV → XLSX 匯入，驗證相同 12 列皆無 formula cell、負數保留且對照算出 2。未修改使用者活頁簿或安裝主機套件；以下既有領域與 UAT 發布閘門仍保留。

## Issue #69：受維護的儲存服務與容器安全更新（2026-10-02）

- 本機與 CI 以固定 digest 的 SeaweedFS 4.48 取代已封存、無法乾淨下載映像的 MinIO。維持 S3 介面，使用獨立 volume；不掛載、不刪除原 MinIO 資料。
- setup 支援新儲存憑證名稱與舊憑證回退；偵測舊 volume 時，必須先完成附件遷移確認才啟動新堆疊。正式環境仍使用外部 TLS S3 服務。
- 新增唯讀預覽、不可覆寫的複製及逐物件下載比對工具與[遷移／復原手冊](../runbooks/OBJECT_STORAGE_MIGRATION.md)。來源空 bucket、不同內容的目標物件及比對失敗都拒絕通過；不自動切換應用程式或改動資料庫。
- Web runtime 安裝目前可用的發行版安全更新；原有 High／Critical 漏洞閘門保留，另納入儲存與遷移工具映像。
- 修正既有瀏覽器負向測試：先確認未完成 MFA 的邀請表單停用，再直接送出含有效防偽 token 的 POST 驗證後端拒絕，避免測試卡在 disabled 欄位而未測到授權。盤查／活動按鈕與計算頁盤查選擇器同步至現行 UI，保留原驗證條件。
- 首輪遠端 CI 另揭露 MFA 設定的登入狀態競態：ASP.NET Core 10.0.11 [內建設定頁](https://github.com/dotnet/aspnetcore/blob/v10.0.11/src/Identity/UI/src/Areas/Identity/Pages/V5/Account/Manage/EnableAuthenticator.cshtml.cs) 建立金鑰／啟用 MFA 時更新 security stamp，卻未更新自己的 cookie。新增僅套用該頁的 handler filter，成功變更 stamp 後以框架 API 更新目前 session，不更新其他 cookie、不提升 MFA claim。瀏覽器回歸刻意等待超過 stamp 驗證間隔，檢查目前 session 可完成設定、舊 cookie 被拒絕、設定完成仍須正式 MFA 登入才能管理組織。

本機隔離驗證：locked restore、Release build（0 warning／error）、format、133 項測試（Unit 82、Integration 23、Security 20、Architecture 3、Contract 1、Golden 4）、20 筆空庫 migration、Compose 安全檢查、PowerShell／Bash 語法與 actionlint 通過。Trivy 對 Web、SeaweedFS 與固定遷移工具映像均未發現可修復 High／Critical。

使用一次性測試附件完成 MinIO → SeaweedFS 預覽、複製、bytes 比對及重啟持久化；衝突物件與空來源拒絕測試通過，未認證寫入回傳 403。Windows PowerShell 5.1 的乾淨 setup、舊資料阻擋及舊憑證回退測試通過。Chromium 完整認證／工作區流程（含 PCR 原始文件上傳）、SMTP 中斷、MFA 過期拒絕及前端互動回歸均通過。

固定 rclone 工具為已掃描及演練的預發布 build，限制與更新條件詳見手冊；這些結果不代表正式附件遷移或人工 UAT 已完成。遠端 CI 仍需於 PR 確認。

## 快照邊界調整的驗證（2026-09-07）

使用專案本機 .NET SDK 10.0.302 與獨立 PostgreSQL 18.4 測試容器，不連接既有業務資料庫。

| 檢查 | 結果 |
|---|---|
| `dotnet restore --locked-mode` | 通過 |
| `dotnet build --configuration Release --no-restore` | 通過，0 warning、0 error |
| `dotnet format --verify-no-changes --no-restore` | 首次發現新增測試空白／換行格式，修正後通過 |
| 空測試資料庫套用現有 migrations | 18 筆全部套用；本次無 schema 變更 |
| `dotnet test --configuration Release --no-build` | 105 passed、0 failed、0 skipped：Unit 63、Integration 23、Architecture 3、Security 11、Contract 1、GoldenCases 4 |
| 新增快照測試 | 精度手算、來源／PCR／係數映射、唯讀、變更偵測、舊快照不變及跨組織拒絕 |
| 文件與來源 | 本機連結檢查、11份原始 DOCX／XLSX hash核對及 `git diff --check` 通過 |

公式與資料表未變動；未重做正式資料庫升級／還原演練、人工 UAT、完整瀏覽器 E2E 或對外發布。舊案例不因工程測試通過而成為經核准的 Golden Case。
