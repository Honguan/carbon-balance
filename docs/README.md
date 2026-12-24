# 文件索引

工作規則見根目錄 [AGENTS.md](../AGENTS.md)；安裝與使用見 [README](../README.md)。

## 規格與設計

- [產品需求](04_PRODUCT_REQUIREMENTS.md)
- [技術架構與資料流](05_ARCHITECTURE.md)、[架構專題與 ADR 清單](architecture/README.md)
- [資料模型](data-model/README.md)、[PCR 規則](data-model/PCR_RULES.md)、[提交前檢查規則](data-model/READINESS_RULES.md)
- [來源證據與受控輸入](15_SOURCE_EVIDENCE_AND_CONTROLLED_INPUTS.md)
- [畫面設計](../DESIGN.md)

## 狀態與決策

- [發布成熟度與證據閘門](release/RELEASE_READINESS.md)：唯一的發布就緒判定入口
- [實作狀態與缺口](IMPLEMENTATION_STATUS.md)
- [待決事項](DECISIONS_NEEDED.md)
- UAT：[計畫](release/P0_UAT_PLAN.md)、[簽核紀錄](release/P0_UAT_SIGNOFF.md)、[候選版本檢核流程](release/P0_RC_CHECKLIST.md)
- [WCAG 2.2 AA 基礎稽核](release/WCAG_22_AA_AUDIT.md)

## 維運與安全

- [維運手冊](runbooks/README.md)、[健康檢查](runbooks/READINESS.md)、[交易稽核與演練紀錄](runbooks/TRANSACTIONAL_AUDIT.md)
- 物件儲存：[佈建與孤立物件清理](runbooks/OBJECT_STORAGE_PROVISIONING.md)、[遷移與復原](runbooks/OBJECT_STORAGE_MIGRATION.md)
- [安全政策](../SECURITY.md)、[驗證與工作階段政策](security/AUTHENTICATION_POLICY.md)、[威脅模型](security/THREAT_MODEL.md)
- [法規與標準工程邊界](compliance/README.md)

## 測試

- [Golden Cases](../tests/GoldenCases/README.md)
- [瀏覽器與負載測試](../tests/E2E/README.md)

## 舊系統與歷史紀錄

內容不再更新，也不是規格來源。

- [舊資料分析](architecture/LEGACY_PURPOSE_ANALYSIS.md)、[舊資料匯入](migration/README.md)、[映射規則](migration/LEGACY_MAPPING.md)、[來源清單](../SOURCE_MANIFEST.md)、[舊敏感資訊清單](compliance/legacy-secret-inventory.md)
- [工程驗證紀錄](history/VERIFICATION_LOG.md)、[P0 RC 驗證紀錄](history/P0_RC_EVIDENCE.md)、[工作區體驗檢查](history/WORKSPACE_EXPERIENCE_AUDIT.md)、[治理分支審查](history/project-completion-review-2026-08-01.md)
- [原始規劃基線](planning-baseline/README.md)
