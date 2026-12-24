# 實作狀態與原始目的對照

更新日期：2026-12-24

目前以[產品需求](04_PRODUCT_REQUIREMENTS.md)及[技術架構](05_ARCHITECTURE.md)為有效入口。[發布成熟度與證據閘門](release/RELEASE_READINESS.md)是唯一發布就緒判定入口；以下只列目前已實作範圍，不以 Phase、測試數或歷史 RC 記錄宣告整體需求完成。2026-10-03 使用者確認尚無領域簽核／人工 UAT，先完成工程修正與預發布。

| Phase | 目前範圍與未完成項目 | 已實作基礎 |
|---|---|---|
| 0 | 基線已建立；授權與外部來源決策待確認 | 規劃基線、舊 ZIP checksum、187 筆唯讀來源清單、ADR 與治理 |
| 1 | 骨架與垂直流程已建立；不代表完整產品完成 | .NET 10 modular monolith、PostgreSQL、EF migrations、Docker Compose、合成 Golden Vertical Slice |
| 2 | 身分／租戶修補已合併；目標版本仍須重驗；SMTP #47 已合併，正式 relay 待驗證 | Identity、長密語／常見密碼拒絕、recovery、TOTP／recovery code、session、auth throttling、組織與角色治理 |
| 3 | 部分實作；PCR 規則 #21 已完成（PR #81），全球係數主目錄 #27 已合併（部分實作，移除語意待領域確認） | 版本化單位／alias／複合單位、PCR／係數治理、staging 匯入 |
| 4 | 部分實作；allocation #24、transport #26（含路線範本）、#58 已合併，方法規則待領域確認 | 五階段活動、適用性、供應商／情境、估算、基本資料品質、多文件版本化佐證鏈（SHA-256／ClamAV 版本／S3 去重／保存鎖定，#28） |
| 5 | 部分實作；品質／不確定性 #23、公式目錄 #25 與組織公式管理已合併，權重與新類別公式待領域確認；#57 工程參考套件 `golden-suite-v1` 已建立，待領域簽核 | decimal、受控換算、基本分配、canonical manifest/hash、不可變 run、lineage/diff |
| 6 | 部分實作；readiness #22 已完成（PR #81），查驗工作流 #29、治理 JSON API、封存包與影響分析 #30、交易內稽核 #54 已合併 | 集中狀態表、職責分離、審查發現與送審週期、外部查驗（Verifier 角色、結構化抽樣）、待辦通知、發布／取代／過期／撤銷、CSV、Evidence index、manifest、HTML 報告與 audit |
| 7 | 係數 staging 已實作；活動批次匯入 #60 已合併，可將既有盤查的活動匯出為匯入檔沿用；歷史案例領域對帳待完成 | Legacy raw／staging／validate／conflict、checksum、防重、CLI、映射與差異分類 |
| 8 | 部分工程驗證；readiness #56、安全 #58、發布治理 #59 已合併；正式等效環境與外部 UAT 閘門未完成 | threat model、CI／SBOM、環境範例、runbooks、遷移／備份還原、效能與 WCAG 基礎稽核 |

各項變更當時的驗證結果見[工程驗證紀錄](history/VERIFICATION_LOG.md)。

## 剩餘發布閘門

早期 P0 RC 的人工 UAT 仍待產品負責人與碳足跡領域審查者執行及簽核。依原始目的分析，另有下列能力／領域缺口，不能再以「只剩 UAT」代表整體產品完成：

| 項目 | 目前狀態 |
|---|---|
| 應用邊界 | 快照讀取已移至 Infrastructure；Workspace 的狀態轉換與寫入也已移至 Application 契約。建立組織與官方係數同步仍在 Web，見 [ADR 0011](adr/0011-workspace-boundaries-and-scoped-queries.md) |
| BOM 與材料彙整 | 有原物料活動列，尚無完整 BOM 結構與供應來源彙整流程 |
| 全廠製造數據分配 | 已有版本化分配池、基準值與守恆檢查（#24）；產量及每宣告單位正規化仍缺完整流程，方法規則待領域確認 |
| 使用模式與廢棄情境 | 有情境文字與候選活動量公式；尚無完整可重用模式與處理占比模型 |
| 歷史案例對帳 | 已辨識工作簿、錯誤參照及外部連結；未核准正式 Golden 答案 |
| 改善分析 | 已有跨版本比較、差異熱點與情境試算（#30）；完整減碳情境管理尚未提供 |

原始目的分析與後續計畫見 [old 來源分析](architecture/LEGACY_PURPOSE_ANALYSIS.md)。人工發布閘門仍依：

- 執行方式：[`docs/release/P0_UAT_PLAN.md`](release/P0_UAT_PLAN.md)
- 簽核紀錄：[`docs/release/P0_UAT_SIGNOFF.md`](release/P0_UAT_SIGNOFF.md)
- 發布檢核：[`docs/release/P0_RC_CHECKLIST.md`](release/P0_RC_CHECKLIST.md)
- 外部決策：[`docs/DECISIONS_NEEDED.md`](DECISIONS_NEEDED.md)

目前尚有工程 blocker 與未整合治理需求，成熟度為「開發中／工程預發布準備」，不是僅待人工 UAT 的完整 P0 Release Candidate。後續依 [RELEASE_READINESS](release/RELEASE_READINESS.md) 逐項提升成熟度；不得標記第三方查驗通過、主管機關核定或可使用碳足跡標籤。
