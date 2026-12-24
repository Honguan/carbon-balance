# 活動量公式目錄（Issue #25）

活動量公式定義在 `ActivityAmountFormula.Catalogue`（`src/CarbonFootprint.Domain/Modules/Calculations/ActivityEmissionFormula.cs`）。每個定義包含：

- `Id`：版本化識別碼，例如 `transport-distance-times-weight-divided-by-1000-v1`。保存在活動資料與計算明細上，不可重用。
- `Status`：`Published` 或 `Withdrawn`。撤回的公式不能用於新活動，但舊活動與歷史計算仍可用它重新驗算。
- `Inputs`：每個輸入的名稱、標籤與固定單位（`null` 表示沿用活動原始單位）。名稱就是 `FormulaInputsJson` 的鍵。
- `OutputUnitCode`：固定輸出單位，或 `null` 表示沿用原始單位。
- `Compute`／`Trace`：純函式；同樣輸入永遠產生同樣結果與追溯文字。

`CurrentByKind` 決定各活動類型的新資料使用哪個公式。推導（`Derive`）與驗算（`ValidateDerived`）都只查目錄，不再寫死公式分支；活動表單的選項帶有 `data-formula-id` 與 `data-formula-inputs`。

## 新增或修改公式

1. 不修改既有定義的輸入、算式或單位。改動一律新增一個新 `Id`（例如 `-v2`）。
2. 新增定義；如要讓某活動類型改用它，更新 `CurrentByKind`。舊定義保留；若不得再使用，將其狀態改為 `Withdrawn`。
3. `ActivityAmountFormulaCatalogueTests` 會自動對目錄中每個公式測試：決定性、輸入往返驗算、零值、負值、缺值與竄改。另需補一個已知數值案例，必要時再補 Golden Case。
4. 以 Pull Request 送審。審查者確認公式來源（PCR、法規或方法學文件）與單位；涉及領域判斷的公式須附依據，未確認前不合併。
5. 已有活動資料的公式不可刪除，否則歷史計算無法重現。

## 組織公式（系統內管理）

組織可在 `/Formulas` 自行定義由多項輸入推算活動量的公式，不需改程式；決策與界線見 [ADR 0015](../adr/0015-managed-activity-formulas.md)。

1. 具係數管理權限者填寫輸入（代號、名稱、單位）、算式、結果單位、依據與至少一組手算案例。算式只接受輸入代號、數字、`+ - * /` 與括號。
2. 儲存時檢查輸入宣告、單位維度與全部手算案例，未通過不建立草稿。單位檢查只比對維度；g 與 kg 等倍率由手算案例把關。
3. 另一位具審查權限且以兩步驟驗證登入的成員核准或退回。
4. 發布後出現在對應活動類型的「活動量算法」選單。改版須建立新版本，發布時自動撤回舊版；也可直接撤回。

使用已撤回公式的草稿盤查會出現 `RDY-FORMULA-WITHDRAWN`，更正活動後才能送審；歷史計算依快照內的公式定義維持不變。

## 尚未涵蓋

- 固定燃燒、冷媒逸散、製程排放、蒸汽／熱、用水、廢水、包材、再生能源、生質碳與再生料等新類別的計算方法，須先由領域確認公式與依據，再依上述流程加入。
- 組織公式不支援運輸活動、函式、次方與條件判斷；需要時仍以上述程式碼流程加入。
