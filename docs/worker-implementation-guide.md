# WIN11-VM1 Worker 實作指南

接手時先讀[交接紀錄](handoff.md)及 [Worker 規格](worker-spec.md)，再依本文件順序完成實作與驗收。基準版本為 `0db6e50`，已包含第二階段 API、`002` 遷移及 Python 單次派送原型。把新 Worker 放到 `Cyh.AgentRelay.slnx`，專案名稱為 `Cyh.AgentRelay.Worker`。

## 1. 核對 checkout 與 Codex

VM1 可從共享路徑 `\\chenserver\lfs\Codex_Env_Win\Cyh.AgentRelay\docs` 讀取這兩份文件。在 VM1 實際開啟的方案根目錄執行下列命令。若本機和 Host 都指向同一份 UNC 工作目錄，先用獨立 checkout 或 worktree 處理本次實作。接手版本尚未包含文件時，先到上述共享路徑讀取最新版本。

```powershell
git rev-parse --show-toplevel
git status --short --branch --untracked-files=all
git log -1 --oneline
dotnet --list-sdks
Get-Command codex
codex --version
```

由 VM1 操作端提供測試 Relay URL、指定任務與憑證來源。先確認 WIN11-VM1 的 Codex 登入與資料目錄，再對「Test host message reception」執行只讀的 App Server `thread/read`，核對回傳的 thread ID 及狀態。輸出只需 ID 與狀態。若無法看到，記錄執行使用者、資料目錄和錯誤類型，並以模擬 App Server 繼續開發可獨立驗證的 Worker 功能。完整 VM1 實機派送等到目標可以辨識後再測。

## 2. 實作順序

1. **Queue API。** 在 [RelayEndpoints.Codex.cs](../Cyh.AgentRelay.Api/Relay/RelayEndpoints.Codex.cs) 擴充既有 dispatch list 的 queued 查詢。保留目前的認證 filter 及無參數查詢。使用資料庫內排序與限制，避免先取最近紀錄才在客戶端過濾。沿用 [002 遷移](../database/002_codex_activity_and_dispatch.sql)已存在的收件者索引與同 thread 唯一認領索引。
2. **Worker 專案。** 使用 `net10.0` Worker／`BackgroundService`。加入設定驗證、Task-scoped HTTP 客戶端、一次一筆的可取消輪詢，以及 VM 本機的復原紀錄。優先提供可在前景執行的單次模式，方便定位問題。前景模式跑通後再加常駐輪詢。
3. **Codex 連接與復原。** 參照 [codex-relay.py](../scripts/codex-relay.py) 的 JSONL 協定與身份核對，將 `initialize`、`thread/read`、`thread/resume`、`turn/start`、終止通知與逾時接入 Worker。驗證實際安裝版本的欄位。處理先於 `turn/start` 回覆到達的終止事件，並只採用符合 thread 和 turn ID 的事件。依規格在送出前寫入本機紀錄；啟動先對帳，再讀新工作。
4. **建置及測試。** 以 [verify-stage2.py](../scripts/verify-stage2.py) 及其中的模擬 App Server 作基準，驗證新 Worker 的隊列查詢、身分隔離、停止與重啟、重送及忙碌行為。先用模擬測試覆蓋外部送出後失聯，再進行一次實機測試。記錄遇到的實際結果與精確重現方式。

建置驗證使用 `dotnet build Cyh.AgentRelay.slnx -c Release --nologo`。如果使用新的 API 端點驗證 Worker，先讓測試 API 執行對應程式版本。Host 的 `127.0.0.1` API 對 VM1 不可直接使用，使用已設定且由 VM1 可到達的 HTTPS 測試 URL。

### 前景執行方式

Worker 的 `appsettings.json` 預設將 `Relay:BypassCertificateValidation` 設為 `false`。若測試 API 使用開發憑證，在 Worker 內容根目錄的 `appsettings.local.json` 設定下列內容後重新啟動。以 `dotnet run --project Cyh.AgentRelay.Worker` 執行時，本機檔放在該專案目錄。直接啟動 DLL 時，使用程序工作目錄。本機檔排除於 Git、建置與發佈輸出。設為 `true` 時，Worker 會接受所設定 Relay HTTPS 位址提供的憑證，包括名稱、期限或信任鏈驗證失敗的憑證。

```json
{
  "Relay": {
    "BypassCertificateValidation": true
  }
}
```

先建置 Release，並由目前 VM 使用者的環境提供 [Stage 2 設定](stage-two.md#活動回報) 中的六個 `RELAY_` 變數。Worker 會讀回 Relay 任務綁定，再核對本機對話。預設使用 `codex app-server proxy` 連到已載入目標對話的本機 App Server。若需指定其已知控制 socket，設定 `RELAY_CODEX_SOCKET` 為本機絕對路徑。獨立 JSONL 程序可設 `RELAY_CODEX_TRANSPORT=stdio`。一般輪詢使用 stdio 時，若首次讀取綁定的對話得到 `notLoaded`，Worker 會在同一個子程序續接並重讀；兩次均核對原 ID 與 `idle` 後才認領新派送。忙碌、續接遭拒或 proxy 回報未載入時，派送留待下次輪詢。使用 proxy 時，請確認目標 App Server 的 hooks 設定讓 Worker 負責這次派送的活動紀錄。

```powershell
dotnet run --project Cyh.AgentRelay.Worker -c Release --no-build -- --once
```

省略 `--once` 會持續輪詢，Ctrl+C 可停止。單次模式在佇列為空或等待閒置時也會正常結束；請以 Relay 的派送狀態確認有無送出。可用 `RELAY_CODEX_EXECUTABLE` 指定 Codex 執行檔。`RELAY_POLL_SECONDS`、`RELAY_HTTP_TIMEOUT_SECONDS`、`RELAY_APP_TIMEOUT_SECONDS`、`RELAY_TURN_TIMEOUT_SECONDS` 預設分別為 10、15、30、300 秒。

復原紀錄預設在 VM 使用者的 `%LOCALAPPDATA%/Cyh.AgentRelay/Worker/<taskId>/dispatch.json`，可用 `RELAY_STATE_DIR` 指定同一使用者的本機專屬目錄。重啟時沿用相同設定和目錄。伺服器有認領、但缺少本機紀錄時，前景輸出會列出待人工核對的 dispatch ID；操作人員可查閱該對話的派送標記。收件任務可透過 `GET /dispatches?state=queued&limit=20` 查最早的工作，改用 `claimed` 或 `accepted` 可查仍在處理的紀錄。三種查詢均支援 1 至 100 筆。

### 模擬驗收入口

在套用 001、002 遷移的隔離測試資料庫，用尚未登記的三組 fixture 裝置身分啟動本版 loopback API。依 [Stage 2 設定](stage-two.md#部署與驗證) 為腳本提供三組測試 token，然後在已建置 Release 的 checkout 執行：

```powershell
python3.12 scripts/verify-worker.py http://127.0.0.1:5199
```

腳本會建立測試任務、超過 100 筆派送和暫存目錄，以模擬 App Server 取代真實 Codex，並透過本機 HTTP 代理重現認領及結果已寫入、但 Worker 未取得成功回應的情況。與 `verify-stage2.py` 分別使用全新 fixture 裝置身分或資料庫。

## 3. 執行首輪實機測試

1. 使用連到 `codex_dev` 的測試 API，登記或選取已允許測試的來源和接收任務。接收任務的 Codex ID 必須對應 VM1 的指定既有對話。使用獨立測試身分，以免和現有 fixture 衝突。若需直接操作 .local profile 指向的資料庫，先確認角色只可操作該目標資料庫。
2. Worker 停止時從 Host 建立一筆派送，內容請對話只回覆唯一確認碼且不執行命令、不更改檔案。記下 dispatch ID，先確認 API 讀回 `queued`。
3. 在 VM1 啟動 Worker 前景模式，核對實際 Codex 回覆、turn ID、`accepted` 及 `completed`。同時確認兩筆活動事件使用同一個 turn ID。留存可追蹤的 ID 及狀態即可。
4. 使用另一筆測試派送驗證中斷。如果無法在實機安全地命中中斷時機，用模擬 App Server 重現並留下測試結果，保留實機驗證的界線。確認同一個 dispatch 的提示只出現一次，或在證據不充分時進入需人工核對的狀態。

Session 以該 Windows 使用者手動執行通過後，可再規劃在登入時以 Task Scheduler 啟動。VM 離線或未登入時由伺服器保留待處理派送。服務安裝、長期憑證布置與正式環境上線由接手者依當次授權安排。

## 4. 交付

更新 [交接紀錄](handoff.md)，填入可取得的 Git ref 或 patch、實際建置與測試結果、使用的非敏感版本、最後已驗證的階段，以及一個具體下一步。若 Host 與 VM 使用分開的 checkout，確認交付版本已放在接收方可讀的位置。

可直接交給 WIN11-VM1 Codex 的指示：

> 依 `docs/worker-spec.md` 與 `docs/worker-implementation-guide.md` 實作 `Cyh.AgentRelay.Worker`。先驗證 VM1 的本機 Codex 能唯讀找到指定既有對話，再做前景模式、隊列認領、結果及活動回報、重啟對帳。以 `codex_dev` 和獨立測試憑證驗證，完成後更新 `docs/handoff.md`。
