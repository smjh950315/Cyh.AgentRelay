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

## 任務事件訂閱與斷線補取

部署帳號接續 001、002 執行 [003_task_events.sql](../database/003_task_events.sql)。依實際日常 API 角色名稱授予讀取事件的權限：

```sql
GRANT SELECT ON relay.task_events TO agentrelay_api;
```

`GET /api/v1/tasks/{taskId}/events` 使用相同的裝置 bearer 與 `X-Relay-Task-Token`。成功回應為 `text/event-stream`。每個事件的 `id` 是「任務 UUID:該任務的遞增序號」，`event` 是下表的名稱，`data` 是單行 JSON。資源的詳細內容可從原有授權 GET 查回。

| 事件 | 收件範圍 | data 欄位 |
| --- | --- | --- |
| `task.updated` | 被更新的任務 | `id`（操作 ID）、`status`、`version` |
| `note.shared` | 筆記來源與收件任務 | `id`（筆記 ID） |
| `note.replied` | 原筆記來源與收件任務 | `id`（回覆 ID）、`noteId`、`outcome` |
| `dispatch.changed` | 派送來源與收件任務 | `id`（派送 ID）、`state`、`turnId` |
| `codex.activity` | 回報活動的任務 | `id`（活動 ID）、`kind`、`threadId`、`turnId` |

首次連線會從該任務最早的已記錄事件開始。事件紀錄從 003 遷移起建立；既有筆記、任務與派送可用原 GET 讀取現況。處理完一個完整事件後，客戶端保存其 `id`。重連時帶入 `Last-Event-ID` 標頭，伺服器從下一筆補取並接續推送。處理和保存游標之間若中斷，客戶端可用事件 ID 去重。格式錯誤、超前或屬於其他任務的游標回傳 HTTP 400。無效裝置回傳 401，任務憑證或裝置歸屬不符回傳 404。

寫入和事件同屬一筆 PostgreSQL 交易。訂閱端每次讀取最多 100 筆，追上進度後每秒檢查一次，閒置約 15 秒送出 SSE 註解保活。讀取使用短查詢，等待期間會歸還資料庫連線。NGINX 須停用串流緩衝；API 已回傳 `X-Accel-Buffering: no`，若代理忽略此標頭，請在 SSE location 設定 `proxy_buffering off;`，讀取逾時應長於保活間隔。

在已套用三個遷移的獨立測試資料庫與 loopback API 執行 `python scripts/verify-sse.py http://127.0.0.1:5199`，使用與第一階段相同的三組全新測試裝置憑證。測試涵蓋同機其他任務、不同裝置、來源與收件者的可見範圍、冪等重送，以及超過一頁的斷線補取。

## 新發現的收件建議

部署帳號在 003 後套用 [004_recipient_suggestions.sql](../database/004_recipient_suggestions.sql)，再依部署環境的 API 角色名稱授權。

```sql
GRANT SELECT, INSERT, UPDATE ON relay.recipient_suggestions TO agentrelay_api;
```

下表路徑接在 `/api/v1/tasks/{作者任務 ID}`。每次請求都帶作者的裝置 bearer token 與 `X-Relay-Task-Token`。客戶端產生並保存建議 UUID，重試沿用同一個 UUID 與內容。

| 請求 | 用途 |
| --- | --- |
| `PUT /suggestions/{id}` | 提供 `body`、`evidence`、`environment`，保存私人草稿。讀取 `proposedTaskId` 與 `reason`。 |
| `PUT /suggestions/{id}/decision` | `{"action":"accept"}` 採用建議，`{"action":"redirect","recipientTaskId":"…"}` 指定其他有效任務，`{"action":"skip"}` 保留私有。 |
| `GET /suggestions/{id}` | 作者查回原建議、理由、決定與時間、實際收件者、筆記 ID 和最新驗證結果。 |
| `GET /suggestions/metrics` | 作者任務的預覽、決定、採用、改派及略過筆數。採用率分母為已有決定且原有建議對象的筆數，分母為零時回傳 null。 |

建議從同專案其他未完成任務的公開標題取詞，比對發現正文。依相異共同詞數排序，忽略常見英文詞，連續漢字以相鄰兩字比對。唯一最高分的理由包含命中詞；零分或最高分同分由作者自行選擇或略過。重送預覽會讀回原推薦快照。任務完成後無法再選為新的收件者。

作者決定分享後，單筆交易建立定向筆記並記錄決定。來源及選定任務依既有 SSE 收到 `note.shared`；收件者透過原筆記回覆，作者查建議即可看到結果。相同決定可安全重送，修改已提交的決定回傳 409。預覽與略過都只保存在作者任務內。

在套用 001–004 的全新獨立資料庫，以三組測試裝置憑證執行 `python scripts/verify-suggestions.py http://127.0.0.1:5199`。測試以事先指定的正確收件者或無建議標籤評估推薦，另核對選定對象與投遞紀錄。實際使用的採用率由作者決定統計。
