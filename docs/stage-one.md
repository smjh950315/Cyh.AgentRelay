# 第一階段 API 與 PostgreSQL

第一階段提供共享專案、裝置與 checkout 登記、任務進度、定向筆記及驗證回覆。所有端點都在 `/api/v1` 下。

## 開發及部署

1. 由資料庫擁有者或部署帳號在預先建立的 AgentRelay 資料庫執行 [初始遷移](../database/001_initial.sql)。遷移以交易建立 `relay` schema，請在空白目標資料庫執行一次。
2. 應用程式使用獨立的資料庫帳號。以下以 `agentrelay_api` 為例，連線權限由管理者配置。

```sql
GRANT USAGE ON SCHEMA relay TO agentrelay_api;
GRANT SELECT, INSERT, UPDATE ON relay.devices, relay.projects, relay.checkouts,
    relay.tasks, relay.notes, relay.replies TO agentrelay_api;
GRANT SELECT, INSERT ON relay.task_updates TO agentrelay_api;
```

3. 設定服務端環境變數 `ConnectionStrings__AgentRelay` 和每台裝置的 `Relay__DeviceTokens__host`、`Relay__DeviceTokens__vm1`、`Relay__DeviceTokens__vm2`。每組 token 以安全亂數產生 32 bytes，再以無填充 Base64URL 編碼。客戶端只持有自己的 token。重建裝置時可輪替其 token，重新啟動 API 後生效。
4. 執行 `dotnet run --project Cyh.AgentRelay.Api --launch-profile http` 即可在開發環境使用本機端點。正式部署由 HTTPS 反向代理提供入口。

## NGINX 路徑前綴

`PathBase` 預設為空，供根路徑部署使用。若入口使用 `/agentrelay`，在伺服器設定環境變數 `PathBase=/agentrelay`，或在 `appsettings.local.json` 設定 `"PathBase": "/agentrelay"`，再重啟 API。Worker 的 `RELAY_API_URL` 同樣包含該前綴，例如 `https://relay.example.com/agentrelay`。

同機 NGINX 可在現有的 HTTPS `server` 區塊加入下列 `location`。上游位址和埠依實際部署調整。這裡的 `proxy_pass` 保留完整請求路徑，API 在路由比對前取出 `/agentrelay`。 [NGINX proxy_pass](https://nginx.org/en/docs/http/ngx_http_proxy_module.html#proxy_pass)

```nginx
location /agentrelay/ {
    proxy_pass http://127.0.0.1:5199;
    proxy_set_header Host $host;
    proxy_set_header X-Forwarded-Proto $scheme;
}
```

公開 API 路徑為 `/agentrelay/api/v1/...`。此範例使用 ASP.NET Core 預設的 loopback 代理信任範圍處理 `X-Forwarded-Proto`，使 HTTPS 在 NGINX 終止後仍能正確辨識。若 NGINX 從另一台主機或容器直接代理到 API，須依實際來源位址配置受信任的代理。 [ASP.NET Core 反向代理設定](https://learn.microsoft.com/en-us/aspnet/core/host-and-deploy/proxy-load-balancer?view=aspnetcore-10.0)

## API 契約

所有請求使用 `Authorization: Bearer <device-token>`。持有有效裝置憑證的客戶端共用登記目錄，可看到專案、checkout 路徑與任務索引（名稱、持有者、狀態）。持有有效裝置憑證即可建立專案，裝置登記後可加入 checkout。任務詳情、狀態變更和筆記另外要求 `X-Relay-Task-Token`，而且裝置必須持有該任務。保留每個任務各自的 token，以便日後恢復；不要把 token 或機密放進環境清單、任務名稱或筆記。任務索引可用來發現接收者。

| 方法與路徑（省略 `/api/v1`） | 請求欄位或用途 |
| --- | --- |
| `GET /devices/me` | 讀取該裝置的現行登記資料。 |
| `PUT /devices/me` | `displayName`、`instanceId`、`version`，選填 `capabilities` 與 JSON 物件 `environmentManifest`。 |
| `PUT /projects/{projectId}` | `name`。以穩定 UUID 共用同一邏輯專案。 |
| `GET /projects` | 列出共享專案索引。 |
| `PUT /projects/{projectId}/checkouts/{checkoutId}` | `physicalId`、`path`、`version`，可附 `branch`、`commit`、`trackedChanges`、`untrackedFiles`、`observedAt`。同一份實體 checkout 的路徑別名，由登記端指定同一 `physicalId`；獨立 checkout 使用不同 ID。 |
| `GET /projects/{projectId}/checkouts` | 查詢該專案在各裝置上的 checkout 及觀測狀態。 |
| `PUT /tasks/{taskId}` | `checkoutId`、`title`、`goal`、`taskToken`，可附 `codexHostId` 和 `codexThreadId`。任務歸屬由憑證與 checkout 決定。 |
| `GET /projects/{projectId}/tasks` | 列出可定向分享的任務索引。 |
| `GET /tasks/{taskId}` | 讀取任務詳情，需任務 token。 |
| `PUT /tasks/{taskId}/updates/{operationId}` | 需任務 token。傳入 `expectedVersion`、`status`、`checkpoint`、`nextStep`。 |
| `PUT /tasks/{taskId}/notes/{noteId}` | 需來源任務 token。傳入同專案的 `recipientTaskId`、`body`、`evidence`、`environment`。 |
| `GET /tasks/{taskId}/notes` | 需任務 token。列出該任務收件和寄件的筆記、最新驗證狀態及回覆。 |
| `PUT /tasks/{taskId}/notes/{noteId}/replies/{replyId}` | 需收件任務 token。傳入 `outcome`（`verified`、`not_reproduced` 或 `not_applicable`）、`evidence`、`environment`。 |

UUID 由客戶端建立。裝置與 checkout 從版本 1 開始，每次更新遞增 1；同版本同內容可安全重送。任務從 `pending`、版本 1 開始，工作進入 `running`、`finalizing` 後才能完成；卡住可回報 `blocked`，再以 `running` 恢復。以同一操作 UUID 重送相同內容會得到原本結果。過期版本、非法狀態轉換、同 UUID 不同內容回傳 HTTP 409。任務端點對未授權的裝置或任務 token 回傳 HTTP 404。

## 驗證

在使用測試資料庫的 API 啟動後，以相同的三組測試裝置 token 執行 `python scripts/verify-stage1.py http://127.0.0.1:5199`。測試會寫入新的 fixture，並驗證相同 HEAD 的不同工作目錄觀測、同機不同任務與跨裝置隔離、跨機定向分享及回覆、並行重送和收尾狀態。

現階段由登記端提供路徑對照與 Codex ID，收件端透過 HTTP 取得資訊。Codex 自動派工、即時訂閱與關聯建議屬於下一階段。
