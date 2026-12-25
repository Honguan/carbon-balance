# 發布成熟度與證據閘門

此文件是唯一發布就緒判定入口。其他狀態文件、CI、PR 與版本說明必須引用此處；單一測試數、Issue 關閉或 CI 綠燈不代表領域核准、正式環境驗證或查驗接受。

## 目前判定

2026-12-25（Asia/Taipei）：**開發中，工程預發布準備中**。使用者確認尚無 PCR／公式／GWP／獨立 Golden Cases 的領域簽核及人工 UAT，要求先完成工程修正與預發布。不得標示正式發布、production-ready、verifier-ready 或認證就緒。

本次盤點基準為主線 `eccab1b`（含至 PR #100；[主線 CI](https://github.com/Honguan/carbon-balance/actions/runs/51766389603) 5/5）；預發布目標 SHA 為合併此文件後的主線，tag／image digest 於建立 prerelease 時記錄。下表是有日期的盤點，不是動態 GitHub 狀態；候選版本變更後必須重新核對。

| 成熟度 | 必須具備的證據 | 可用聲明 |
|---|---|---|
| 開發中／工程預發布 | 明確版本、已實作與未完成清單、實際驗證及限制；GitHub Release 勾選 prerelease | 測試用工程版本；不可對外提供正式盤查／查驗服務 |
| UAT candidate | 所有候選範圍內工程 blocker 已在主線驗收；同一 SHA 的完整 CI／安全、Golden、migration／restore、瀏覽器證據；領域案例可供獨立審查 | 可供封閉 UAT；尚未領域接受 |
| Release candidate | 上述證據及獨立 PCR／公式／GWP／reference suite 簽核、產品 UAT；未接受的 Blocker／Major 為零，Minor 有具名處置 | 候選正式版本；仍須環境驗證與發布核准 |
| Production-ready | 同一候選的正式等效 TLS／egress／tenant／S3／scanner／Data Protection／secret 配置、備份復原與回滾演練；DEC-003／005、授權及平台 owner 確認 | 僅對已驗證的環境及範圍聲稱可正式部署 |
| Verifier-ready | 指定產品／盤查／run／PCR 的完整查驗包、追溯／證據完整性及獨立查驗者接受紀錄 | 僅對該盤查與接受範圍描述查驗準備；不等於 ISO 認證、主管機關核定或碳標籤 |

預發布不能透過名稱或勾選欄位跳過工程驗證；已知未完成要求必須出現在版本說明。任何新 blocker、來源／規則變更、撤回、artifact hash 不符、CI 失敗或過期的環境／領域證據，都使受影響閘門回到待驗證。

## 工程需求盤點

OPEN 表示尚未以主線驗收證據證明完成；CLOSED 表示 GitHub 已關閉，目標版本仍須重驗。已關閉的 PR #31 的分支程式及 95% 評估不屬主線交付，不能以過去 CI 取代各 Issue 驗收；其中 main 沒有的功能記錄於 [#87](https://github.com/Honguan/carbon-balance/issues/87)。

| Issue | 要求／發布影響 | 本次狀態與證據 |
|---|---|---|
| [#21](https://github.com/Honguan/carbon-balance/issues/21) | 版本化 PCR／法規規則 | CLOSED（[PR #81](https://github.com/Honguan/carbon-balance/pull/81) 已合併 `83ae49e`）；候選須重跑 PCR 選用／驗證／影響分析 E2E，且 PCR 內容仍須領域證據 |
| [#22](https://github.com/Honguan/carbon-balance/issues/22) | readiness／送審閘門 | CLOSED（[PR #81](https://github.com/Honguan/carbon-balance/pull/81) 已合併 `83ae49e`）；候選須重跑阻擋／確認／成功送審 E2E，資料年限與估算比例預設待 DEC-007 |
| [#23](https://github.com/Honguan/carbon-balance/issues/23) | 品質／不確定性 | CLOSED（部分實作，[PR #83](https://github.com/Honguan/carbon-balance/pull/83) 已合併 `fe84972`）：五面向 1～5 評分與資料類別（規則版本 `dqi-pedigree-mean-v1`）、活動量／係數相對不確定度、區間法結果範圍、不確定度貢獻排序與各類別排放占比；評估凍結於 manifest，`/Quality` 由計算版本重算。評分權重、信賴區間與蒙地卡羅待領域確認，見 docs/architecture/data-quality.md |
| [#24](https://github.com/Honguan/carbon-balance/issues/24) | 共同資源／allocation | CLOSED（部分實作，[PR #83](https://github.com/Honguan/carbon-balance/pull/83) 已合併 `fe84972`）：`/Allocation` 分配池（質量、能量、經濟、生產時間、設備運轉、面積、直接量測、自訂），比例＝基準值÷總和並守恆檢查，經濟分配須幣別／價格期間／佐證，直接量測與自訂須依據；建立者不可核准、核准後 DB 凍結、新版取代舊版並以 readiness 阻擋引用舊版的活動；活動套用後分配比例與池版本進入 manifest 與封存 allocation-trace。系統擴充、容差值（暫定 1e-12）與匯入套用分配池待領域確認 |
| [#25](https://github.com/Honguan/carbon-balance/issues/25) | 受控活動／公式 | CLOSED（部分實作，[PR #83](https://github.com/Honguan/carbon-balance/pull/83) 已合併 `fe84972`）：版本化公式目錄取代寫死分支、撤回公式不可用於新資料但可驗算歷史、逐公式自動測試與開發指引 docs/architecture/activity-formulas.md；組織公式可在系統內草擬、測試、審查、發布與撤回，見 ADR 0015；新活動類別公式待領域確認 |
| [#26](https://github.com/Honguan/carbon-balance/issues/26) | 多段運輸 | CLOSED（部分實作，[PR #83](https://github.com/Honguan/carbon-balance/pull/83) 已合併 `fe84972`）：運輸活動可標註運輸鏈與第幾段（起訖、方式、等級、燃料、距離來源、裝載率／空回／冷藏、轉運），依方式驗證且同鏈段次唯一；`/TransportChains` 顯示逐段與整鏈排放並標示缺段，並可把整條鏈存成組織的路線範本再套用到其他盤查（只新增活動、整條成功或全部不建立）；路段進入 manifest 與封存 `transport-legs.csv`／工作簿。TTW/WTT/WTW、以燃料量或車公里計算、裝載率／空回調整與物流批次匯入待領域確認（ISO 14083） |
| [#27](https://github.com/Honguan/carbon-balance/issues/27) | 全球官方係數主目錄 | CLOSED（部分實作，[PR #83](https://github.com/Honguan/carbon-balance/pull/83) 已合併 `fe84972`）：官方版本只存一份（organization_id 為空），組織可隱藏、別名、限用活動類型或以本組織已發布係數覆寫，主檔不變；同步以穩定來源鍵比對、版本化變更、撤回已移除紀錄並序列化執行；全域寫入僅限系統範圍；`/FactorCatalogue` 列出受影響盤查。既有組織副本保留不動；來源批次人工核可與其他資料庫接入待領域確認，見 ADR 0014 |
| [#28](https://github.com/Honguan/carbon-balance/issues/28) | 多文件證據鏈／hash | CLOSED（已實作，[PR #83](https://github.com/Honguan/carbon-balance/pull/83) 已合併 `fe84972`）；PCR、分配池、計算版本與抽樣項目的佐證連結依 [#87](https://github.com/Honguan/carbon-balance/issues/87) 補上；組織可設定保存年數並由兩位管理者處置到期佐證（預設永久保存），適用年限由組織確認，見 ADR 0012 |
| [#29](https://github.com/Honguan/carbon-balance/issues/29) | 查驗工作流 | CLOSED（已實作，[PR #83](https://github.com/Honguan/carbon-balance/pull/83) 已合併 `fe84972`）：集中狀態表、職責分離、審查發現、送審週期、外部查驗紀錄、發布／取代／過期／撤銷；到期標示由操作人員執行或排程 `--expire-inventories`；結構化抽樣項目與待辦通知依 [#87](https://github.com/Honguan/carbon-balance/issues/87) 補上，到期前提醒與郵件通知未做，見 ADR 0013 |
| [#30](https://github.com/Honguan/carbon-balance/issues/30) | 查驗封存包／影響分析 | CLOSED（已實作，[PR #83](https://github.com/Honguan/carbon-balance/pull/83) 已合併 `fe84972`）：v2 封存包（逐檔 hash、封存摘要入稽核、決定性重產）、跨版本比較與熱點、情境試算、變更影響清單，見 docs/architecture/verification-archive.md |
| [#42](https://github.com/Honguan/carbon-balance/issues/42) | MFA／account recovery | CLOSED；候選 CI 必須重跑真實 TOTP、recovery、stale／password-only 負向案例 |
| [#43](https://github.com/Honguan/carbon-balance/issues/43) | Administrator bootstrap | CLOSED；候選須單次原子 claim、授權／稽核與 stamp 驗證 |
| [#44](https://github.com/Honguan/carbon-balance/issues/44) | tenant／organization context | CLOSED；候選須跨租戶／claim race／resource authorization |
| [#45](https://github.com/Honguan/carbon-balance/issues/45) | password／session／throttling | CLOSED；候選須 recovery／session／限流負向案例 |
| [#46](https://github.com/Honguan/carbon-balance/issues/46) | hardened deployment | CLOSED；範例與 CI 不是正式環境部署證據 |
| [#47](https://github.com/Honguan/carbon-balance/issues/47) | SMTP egress／TLS | CLOSED；[PR #74](https://github.com/Honguan/carbon-balance/pull/74) 已合併 `5fa38e7`，[主線 CI](https://github.com/Honguan/carbon-balance/actions/runs/37120615999) 5/5；正式 relay 與平台防火牆仍須實際環境驗證 |
| [#48](https://github.com/Honguan/carbon-balance/issues/48) | feature application boundaries | CLOSED；應用操作已在主線。Workspace 依功能拆成七個頁面與架構測試見 [PR #84](https://github.com/Honguan/carbon-balance/pull/84)；報告匯出的授權與稽核於 [PR #100](https://github.com/Honguan/carbon-balance/pull/100) 移至應用操作，並以架構測試禁止 PageModel 直接寫入，見 [ADR 0011](../adr/0011-workspace-boundaries-and-scoped-queries.md) |
| [#49](https://github.com/Honguan/carbon-balance/issues/49) | 限範圍／分頁查詢 | CLOSED；[PR #82](https://github.com/Honguan/carbon-balance/pull/82) 已合併 `6aa8837`：分區載入、分頁上限、查詢遙測，以及 120 專案／10,080 筆活動／10,000 筆係數的查詢數與延遲測試；候選須重跑 |
| [#50](https://github.com/Honguan/carbon-balance/issues/50) | freshness／核准前驗證 | CLOSED；[實測](../history/VERIFICATION_LOG.md)與候選快照／治理拒絕案例 |
| [#51](https://github.com/Honguan/carbon-balance/issues/51) | migration／同步分離 | CLOSED；[PR #72](https://github.com/Honguan/carbon-balance/pull/72) 已合併 `fadf3b8`，[主線 CI](https://github.com/Honguan/carbon-balance/actions/runs/37119150558) 5/5 |
| [#52](https://github.com/Honguan/carbon-balance/issues/52) | immutable build provenance | CLOSED；候選 binary／image／manifest SHA 必須等於 checkout SHA |
| [#53](https://github.com/Honguan/carbon-balance/issues/53) | CSV formula injection | CLOSED；[實測](../history/VERIFICATION_LOG.md)與候選匯出回歸 |
| [#54](https://github.com/Honguan/carbon-balance/issues/54) | transactional audit | CLOSED；[PR #77](https://github.com/Honguan/carbon-balance/pull/77) 已合併 `fbde4f3`，PR CI 5/5；空庫／升級／備份還原／降版已於 `4f476f1` 在本機拋棄式環境演練（[紀錄](../runbooks/TRANSACTIONAL_AUDIT.md)），正式等效環境須重跑 |
| [#55](https://github.com/Honguan/carbon-balance/issues/55) | optimistic concurrency | CLOSED；[PR #82](https://github.com/Honguan/carbon-balance/pull/82) 已合併 `6aa8837`：xmin 版本權杖、過期草稿 409 與重新載入提示、真實並行 PostgreSQL 測試、`concurrency.rejected` 稽核；佐證保存期限、分配池、組織公式、活動更正／移除與處置決定於 [PR #100](https://github.com/Honguan/carbon-balance/pull/100) 補齊 |
| [#56](https://github.com/Honguan/carbon-balance/issues/56) | critical dependency readiness | CLOSED；[PR #75](https://github.com/Honguan/carbon-balance/pull/75) 已合併 `7e2d084`，[主線 CI](https://github.com/Honguan/carbon-balance/actions/runs/37123265290) 5/5；S3／ClamAV 中斷與恢復已實測，資料庫中斷只以替代方式測試，正式等效環境演練仍屬 G-04 |
| [#57](https://github.com/Honguan/carbon-balance/issues/57) | 獨立 Golden reference suite | OPEN；`golden-suite-v1` 含 16 個計算與 26 個拒絕案例，分配池、運輸鏈與不確定度案例見 [PR #84](https://github.com/Honguan/carbon-balance/pull/84)；全部為工程手算，仍待獨立領域審查，見[案例說明](../../tests/GoldenCases/README.md) |
| [#58](https://github.com/Honguan/carbon-balance/issues/58) | 最小 S3 權限／串流上傳 | CLOSED；[PR #78](https://github.com/Honguan/carbon-balance/pull/78) 已合併 `d7f7908`，PR CI 5/5；權限矩陣在 SeaweedFS `dev` 快照以本機驗證。多並行最大檔案的 HTTP 負載已於本機單機環境量測，孤立物件由操作人員命令 `--clean-orphan-evidence` 清理（[手冊](../runbooks/OBJECT_STORAGE_PROVISIONING.md)）；完整 compose 實跑仍須於候選版本補齊 |
| [#59](https://github.com/Honguan/carbon-balance/issues/59) | 本發布治理修正 | CLOSED；[PR #73](https://github.com/Honguan/carbon-balance/pull/73) 已合併 `9d7fc66`，[主線 CI](https://github.com/Honguan/carbon-balance/actions/runs/37120615999) 5/5 |
| [#60](https://github.com/Honguan/carbon-balance/issues/60) | 版本化 inventory bulk import | CLOSED（已實作，[PR #83](https://github.com/Honguan/carbon-balance/pull/83) 已合併 `fe84972`）：`activity-import-v1` CSV／XLSX 範本、預檢不寫入、逐列欄位錯誤代碼與錯誤報告、同檔防重、整批交易（任一列失敗全不寫入）、批次與檔案 SHA-256 稽核；與手動輸入共用驗證，1,500 列整合測試 |
| [#61](https://github.com/Honguan/carbon-balance/issues/61) | 可續接引導工作流程 | CLOSED（已實作，[PR #83](https://github.com/Honguan/carbon-balance/pull/83) 已合併 `fe84972`）：`/Overview` 專案總覽（狀態與所指計算、階段與佐證覆蓋、計算過期、提交前檢查逐項直達處理位置、未結案發現、治理變更影響、依角色與狀態列出下一步及其阻擋原因）、依使用者記住上次專案；E2E 涵蓋 resume。專案層級排除、假設與估算理由可於盤查範圍頁編輯 |
| [#69](https://github.com/Honguan/carbon-balance/issues/69) | 受維護容器／儲存服務 | CLOSED；[遷移證據](../runbooks/OBJECT_STORAGE_MIGRATION.md)，候選重掃所有固定 image digests |
| [#87](https://github.com/Honguan/carbon-balance/issues/87) | PR #31 未納入 main 的功能 | OPEN；9 項已合併，其餘四項計算方法（DEC-009、DEC-010、DEC-012、DEC-014）待領域審核者提供依據與手算案例 |

PR #31 的 [head `8b22c75`](https://github.com/Honguan/carbon-balance/pull/31) 有歷史測試紀錄；該 PR 與 main 衝突，已關閉而未合併，分支保留供參考。其「只剩 production validation／external acceptance」與 95% 文字不作本專案發布判定。

## 候選版本證據表

每次候選版本填寫一份此表於版本說明／驗收紀錄，並從本文件連結。證據必須指向同一 commit 與不可變 artifact；缺漏、Pending 或僅歷史記錄一律不是通過。

| 閘門 | 必須記錄 | 目前狀態 |
|---|---|---|
| G-01 工程範圍 | scope、Issue／PR／merge SHA、逐條驗收、未完成／接受的限制 | 工程修正中；尚無完整候選 |
| G-02 同版 CI／security | run URL、SHA、全部 jobs、unit/integration/architecture/security/Golden/browser、scan 時間／版本、SBOM／image digest | [`eccab1b` 主線 CI](https://github.com/Honguan/carbon-balance/actions/runs/51766389603) 5/5；最終候選須重驗 |
| G-03 計算與獨立領域確認 | PCR／rule／formula／GWP／unit／factor versions、來源授權／hash、獨立 expected line/stage/product totals、reviewer／日期／接受範圍 | #57／DEC-002／006，待領域簽核 |
| G-04 正式等效基礎設施 | TLS／egress／SMTP／S3 IAM／scanner／keyring／secrets、tenant 隔離、失效 readiness 與故障證據 | #47／56／58／DEC-005；未在正式等效環境完成 |
| G-05 遷移／restore／compatibility | 前版與候選 schema、空庫／升級、backup hash、隔離 restore、evidence bytes／hash、歷史 run／archive replay | `4f476f1` 已於本機拋棄式環境演練，資料量小；候選於正式等效環境須重驗 |
| G-06 產品／查驗 UAT | [產品 UAT](P0_UAT_SIGNOFF.md)與獨立查驗者的指定 run／archive 接受、具名簽核 | 使用者確認未提供；Pending |
| G-07 外部發布與授權 | DEC-001／003／004／005、未散布受限內容／secret、發布類型與使用者授權 | 已授權工程預發布；外部決策未全部完成 |

## 更新與版本說明規則

每次合併需求、候選 SHA 改變、外部證據到齊或新 blocker 出現，維護者先查 GitHub 真實 Issue／PR 狀態與對應 workflow，再更新此表的日期、SHA、證據 URL、適用範圍與未完成項目。CI 不得自動勾選人工／領域接受；也不得挑選另一個 SHA 的綠色 workflow 掩蓋失敗。

版本說明必須分開列：**已實作**（程式與 merge SHA）、**已驗證**（同版測試與 artifact）、**正式等效環境已驗證**（環境、設定、演練）、**外部已接受**（簽核人／日期／範圍）。未有證據的欄位明寫待驗證。工程預發布使用 prerelease tag，列所有已知缺口，不使用完整產品百分比代替驗收。
