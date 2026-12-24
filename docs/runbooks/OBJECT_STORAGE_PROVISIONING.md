# 物件儲存佈建與證據上傳界線（#58）

## 佈建（明確的部署步驟）

`scripts/provision-object-storage.sh` 於物件儲存的管理界線內執行，Web 容器不參與：

1. 建立證據 bucket（已存在時略過）。
2. 重建應用程式身分 `carbon_app`，只授與：
   - `Write:<bucket>/organizations/*`、`Read:<bucket>/organizations/*`
   - `Read:<bucket>/system/readiness-sentinel*`
3. 寫入 `system/readiness-sentinel`，供 `/health/ready` 讀取。

Compose 以一次性 `object-storage-provision` 服務執行，Web 必須等它成功完成。其他環境（含 CI e2e）以
`docker exec -i … sh -s < scripts/provision-object-storage.sh` 執行；腳本可重複執行。
正式環境的外部物件儲存須依同一組權限由部署流程建立身分，Web 只接收 `OBJECT_STORAGE_APP_*` 與 HTTPS endpoint
（`Deployment:Hardened` 已要求 HTTPS）。

## 上傳管線

- `multipart/form-data` POST 先通過非等待的 process-wide 名額（預設 2 個，超額立即 503 + `Retry-After`），
  名額與 90 秒總期限涵蓋整個請求；請求主體上限 12 MiB（含 multipart 框架）。
- 內容分段寫入隔離暫存檔並同時計算 SHA-256（64 KiB 緩衝），檔案上限 10 MiB 以實際讀取位元組計算；
  之後由暫存檔交給 ClamAV 並上傳，暫存檔於 `finally` 刪除。記憶體用量與總上傳位元組數無關。
- 只有掃描回覆為完整 frame 且為 `OK`、上傳成功並提交資料庫後，才建立可用的證據關聯。
- 使用者只會看到 `EvidenceUploadException` 的安全訊息；基礎設施例外不再回顯到畫面。

## 孤立物件清理（操作人員命令）

上傳成功但資料庫提交失敗時，物件會留在儲存中而沒有任何紀錄引用。`--clean-orphan-evidence` 比對 bucket 與資料庫：

- 只處理 `organizations/<組織>/evidence/<編號>` 形式的鍵；其他鍵一律忽略。
- 引用檢查涵蓋所有組織的 `app.evidence_document_versions.object_key`（含保存鎖定與已移除連結的版本）與
  `app.pcr_versions.original_document_object_key`。被引用的物件一律保留。
- 預設只報告。刪除須另加 `--delete`，且物件必須超過最短保留時間：預設 24 小時，可用 `--minimum-age-hours` 調整，最低 1 小時。
- 清單與資料庫比對全部完成後才開始刪除，每次刪除前再查一次引用。清單不完整、資料庫查詢失敗或 migration
  與程式版本不一致時，不刪除任何物件並回傳非零。刪除階段中途失敗會立即停止並回傳非零，先前已刪除的鍵已逐筆列出。
- 組織不存在於資料庫的物件只列出、不刪除（可能連到錯誤的資料庫）。單次最多刪除 10,000 個，其餘再次執行即可。

### 操作人員身分

清理使用獨立憑證，不使用也不擴充 Web 的 `carbon_app` 身分；憑證未提供或 access key 與應用程式相同時命令拒絕執行。
只報告時需要 `List`；刪除時再加 `Write`。SeaweedFS 於儲存管理界線內建立，憑證由祕密管理系統提供，用畢移除：

```sh
# weed shell -master=<master> -filer=<filer>
s3.configure -user=carbon_evidence_cleanup -access_key=<KEY> -secret_key=<SECRET> -actions=List:<bucket>/organizations/*,Write:<bucket>/organizations/* -apply
s3.configure -user=carbon_evidence_cleanup -delete -apply
```

### 執行

使用與線上 Web 相同版本的映像。先在目前的 shell 設定 `OBJECTSTORAGEOPERATOR__ACCESSKEY` 與
`OBJECTSTORAGEOPERATOR__SECRETKEY`（不要寫入 `.env`、compose 或命令列），endpoint、bucket 與資料庫沿用 Web 設定：

```sh
docker compose -f docker-compose.production.yml run --rm --no-deps \
  --env OBJECTSTORAGEOPERATOR__ACCESSKEY --env OBJECTSTORAGEOPERATOR__SECRETKEY \
  web --clean-orphan-evidence
```

1. 執行報告並保存輸出，確認「孤立」清單合理。數量異常時先查明原因，不要刪除。
2. 確認資料庫是線上主要資料庫，不是唯讀複本或較舊的還原。**資料庫還原後、確認還原點以後的證據去向之前，不可使用
   `--delete`**：還原點之後上傳的有效證據此時會顯示為孤立。
3. 確認物件儲存已有可還原的備份；刪除無法由應用程式復原。
4. 以同一命令加上 `--delete` 執行，保存輸出作為刪除紀錄；命令不寫入稽核事件表。

### 到期處置的檔案

在系統中已核准到期處置的佐證版本不再算是引用，其物件會列在「孤立」清單，並由同一命令的 `--delete` 清除。
核准處置後無法從系統復原；刪除前先確認備份保存政策是否允許保留或必須一併到期。

## 已驗證的權限矩陣（SeaweedFS `dev` 快照 digest，應用程式身分）

| 操作 | 結果 |
| --- | --- |
| 上傳 `organizations/…`（小檔與 10 MiB multipart） | 允許 |
| 讀取 sentinel | 允許（預簽名 ranged GET） |
| 覆寫 sentinel、讀寫其他前綴、建立／刪除／列出 bucket 內容 | 拒絕 |

## 已知限制

- SeaweedFS 的 `Write` 動作同時涵蓋刪除，無法只授與 put 而排除 delete；應用程式身分可刪除 `organizations/` 下的物件。
- 身分可列出 bucket 名稱（`ListBuckets`），但無法讀取其他 bucket 內容。
- Minio SDK 的 stat／get 會先送 bucket 層級 HEAD，故 readiness 改用預簽名 GET。
- 資料庫提交失敗後已上傳的物件視為孤立物件（不可由應用程式下載），由上述操作人員命令清理，沒有自動排程。
  #55（掃描與儲存期間的專案狀態競爭）未解決。
- 並行最大檔案 HTTP 負載（2026-12-24，commit `4f476f1` 映像，Docker 29.9.3 單機拋棄式環境，非正式等效）：`node tests/E2E/evidence-upload-load.mjs`（[執行方式](../../tests/E2E/README.md#證據上傳負載)）以 16 並行、預設 2 名額送出 115 個請求；接受 12、超額 503 + `Retry-After` 100、超過大小 1、暫停 ClamAV 後逾時 2（61.5–61.6 秒），無其他狀態或連線錯誤；171 次 `/health/live` 全部 200，暫停期間 `/health/ready` 503；應用容器記憶體閒置 112 MiB、峰值 236 MiB（未設容器上限）；新增 12 筆資料列與下載內容 SHA-256 相符，bucket 物件集合等於資料庫鍵值集合，無殘留暫存檔。未涵蓋長時間浸泡、資料庫或物件儲存中斷、多個應用實例。
