# 第二階段 Codex 活動與派送

## 部署與驗證

先完成[第一階段設定](stage-one.md)，再由遷移帳號執行 [002 遷移](../database/002_codex_activity_and_dispatch.sql)。若 API 使用獨立的日常帳號，另外授權下列資料表。

```sql
GRANT SELECT, INSERT, UPDATE ON relay.codex_activity, relay.codex_dispatches TO agentrelay_api;
```

以測試裝置憑證設定 `Relay__DeviceTokens__host`、`Relay__DeviceTokens__vm1`、`Relay__DeviceTokens__vm2`，並執行 `python scripts/verify-stage2.py http://127.0.0.1:5199`。測試在開發資料庫建立 fixture。若要重跑，可讓 API 使用新的裝置識別與測試 token，並在測試程序以三個名稱提供對應 token。測試使用模擬 Codex App Server 驗證 JSONL 往返。

## 活動回報

先用第一階段 API 登記任務的 `codexHostId` 和 `codexThreadId`。在要回報活動的 Codex 執行環境提供下列變數。派送程式也使用同一組變數。

| 變數 | 用途 |
| --- | --- |
| `RELAY_API_URL` | Relay 的 HTTPS 基底 URL，開發時可用 HTTP loopback |
| `RELAY_DEVICE_TOKEN` | 該裝置的憑證 |
| `RELAY_TASK_ID`、`RELAY_TASK_TOKEN` | 裝置持有的 Relay 任務及其憑證 |
| `RELAY_CODEX_HOST_ID`、`RELAY_CODEX_THREAD_ID` | 與該任務登記相同的 Codex 主機及既有 thread ID |

在該機器的 Codex `hooks.json` 合併下列 Windows 範例，將路徑換成實際位置，並在 Codex 檢視及信任 hooks。可依需保留 `SessionStart`、`UserPromptSubmit`、`Stop`、`Interrupt`。 [Codex Hooks](https://learn.chatgpt.com/docs/hooks)

```json
{
  "hooks": {
    "SessionStart": [
      { "hooks": [{ "type": "command", "command": "python \"C:\\Work\\Cyh.AgentRelay\\scripts\\codex-relay.py\" hook", "async": true }] }
    ],
    "UserPromptSubmit": [
      { "hooks": [{ "type": "command", "command": "python \"C:\\Work\\Cyh.AgentRelay\\scripts\\codex-relay.py\" hook", "async": true }] }
    ],
    "Stop": [
      { "hooks": [{ "type": "command", "command": "python \"C:\\Work\\Cyh.AgentRelay\\scripts\\codex-relay.py\" hook", "async": true }] }
    ],
    "Interrupt": [
      { "hooks": [{ "type": "command", "command": "python \"C:\\Work\\Cyh.AgentRelay\\scripts\\codex-relay.py\" hook", "async": true }] }
    ]
  }
}
```

Hook 只回報設定的 thread。傳輸欄位是事件類型、thread ID 與 turn ID。停止一回合只留下活動紀錄，Relay 任務狀態仍由第一階段的更新端點管理。Hook 回報採盡力送達，連線失敗時 Codex 可繼續運作。

## 指定既有任務派送

1. Host 使用來源任務憑證送出派送，指定同一專案下已登記 Codex 主機和 thread ID 的接收任務。
2. 在接收端機器，以該任務的憑證與相同 Codex 使用者環境執行下列指令。執行前確認設定的 Codex 資料目錄中已有目標對話，並讓該對話處於閒置。 [Codex App Server](https://learn.chatgpt.com/docs/app-server)
3. 來源和收件方都可查詢派送結果。收到 Codex turn ID 後標記 `accepted`，收到該 turn 的終止通知才標記 `completed` 或 `failed`。

```powershell
python scripts/codex-relay.py dispatch <dispatch-id>
```

可在指令末尾用 `--codex-command` 指定 Codex 執行檔。程式在接收機器啟動本機 App Server，用 `thread/resume` 核對既有 thread，再送出一個 turn。相同 Codex 主機和 thread 同時只允許一筆派送處於 `claimed` 或 `accepted`。未被認領的指派會保留在 `queued`。若過程中斷，狀態可能留在 `claimed`、`accepted` 或進入 `needs_review`。操作人員先在原對話查找 `[AgentRelay dispatch <UUID>]`，確認是否已送達，再決定是否提交一筆新的派送。啟動或恢復 VM 仍由 Host 管理。

## API

下列路徑接在 `/api/v1/tasks/{taskId}/codex`。所有請求都需要裝置 bearer token 和 `X-Relay-Task-Token`。

| 請求 | 資料與用途 |
| --- | --- |
| `PUT /activity/{eventId}` | `kind`、`threadId`、`turnId`。`session_started` 省略 turn ID。 |
| `GET /activity` | 最近 100 筆回報。 |
| `PUT /dispatches/{dispatchId}` | 來源提供 `recipientTaskId` 和 `prompt`。 |
| `GET /dispatches`、`GET /dispatches/{dispatchId}` | 來源或收件任務讀取最近 100 筆或指定派送。 |
| `POST /dispatches/{dispatchId}/claim` | 收件任務提供 `claimId`、`codexHostId` 和 `codexThreadId`。 |
| `PUT /dispatches/{dispatchId}/result` | 持有認領權的收件任務回報 `claimId`、`state`、`codexTurnId` 和選填的 `detail`。 |

本次範圍涵蓋 HTTP 查詢、hook 回報及單次派送。即時訂閱與關聯建議仍依[產品規格](requirements.md)另行實作。
