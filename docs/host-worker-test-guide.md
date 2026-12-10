# Host 操作指南：驗收 VM1 Worker

**目標**　在既有 VM1 對話「Test host message reception」收到一次指定確認碼。Host 建立一筆派送並讀回結果；VM1 本機 Worker 認領、啟動回合及回報活動。完成條件見第 4 節。

## 1. Host 核對版本與測試入口

在共享儲存庫根目錄讀取本指南。共享分支為 `refs/heads/codex/vm1-worker`，`6cea213` 已包含佇列查詢、反向代理前綴和 Worker 本機 TLS 設定。以下命令可以在原 checkout 核對版本。需要建置時，使用該版本的獨立 checkout，保留共用目錄現有異動。

```powershell
git rev-parse --show-toplevel
git status --short --branch --untracked-files=all
git log -1 --oneline
git log -1 --oneline refs/heads/codex/vm1-worker
```

確認測試服務指向 `codex_dev`，已套用 [001](../database/001_initial.sql) 與 [002](../database/002_codex_activity_and_dispatch.sql)。從共享 checkout 的根目錄執行本節。若 Host 工作階段尚未設定 `RELAY_API_URL`，下方指令會從使用者放在根目錄的 `dev_env.txt` 讀取單行基底網址。使用獨立 checkout 時，可先從共享 checkout 的該檔載入網址。Host 若與 API 在同一台機器，可用**實際設定的 loopback 上游位址**。僅在 VM1 啟用的 Worker 本機憑證設定不會套用到 Host PowerShell。

準備同一 Relay 專案中的兩個測試任務。優先沿用已登記且持有憑證的測試身分。如需新任務，由各裝置依[第一階段 API 契約](stage-one.md#api-契約)登記自己的 checkout 與任務，共用同一 project ID。各裝置從自己的執行環境載入 token。

| 執行端 | 本次要載入的環境變數 |
| --- | --- |
| Host | `RELAY_API_URL`（含路徑前綴的基底網址）、`RELAY_DEVICE_TOKEN`、`RELAY_TASK_ID`、`RELAY_TASK_TOKEN` 指向來源任務；`RELAY_RECIPIENT_TASK_ID` 指向 VM1 的收件任務。 |
| VM1 | `RELAY_API_URL`、`RELAY_DEVICE_TOKEN`、`RELAY_TASK_ID`、`RELAY_TASK_TOKEN` 使用收件端設定。`RELAY_CODEX_HOST_ID` 使用收件任務實際登記值，`RELAY_CODEX_THREAD_ID` 為 `01a25b49-54d5-7ba3-b542-f2f951808ac1`。 |

Host 的裝置 token、來源任務 ID 與來源任務 token 從該環境的測試身分設定載入。收件任務 ID 取自 VM1 的 Relay 任務登記；Codex thread ID 與 Relay 任務 ID 是兩個不同欄位。若設定位置未知，請回報缺少的變數名稱，並向操作人員索取設定位置。

在同一個 Host PowerShell 工作階段依序執行。以下先讀來源任務與同專案任務索引，再用無效的 limit 確認部署版本會檢查佇列參數。舊版可能忽略參數而回傳 200。

```powershell
$ErrorActionPreference = 'Stop'
if (!$env:RELAY_API_URL -and (Test-Path -LiteralPath './dev_env.txt' -PathType Leaf)) {
    $env:RELAY_API_URL = (Get-Content -LiteralPath './dev_env.txt' -Raw).Trim()
}
$required = 'RELAY_API_URL','RELAY_DEVICE_TOKEN','RELAY_TASK_ID','RELAY_TASK_TOKEN','RELAY_RECIPIENT_TASK_ID'
$missing = @($required | Where-Object { [string]::IsNullOrWhiteSpace([Environment]::GetEnvironmentVariable($_)) })
if ($missing.Count) { throw ("Host 工作階段缺少 " + ($missing -join ', ')) }
$base = [uri]$env:RELAY_API_URL
if (!($base.Scheme -eq 'https' -or ($base.Scheme -eq 'http' -and $base.IsLoopback)) -or
    $base.UserInfo -or $base.Query -or $base.Fragment) { throw '請核對 Relay 基底網址' }
$api = $base.AbsoluteUri.TrimEnd('/') + '/api/v1'
$auth = @{
    Authorization = "Bearer $env:RELAY_DEVICE_TOKEN"
    'X-Relay-Task-Token' = $env:RELAY_TASK_TOKEN
}
$sourceId = [guid]$env:RELAY_TASK_ID
$recipientId = [guid]$env:RELAY_RECIPIENT_TASK_ID
$source = Invoke-RestMethod "$api/tasks/$sourceId" -Headers $auth -MaximumRedirection 0
$tasks = Invoke-RestMethod "$api/projects/$($source.projectId)/tasks" -Headers $auth -MaximumRedirection 0
if ($source.id -ne "$sourceId" -or $recipientId -eq $sourceId -or "$recipientId" -notin $tasks.id) {
    throw '請核對來源與收件任務及 project ID'
}
$dispatches = "$api/tasks/$sourceId/codex/dispatches"
try {
    $null = Invoke-RestMethod "${dispatches}?state=queued&limit=0" -Headers $auth -MaximumRedirection 0
    throw 'API 接受了 limit=0，請核對部署版本'
} catch {
    if ([int]$_.Exception.Response.StatusCode -ne 400) { throw }
}
```

## 2. VM1 確認可接收

請 VM1 操作端回覆「就緒」、收件任務 ID、project ID 與登記的 Codex host ID。VM1 用自己的任務憑證讀 `GET /api/v1/tasks/{收件任務 ID}`，比對 project 與 thread；再查該任務的 `/codex/dispatches?state=queued&limit=1`。本次使用佇列為空、無待復原紀錄的測試任務，讓單次模式取到預期的工作。如有前次未完成派送，先以原 dispatch ID 對帳。

VM1 使用擁有該對話的本機 App Server，唯讀 `thread/read` 須回報同一 thread 且為 `idle`。先前在獨立 stdio 讀到 `notLoaded`，預設 proxy 曾回報 socket 錯誤 10050。若仍遇到這兩種情形，記錄並停在本步，由 VM1 確認桌面對話與 socket。讓 Worker 維持停止，直到 Host 讀到本次派送為 `queued`。VM1 的 Relay 活動回報由 Worker 負責，避免對同一回合同時啟用 Relay hooks。[VM1 前景執行方式](worker-implementation-guide.md#前景執行方式)

## 3. Host 建立一筆派送，VM1 執行一次

以下命令在第一次執行時產生 dispatch ID。**先記下輸出的 ID 再送出**；若換視窗或接續前次驗收，先將原值放回 `RELAY_TEST_DISPATCH_ID`。同一 ID 會產生同一確認碼與請求內容。

```powershell
if (!$env:RELAY_TEST_DISPATCH_ID) { $env:RELAY_TEST_DISPATCH_ID = [guid]::NewGuid().ToString() }
$id = [guid]$env:RELAY_TEST_DISPATCH_ID
$code = 'AGENTRELAY-OK-' + $id.ToString('N')
$uri = "$dispatches/$id"
"dispatch=$id  expected=$code"
```

```powershell
$body = @{
    recipientTaskId = "$recipientId"
    prompt = "Reply only with $code. Do not run commands or change files."
} | ConvertTo-Json -Compress
$row = Invoke-RestMethod $uri -Method Put -Headers $auth -MaximumRedirection 0 -ContentType 'application/json' -Body $body
$row = Invoke-RestMethod $uri -Headers $auth -MaximumRedirection 0
$row | Select-Object id, sourceTaskId, recipientTaskId, codexHostId, codexThreadId, state
if ($row.id -ne "$id" -or $row.recipientTaskId -ne "$recipientId" -or
    $row.codexThreadId -ne '01a25b49-54d5-7ba3-b542-f2f951808ac1') { throw '派送綁定不符' }
```

比對 `codexHostId` 與 VM1 提供的值。初次讀回 `queued` 後，把 dispatch ID 和預期確認碼交給 VM1。若已為 `claimed`、`accepted` 或終止狀態，沿用這筆 ID 直接對帳。若 PUT 回應遺失，先 GET 同一 URI；需要重試時沿用相同 ID 與 body。

VM1 在 Worker checkout 根目錄執行：

```powershell
dotnet build Cyh.AgentRelay.slnx -c Release --nologo
if ($LASTEXITCODE -ne 0) { throw 'Worker build failed' }
dotnet run --project Cyh.AgentRelay.Worker -c Release --no-build -- --once
```

## 4. Host 查結果，VM1 核對回覆

Host 在原 PowerShell 視窗執行。這段只讀取原派送；等候時間已到時會顯示最近狀態，可用同一 ID 接續查詢。

```powershell
$deadline = (Get-Date).AddMinutes(6)
do {
    $row = Invoke-RestMethod $uri -Headers $auth -MaximumRedirection 0
    $row | Select-Object id, state, codexTurnId, updatedAt
    if ($row.state -in 'completed','failed','needs_review' -or (Get-Date) -ge $deadline) { break }
    Start-Sleep -Seconds 2
} while ($true)
```

| 驗收項目 | 所需證據 |
| --- | --- |
| 派送狀態 | Host 與 VM1 各用自己的憑證讀同一派送，皆見 `completed`、同一個非空的 `codexTurnId`。狀態順序為 `queued → claimed → accepted → completed`；短回合的中間狀態可能落在兩次查詢之間。 |
| 實際回覆 | VM1 在指定 thread 的同一 turn 核對唯一一個 `[AgentRelay dispatch <ID>]` 提示及完整確認碼；該回合沒有執行命令或變更檔案。 |
| 活動 | VM1 以收件任務憑證讀 `GET /api/v1/tasks/{收件任務 ID}/codex/activity`，依該 thread ID 與 turn ID 篩選。應各有一筆 `prompt_submitted` 與 `turn_stopped`。記錄兩個 event ID 即可。 |

若回傳 401，核對本端裝置憑證；若任務讀取回傳 404，核對裝置、任務 ID 與任務 token；409 時核對原請求及認領狀態。持續 `queued` 時查看 VM1 的綁定、較早派送與 idle 狀態。若有 `needs_review`、逾時或中斷，保留原 ID 與 VM1 本機復原紀錄，先查該對話的派送標記。模擬斷線或重送的回歸測試使用[隔離測試資料庫](worker-implementation-guide.md#模擬驗收入口)。

在 [交接紀錄](handoff.md) 記下日期、部署 commit、dispatch／thread／turn ID、兩端狀態、確認碼比對結果與 event ID。三項均核對成功才記 PASS；若停在某一步，記最後成功步驟、具體錯誤與下一個動作。憑證留在各自執行環境。
