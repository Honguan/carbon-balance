# ADR 0013：可供外部查驗的盤查工作流

- 狀態：工程決策已採用；查驗聲明格式及查驗機構資格條件待領域確認。
- 關聯：Issue #29、ADR 0008、ADR 0010、ADR 0012。

## 決策

盤查版本的狀態轉移只定義在一處：`InventoryWorkflow.Transitions`（Domain）。每一列寫明起訖狀態、稽核動作、所需權限、是否須 MFA、是否須職責獨立。`InventoryWorkflowService` 是唯一寫入 `WorkflowStatus` 的程式；Razor 頁面只呼叫它（`RazorHandlerBoundaryTests` 持續檢查）。

「完整性檢查未通過」與「可送審」由就緒報告即時推導，不另存狀態，避免與實際資料不一致。

```mermaid
stateDiagram-v2
    [*] --> Draft
    Draft --> Submitted: 送審（編輯者＋MFA）
    ChangesRequested --> Resubmitted: 補正後重新送審
    Submitted --> InReview: 開始審查（獨立審查者）
    Resubmitted --> InReview
    Submitted --> ChangesRequested: 要求補正
    Resubmitted --> ChangesRequested
    InReview --> ChangesRequested
    Submitted --> Approved: 核准（無未結發現、計算為最新）
    Resubmitted --> Approved
    InReview --> Approved
    Approved --> VerificationRequested: 申請外部查驗（管理者）
    VerificationRequested --> UnderVerification: 開始查驗（被指派查驗者）
    UnderVerification --> Verified: 查驗通過（簽署聲明＋無未結發現）
    UnderVerification --> Rejected: 查驗未通過
    UnderVerification --> ChangesRequested: 退回補正（須原因）
    Verified --> Published: 發布（有效期限）
    Verified --> Revoked: 撤銷（須原因）
    Published --> Superseded: 同產品新版發布
    Published --> Expired: 超過有效期限（管理者或系統命令）
    Published --> Revoked
```

只有 Draft 與 ChangesRequested 可編修受治理輸入（活動、階段、排除／假設／估算理由、佐證、計算）。其後任何狀態要修正，都必須建立新的盤查版本；Rejected、Revoked、Expired、Superseded 為終止狀態並完整保留。

## 角色與權限

| 動作 | 擁有者 | 管理者 | 編輯者 | 審查者 | 檢視者 | 外部查驗者 |
|---|---|---|---|---|---|---|
| 送審、回覆發現 | ✓ | ✓ | ✓ | | | |
| 開始審查、核准、要求補正、記錄／結案審查發現 | ✓ | | | ✓ | | |
| 申請查驗、發布、撤銷 | ✓ | ✓ | | | | |
| 標示過期（另可由系統命令 `--expire-inventories` 執行） | ✓ | ✓ | | | | |
| 開始查驗、記錄／結案查驗發現、退回補正、作成結論 | | | | | | ✓（僅被指派者） |
| 檢視 | ✓ | ✓ | ✓ | ✓ | ✓ | ✓ |

新增角色 `Verifier`（外部查驗者）與權限 `VerifyInventory`；查驗者不能編輯、計算或審查。除「標示過期」外，所有狀態轉移都要求 MFA。

有效期限以 UTC 日期判斷，期限當日仍有效；手動標示與系統命令共用 `InventoryWorkflow.IsPastValidity`。系統命令跨組織找出過期的已發布版本，再逐筆於所屬組織範圍內以獨立交易更新狀態並寫入該組織的稽核事件（`actor_id` 為空、`metadata.initiator = "system"`）。執行期間已被他人變更的版本略過並回報，不影響其他版本。

## 職責分離

審查、核准、記錄發現與查驗要求「獨立」：行為者不得曾對此盤查版本做過編修類稽核動作——建立版本、送審、階段宣告、排除／假設／估算理由修改、活動資料、佐證上傳／連結／更換／移除、建立計算（`InventoryWorkflow.IsAuthoringAction`）。判斷依據是稽核紀錄，而非畫面或角色，因此擁有者同時具備編輯與審查權限時，仍不能審查自己編修過的版本。

## 審查發現、送審週期與查驗紀錄

- `inventory_review_findings`：階段（審查／查驗）、嚴重度（重大／輕微／觀察）、類別、指向本版本內的紀錄、負責人、期限、狀態（待處理→已回覆→已解決或明確接受）。接受未改善須寫理由。佐證可透過 #28 文件鏈連結到發現。未結發現阻擋核准或查驗通過。
- `inventory_review_cycles`：每次送審一列，保存送審者、就緒報告雜湊、當時計算快照與輸入雜湊、決定者與結果。審查頁以相鄰兩輪的計算快照顯示產品與各階段的差異。
- `inventory_verifications`：查驗機構、查驗人員資格、委任編號、範圍、指派的查驗者、抽樣計畫、查核清單摘要、結論與聲明。「查驗通過」必須先連結掃描通過的「簽署之查驗聲明」文件，系統記錄其集合摘要 `StatementSha256` 並鎖定保存。

- `inventory_verification_samples`：抽樣項目，每筆記錄對象、抽樣理由、查驗程序與結果，佐證透過 #28 文件鏈連結。只有被指派的查驗者能在作成結論前新增或撤除，撤除後原紀錄仍保留；作成結論前至少要有一筆。先前以文字保存的 `sampling_records` 保留供查閱，不再寫入。

查驗中可附理由退回補正，不須先有抽樣項目。該次查驗以 `ChangesRequested` 結案，連同抽樣、發現與佐證保留在審查頁和封存包；盤查回到可編修狀態。補正後須重新送審、核准，並申請新的查驗，未結的查驗發現仍由查驗者結案。只有被指派的查驗者可以退回，審查者不可終止查驗。

資料庫觸發器 `app.protect_review_rows()` 禁止刪除與清空這三張表，且送審週期一旦有決定即不可再改。`app.protect_verification_samples()` 另外禁止刪除或改寫抽樣項目，只允許撤除一次。

## 待辦通知

`/Notifications` 與導覽列數字由 `NotificationQuery` 從流程紀錄即時推導，不另存資料、不寄信，也沒有已讀狀態；事項處理完成後自動消失。

| 通知 | 收件人 | 消失時機 |
|---|---|---|
| 由您負責的發現（含期限與逾期標示） | 發現的負責人 | 回覆、結案，或盤查離開審查與查驗階段 |
| 指派給您的查驗 | 被指派的查驗者 | 作成結論或退回 |
| 盤查已由審查者或查驗者退回補正 | 最近一次的送審者 | 重新送審 |
| 查驗通過，待發布 | 申請查驗的管理者 | 發布或撤銷 |
| 查驗未通過 | 申請查驗的管理者 | 同產品建立較新的盤查版本 |

## 遷移與相容性

既有狀態值不變；新增狀態以字串保存。回復到前一版時，`InReview／Resubmitted` 對應回 `Submitted`，其後的查驗與發布狀態對應回 `Approved`，`Verifier` 角色對應回 `Viewer`；三張新表與其資料隨回復移除。

## 未決事項

- 有效期限到期前的提醒，以及是否以郵件寄送通知，待負責人決定。
- 自動標示過期以選用命令 `--expire-inventories` 提供；系統不內建排程，是否排程與頻率由維運者決定（見[維運手冊](../runbooks/README.md#標示過期盤查版本選用)）。
- 查驗聲明的格式、查驗機構資格要求與保存年限待領域確認。
- 本系統只記錄外部查驗的過程與結論，不代表或宣稱任何認證。
