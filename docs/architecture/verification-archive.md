# 查驗封存包、版本比較與變更影響

關聯：Issue #30、ADR 0012（佐證鏈）、ADR 0013（查驗工作流）。

## 封存包（`verification-archive-v2`）

由「報表 → 稽核驗證封存 ZIP」對單一計算版本產生。需要檢視權限與 MFA；每次下載寫入 `report.verification-archive-exported` 稽核事件，metadata 含 `archiveSha256`、`auditArtifactSha256`、`archiveSchemaVersion` 與稽核截止點。回應標頭 `X-Archive-Sha256` 同樣回傳封存摘要。

### 檔案

| 檔案 | 格式 | 來源 |
|---|---|---|
| `archive-info.json` | 正規化 JSON | 計算版本：引擎、規則集、PCR、GWP、單位目錄、manifest schema、應用程式版本與原始碼修訂、公式版本、係數版本清單、產品總量、稽核截止點、雜湊程序 |
| `canonical-input-manifest.json`／`.sha256` | 原始位元組 | 計算當時凍結的輸入快照與其 SHA-256 |
| `calculation-lines.csv` | CSV | 計算明細（公式、輸入、活動量、係數值、分配、排放量） |
| `stage-summaries.csv` | CSV | 各階段小計與產品總量 |
| `factor-register.csv` | CSV | 快照中的係數值與單位；名稱、來源、資料集、授權取自不可變係數版本；`publication_status_at_export` 明確標示為匯出當下狀態 |
| `unit-conversion-trace.csv` | CSV | 原始值／單位 → 標準值／單位、換算規則版本、活動量公式與輸入（取自快照） |
| `allocation-trace.csv` | CSV | 分配方法、理由、分配係數、估算與資料品質，以及套用的分配池版本與基準值（取自快照） |
| `transport-legs.csv` | CSV | 多段運輸路段（運輸鏈、順序、起訖、方式、等級、燃料、距離來源、裝載率／空回／冷藏假設、公式輸入、係數與佐證雜湊；取自快照） |
| `evidence-index.csv` | CSV | 計算當時有效的佐證連結，標示是否與快照雜湊一致 |
| `validation-report.csv` | CSV | 計算警示、資料品質摘要、送審時就緒報告雜湊 |
| `review-records.json` | 正規化 JSON | 送審週期、審查／查驗發現、外部查驗紀錄（含抽樣項目 `samples`）、發布狀態，以及 PCR、分配池、計算版本與抽樣項目的佐證 `supportingEvidence`（產生當下的流程紀錄，不是計算輸入） |
| `audit.json`／`audit.sha256` | 正規化 JSON | 截止點以前、與本計算相關的租戶稽核事件 |
| `inventory-workbook.xlsx` | OOXML | 上述表格的工作簿版本（同一份資料列） |
| `report.md` | Markdown | 人可讀摘要；明確聲明不代表任何認證 |
| `hashes.sha256` | `sha256sum` 格式 | 其餘每個檔案的 SHA-256 |

所有文字檔為 UTF-8（無 BOM）、換行 `\n`；CSV 欄位一律加引號，並對可能被試算表解讀為公式的開頭字元加 `'` 防護（manifest 不做此處理）。

### 雜湊程序與驗證

1. 對每個檔案的位元組計算 SHA-256（小寫十六進位）。
2. `hashes.sha256` 依檔名序數排序，每列 `<hash>␠␠<檔名>\n`。
3. 封存摘要 = `hashes.sha256` 的 SHA-256，記錄於稽核事件與回應標頭。

下載後可用 `sha256sum -c hashes.sha256` 驗證各檔，再比對 `hashes.sha256` 本身的雜湊與稽核紀錄。

### 決定性與不可變性

計算輸入與結果只取自計算版本的 manifest、明細、小計與警示，絕不以目前專案資料替代。ZIP 項目時間固定為 1980-01-01，工作簿內部同樣固定。以相同稽核截止點（`cutoffTimestamp` + `cutoffId`）重新產生，除 `review-records.json` 與係數「匯出當下狀態」欄位外內容完全相同；整合測試在事後修改專案後重產並比對位元組。

### 相容性政策

- 檔名與既有欄位不改名、不移除；新增欄位只附加在 CSV 最後或 JSON 新鍵。
- 不相容的變更必須升級 `archiveSchemaVersion`（例如 `verification-archive-v3`），並保留舊版說明。
- v1（只含 `audit.json` 與 manifest）的檔案在 v2 中位置與內容不變。

## 版本比較與情境

「報表 → 版本比較、情境試算與變更影響」頁（`/Compare`）：

- 比較任兩個計算版本（可跨盤查版本）：盤查設定、階段適用性、活動（先以 ID，再以階段／類型／名稱／供應商配對）、係數、公式、單位、分配、佐證雜湊與計算警示的新增／移除／變更，並列出產品與各階段的差異量與變化率，以及依差異絕對值排序的活動熱點。
- 情境試算：在單一計算版本上以同單位的另一係數版本取代某係數，以正式公式 `ActivityEmissionFormula.Calculate` 重算受影響明細。結果只在該次請求中計算、不保存，畫面以「非正式結果」明確區隔。

## 變更影響

同頁列出仍有效（非已取代／過期／撤銷）的盤查版本中，因下列原因需重新計算或處理者：係數撤回、係數有新版、PCR 撤回／被取代／到期、計算公式規則與目前 PCR 不同、計算單位目錄不是目前版本、佐證未通過掃描或雜湊與活動記錄不符。
