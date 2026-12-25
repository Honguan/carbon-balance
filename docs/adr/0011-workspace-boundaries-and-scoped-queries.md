# ADR 0011：Workspace 應用邊界與分區、專案範圍化查詢

- 狀態：工程決策已採用。
- 關聯：Issue #48、#49、ADR 0009、ADR 0010。

## 決策

### 應用邊界（#48）

狀態轉換不留在 Razor handler：PCR 與係數治理（`IPcrGovernance`、`IFactorGovernance`）、盤查提交與審查（`IInventoryWorkflow`）、可提交性與計算時效判斷（`IInventoryReadiness`）、建立計算版本（`IInventoryCalculation`）、活動資料新增／更正／移除與佐證上傳（`IActivityData`，以 `ActivityInput` 作為請求 DTO）、成員邀請／撤銷與 SMTP 設定（`IOrganizationAdministration`）、廠場與產品建立（`IProductCatalogue`）、盤查版本建立與階段適用性（`IInventoryProjects`）、Excel 匯出（`IInventoryExport`，唯讀）、計算版本的 CSV／佐證索引／manifest／查驗封存包下載（`IRunReports`，每次匯出寫入稽核）、PCR 草稿建立（`IPcrGovernance.CreateAsync`）、係數草稿建立與更新草稿（`IFactorGovernance.CreateAsync`／`SupersedeAsync`）、環境部係數同步（`IFactorCatalogueSync`，Web 層實作，因官方來源用戶端在 Web）。建立組織仍在 PageModel，因其需刷新目前使用者的登入 cookie，屬 Web 身分驗證邊界。上述介面都在 Application 定義、Infrastructure 實作（另有註明者除外）。每個操作自行負責授權（`IOperationAuthorizer`）、驗證、稽核與 xmin 衝突處理，PageModel 只轉換 HTTP 輸入與結果。

每個功能各有自己的 Razor Page，網址維持 `/Workspace/{section}`：

| 頁面 | 網址區段 | 使用的應用操作 |
| --- | --- | --- |
| `Workspace` | governance、settings | `IOrganizationAdministration`、`IProductCatalogue`（廠場） |
| `Workspace/Product` | product | `IProductCatalogue` |
| `Workspace/Pcr` | pcr | `IPcrGovernance` |
| `Workspace/Inventory` | inventory | `IInventoryProjects`、`IInventoryWorkflow`（審查） |
| `Workspace/Factors` | factors | `IFactorGovernance`、`IFactorCatalogueSync` |
| `Workspace/Lifecycle` | lifecycle/{stage} | `IActivityData` |
| `Workspace/Calculation` | calculation | `IInventoryCalculation`、`IInventoryWorkflow`（提交）、`IInventoryReadiness`、`IInventoryExport` |

共用外框（組織、專案挑選器、權限、操作結果轉 HTTP）在 `WorkspacePageModel` 與 `Shared/_WorkspaceLayout.cshtml`，基底類別不得有寫入 handler。各功能頁的路由以正規式限定 `section`，優先於 `Workspace` 的一般路由；POST handler 只存在於所屬區段的網址。舊的合併區段 `/Workspace/setup` 導向 inventory。

`tests/Architecture/RazorHandlerBoundaryTests` 限制已抽出的轉換不得回到 PageModel，固定每個頁面可使用的應用操作，並禁止任何 Razor PageModel 直接寫入資料庫或稽核。

### 查詢範圍化（#49）

`WorkspacePageModel.LoadAsync` 載入共用外框，再由各頁的 `LoadSectionAsync` 載入該區段與選定專案的資料，不再一次讀取整個組織：

| 區段 | 讀取 |
| --- | --- |
| governance | 成員、邀請 |
| settings | 郵件設定 |
| product | 廠場、全部產品版本 |
| pcr | PCR 與階段規則、單位；受影響專案以 SQL 計數 |
| inventory | 全部產品版本、可選用的 PCR、階段宣告、單位 |
| factors | 係數第 N 頁（每頁 50 筆）與伺服器端搜尋 |
| lifecycle | 選定專案、選定階段的活動；只讀這些活動引用的證據與係數；可選係數上限 1000 筆（`factorQuery` 伺服器端搜尋；更正中活動的係數一併列出） |
| calculation | 就緒度報告與計算時效（單次評估）；最新兩次計算、最多 200 筆明細；已存階段數與是否有計算的 SQL 旗標 |
| 全部 | 組織名稱、權限、專案挑選器（最新 100 筆，必含目前專案；超過 100 筆時可用 `projectQuery` 依產品名稱搜尋）與挑選器所列產品 |

`WorkspaceQueries` 集中這些有上限的唯讀查詢。`tests/Integration/WorkspaceQueryScopeTests` 以 120 個專案、10,080 筆活動、10,000 筆係數驗證各區段的資料列範圍、查詢次數（governance ≤ 14、factors ≤ 20、lifecycle ≤ 25、calculation ≤ 40）與單次延遲（< 3 秒）。

執行期量測：`WorkspaceQueryTelemetry`（EF Core command interceptor 加上 `/Workspace` 請求中介層）對每個 Workspace 請求記錄資料庫命令數 `carbon.workspace.db.queries` 與累計耗時 `carbon.workspace.db.duration`（ms），以 `section` 與 HTTP method 標記，經 OpenTelemetry meter `CarbonFootprint.Workspace` 匯出，並寫入 Debug log，可與上述預算比對。

索引檢視：活動、計算、證據與階段宣告的專案外鍵皆已有索引，目前資料量下查詢走 index scan，不需新增 migration。稽核事件依資源與 correlation 查詢，使用 `(organization_id, resource_id)` 與 `(organization_id, correlation_id)` 索引。係數以名稱排序分頁在 10,000 筆時約 20 ms；規模再大一個量級時再評估 `(organization_id, name, version_number)` 索引。

批次匯入：`IActivityData.SaveManyAsync` 與單筆 `SaveAsync` 共用同一套驗證與稽核。`ActivityImportService` 在單一交易內每 100 列存檔一次並清空 change tracker；專案、階段、係數、單位與運輸路段每批只讀一次，批次之間重新讀取。`tests/Integration/ActivityImportServiceTests` 以 10,000 列（單次上限）驗證可在 90 秒 multipart 期限內完成。

其他唯讀頁面：`ChangeImpactQuery` 可限定單一盤查版本，專案總覽只讀該版本的資料。計算與稽核匯出頁每頁 20 筆、由新到舊，只驗證該頁計算快照。

## 限制

- 專案挑選器一次最多列 100 筆符合的專案（另加目前專案），只能依產品名稱搜尋，沒有分頁。
- 生命週期頁的係數下拉一次最多列 1000 筆符合的已發布係數（另加更正中活動的係數），沒有分頁；需以搜尋縮小範圍。
- 計算明細畫面最多 200 筆，完整明細請匯出 Excel。
- 計算與稽核匯出頁的快照無法驗證提示只涵蓋目前這一頁。
