# 開發交接紀錄

## 2026-12-09 初始基準

- **目的。** 接手者應能在沒有先前聊天紀錄的情況下，從此方案實作第一個可驗收流程。需求與案例見[產品規格](requirements.md)。
- **現有內容。** `Cyh.AgentRelay.slnx` 包含 `Cyh.AgentRelay.Api/Cyh.AgentRelay.Api.csproj`，使用 .NET 10 Web SDK 與 Minimal API 範本，現有 GET 路由為 `/weatherforecast`。目前尚待實作認證、資料庫、Relay 端點、Codex 整合、NGINX 部署與復原演練。
- **已驗證。** 在 Host 的 `Z:\Codex_Env_Win\Cyh.AgentRelay`，SDK 11.0.101 執行 `dotnet build Cyh.AgentRelay.slnx --nologo --verbosity quiet` 成功，0 警告、0 錯誤。沒有端到端派送測試。前次 VoiceFoundry 查核只驗證 Host 能讀到一筆 VM1 既有對話；送出新指示、啟動執行及自動回報仍待驗證。
- **下一步。** 建議先完成「Host 指定一則待驗證線索 → VM1 的既有任務讀取並回覆 → VM2 被拒絕」的 API 與 PostgreSQL 整合測試。以兩個測試任務、三組裝置身分和獨立工作目錄驗收，再接桌面派送。資料庫配置、正式服務 URL 與憑證交付方式尚待部署時決定。
- **接手位置。** 從此儲存庫的 Git ref 取得對應版本。掛載共享資料夾的不同路徑仍可能操作同一份 checkout。用 `git rev-parse HEAD` 確認接手版本；如採獨立 clone，須有接收端可取得的儲存庫或 bundle。

## 2026-12-09 PostgreSQL 連線設定

三個 appsettings 檔案採用 Npgsql 格式的 `ConnectionStrings:AgentRelay`，內含範例值。基本與 Development 範例可從 Git 取得；小寫 `appsettings.local.json` 由各工作目錄自行管理，排除於 Git、建置及發佈輸出。若工作目錄位於 SMB，共享目錄的讀取權限仍適用。

API 啟動時會從內容根目錄選擇性載入 `appsettings.local.json`。就應用程式設定而言，環境變數優先於命令列，其次為 local 檔，再來是框架預設來源。可用 `ConnectionStrings__AgentRelay` 覆寫連線設定；部署若需要 local 檔，請在內容根目錄另行提供。

驗證（2026-12-09）：Release 建置成功。在獨立目錄以不同回環連接埠實際啟動 API，依序驗證缺少 local 檔、local 覆寫 Development、命令列覆寫 local、環境變數覆寫全部四種情境；各自在預期位址取得 `GET /weatherforecast` HTTP 200。測試只驗證設定載入與服務啟動，未連線 PostgreSQL。

## 2026-12-09 第一階段實作

- **交付。** [第一階段操作](stage-one.md)記錄 PostgreSQL 初始遷移、部署與日常帳號分工、裝置及任務驗證方式與 HTTP 契約。API 支援登記、版本化的任務更新、定向筆記和收件人回覆。
- **驗證。** `dotnet build Cyh.AgentRelay.slnx -c Release --nologo` 通過。啟動隔離的 PostgreSQL 17.12，使用專用低權限帳號及三組裝置 token 執行 `scripts/verify-stage1.py`。Host、VM1、VM2 驗收案例通過，包含同一台 VM 上的非收件任務、同一操作的並行重送與狀態衝突。未讀取或使用 `appsettings.local.json` 的連線，也未對該資料庫執行遷移。
- **下一步。** 部署人員可依操作說明在目標資料庫套用初始遷移。完成部署後，以實際 Host 與 VM 的 checkout 和裝置 token 重跑一個定向分享流程，再接 Codex 派送與即時回報。

## 2026-12-09 codex_dev 驗證

- **權限。** 用唯讀查詢確認 `AgentRelayDev` 登入 `codex_dev`，且登入角色及其可使用的角色在其他資料庫均無 `CONNECT`、`CREATE` 或所有權，也無高權限叢集角色。查核在 `codex_dev` 完成。
- **結果。** `database/001_initial.sql` 已套用到 `codex_dev`。Release 建置通過，0 警告、0 錯誤。`scripts/verify-stage1.py` 透過臨時 loopback API 通過登記、路徑別名、任務隔離、定向筆記、回覆、重送及狀態轉換驗證。
- **接手。** 測試資料保留在 `codex_dev`，含 `host`、`vm1`、`vm2` 固定裝置識別。下次執行整套驗證時，使用一個新建且套用遷移的測試資料庫，以免固定識別與既有資料衝突。

## 2026-12-09 第二階段活動回報與派送

- **交付。** [第二階段操作](stage-two.md)記錄 Codex hook 設定、活動與派送端點、`002_codex_activity_and_dispatch.sql` 遷移，以及接收機器的單次派送指令。
- **驗證。** 再次驗證 dev 帳號僅能連接 `codex_dev` 後套用 002。Release 建置為 0 警告、0 錯誤。透過 loopback API、`codex_dev` 與模擬 Codex App Server 完成活動欄位、任務隔離、既有 thread 派送、並行認領及忙碌拒絕測試。資料庫保留使用獨立裝置 ID 的測試資料。
- **實機驗證。** 在 `codex_dev` 建立派送 `47a67573-f7e9-4120-87ab-0a4a1067f78a`。Host 透過 Codex Remote Control 將測試訊息送到 WIN11-VM1 的既有對話「Test host message reception」，核對回覆碼 `AGENTRELAY-VM1-E7F09A2E`。來源與收件任務皆讀回 `completed`，並確認 `prompt_submitted`、`turn_stopped` 對應同一回合。該回合未執行命令或變更檔案。
- **接手。** 本次實機由 Host 根據觀測到的回合回報活動。下一個驗收是讓 VM1 本機的 App Server worker 接手一筆唯讀測試派送，並由 VM1 的 Codex hooks 自動回報同一回合的活動。

## 2026-12-09 VM1 Worker 實作交接

- **交付。** [Worker 規格](worker-spec.md)與[實作指南](worker-implementation-guide.md)已寫入共享儲存庫。方案基準為 `0db6e50`。這次交付包含規格、實作順序和驗收案例，Worker 程式由 VM1 接手實作。
- **目前證據。** 已在 `codex_dev` 透過 Host Remote Control 驗證既有 VM1 對話可接收派送。VM1 本機 App Server 能否以相同 Windows 使用者讀取該對話，以及從 VM1 可到達的測試 API URL，仍待接手時核對。
- **下一步。** 由 WIN11-VM1 Codex 先依[實作指南第一節](worker-implementation-guide.md#1-核對-checkout-與-codex)唯讀驗證本機 `thread/read`，記錄找到的 thread 與狀態，再實作前景 Worker。

## 2026-12-09 VM1 前景 Worker

- **交付位置。** 共享儲存庫的 Git ref `refs/heads/codex/vm1-worker`，從 `f36c6ca` 分出。實作與操作方法見 [Worker 指南](worker-implementation-guide.md#前景執行方式)。Host 可從同一共享儲存庫讀取此 ref。原始 `main` checkout 有既存未追蹤檔，本次實作使用 VM1 獨立 worktree。
- **實作。** 收件佇列依建立時間與 ID 排序。前景 Worker 支援單次或持續輪詢、任務與 thread 綁定核對、冪等回報、送出前寫入本機意圖，以及重啟後依標記和 turn ID 對帳。模擬驗收入口為 `scripts/verify-worker.py`。
- **已核對。** MyCodexVM1 的 `mycodexvm1\administrator` 使用預設 `%USERPROFILE%/.codex`，Codex CLI `0.174.0-alpha.17` 已登入。獨立 stdio App Server 唯讀查到「Test host message reception」的唯一相符對話，`thread/read` 回傳 `01a25b49-54d5-7ba3-b542-f2f951808ac1`、`notLoaded`。預設 proxy 在 initialize 取得回應前關閉，桌面擁有者端的即時狀態仍待確認。SDK 11.0.100 的 `dotnet build Cyh.AgentRelay.slnx -c Release --nologo` 通過，0 警告、0 錯誤。
- **驗收狀態。** 使用者要求等環境準備好再測。這次未啟動測試資料庫、執行模擬驗收或向實機對話送出 turn。VM1 可到達的測試 API、任務憑證來源與可觀察該對話 idle 的本機 App Server 連線仍待操作端準備。
- **下一步。** 收到使用者的就緒通知後，先依[模擬驗收入口](worker-implementation-guide.md#模擬驗收入口)跑一次 `scripts/verify-worker.py`；成功條件為腳本列出 PASS 且結束碼為 0。

## 2026-12-10 API 反向代理路徑前綴

- **交付。** `PathBase` 可由環境變數或本機設定覆寫。API 在路由前處理前綴。[第一階段操作](stage-one.md#nginx-路徑前綴)提供保留前綴的同機 NGINX 範例及 Worker URL。
- **驗證。** Release 建置成功。回環測試覆蓋根路徑、設定前綴、環境變數優先、受信任 loopback 代理的 HTTPS 標頭，以及保留前綴與查詢字串的重新導向。
- **接手。** 部署時將 NGINX 的 `location` 與 API 的 `PathBase` 設成相同前綴，再從對外 HTTPS 位址驗證路由。本次在開發主機執行回環測試。

## 2026-12-10 Host → VM1 Worker 單筆派送驗收

- **本輪修訂的驗收條件。** 對既有測試 thread，先確認桌面沒有執行中的 turn（`idle` 或已卸載），由 VM1 Worker 的 stdio 實例直接 `thread/resume → thread/read`；兩次回傳均須對應原 thread ID 且讀回 `idle`。此步不啟動 turn，桌面可保持載入。派送另行確認測試期間只有 Worker 會送訊息、收件綁定相符、無待處理或待復原派送，並由實際執行送出的 Worker 再核對 thread 與狀態。通過後沿用原 ID 驗收一筆，核對兩端終態、唯一回覆及同回合活動。
- **首次執行。** Host 在共享 checkout 的 `main`（`cd63f87`）執行 `git show refs/heads/codex/vm1-worker:docs/host-worker-test-guide.md` 成功。當時指南分支為 `4ab826e`。開始時 Git 列出既有未追蹤檔 `dev_env.txt`。
- **最後成功步驟與錯誤。** 已核對 checkout 與指南版本。執行指南的 Host 環境檢查時，第一個錯誤為 `缺少 RELAY_API_URL`。另核對程序、使用者與系統三個環境變數範圍，`RELAY_API_URL`、`RELAY_DEVICE_TOKEN`、`RELAY_TASK_ID`、`RELAY_TASK_TOKEN`、`RELAY_RECIPIENT_TASK_ID` 均未設定。
- **派送證據。** 本次未發出 API 請求，部署 commit、來源與收件任務及 VM1 就緒狀態均待確認。指南指定的 thread 為 `01a25b49-54d5-7ba3-b542-f2f951808ac1`。本次未建立派送，無 dispatch、turn 或 event ID 可對帳，亦無兩端狀態或確認碼比對結果。
- **依新版指南續測（`750e33f`）。** Host（SLEEPERHOMEPC）從第 1.1 節建立本輪來源與收件身分，已從 Host 帳號的 `%LOCALAPPDATA%/Cyh.AgentRelay/HostAcceptance/session.dpapi` 解密讀回，確認四個 token 各自獨立。預留 project ID 為 `6d1e7da3-dc52-4556-b6a4-603112dc86c2`、Host task ID 為 `dd9bf25c-6b0a-4b37-80f6-d4db55e97c94`、VM1 task ID 為 `6a283609-9819-4b90-b9c9-06467b7f615a`。兩端任務均待 API 登記。
- **本輪停止點。** `dev_env.txt` 指向 `https://192.168.50.3/agent-relay-dev`。該 IP 不屬於 Host 的本機介面；Host 的 Windows 服務與程序查核未找到 Relay API 或 NGINX。實際測試 API 的設定與重啟入口、部署 commit 及資料庫綁定仍待確認。Host 對指定 HTTPS 入口做不帶 token 的查詢，在沙箱內外均得到 `curl (60) SEC_E_UNTRUSTED_ROOT (0x80090325)`，沒有 HTTP 回應。本輪尚未將裝置鍵載入部署、執行登記 PUT 或交付 VM1 設定；尚無就緒回覆、派送或回合證據。
- **略過 TLS 憑證驗證後續測。** 依使用者指示，Host 重載本輪 DPAPI session，僅對上述開發入口的兩次請求略過 TLS 憑證驗證。來源與收件裝置分別用自己的 bearer token 呼叫 `GET /api/v1/devices/me`，兩次均取得 HTTP 401。最後成功步驟是收到開發入口的 HTTP 回應；目前卡在裝置認證。兩端任務仍待登記，尚未交付 VM1 設定或建立派送。
- **兩端登記完成。** 在 `agent_relay_dev` 確認設定指向 `codex_dev` 及 `/agent-relay-dev`，加入本輪兩個裝置鍵並重啟。兩端裝置、checkout、任務的 PUT 與各自任務的 GET 均為 HTTP 200；Host 核對同專案清單包含兩個任務，VM1 收件任務綁定 `WIN11-VM1` 及上述 thread。
- **部署與版本驗證。** 原部署 DLL 標示 `9eb9fee`，對 `state=queued&limit=0` 回傳 HTTP 200。從共享分支 `refs/heads/codex/vm1-worker` 的獨立 clone 發佈 Release API `750e33f`，備份原 DLL 與 PDB 後更新測試容器。重啟後來源任務讀回 HTTP 200，同一個無效 limit 探測回傳預期的 HTTP 400。原檔留在 SLEEPERHOMEPC 的 `%TEMP%/Cyh.AgentRelay.Acceptance.e4eb0aba0a9b4d8b9d87cc22acc92fac/deployed-before-750e33f/`。
- **收件設定交付。** Host 經 VM1 操作對話核對該機器提供的 CMS 公開憑證檔 SHA-256，以此憑證加密六項收件設定，並將密文位置與 SHA-256 交給 VM1。VM1 回報私鑰在 Worker 帳號下且不可匯出。
- **VM1 最後成功步驟。** VM1 比對密文雜湊、解密並在檢查程序載入六項設定。收件端 GET 任務回傳 HTTP 200，task、project、host 與 thread 全數相符。`queued`、`claimed`、`accepted` 查詢均為 HTTP 200 與空陣列，本輪沒有本機復原紀錄。VM1 原始驗收紀錄已在共享分支 `refs/heads/codex/vm1-worker` 的 `36e2a7a:docs/handoff.md` 核對。
- **VM1 的 10050 診斷。** 共享分支 `codex/vm1-worker` 的 `f0f3277:docs/handoff.md` 記錄實測：桌面 App Server 使用 stdio，CLI proxy 預設的控制 socket 及父目錄均不存在，連線在 JSON-RPC 之前失敗。同帳號、同 Windows 工作階段可重現 10050；在有效的暫存端點上 AF_UNIX 可正常連線。對隔離的 Codex Unix listener 經 proxy 完成 WebSocket 握手（HTTP 101），而現行 Worker 對 proxy 使用 JSONL。
- **開啟對話與 Worker 實測。** VM1 開啟既有對話「Test host message reception」並停留，沒有送訊息。桌面在 Worker 診斷前後唯讀查詢同一個 thread，兩次皆為 `idle`。使用 Worker 本身的連線程式碼測試時，預設 proxy 在 `initialize` 收到 `EndOfStreamException`，CLI 連預設 socket 回報 Windows `10050`。獨立 stdio 可完成握手，但同一 thread 在該實例為 `notLoaded`。明細見共享分支 `codex/vm1-worker` 的 `89ed2a1:docs/handoff.md`。
- **方案 1：先釋放，再由 Worker 接手。** VM1 於台北時間 11:33:15 切離「Test host message reception」，原桌面實例於 11:33:19、11:34:35、11:38:02 和 11:38:37 均回報原 thread 為 `idle`。VM1 只看到一個 ChatGPT 頂層視窗，內部分頁及分割檢視尚待確認。CLI 的 `thread/unsubscribe` 只作用於呼叫者自己的訂閱。VM1 的紀錄已提交至共享分支 `codex/vm1-worker` 的 `0b724a3` 及 `605b1c6`。
- **單筆派送狀態。** Host 讀回來源任務為 HTTP 200，查詢預留 dispatch ID `489bbf72-575d-480e-9a24-03152b29c547` 為 HTTP 404。本輪未入列，VM1 未執行 `thread/resume` 或啟動回合。
- **依修訂條件驗收：續接未通過。** VM1 已先修正 Host 指南第 2 節與 Worker 規格，提交於共享分支 `codex/vm1-worker` 的 `1da9ae9`。預檢前後桌面均為 `idle`。Worker 實際連線程式完成 stdio `initialize`，隨後收到 `Codex rejected thread/resume`。同版 CLI 的獨立 stdio 子程序重試，取得 JSON-RPC `-32600 thread 01a25b49-54d5-7ba3-b542-f2f951808ac1 already has an active writer`。回應未指明持有寫入權的程序。兩次均未進入續接後的 `thread/read`，沒有送出訊息或建立 turn。Host 再查預留 dispatch ID 仍為 HTTP 404。
- **下一步。** 若沿用原 thread，須先讓現有寫入者正常釋放寫入權，再重跑同一個 stdio 預檢；以 `resume` 成功及 `read` 讀回原 ID、`idle` 為準。若改用 Worker 專用新 thread，須另行確認驗收範圍與收件綁定。本輪停在原對話續接，未建立派送或新增單筆接手模式。

## 2026-12-10 VM1 Worker 模擬驗收與 Host 準備

- **交付。** 共享儲存庫 `refs/heads/codex/vm1-worker` 的 `90891b6` 整合 Worker、收件佇列與 main 的反向代理前綴。Host 的測試 API 可從此版本建置。VM1 使用獨立 worktree。
- **已驗證。** Release 建置 0 警告、0 錯誤。在 VM1 新建 PostgreSQL 16.2，套用 001、002 遷移，使用獨立 API 角色、臨時裝置憑證及帶 `/agentrelay` 前綴的 loopback API。執行 `scripts/verify-worker.py` 通過（退出碼 0），涵蓋舊佇列、任務隔離、忙碌對話、認領及終止回報重送、提早收到終止事件、送出後依標記復原、歧義及遺失認領紀錄。測試 PostgreSQL 與 API 已停止。
- **實機狀態。** VM1 再次唯讀查到指定 thread，獨立 App Server 回傳 `notLoaded`。預設 `codex app-server proxy` 連本機控制 socket 回報 Windows 錯誤 10050。實機尚未送出派送。VM1 的現行工作程序未收到 Relay 環境變數。
- **下一步。** 取得 Host 測試 API 的 HTTPS 基底 URL、VM1 綁定及憑證在 VM1 的載入位置後，先從 VM1 用任務身分讀取測試任務與其 `dispatches?state=queued&limit=1`。驗證成功後，核對擁有目標 thread 的本機 App Server 回報 idle，再進行一筆指定確認碼的派送。

## 2026-12-10 VM1 Worker 開發憑證設定

- **交付。** 共享分支 `refs/heads/codex/vm1-worker`。Worker 的 `Relay:BypassCertificateValidation` 預設為 `false`；VM1 的 Worker 專案目錄已有忽略於 Git 的 `appsettings.local.json`，此值為 `true`。其他機器可依[前景執行方式](worker-implementation-guide.md#前景執行方式)建立自己的本機設定。
- **驗證。** Release 建置成功，0 警告、0 錯誤。自簽 HTTPS 測試中，預設設定拒絕憑證，本機覆寫後可送達 HTTP 請求；環境變數覆寫回 false 後再次拒絕。建置及發佈產物均僅包含預設設定。VM1 以前景 Worker 與隨機未登記的 token 連線至 Host 開發入口，取得 HTTP 401。
- **下一步。** 在 VM1 載入已登記的測試任務綁定與裝置、任務 token，核對任務詳情與收件佇列。

## 2026-12-10 Host 實機驗收指南

- **交付。** 共享儲存庫分支 `refs/heads/codex/vm1-worker` 包含[Host 操作指南](host-worker-test-guide.md)。在共享 checkout 的其他分支可用 `git show refs/heads/codex/vm1-worker:docs/host-worker-test-guide.md` 直接讀取。
- **已驗證。** 六段 PowerShell 均通過語法檢查。在模擬 HTTP 回應下核對了 Host 的版本檢查、舊 API 拒絕、單筆 PUT 及終止狀態輪詢。撰寫指南期間未在實機建立派送。
- **下一步。** 由 Host 依指南第 1 節使用來源任務身分核對部署版本與同專案的收件任務，再依序執行至第 4 節並回填驗收結果。

## 2026-12-10 Host 驗收環境缺項追蹤

- **Host 回報。** 共享 main checkout 的交接紀錄顯示，Host 在指南第 1 節核對版本後遇到五個未設定的變數。該次尚未發出 API 請求或建立派送。
- **修正與驗證。** 共享分支 `refs/heads/codex/vm1-worker` 的[Host 指南](host-worker-test-guide.md)會從共享根目錄的 `dev_env.txt` 補上缺少的基底網址。以該檔執行指南的環境檢查，確認網址可載入、已有網址優先，且會一次列出其餘四個缺項。此驗證只涵蓋準備設定。
- **下一步。** 操作人員提供 Host 測試身分設定的載入位置及 VM1 的 Relay 收件任務 ID。Host 在同一工作階段載入裝置 token、來源任務 ID、來源任務 token 和收件任務 ID 後，接續第 1 節的已認證查詢。

## 2026-12-10 Host 自建驗收身分與任務

- **交付。** 共享儲存庫 `refs/heads/codex/vm1-worker` 的[Host 指南](host-worker-test-guide.md)第 1.1 至 1.3 節，涵蓋產生正式格式的測試 token 與 UUID、設定測試 API、以兩個不同裝置身分登記 checkout 與任務、讀回 ID、VM1 憑證交付及既有驗收流程。Host 的本輪機密保存在本機使用者的 DPAPI 檔案。
- **已驗證。** Release 建置 0 警告、0 錯誤。VM1 以隔離 PostgreSQL 16.2、001/002 遷移及 loopback Relay API 執行指南的 PowerShell 程式碼。Windows PowerShell 與 pwsh 分別載入同一本輪紀錄，皆通過任務讀回、Host 佇列參數檢查與指定派送入列。跨裝置讀收件任務取得 404；兩輪後資料庫仍為 2 個裝置、1 個專案、2 個 checkout、2 個任務、1 筆派送。實際 Host 服務設定及 VM1 桌面對話派送待驗收。
- **下一步。** Host 在可管理測試 API 的環境從指南第 1.1 節開始執行，讓該服務載入本輪兩個裝置設定後，接續登記來源與收件任務。

## 2026-12-10 VM1 接收本輪 CMS 設定（6d1e7da3）

- **交付。** Host 可從共享 checkout 讀取 DER 公開憑證 `.local-only/vm1-6d1e7da3.cer`。檔案 SHA-256 為 `F5D9F1928ABFF395363687C28673F38E007A027E3A68EA8A51FE0FD7E7E4A61F`。VM1 使用 Worker 帳號在 CurrentUser/My 建立本輪專用、效期七天的文件加密憑證，核對了不可匯出私鑰的設定，並以隨機測試文字完成 CMS 加密解密。
- **VM1 狀態。** Worker 停止。獨立 stdio 以唯讀查詢找到指定 thread，但回報 `notLoaded`。連擁有者端的預設控制 socket 時得到 Windows 錯誤 10050，尚無 idle 證據。
- **下一步。** Host 比對公開檔 SHA-256 後，用此憑證加密六個收件端設定，將 CMS 密文交回 VM1。

## 2026-12-10 VM1 收件任務驗收第 2 節（6d1e7da3）

- **設定與身分。** VM1 Worker 帳號已核對共享檔 `.local-only/vm1-6d1e7da3-worker.cms` 的 SHA-256 為 `C3F16210D6237E23010B08AF5273F2EA56ECF25DE22D7862C783544D58B4A0B1`，成功解密，六項設定僅載入本次檢查程序。啟動 Worker 的工作階段須重新從同份已驗證密文載入。
- **API 與復原。** 以收件端身分唯讀 GET 取得 HTTP 200；task `6a283609-9819-4b90-b9c9-06467b7f615a`、project `6d1e7da3-dc52-4556-b6a4-603112dc86c2`、Codex host `WIN11-VM1` 與 thread `01a25b49-54d5-7ba3-b542-f2f951808ac1` 均相符。queued、claimed、accepted 分別回傳 HTTP 200 和空陣列。本輪任務目錄中沒有 dispatch.json 或其暫存檔。
- **停止點。** VM1 Worker 程序數為 0。獨立 stdio App Server 唯讀查到指定 thread，狀態為 `notLoaded`；預設桌面控制 socket 連線失敗，Windows 錯誤 10050。未取得擁有該對話的 App Server 回報 idle；本次無派送或新回合。
- **下一步。** VM1 操作端確認擁有目標對話的 App Server 控制 socket 位置及可達性，再對原 thread 執行唯讀查詢；取得 idle 後回報 Host。

## 2026-12-10 VM1 桌面控制 socket 10050 診斷（6d1e7da3）

- **桌面讀取結果。** VM1 透過 Codex 桌面支援的 `read_thread` 工具在本機以 `includeTurns=false`，兩次讀取 thread `01a25b49-54d5-7ba3-b542-f2f951808ac1` 的 metadata，皆回傳 `status.type=notLoaded`。第二次明確指定 local；第一次使用本機預設值。此路徑可觀察桌面狀態，Worker 仍缺乏對該桌面實例可用的連線。尚未就緒，Worker 程序數 0。
- **程序與版本。** VM1 為 Windows 11 build 26300。診斷 shell、ChatGPT 桌面程序及其子 App Server 均由 Administrator 在 Windows Session 1 執行。桌面套件為 `26.1201.5006.0`；CLI 和桌面 App Server 使用同一套件內的 `app/resources/codex.exe`，版本 `0.174.0-alpha.17`。程序參數未指定 `--listen`。桌面日誌的本機啟動紀錄顯示 `transport=stdio`，當時該 App Server 無 TCP 監聽埠。
- **10050 的位置。** 本機預設 `%USERPROFILE%/.codex/app-server-control` 目錄和其中的 `app-server-control.sock` 均不存在。`codex app-server daemon version` 於連線時回報 10050，尚未交換 JSON-RPC。以同帳號、同工作階段在獨立暫存目錄做 Windows AF_UNIX 對照：父目錄不存在時重現 10050、父目錄存在但無 socket 時得到 10061、自建 listener 與 client 連線成功。這些結果可解釋本次錯誤。
- **Worker 傳輸相容性。** 另一個隔離的 CLI App Server 以 `--listen unix://` 啟動，對其指定 socket 執行 `proxy --sock`，完成真正的 WebSocket HTTP 101 握手並核對 accept。這個 proxy 是雙向位元組轉送器。現有 `Cyh.AgentRelay.Worker/AppServer.cs` 對 proxy 直接寫讀 JSONL；即使改指有效的 Unix listener，仍需相應的 WebSocket 傳輸支援。隔離實例沒有載入測試對話，也沒有建立派送。參考[官方傳輸說明](https://learn.chatgpt.com/docs/app-server)及[相同 CLI 版本的 proxy 原始碼](https://github.com/openai/codex/blob/rust-v0.174.0-alpha.17/codex-rs/cli/src/app_server_proxy.rs)。
- **下一步。** VM1 操作端在適合切換檢視的時間，於同一桌面工作階段開啟指定既有對話、保持停在該對話且不送訊息，再由桌面 metadata 唯讀核對是否為 idle。開啟會切換檢視並可能載入對話。確認 idle 後，還須為 Worker 確認可接到同一擁有者實例的受支援傳輸。這次未重啟桌面、變更端點、啟動 Worker 或送出回合。

## 2026-12-10 VM1 開啟指定對話後的雙端讀取（6d1e7da3）

- **桌面證據。** 以桌面導覽工具開啟「Test host message reception」，回傳 `navigated=true`，畫面留在該對話。以 `hostId=local`、`includeTurns=false` 在 Worker 診斷前後讀取同一 thread `01a25b49-54d5-7ba3-b542-f2f951808ac1`，兩次均為 `idle`。
- **Worker 實際連線。** 在暫存 .NET 程序直接編入本分支的 `AppServer.cs` 與 `Settings.cs`，只呼叫 `Initialize` 及 `Thread(resume:false, history:false)`。預設 proxy 在 initialize 回報 `EndOfStreamException`，未進入 thread/read。同行 CLI 探測不存在的預設 socket 仍得到 Windows 10050；桌面子 App Server PID 5728（Session 1）沒有指定 --listen，TCP listener 數 0。獨立 stdio 模式 initialize 成功且讀回相同 thread ID，但狀態為 `notLoaded`。桌面 stdio 屬於桌面用戶端，目前兩條 Worker 路徑均未通過同實例驗收。
- **Relay 複核。** VM1 以已核對雜湊的 CMS 收件身分再次唯讀查詢，任務、專案、Codex host 和 thread 綁定相符。queued、claimed、accepted 皆 HTTP 200 與空陣列；無 dispatch.json 或暫存檔。Worker 程序數 0，未認領、建立派送或送出新回合。
- **下一步。** 在變更桌面部署前，先確認是否有桌面與 Worker 可共同連線的受支援 App Server 端點；以 Worker 端唯讀查詢能在該擁有者實例讀到同一個 idle thread 作為放行條件。Host 暫緩入列。

## 2026-12-10 方案 1：桌面釋放門檻（6d1e7da3）

- **操作與結果。** VM1 桌面切離前，`Test host message reception`（`01a25b49-54d5-7ba3-b542-f2f951808ac1`）為 `idle`。台北時間 11:33:15 導覽至本輪操作對話，桌面回覆 `navigated=true`。在原桌面實例（`hostId=local`）以 `includeTurns=false` 唯讀複查，11:33:19 及 11:34:35 均為 `idle`。切換約 80 秒後，仍未取得 `notLoaded`。
- **判讀。** 官方說明指出最後一個訂閱者離開後，預設閒置 60 秒才會卸載；`thread/unsubscribe` 作用於呼叫端自己的連線。本次沒有確認最後一個訂閱者已離開。目前桌面工具未提供對原桌面連線執行此操作的入口。參見[App Server 文件](https://learn.chatgpt.com/docs/app-server#unsubscribe-from-a-loaded-thread)。
- **停止點。** Worker 程序數為 0，未執行 stdio 接手、thread/resume、認領或派送。本次只更新交接紀錄，桌面及其他任務繼續運作。
- **下一步。** VM1 操作端先確認是否還有其他桌面分頁或視窗開著該對話，若有，僅關閉其檢視，再從桌面複查原 ID。若仍無法單獨釋放，須另行安排整個桌面的維護時段並取得同意；重啟可能中斷其他執行中工作。Host 暫緩入列，直到桌面證實釋放且 Worker 接手驗收成功。

## 2026-12-10 VM1 指定檢視與訂閱複查（6d1e7da3）

- **桌面與視窗。** 台北時間 11:38:02、11:38:37，原桌面 `local` 對指定 thread 的唯讀 metadata 均為 `idle`，距上次切離已逾五分鐘。Windows 可操作視窗清單只列出一個屬於該套件的頂層視窗，標題為 ChatGPT。標題無法識別內部分頁或分割檢視。Windows Computer Use 技能禁止自動操作 ChatGPT 桌面 UI；目前桌面專用工具有導覽與 metadata 讀取，未提供列出分割檢視、關閉指定分頁或替桌面連線取消訂閱的操作。沒有關閉視窗或分頁。
- **協定與日誌。** 已安裝 CLI 產生的 JSON schema 含 `thread/unsubscribe`；它只解除呼叫者自己的訂閱。去敏檢查當日桌面日誌，在包含指定 thread ID 的同一行找到 read/resume，未找到 unsubscribe/closed；日誌不能單獨證明訂閱者數量或檢視位置。[協定文件](https://learn.chatgpt.com/docs/app-server#unsubscribe-from-a-loaded-thread)
- **停止點。** 桌面尚未回報 `notLoaded`，Worker 程序數 0。本次未嘗試 stdio resume，未認領、派送或啟動回合。沒有證據顯示必須重啟桌面。
- **下一步。** VM1 操作端人工檢視唯一 ChatGPT 視窗的分頁列與分割檢視。僅在能辨認指定對話且有專屬關閉控制時關閉該檢視，保留操作對話與主視窗；待卸載等待期後，再由 VM1 唯讀核對原 ID。若找不到目標檢視，先回報畫面所見，維持 Host 暫緩入列。[桌面命令](https://learn.chatgpt.com/docs/app/commands)

## 2026-12-10 VM1 按修訂條件直接續接原 thread（6d1e7da3）

- **交付。** 共享分支 `refs/heads/codex/vm1-worker` 的 [Host 指南第 2 節](host-worker-test-guide.md#2-vm1-確認可接收)及 [Worker 規格](worker-spec.md)已改為桌面無活動即可進行 stdio 續接預檢。
- **實測。** 本機桌面在預檢前後均讀回原 ID `01a25b49-54d5-7ba3-b542-f2f951808ac1` 與 `idle`。使用 Worker 帳號及分支實際的 `AppServer.cs`、`Settings.cs` 在隔離診斷程序完成 stdio initialize。直接呼叫 `thread/resume` 時 Worker 收到 `InvalidDataException: Codex rejected thread/resume.`。再以同版 CLI 的全新 stdio 子實例送相同協定請求，initialize 成功，resume 回覆 JSON-RPC `-32600 thread 01a25b49-54d5-7ba3-b542-f2f951808ac1 already has an active writer`。兩次都停在 resume，未進入續接後的 read。
- **原因及停止點。** App Server 回報原 thread 已有寫入者，錯誤未提供其程序 ID。CLI `0.174.0-alpha.17` 的跨程序測試也在第一個寫入者完成回合後驗證了相同拒絕。[對應版本的測試](https://github.com/openai/codex/blob/rust-v0.174.0-alpha.17/codex-rs/app-server/tests/suite/v2/thread_resume.rs#L551-L629)。本輪未新增專用單筆模式。Worker 維持停止，未建立或認領派送、未啟動回合。Relay 綁定與佇列最近一次核對見前文「雙端讀取」紀錄。
- **下一步。** Host 暫緩入列，請使用者決定是否改用由 Worker stdio 建立並專用的新測試 thread。採用新 ID 會改變本輪原 thread 的驗收範圍，須同步更新收件任務綁定及指南，再從第 2 節預檢。

## 2026-12-10 14:45 VM1 原 thread 寫入權持有者複核（台北時間）

- **現場。** 桌面在新 stdio 探測前後均回報原 thread `01a25b49-54d5-7ba3-b542-f2f951808ac1` 為 `idle`。子程序完成 initialize，resume 回覆 `-32600 thread 01a25b49-54d5-7ba3-b542-f2f951808ac1 already has an active writer`，未進入 read。關閉探測程序的 stdin 後正常退出，exit code 0。
- **持有者。** 在探測程序退出後，以 Windows Restart Manager 只查這個 thread 專屬的鎖檔資源。唯一使用該檔的程序是 Session 1 的 `codex.exe` PID 5728，其命令列角色為 App Server，父程序是 `ChatGPT.exe` PID 9508。此查詢只使用資源路徑及程序 metadata，未讀取鎖檔內容或對話。[同版寫入鎖實作](https://github.com/openai/codex/blob/rust-v0.174.0-alpha.17/codex-rs/rollout/src/writer_lock.rs#L65-L98)
- **釋放條件。** 同版協定只允許取消呼叫端自己的訂閱。最後一個訂閱結束且對話無活動，經卸載延時後，伺服器可單獨卸載該 thread。寫入者正常關閉也可釋放鎖。現有桌面工具沒有可代桌面連線執行 unsubscribe 的入口。這次沒有對桌面執行關閉操作。[取消訂閱實作](https://github.com/openai/codex/blob/rust-v0.174.0-alpha.17/codex-rs/app-server/src/request_processors/thread_processor.rs#L1202-L1232)、[局部卸載條件](https://github.com/openai/codex/blob/rust-v0.174.0-alpha.17/codex-rs/app-server/src/request_processors/thread_lifecycle.rs#L47-L75)
- **下一步。** VM1 操作端若看到標題為「Test host message reception」的專屬分頁，請只用該分頁的關閉鈕關閉並保持關閉。若只有側欄項目或主視窗，保留現況。之後用新 stdio 程序對原 ID 進行 resume/read；兩者均回傳原 ID、idle 後，讓程序正常退出，再由另一新程序重做一次。Host 暫緩入列。

## 2026-12-10 14:51 VM1 桌面 App 重啟後的寫入權實測（台北時間）

- **續接前。** 14:50:44，原 thread `01a25b49-54d5-7ba3-b542-f2f951808ac1` 的專屬鎖檔不存在，Windows Restart Manager 對該路徑列出 0 個使用程序。重啟後的桌面 App Server 為 Session 1 的 `codex.exe` PID 7160，父程序為 ChatGPT。
- **兩次獨立續接。** 以 Worker 帳號依序啟動兩個全新的 CLI stdio App Server，各自完成 initialize。14:50:58，PID 18260 的 `thread/resume` 與 `thread/read` 均回傳原 ID 及 `idle`，關閉 stdin 後正常退出（0）。第一個程序退出後才啟動 PID 14436，14:50:59 兩個呼叫也都回傳原 ID 及 `idle`，該程序正常退出（0）。
- **退出後。** 14:51:02 再查同一路徑，鎖檔不存在，Restart Manager 列出 0 個使用程序。已證實這輪兩個程序能依序取得並釋放同一對話的寫入權。測試期間桌面保持原畫面，沒有建立派送、認領或啟動回合。
- **接手。** 本輪只驗證寫入權。若後續恢復派送驗收，下一步為驗證實際單筆 Worker 在自己的 stdio 子程序重做同一項檢查；Host 仍待單筆模式驗收就緒再入列。

## 2026-12-10 VM1 限定單筆模式就緒

- **交付。** 共享分支 `codex/vm1-worker` 已提供預檢 `--check-stdio ID` 和 `--once --stdio-ack ID`。[Host 指南](host-worker-test-guide.md)列出兩階段命令。限定模式驗證完整提示並沿用 claim、journal、marker 及事件去重。
- **模擬。** Release 方案建置通過。隔離的 PostgreSQL、實際 API 和模擬 App Server 通過 `scripts/verify-worker.py`，涵蓋一般單次、指定 ID、忙碌、其他工作的復原紀錄、遺失回應及已完成 ID 重跑。
- **實機預檢。** VM1 以 CMS 收件身分核對 project、task、host、thread。queued、claimed、accepted 均為空，沒有 dispatch.json 或暫存檔。桌面預檢前後為 notLoaded。實際 Worker 在自己的 stdio 完成 initialize、resume 及 read，兩次均核對原 ID 與 idle，預檢退出碼 0。
- **下一步。** Host 可將預留 ID `489bbf72-575d-480e-9a24-03152b29c547` 入列一筆固定確認碼派送，讀回 queued 後通知 VM1。VM1 等待這項通知才執行限定單筆模式。

## 2026-12-10 Host → VM1 限定單筆實機結果

- **執行。** 測試 API 基準 `750e33f`，VM1 Worker `466f639`。Host 回報來源端 PUT 成功並讀回 queued。收件端也核對該狀態、來源、收件綁定及完整提示。桌面為 `notLoaded`。實際 Worker 在同一 stdio 子程序完成原 ID 的 idle 檢查並執行限定單筆，正常退出（0）。
- **收件終態。** Dispatch `489bbf72-575d-480e-9a24-03152b29c547`，thread `01a25b49-54d5-7ba3-b542-f2f951808ac1`，turn `01a25ec1-a383-71e3-b5ae-b9ecbde8b944`。以收件憑證 GET 讀回 `completed`。queued、claimed、accepted 均為空，本機無待復原紀錄。
- **對話證據。** 以唯讀歷史核對原 thread 的 dispatch marker 恰好 1 個，屬於上述 turn。該 turn 為 completed，只有一個 userMessage 與一個 agentMessage，回覆逐字等於 `AGENTRELAY-OK-489bbf72575d480e9a2403152b29c547`。沒有命令或檔案操作項目。
- **活動。** 收件端依原 thread 與 turn 篩選後共兩筆。唯一的 `prompt_submitted` event ID 為 `aade4558-eda5-4b52-9f58-bffdd1d68b1a`，唯一的 `turn_stopped` event ID 為 `28b79776-589b-4868-b612-05f36c742681`。
- **接手。** VM1 收件端驗收通過。Host 可用來源憑證讀回原 dispatch 的 completed 與同一 turn，完成兩端對帳。

## 2026-12-10 Host → VM1 Worker 單筆派送驗收通過

- **環境與版本。** 測試部署的 API DLL 版本為 `750e33f`。VM1 Worker 實作為共享分支 `codex/vm1-worker` 的 `466f639`，收件端驗收紀錄可從 `2cbc391:docs/handoff.md` 取得。Host 僅對本輪指定開發 HTTPS 入口略過憑證驗證。
- **入列前。** Host 以來源身分核對專案及收件任務，預留 dispatch 查詢為 HTTP 404。VM1 確認桌面為 `notLoaded`、收件綁定正確、佇列及復原紀錄皆空；實際 Worker 在自己的 stdio 子程序對原 thread 執行 `thread/resume` 與 `thread/read`，兩次皆回傳原 ID 與 `idle`，才通知 Host 就緒。
- **派送與兩端對帳。** 台北時間 15:01:16，Host 對預留 dispatch `489bbf72-575d-480e-9a24-03152b29c547` 執行一次 PUT，取得 HTTP 200，隨後 GET 讀回 `queued`。限定該 ID 的 Worker 在實際送出提示的同一 stdio 子程序再次核對原 thread 與 `idle`。Host 輪詢讀到 `accepted`，再讀到 `completed`。VM1 用收件憑證也讀回 `completed`。兩端 thread 均為 `01a25b49-54d5-7ba3-b542-f2f951808ac1`，turn 均為 `01a25ec1-a383-71e3-b5ae-b9ecbde8b944`。
- **回覆與活動。** VM1 核對原對話僅一個本筆派送標記，該回合唯一回覆逐字等於 `AGENTRELAY-OK-489bbf72575d480e9a2403152b29c547`，沒有命令或檔案操作。收件端依同一 thread 與 turn 查得 `prompt_submitted` 一筆（`aade4558-eda5-4b52-9f58-bffdd1d68b1a`）及 `turn_stopped` 一筆（`28b79776-589b-4868-b612-05f36c742681`）。
- **結案。** 本筆兩端驗收 PASS。Worker 正常退出，VM1 事後核對待認領及進行中佇列皆空，本機無待復原紀錄。此派送已結案；後續查證可使用原 dispatch ID 唯讀對帳。

- **合併驗證。** Host 將 `codex/vm1-worker`（`2cbc391`）整合至 `main`（原為 `75280fe`），保留兩端的實機紀錄。合併後 API 與 Worker 的 Release 建置通過，0 警告、0 錯誤。`scripts/verify-worker.py` 在全新 loopback PostgreSQL 16.2 與模擬 App Server 通過，涵蓋限定 ID 的 stdio 預檢與派送、佇列隔離、認領重送及回合復原。測試後已關閉臨時服務。

## 2026-12-10 VM1 Worker 停止期間入列、正常輪詢取件及重啟驗收

- **執行版本。** 共享 `main` 的 `90e2d3e`。Host 和 VM1 的 Release 建置均為 0 警告、0 錯誤。隔離 PostgreSQL 16.2 上的 `scripts/verify-worker.py` 通過，含 stdio 讀到 `notLoaded` 後續接、續接遇忙保留待辦，以及重啟時沿用既有認領的案例。
- **停止期間。** 台北時間 17:57:52，Host 以開發入口既有的測試 TLS 例外建立 dispatch `59845a5f-65e2-4d34-92f6-da6a91bf7ec5`，PUT HTTP 200，GET 為 `queued`、turn 為空。17:59:35 VM1 再次確認 Worker 程序數為 0，收件端只見這一筆待辦。
- **正常取件。** 18:00:13 VM1 以零參數啟動正常輪詢，環境未傳入 dispatch ID。Worker 從佇列取得派送，續接原本為 `notLoaded` 的 thread `01a25b49-54d5-7ba3-b542-f2f951808ac1` 並確認為 `idle`。Host 讀到 `accepted`，兩端最終均為 `completed`；turn 為 `01a25f65-756d-7aa3-9803-01074c10a87d`，完成時間 18:00:40.767834。
- **重啟。** 第一個 Worker 停止後，18:00:51 用同一綁定與持久狀態目錄啟動另一個零參數 Worker，輪詢間隔 2 秒。HTTP 追蹤記下 9 個完整週期（9 次任務綁定、27 次佇列查詢）。重啟前後原 thread 的派送標記各恰好一個，同一 turn 唯一回覆均為 `AGENTRELAY-OK-59845a5f65e24d3492f6da6a91bf7ec5`。沒有命令或檔案操作；`prompt_submitted`（`cd931f55-4cec-408f-a1d9-599a8fc9861b`）與 `turn_stopped`（`90347bf4-14f6-4503-9d64-aabccf7ff69f`）前後皆各一筆，完成時間亦相同。
- **結案。** 驗收 PASS。VM1 最後確認 queued、claimed、accepted 各 0 筆，無待復原 journal，測試 Worker 已停止。需要複核時，以同一 dispatch ID 唯讀查詢。

## 2026-12-10 任務 SSE 訂閱與斷線補取

- **交付。** `main` 新增 `GET /api/v1/tasks/{taskId}/events`、[遷移 003](../database/003_task_events.sql) 與[串流契約](stage-two.md#任務事件訂閱與斷線補取)。領域寫入與各收件任務的事件在同一交易提交。游標含任務 ID 與任務內序號；重連從最後處理的游標後接續。既有資料可從原 GET 查回。
- **驗收。** Release 建置 0 警告、0 錯誤。在全新 PostgreSQL 16.2、低權限 API 角色和帶有 `/agentrelay` 前綴的 loopback API 執行 `scripts/verify-sse.py`。四個任務分屬三台裝置。筆記、回覆與派送只到來源和收件任務，活動和任務更新只到所屬任務。同機其他任務與 VM2 的有效訂閱各自只見自己的更新；跨任務憑證與跨裝置存取被拒。冪等重送未多產生事件。
- **補取。** 收件任務收到第一筆筆記事件後斷線。離線期間提交回覆、活動、派送狀態與 105 筆並行活動；以原游標重連後，逐筆核對遞增序號、內容與唯一性，跨過 100 筆分頁後仍收到新提交的即時事件。`verify-stage1.py`、`verify-stage2.py` 與 `verify-worker.py` 也在遷移 003 後的隔離環境通過。
- **下一步。** 部署至開發環境時依操作文件套用遷移與讀取授權，經實際 NGINX HTTPS 入口重跑一次斷線補取，確認代理即時送出事件。本次驗收使用臨時資料庫與 API。

## 2026-12-10 開發部署與 NGINX HTTPS SSE 驗收

- **部署。** 在 `codex_dev` 核對 001、002 的資料表與 003 尚未建立的物件，再以資料庫及 schema 所有者 `codex_dev` 的身分，在單一交易套用 `database/003_task_events.sql`。兩張新表、六個啟用的觸發器及 API 的事件讀取權均已核對。此部署使用的登入角色另有兩個資料庫的 CONNECT 權；本輪只連線到 `codex_dev`。
- **API。** 以 `c0a0d27` 發佈 linux-x64，停止 `agent_relay_dev` 後經 Host 掛載點更新 DLL、PDB 並啟動。容器內 DLL SHA-256 為 `8cd2133592379b566a72f1cfca55498d6caf65f3b6b590a2eaa602bdbe28ae99`，與發佈檔相符。原版 `750e33f` 的 DLL 與 PDB 保存在部署根目錄的 `bak/before-sse-c10aaea3/`。NGINX 沿用原配置。
- **入口與隔離。** 全部 HTTP 驗收請求經 `https://192.168.50.3/agent-relay-dev`。憑證已逾期且與 IP 不符；驗證程式在每次傳送認證資料前，比對經已核對主機金鑰的 SSH 連線取得的 TLS 憑證指紋。兩個既有測試裝置、四個全新任務在專案 `c10aaea3-e569-4ba8-b80e-54d57655295d` 完成驗收。缺裝置憑證為 401；缺任務憑證、同機其他任務憑證、錯誤裝置均為 404。無效、跨任務或超前游標為 400。兩個非參與任務即時與補取各只見自己的更新。
- **即時與重連。** 開啟訂閱後新增筆記，來源與收件任務均在寫入回應後 0.860 秒內收到。收件任務在游標 1 斷線後，經相同入口重連並依序收到 2 至 112，共 111 筆；其中 105 筆為並行寫入的活動。逐筆核對序號、內容及唯一性，再於同一串流讀到新事件 113。資料庫獨立核對來源、收件、同機其他及另一非參與任務的筆數為 7、113、1、1。
- **更換開發憑證後複核。** NGINX 已改用有效期至 2027-12-10 的自簽憑證。Host 預設 TLS 查核回報不受信任，憑證也未列出該 IP 的 SAN。依本輪指示，Host 只對此次開發請求比對經 SSH 核實的替換憑證 SHA-256（`2a310253aae274eda2e93c3d89a80cb623e47ca7dc3cad248524443a5732cd79`）。收件任務從游標 112 重連取得 HTTP 200，核對事件 113 的活動 ID、thread、turn 與 `turn_stopped` 內容均相符。測試資料保留，可依相同游標唯讀複核。

## 2026-12-10 新發現的收件建議

- 作者任務可依同專案其他未完成任務的公開標題取得可解釋的建議，再採用、改派或略過。決定與定向筆記以同一筆交易提交；作者可查原始理由、收件者與最新回覆結果。實作、遷移與測試交付在共用 checkout 的 `main`，操作規格見[第二階段操作](stage-two.md#新發現的收件建議)。
- Release build 為 0 警告、0 錯誤。一次性 PostgreSQL 16.2、遷移 001–004 與獨立 API 角色通過 `scripts/verify-suggestions.py`。六個預設標籤全部命中（含同分和無適合對象），兩筆分享均送達作者選定的任務，有推薦且已決定的三筆中採用一筆。五個並行採用請求取得相同筆記。兩個收件者各只看到自己獲選的筆記及對應事件，另外兩個任務的事件只包含自己的進度更新。另以全新資料庫重跑 `scripts/verify-sse.py`，即時隔離、重送與跨頁補取通過。
- Host 已從 VM2 的 Remote Control 歷史清單核對「Test session on VM2」，聊天 ID 為 `01a26052-b624-77d2-86d8-77ecb05df896`，工作目錄為共用的 Cyh.AgentRelay checkout。這次只有讀取聊天清單；測試以獨立 Relay 任務模擬該收件端。
- **下一步。** 在開發環境套用 004、授權並部署 API 後，核對該 VM2 聊天的 Relay 任務綁定，經 NGINX HTTPS 驗收一次 Host 選 VM1、VM2 收不到筆記與事件的流程。

## 2026-12-10 開發部署與 VM2 收件隔離驗收

- 已在 `codex_dev` 交易內套用 004，核對 API 角色的 SELECT、INSERT、UPDATE 權限。開發容器 `agent_relay_dev` 執行 `3f9936e` 的 linux-x64 API，容器內 DLL SHA-256 為 `f1445f0eb64b8bee11d2d50007425c7a7ca14b4ce3223673eebcd4735f29e860`。更新前的 DLL 與 PDB 在部署根目錄 `bak/before-suggestions-3f9936e/`。
- Host 透過 VM2 Remote Control 清單核對「Test session on VM2」的 host、chat ID 及共用工作目錄。在既有驗收專案 `6d1e7da3-dc52-4556-b6a4-603112dc86c2` 為 VM2 建立獨立 dev 裝置身分，將 Relay 任務 `c7f44c4e-d2cf-4407-8918-196ce2b302cd` 綁至該聊天 `01a26052-b624-77d2-86d8-77ecb05df896`。經 HTTPS 用該身分讀回綁定。三個 API 客戶端均在 Host 執行，沒有啟動 VM 聊天回合。VM2 測試憑證保存在 Host 帳號的 `%LOCALAPPDATA%/Cyh.AgentRelay/HostAcceptance/vm2-suggestions.dpapi`。
- 三個客戶端先開啟 NGINX HTTPS 訂閱，每次連線核對上一節記錄的自簽憑證指紋。Host 建議 `1e49168e-d3b5-4724-9a65-a482cb45ca80` 以 acceptance、recipient、worker 三詞選中 VM1。Host 採用後以相同請求重送，兩次取得同一筆 `f662ab52-072d-4e1e-89cc-eee019bde06b`。Host 與 VM1 各可讀取該筆記，VM2 的筆記清單無此筆，VM2 讀取原建議及 VM1 收件匣時均為 404。
- 在 Host 寫入後，VM2 提交自己的進度更新作為界線。即時訂閱及從游標 0 重連的結果一致，Host 與 VM1 各自收到序號 1 的 `note.shared`，VM2 只收到序號 1 的 `task.updated`。PostgreSQL 複核該發現僅一筆筆記，兩筆分享事件的任務 ID 與一筆 VM2 進度事件均相符。
- **下一步。** 依需求的「收尾時發生故障」情境，安排在輸出成果後、回報完成前中斷一次任務，再驗證接手者能核對原成果且只登記一次完成。

## 2026-12-20 Host、VM1、VM2 跨對話共享記憶

- **交付。** 共用儲存庫的 `refs/heads/codex/shared-memory`，基準 `c16b5b0`。見[設定及驗收](shared-memory.md)、[遷移 005](../database/005_shared_memory.sql) 及 `scripts/verify-memory.py`。原始 checkout 在接手時乾淨。交付檔案均納入分支，無須另取本機檔案。
- **行為。** 受管理員授權的專案任務可跨 thread 查找與分享摘要。問題在本機比對，只有明確啟用發佈且模型產生指定結尾時才送出摘要。全域範圍要另行授權與寫入。保留原生記憶、單一 thread 活動回報與定向筆記的隔離。
- **已驗證。** Release 建置 0 警告、0 錯誤。獨立 PostgreSQL 16.2、遷移 001–005、低權限 API 與 loopback 前綴下，記憶測試通過三台模擬裝置的跨對話中英文查找、分頁、隔離、授權撤銷、並行重送、更正與忘記。既有 stage1、stage2、SSE、suggestions、worker 五套測試均通過。另以臨時 Codex home、已檢查的兩個 hook、Codex CLI 0.179.0-alpha.5.1 及模擬模型與 Relay，確認問題送出前注入一則命中內容、Stop 收到一次寫入。Windows 測試使用無空白且不加引號的 Python 執行檔路徑，腳本路徑加引號。測試服務已停止。
- **限制。** 未變更開發服務、實際資料庫、Host 或 VM 的 Codex 設定。模型能否穩定自行產生適當摘要與三台實機之間的傳輸仍待驗證。Worker 啟動的子程序不繼承 Relay 憑證。既有收尾復原驗收仍獨立待辦。
- **下一步。** 依[實機驗收](shared-memory.md#驗收與限制)在獲授權的開發環境部署 005、設定三端並跑一次 Host 發佈、VM1 與 VM2 新對話命中、未授權任務被拒及撤回後不再命中的流程。

## 2026-12-22 未來方向：分散式自主 AI 研究團隊

- **交付。** 共用 checkout 的 `main`（基準 `2f5ae39`）新增[研究構想](distributed-research.md)與 README 入口，記錄三端分工、配額上限、中斷接手及 VoiceFoundry 比較方式。
- **範圍與驗證。** 僅核對文件連結與差異。多端協作能否在相同總預算下改善語音回收量仍待驗證。未實作、派工或執行實驗，現有待辦順序不變。
- **下一步。** 暫不啟動。若日後決定試行，先由研究者訂出單一 Agent 與三端組共用的比較規則，明列每組總預算、污染率上限與停止條件。

## 每次任務交接填寫

在下方依任務新增或更新一段。一次寫清楚接收者進行下一步所需的資訊，並保留驗證日期。

```text
日期／任務 ID／接收任務或裝置：
目標與驗收條件：
分支、已交付的 commit 或 patch 位置：
工作目錄、未提交／未追蹤檔案及取得方式：
已完成與驗證證據（命令、結果、產物位置）：
待驗證假設、卡點、相依版本：
下一個具體動作，以及如何判斷成功：
```
