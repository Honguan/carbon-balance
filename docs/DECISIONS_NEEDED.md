# 待決事項

僅記錄需要使用者、領域人員、法務或外部環境決定，且無法由工程實作安全推進的事項。

2026-10-03 使用者確認尚無領域簽核／人工 UAT，授權先完成工程修正與預發布；不因此解除正式發布或查驗接受閘門。成熟度統一依 [RELEASE_READINESS](release/RELEASE_READINESS.md)。

| ID | 決策 | 所需角色 | 目前處置 |
|---|---|---|---|
| DEC-001 | repository 授權方式 | Owner／法務 | Repository 目前可公開讀取但未提供 `LICENSE`；維持 unlicensed，待正式決策後再新增授權文件 |
| DEC-002 | 歷史 PCR 與案例係數的現行有效性 | 碳足跡領域審核者 | 只作 historical／pending-domain-review，不發布。已核對官方滑鼠21-024文件；同版號官方檔與old檔hash不同，清單期限與本文修改須分開紀錄；見 [公開來源核對](architecture/LEGACY_PURPOSE_ANALYSIS.md) |
| DEC-003 | 舊 ZIP 內暴露 Google Maps Key 與服務帳戶是否已撤銷 | 憑證 owner | 不複製值；發布前需取得撤銷證據 |
| DEC-004 | 係數來源資料的再散布授權 | 法務／資料 owner | 未確認資料只可 quarantined/staging |
| DEC-005 | 正式環境 hosting、email、object storage 與 secrets provider | Owner／平台 | P0 hardened profile 已定義 TLS、網路與 secret 注入契約；仍須選定實際供應商 |
| DEC-006 | 舊版各階段活動量公式的領域有效性 | 碳足跡領域審核者 | 既有活動量公式維持 `pending-domain-review`。公開標準已支持以物理等合理關係分配；仍需確認工廠實際基礎及每單位正規化。舊 `/3` 已確認是三家焚化廠替代估算平均，須確認代表性及回收重量假設，不可直接改為三筆加總。公式、來源與儲存格定位見 [old 分析](architecture/LEGACY_PURPOSE_ANALYSIS.md)，本次不以舊值定義正式答案 |
| DEC-007 | PCR／公式／GWP／獨立參考案例及人工 UAT 的具名接受 | 領域審查者／產品負責人／外部查驗者 | 使用者確認未提供；工程預發布保持明確限制。依 [簽核範本](release/P0_UAT_SIGNOFF.md) 記錄版本、來源 hash、審查者、日期與適用範圍；不可由 CI 或工程完成百分比替代 |
| DEC-008 | 提交前檢查的資料年限（目前 36 個月）與估算資料占比上限（目前 30%） | 碳足跡領域審查者 | 工程暫定預設，僅要求提交者說明並確認，不阻擋；見 [readiness 規則](data-model/READINESS_RULES.md) |

## Issue #87 待決功能

「建議」是工程觀點，不代表已核准；涉及計算方法者仍須領域依據與 Golden Case。

| ID | 決策 | 所需角色 | 建議 |
|---|---|---|---|
| DEC-009 | 運輸採用哪些算法（車公里、實際油耗、貨運分攤、PCR 指定） | 碳足跡領域審核者 | 先維持噸公里；由適用 PCR 指定後再逐一增加 |
| DEC-010 | 運輸是否分列 TTW／WTT／WTW 與冷藏能耗 | 碳足跡領域審核者 | 先確認係數來源有分列數值，否則不分列 |
| DEC-012 | 質量／能量平衡公式與新活動類別（固定燃燒、冷媒逸散、蒸汽／熱） | 碳足跡領域審核者 | 提供公式依據與一組手算案例後，各以獨立 PR 實作 |
| DEC-014 | 不確定度分布、可調評分規則與蒙地卡羅 | 碳足跡領域審核者 | 沒有查驗需求前不新增 |
| DEC-017 | 治理功能的 JSON API | 產品負責人 | 有實際串接對象時再設計 |
