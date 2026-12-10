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

### 1.1 首次驗收：Host 建立兩個測試身分

Host 可在有權設定的**測試 API** 建立一組來源與收件任務。API 用服務端設定 `Relay:DeviceTokens` 辨識裝置；裝置登記端點本身也需要有效的 bearer token。下面先產生四個各自獨立的 token（每個 32 bytes，無填充 Base64URL），再把兩個裝置 token 加到服務端。兩個 task ID 由 Host 產生，API 在登記成功時回傳相同 ID。

在 **Windows Host、同一個 Windows 帳號** 下依序執行。第一段將本輪 UUID 與 token 以 Windows DPAPI 加密存在 Host 的 `%LOCALAPPDATA%/Cyh.AgentRelay/HostAcceptance/session.dpapi`。換 PowerShell 工作階段時重跑本段載入原值。此檔留在 Host，VM1 只需要自己的六個設定。

```powershell
$ErrorActionPreference = 'Stop'
function New-RelayToken {
    $bytes = New-Object byte[] 32
    $rng = [Security.Cryptography.RandomNumberGenerator]::Create()
    try { $rng.GetBytes($bytes) } finally { $rng.Dispose() }
    [Convert]::ToBase64String($bytes).TrimEnd('=').Replace('+','-').Replace('/','_')
}
function New-TestIdentity([string]$role, [string]$run) {
    @{
        deviceId = "test_${role}_$run"; deviceToken = New-RelayToken
        taskId = [guid]::NewGuid().ToString(); taskToken = New-RelayToken
        checkoutId = [guid]::NewGuid().ToString(); instanceId = [guid]::NewGuid().ToString()
    }
}
$stateDir = Join-Path $env:LOCALAPPDATA 'Cyh.AgentRelay/HostAcceptance'
$null = [IO.Directory]::CreateDirectory($stateDir)
$stateFile = Join-Path $stateDir 'session.dpapi'
if (!(Test-Path -LiteralPath $stateFile)) {
    $run = [guid]::NewGuid().ToString('N')
    $new = @{
        projectId = [guid]::NewGuid().ToString(); physicalId = [guid]::NewGuid().ToString()
        source = New-TestIdentity 'host' $run; recipient = New-TestIdentity 'vm1' $run
        dispatchId = [guid]::NewGuid().ToString()
    }
    $sealed = ConvertFrom-SecureString (ConvertTo-SecureString ($new | ConvertTo-Json -Depth 4 -Compress) -AsPlainText -Force)
    $tmp = "$stateFile.$run.tmp"
    [IO.File]::WriteAllText($tmp, $sealed)
    [IO.File]::Move($tmp, $stateFile)
}
$secure = ConvertTo-SecureString ([IO.File]::ReadAllText($stateFile))
$session = ([Net.NetworkCredential]::new('', $secure).Password | ConvertFrom-Json)
$deviceSettings = @{}
foreach ($identity in $session.source, $session.recipient) {
    $name = "Relay__DeviceTokens__$($identity.deviceId)"
    $deviceSettings[$name] = $identity.deviceToken
    [Environment]::SetEnvironmentVariable($name, $identity.deviceToken, 'Process')
}
```

**讓測試 API 載入裝置身分。** 對由 Host 手動啟動的測試 API，在已執行上段的 PowerShell 中用原本的啟動命令與設定重新啟動，維持原有 `codex_dev` 連線、NGINX 上游埠與 PathBase。若 API 是服務或容器，由 Host 用該部署既有的機密設定機制，把 `$deviceSettings` 中的兩個新增鍵值加入該服務，再重新啟動測試實例。保留原裝置設定。單純在用戶端設定程序變數不會更新已在運作的 API。若 Host 沒有該部署的設定權，請部署管理者完成這一步。請勿輸出 `$session`、`$deviceSettings` 或把值寫入共享 checkout。

### 1.2 Host 依裝置身分登記並讀回任務

若 Host 上的開發憑證無法通過驗證，將本工作階段的 `RELAY_API_URL` 設為本機 NGINX 設定中實際對應此測試 API 的 loopback 上游與路徑前綴。VM1 對外網址仍取自 `dev_env.txt` 或 `RELAY_VM1_API_URL`。

在可用的 Host PowerShell 工作階段載入上段，再執行下段。Host 對兩個測試裝置各使用自己的 bearer token。兩個 checkout 在本次範例均登記為共享的 Cyh.AgentRelay 目錄，共用 physical ID；VM1 的指定 thread 曾以唯讀查詢確認使用此 UNC。若實際改用獨立目錄，請在首次登記前改用相應路徑及獨立的 physical ID。

```powershell
$publicUrl = $env:RELAY_VM1_API_URL
if (!$publicUrl -and (Test-Path -LiteralPath './dev_env.txt' -PathType Leaf)) {
    $publicUrl = (Get-Content -LiteralPath './dev_env.txt' -Raw).Trim()
}
if (!$publicUrl -and $env:RELAY_API_URL -like 'https://*') { $publicUrl = $env:RELAY_API_URL }
$workerBase = [uri]$publicUrl
if (!$workerBase.IsAbsoluteUri -or $workerBase.Scheme -ne 'https' -or $workerBase.UserInfo -or
    $workerBase.Query -or $workerBase.Fragment) { throw '請指定 VM1 可達的 HTTPS 基底網址 RELAY_VM1_API_URL' }
if (!$env:RELAY_API_URL) { $env:RELAY_API_URL = $publicUrl }
$base = [uri]$env:RELAY_API_URL
if (!$base.IsAbsoluteUri -or !($base.Scheme -eq 'https' -or ($base.Scheme -eq 'http' -and $base.IsLoopback)) -or
    $base.UserInfo -or $base.Query -or $base.Fragment) { throw '請核對 Host 測試 API 網址' }
$api = $base.AbsoluteUri.TrimEnd('/') + '/api/v1'
$sharedPath = '\\chenserver\lfs\Codex_Env_Win\Cyh.AgentRelay'
$vmHostId = 'WIN11-VM1'
$threadId = '01a25b49-54d5-7ba3-b542-f2f951808ac1'
function Register-RelayResource($path, $headers, $body) {
    Invoke-RestMethod "$api/$path" -Method Put -Headers $headers -MaximumRedirection 0 `
        -ContentType 'application/json; charset=utf-8' -Body ($body | ConvertTo-Json -Depth 4 -Compress)
}
foreach ($role in 'source','recipient') {
    $identity = $session.$role
    $headers = @{ Authorization = "Bearer $($identity.deviceToken)" }
    $device = Register-RelayResource 'devices/me' $headers @{
        version = 1; instanceId = $identity.instanceId; displayName = "Worker acceptance $role"
    }
    if ($device.id -ne $identity.deviceId) { throw "裝置綁定錯誤：$role" }
    $projectPath = "projects/$($session.projectId)"
    if ($role -eq 'source') {
        $null = Register-RelayResource $projectPath $headers @{ name = 'Host to VM1 worker acceptance' }
    }
    $checkout = Register-RelayResource "$projectPath/checkouts/$($identity.checkoutId)" $headers @{
        version = 1; physicalId = $session.physicalId; path = $sharedPath
    }
    $body = @{
        checkoutId = $checkout.id; taskToken = $identity.taskToken
        title = "Worker acceptance $role"; goal = 'Verify one acknowledgement-only turn'
    }
    if ($role -eq 'recipient') { $body.codexHostId = $vmHostId; $body.codexThreadId = $threadId }
    $path = "tasks/$($identity.taskId)"
    $created = Register-RelayResource $path $headers $body
    $headers['X-Relay-Task-Token'] = $identity.taskToken
    $saved = Invoke-RestMethod "$api/$path" -Headers $headers -MaximumRedirection 0
    if ($created.id -ne $identity.taskId -or $saved.id -ne $created.id -or
        $saved.projectId -ne $session.projectId -or $saved.deviceId -ne $identity.deviceId -or
        $saved.checkoutId -ne $identity.checkoutId) { throw "任務登記核對失敗：$role" }
    if ($role -eq 'recipient' -and ($saved.codexHostId -ne $vmHostId -or $saved.codexThreadId -ne $threadId)) {
        throw '收件任務的 Codex 綁定不符'
    }
    $saved | Select-Object id, projectId, deviceId, checkoutId, codexHostId, codexThreadId
}
$env:RELAY_DEVICE_TOKEN = $session.source.deviceToken
$env:RELAY_TASK_TOKEN = $session.source.taskToken
$env:RELAY_TASK_ID = $session.source.taskId
$env:RELAY_RECIPIENT_TASK_ID = $session.recipient.taskId
$env:RELAY_TEST_DISPATCH_ID = $session.dispatchId
$vm1Settings = @{
    RELAY_API_URL = $publicUrl
    RELAY_DEVICE_TOKEN = $session.recipient.deviceToken; RELAY_TASK_TOKEN = $session.recipient.taskToken
    RELAY_TASK_ID = $session.recipient.taskId; RELAY_CODEX_HOST_ID = $vmHostId; RELAY_CODEX_THREAD_ID = $threadId
}
```

透過雙方已授權的機密交付管道，將 `$vm1Settings` 這六個鍵值載入 VM1 Worker 的工作階段。公開回報可列出兩個 task ID 與 project ID。HTTP 401 表示應檢查**實際接收請求的 API 實例**是否載入本輪相符的裝置設定；409 時請核對原登記資料。中途失敗或開新視窗時，重跑 1.1 載入同一份 session，再重送 1.2 的相同 PUT。驗收結束、已留存結果後，可在測試 API 移除本輪兩個裝置鍵並重啟，依環境程序清理本輪的本機機密。

### 1.3 用 Host 來源任務繼續驗收

已完成 1.2 的 Host 可直接執行下段。若已有一組可用的測試任務，也可跳過 1.1、1.2，在 Host 工作階段載入來源裝置 token、來源 task ID 與 token、收件 task ID 及 API 網址後，從這裡開始。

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

1. Host 與桌面操作端保留指定測試對話給本輪 Worker，只有 Worker 會在驗收時送出確認碼提示。VM1 在桌面唯讀核對原 thread，狀態可為 `idle` 或 `notLoaded`。遇到執行中、待核准或未知狀態即暫停。
2. 使用 Worker 帳號及其實際 stdio 連線程式，在同一子實例執行 `initialize → thread/resume → thread/read`。resume 與 read 都須回傳指定 ID 與 `idle`。預檢全程不啟動回合。桌面可以維持載入。若 resume 回報 `-32600 … already has an active writer`，記錄錯誤並停止，Host 暫緩入列。
3. VM1 再次核對桌面無活動，以收件任務憑證讀取 `GET /api/v1/tasks/{收件任務 ID}`，比對 project、Codex host 與 thread。查該任務的 `/codex/dispatches?state=queued&limit=1` 及本機復原紀錄。若有前次未完成派送，先用原 dispatch ID 對帳。
4. 上述預檢、空佇列、無待復原紀錄與專用單筆執行方式都驗證通過後，VM1 才回覆「就緒」、收件任務 ID、project ID 與 Codex host ID。Host 收到就緒再執行第 3 節。測試回合的 Relay 活動由 Worker 回報，請保持該回合的 Relay hooks 停用。

在 VM1 以 Worker 帳號載入六項收件設定，於獨立 Worker checkout 根目錄使用本輪預留 ID。預檢使用實際 Worker 的 stdio 子程序，只核對綁定、佇列、復原紀錄及對話狀態，正常退出後釋放寫入權。

```powershell
$env:RELAY_CODEX_TRANSPORT = 'stdio'
dotnet run --project Cyh.AgentRelay.Worker -c Release --no-build -- --check-stdio $env:RELAY_TEST_DISPATCH_ID
if ($LASTEXITCODE -ne 0) { throw 'VM1 預檢未通過' }
```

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

VM1 收到 Host 讀回的 `queued` 及 dispatch ID 後，核對該 ID 與預留值相符、桌面仍無活動。在同一工作目錄載入相同收件設定及 stdio 傳輸後執行：

```powershell
dotnet run --project Cyh.AgentRelay.Worker -c Release --no-build -- --once --stdio-ack $env:RELAY_TEST_DISPATCH_ID
```

Worker 只讀取指定 ID，核對收件綁定、queued 狀態及固定確認碼提示。在同一 stdio 子程序核對 resume/read 均為原 ID、idle，認領後再讀一次原對話且仍為 idle 才會送出。若另有待復原的 ID，先依其紀錄對帳。若結果不明，保留原 ID 及復原紀錄，先查收件狀態與同回合 marker。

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
