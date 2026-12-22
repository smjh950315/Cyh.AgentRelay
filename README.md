# Cyh.AgentRelay

Cyh.AgentRelay 讓 Host 和多台開發 VM 找到彼此正在進行的任務、分享一則有來源的發現，並在機器更換後接續工作。第一個案例是 VoiceFoundry：Host 發現一條可能有用的線索，VM1 的既有任務在自己的工作目錄驗證，將結果回覆到原紀錄。

| 目的 | 入口 |
| --- | --- |
| 了解需求、預計架構與驗收情境 | [產品規格](docs/requirements.md) |
| 安裝第一階段資料庫、設定裝置憑證與呼叫 API | [第一階段操作](docs/stage-one.md) |
| 設定 Codex 活動回報與既有對話派送 | [第二階段操作](docs/stage-two.md) |
| 讓 Host、VM1 和 VM2 在新對話自動查找與分享專案記憶 | [共享記憶設定與驗收](docs/shared-memory.md) |
| 交由 VM1 實作常駐 Worker | [Worker 規格](docs/worker-spec.md) · [實作指南](docs/worker-implementation-guide.md) |
| 接續此儲存庫的開發、了解已驗證範圍 | [交接紀錄](docs/handoff.md) |
| 使用 Codex 開始或移交一次工作 | [AGENTS.md](AGENTS.md) |
| 評估有限配額下的多機研究協作 | [未來方向：分散式自主 AI 研究團隊](docs/distributed-research.md) |

## 開發基準

從包含 `Cyh.AgentRelay.slnx` 的目錄執行：

```powershell
dotnet build Cyh.AgentRelay.slnx
dotnet run --project Cyh.AgentRelay.Api --launch-profile http
```

範本的開發端點是 `GET http://localhost:5199/weatherforecast`。專案目標為 `net10.0`；執行需要相容的 ASP.NET Core runtime。Relay API 的資料庫設定、端點與測試見[第一階段操作](docs/stage-one.md)。
