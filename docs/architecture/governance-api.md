# 治理功能 JSON API

`/api/governance` 提供與畫面相同的治理操作（Issue #87、DEC-017）。實作在 `src/CarbonFootprint.Web/Api/GovernanceApi.cs`，只負責轉換請求與回應；授權、檢查、職責分離與稽核仍由 `IFactorGovernance`、`IPcrGovernance`、`IFormulaGovernance` 與 `IInventoryWorkflow` 執行。

## 驗證與權限

- 使用網站登入工作階段（cookie）。沒有獨立的 API 金鑰或服務帳戶，因此不適合無人值守的系統串接。
- 資料範圍為登入者目前的組織。讀取需檢視權限；寫入的權限、兩步驟驗證與獨立性要求與畫面相同。
- 所有 `POST` 都要防偽權杖：先呼叫 `GET /api/governance/token`，再把 `token` 放進回應指定的 `headerName` 標頭。重新登入後須重新取得。
- 一般頻率限制（預設每個來源每分鐘 120 次）同樣適用。

## 讀取

| 路徑 | 篩選 |
|---|---|
| `GET /factors` | `status`、`query`（名稱）、`page` |
| `GET /pcr` | `status`、`page` |
| `GET /formulas` | `status`、`page` |
| `GET /inventories` | `status`、`page` |
| `GET /inventories/{id}/findings` | `page` |

回應為 `{ items, total, pageNumber, pageSize }`，每頁 100 筆。每筆都有 `id` 與 `rowVersion`。

## 寫入

內容為 JSON；列舉值使用名稱。未標示為選填的欄位都要提供，沒有值時填 `null`。變更既有紀錄時須帶入讀到的 `rowVersion`。

| 路徑（`POST`） | 內容 |
|---|---|
| `/factors` | `FactorInput` 欄位 |
| `/factors/{id}/supersede` | `rowVersion`、`input` |
| `/factors/{id}/review`、`/publish`、`/withdraw` | `rowVersion` |
| `/pcr/{id}/review`、`/reject`、`/publish`、`/withdraw` | `rowVersion` |
| `/formulas` | `FormulaDraftInput` 欄位 |
| `/formulas/{id}/review` | `rowVersion`、`approve`、`comment`（選填） |
| `/formulas/{id}/withdraw` | `rowVersion`、`reason` |
| `/inventories/{id}/submit` | `rowVersion`、`acknowledgements`（選填） |
| `/inventories/{id}/start-review`、`/start-verification`、`/expire` | `rowVersion` |
| `/inventories/{id}/review` | `rowVersion`、`decision`、`comment`（選填） |
| `/inventories/{id}/findings` | `ReviewFindingInput` 欄位 |
| `/findings/{id}/respond` | `rowVersion`、`response` |
| `/findings/{id}/close` | `rowVersion`、`accept`、`resolution` |
| `/inventories/{id}/request-verification` | `rowVersion`、`input` |
| `/inventories/{id}/samples` | `VerificationSampleInput` 欄位 |
| `/inventories/{id}/samples/{sampleId}/remove` | 無 |
| `/inventories/{id}/conclude-verification` | `rowVersion`、`input` |
| `/inventories/{id}/publish` | `rowVersion`、`validUntil` |
| `/inventories/{id}/revoke` | `rowVersion`、`reason` |

## 回應

成功為 `200` 與 `{ id, message }`；`id` 是新建紀錄的識別碼，其他操作為 `null`。錯誤使用 Problem Details：

| 狀態 | 意義 |
|---|---|
| 400 | 格式錯誤、缺少防偽權杖，或目前狀態不允許 |
| 401 | 未登入或工作階段已過期 |
| 403 | 沒有權限，或需要以兩步驟驗證登入 |
| 404 | 目前組織沒有此紀錄 |
| 409 | `rowVersion` 已過期 |
| 422 | 未通過業務檢查；`errors` 列出原因 |

## 不包含

- 需要上傳檔案的操作：建立 PCR 草稿與附加佐證，請使用畫面。
- 路徑目前不含版本號，僅保證與同版系統相容；提供給外部系統前須先決定服務驗證方式與相容政策。
