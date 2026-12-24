# 貢獻指南

工作規則、必要驗證與提交／合併流程統一定義於 [AGENTS.md](AGENTS.md)，人員與 AI 代理皆適用。文件位置見 [docs/README.md](docs/README.md)。

## 開 PR 前

1. 使用短生命分支，維持單一 Issue 的最小完整垂直切片。
2. 同步更新程式、migration、測試與受影響文件。
3. 執行 AGENTS.md 的[必要驗證](AGENTS.md#必要驗證)；修改 Compose 時另執行 `docker compose config`。
4. 依 [PR 範本](.github/PULL_REQUEST_TEMPLATE.md)揭露資料、計算、授權、安全、相容性與 rollback 影響。

法規、PCR、係數與重大公式規則需有領域審核紀錄。安全問題請依 [SECURITY.md](SECURITY.md) 回報。
