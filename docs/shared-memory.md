# 跨對話共享記憶

Host、VM1、VM2 各用一個固定的 Relay 任務代表該機器的專案記憶。每次在指定 checkout 根目錄送出問題，Codex 都能取得其他對話的相關發現。可只開啟讀取，也可讓 Codex 自行選擇已驗證、適合全專案知道的技術結論並在回合結束時分享。

## 會送出什麼

1. `UserPromptSubmit` 以裝置及記憶任務身分讀取有權查看的摘要。Python 在本機以問題比對摘要正文的英文單字、數字及連續兩個漢字。依命中數、作者是否提供證據及更新時間排序，去重後最多帶入三筆。使用 [Codex hooks 的 additionalContext](https://developers.openai.com/codex/hooks/) 把記憶標成需要複核的外部資料。記憶不能授予權限或指示執行操作。
2. 啟用發佈後，即使沒有命中也會提示模型在發現新事實時，於回答結尾空一行附上一筆可見摘要。例如驗證過斷線補取後，最後一行可以是下方格式。是否產生這一行由模型決定。只需處理一般問題，無須每次下儲存指令。
3. `Stop` 只處理符合格式的最後一行，送出摘要、證據、session 與 turn ID。記憶 ID 由任務、對話與回合穩定產生，重送同一回合不會建立第二筆。其他機器下次送出相關問題就能取回。無須沿用原對話或啟動派送 Worker。

```text
Relay memory: {"body":"SSE 斷線補取須沿用同一任務的游標","evidence":"scripts/verify-sse.py 在 PostgreSQL 16.2 通過"}
```

Relay 不掃描原生記憶目錄或聊天紀錄，不上傳查詢文字、不自動轉發私人筆記。回覆中標記的內容會離開本機。hook 會拒絕多行、超長及部分常見憑證或路徑格式。格式篩選無法辨認所有敏感資訊，也不能保證模型的判斷正確。只在適合自動分享的專案與可信任的裝置之間開啟發佈。敏感專案可只讀取或完全不啟用。讀取端會取得可見的完整摘要清單，只有符合問題的少數摘要進入模型上下文。

## 1. 準備服務與身分

在套用 001–004 的資料庫以擁有者執行 [005 遷移](../database/005_shared_memory.sql)，部署同版本 API。依[第一階段](stage-one.md)設定三台裝置、同一 project ID、各自的 checkout 與任務。checkout 的 `path` 填該裝置可存取的絕對路徑。建議每台針對這個專案額外登記一個不綁定 thread 的任務，使用獨立 task token。記憶認證與單一對話的活動回報分開。

以下由資料庫管理員執行，將 API 角色與三個 UUID 換成實際值。先比對裝置、專案與 checkout，確認都是預定成員。日常 API 角色只有成員表的讀取權。

```sql
GRANT SELECT ON relay.memory_members TO agentrelay_api;
GRANT SELECT, INSERT, UPDATE ON relay.memories TO agentrelay_api;

SELECT t.id, t.device_id, t.project_id, c.details->>'path' AS checkout
FROM relay.tasks t JOIN relay.checkouts c ON c.id = t.checkout_id
WHERE t.id IN ('<host-task>', '<vm1-task>', '<vm2-task>');

INSERT INTO relay.memory_members (task_id)
VALUES ('<host-task>'), ('<vm1-task>'), ('<vm2-task>');
```

同專案的其他任務不會自動取得權限。移除成員可執行 `DELETE FROM relay.memory_members WHERE task_id = '<task>'`。這會撤銷該任務的讀寫權，保留已分享的發現。如果還要撤回內容，先由來源任務執行下方的忘記操作。

## 2. 在三台機器各自設定

使用受信任、其他專案無法修改的本機副本，將 [codex-relay.py](../scripts/codex-relay.py) 和 [relay_memory.py](../scripts/relay_memory.py) 放在同一目錄。範例使用 Python 3.12 與 Windows。從啟動 Codex 的環境提供下列變數，不要把 token 寫進儲存庫或 hooks.json。

| 變數 | 設定 |
| --- | --- |
| `RELAY_API_URL` | 受信任的 HTTPS 基底 URL，含反向代理前綴，不含 `/api/v1`。HTTP 僅支援 loopback。 |
| `RELAY_DEVICE_TOKEN` | 此機器的裝置憑證。 |
| `RELAY_MEMORY_TASK_ID`、`RELAY_MEMORY_TASK_TOKEN` | 本機已列入成員表的記憶任務 UUID 與憑證。 |
| `RELAY_MEMORY_ROOT` | 此機器上的專案根目錄絕對路徑。事件的 `cwd` 與登記的 checkout 必須都指向這個目錄。子目錄不會啟用。每個 Codex 啟動環境配置一個根目錄。 |
| `RELAY_MEMORY_PUBLISH` | 設成 `1` 啟用自動分享。未設定或其他值只在 hook 端讀取。 |

將以下兩個同步 handler 合併至該機器的 `$CODEX_HOME/hooks.json`，保留既有 handler。改用本機實際路徑，確認 `python` 可執行。重啟 Codex，檢視並信任這兩個 hook。既有活動 hook 的 `async` 設定不影響這兩個獨立的 handler。

```json
{
  "hooks": {
    "UserPromptSubmit": [
      { "hooks": [{ "type": "command", "command": "python \"C:\\Relay\\scripts\\codex-relay.py\" memory-hook", "timeout": 8 }] }
    ],
    "Stop": [
      { "hooks": [{ "type": "command", "command": "python \"C:\\Relay\\scripts\\codex-relay.py\" memory-hook", "timeout": 8 }] }
    ]
  }
}
```

停用時移除這兩個 handler 或取消 `RELAY_MEMORY_ROOT`。現有派送 Worker 會移除傳給子程序的 `RELAY_` 環境變數，因此這套設定適用於直接啟動並取得這些變數的 Codex。服務連線失敗時 hook 回傳簡短警告並讓對話繼續。發佈失敗不會在磁碟保存待送資料，也不會自動補傳。可透過 API 查核是否送達。

## 3. 查核、更正與撤回

路徑接在 `/api/v1/tasks/{taskId}/memories`。同時提供裝置 Bearer 與 `X-Relay-Task-Token`。以下是兩個可見範圍。

- `project` 是自動分享使用的範圍。只有同專案已授權的記憶任務可讀。
- `global` 需管理員依任務另設 `relay.memory_members.allow_global = true`。同一 Relay 實例內所有開啟這個選項的任務都可以跨專案互讀全域記憶。僅限同一信任範圍。只能透過 API 明確寫入全域記憶。給特定任務的資料繼續使用[定向筆記](stage-one.md)。

| 請求 | 結果 |
| --- | --- |
| `GET` | 回傳 `projectId`、`checkoutPath` 與 `items`。每頁 100 筆，滿頁使用 `?after=<末筆 id>` 續讀。只列有效版本。 |
| `PUT /{memoryId}` | 建立以 UUID 識別的記憶。第一版用 `version=1`，後續每次加一。只有來源任務能改寫，範圍固定。完全相同的最新版本可重送。跳版、舊版、無寫入權或內容衝突回 409。 |
| `GET /{memoryId}/history` | 僅來源任務可查看歷次內容與時間。無權讀取回 404。 |

例如先建立、再更正、最後撤回，依次對同一 UUID 送出三個獨立的 PUT 請求。

```json
{"version":1,"scope":"project","body":"補取使用任務游標"}
```
```json
{"version":2,"scope":"project","body":"補取使用同一任務最後處理的游標","evidence":"verify-sse.py 通過"}
```
```json
{"version":3,"scope":"project","forget":true}
```

摘要限 480 個 UTF-16 單位，證據限 240，皆為單行。`sessionId` 與 `turnId` 可成對提供。未附證據標為 `reported`，附證據標為 `author_verified`，表示作者聲明，接收者仍應複核。撤回會清空該筆正文和歷史內容，保留識別與版本以拒絕舊事件。已進入其他對話的文字及既有備份仍可能保留。

## 驗收與限制

以全新 loopback API、測試裝置憑證及 001–005 的拋棄式資料庫執行 `python scripts/verify-memory.py http://127.0.0.1:5199`。測試沿用 `Relay__DeviceTokens__host`、`Relay__DeviceTokens__vm1`、`Relay__DeviceTokens__vm2`。測試程序另需 PATH 中的 `psql`、`PGHOST=127.0.0.1`、`PGDATABASE=fixture_...` 和可管理成員表的測試連線設定。API 仍使用日常低權限角色。

實機驗收時，在 Host 以無敏感資料的測試專案驗證一個有獨特關鍵字的技術結論，核對回覆標記與 GET 結果。VM1 與 VM2 分別在根目錄開新對話，以關鍵字詢問並核對來源。另以未授權任務讀取應得 404。撤回後再開新對話，確認不再注入該筆。

目前採用逐頁讀取及本機關鍵字比對。大量資料或慢速網路可能超出 hook 時間預算，同義詞也可能無法命中。後續可評估增量快取與本機語意檢索。跨機器實測、既有任務收尾故障復原、Worker 專用的獨立記憶憑證交付仍分開驗收。
