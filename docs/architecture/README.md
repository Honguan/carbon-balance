# 架構文件

正式決策採模組化單體，沿用 Domain／Application／Infrastructure／Web 四個專案。五階段共享盤查與計算引擎。Domain 層不得依賴 Web、EF Core、資料庫、檔案系統或外部 API。

- [目前產品需求](../04_PRODUCT_REQUIREMENTS.md)
- [目前技術架構、模組責任與資料流](../05_ARCHITECTURE.md)
- [old 來源分析、證據與架構修正計畫](LEGACY_PURPOSE_ANALYSIS.md)

專題文件：

- [活動量公式目錄](activity-formulas.md)
- [治理功能 JSON API](governance-api.md)
- [資料品質與不確定度](data-quality.md)
- [查驗封存包、版本比較與變更影響](verification-archive.md)

目前核准決策：

- [ADR-0001：正式版重新建立](../adr/0001-rebuild-instead-of-refactor.md)
- [ADR-0002：ASP.NET Core 10 + PostgreSQL 18 模組化單體](../adr/0002-modular-monolith-dotnet-postgresql.md)
- [ADR-0003：係數版本化與不可變計算](../adr/0003-versioned-factors-and-immutable-calculations.md)
- [ADR-0004：受控公開係數同步](../adr/0004-curated-public-factor-sync.md)
- [ADR-0005：組織級 SMTP 設定](../adr/0005-organization-smtp-settings.md)
- [ADR-0006：單一組織上下文](../adr/0006-single-organization-context.md)
- [ADR-0007：以五階段盤查為主流程，集中計算快照讀取](../adr/0007-lifecycle-workflow-and-snapshot-boundary.md)
- [ADR-0008：保存計算快照原文，按原始雜湊修復 JSONB 格式損失](../adr/0008-preserve-canonical-manifest-bytes.md)
- [ADR-0009：交易內安全稽核證據](../adr/0009-transactional-safe-audit.md)
- [ADR-0010：以 PostgreSQL xmin 作為可變草稿的樂觀並行控制](../adr/0010-optimistic-concurrency-xmin.md)
- [ADR-0011：Workspace 應用邊界與分區、專案範圍化查詢](../adr/0011-workspace-boundaries-and-scoped-queries.md)
- [ADR-0012：版本化佐證文件鏈與保存鎖定](../adr/0012-versioned-evidence-document-chains.md)
- [ADR-0013：可供外部查驗的盤查工作流](../adr/0013-verifier-ready-inventory-workflow.md)
- [ADR-0014：全域官方係數目錄與組織設定](../adr/0014-global-factor-catalogue.md)
- [ADR-0015：組織自訂活動量公式](../adr/0015-managed-activity-formulas.md)
