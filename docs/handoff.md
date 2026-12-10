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

## 2026-12-10 Host → VM1 Worker 單筆派送驗收通過

- **環境與版本。** 測試部署的 API DLL 版本為 `750e33f`。VM1 Worker 實作為共享分支 `codex/vm1-worker` 的 `466f639`，收件端驗收紀錄可從 `2cbc391:docs/handoff.md` 取得。Host 僅對本輪指定開發 HTTPS 入口略過憑證驗證。
- **入列前。** Host 以來源身分核對專案及收件任務，預留 dispatch 查詢為 HTTP 404。VM1 確認桌面為 `notLoaded`、收件綁定正確、佇列及復原紀錄皆空；實際 Worker 在自己的 stdio 子程序對原 thread 執行 `thread/resume` 與 `thread/read`，兩次皆回傳原 ID 與 `idle`，才通知 Host 就緒。
- **派送與兩端對帳。** 台北時間 15:01:16，Host 對預留 dispatch `489bbf72-575d-480e-9a24-03152b29c547` 執行一次 PUT，取得 HTTP 200，隨後 GET 讀回 `queued`。限定該 ID 的 Worker 在實際送出提示的同一 stdio 子程序再次核對原 thread 與 `idle`。Host 輪詢讀到 `accepted`，再讀到 `completed`。VM1 用收件憑證也讀回 `completed`。兩端 thread 均為 `01a25b49-54d5-7ba3-b542-f2f951808ac1`，turn 均為 `01a25ec1-a383-71e3-b5ae-b9ecbde8b944`。
- **回覆與活動。** VM1 核對原對話僅一個本筆派送標記，該回合唯一回覆逐字等於 `AGENTRELAY-OK-489bbf72575d480e9a2403152b29c547`，沒有命令或檔案操作。收件端依同一 thread 與 turn 查得 `prompt_submitted` 一筆（`aade4558-eda5-4b52-9f58-bffdd1d68b1a`）及 `turn_stopped` 一筆（`28b79776-589b-4868-b612-05f36c742681`）。
- **結案。** 本筆兩端驗收 PASS。Worker 正常退出，VM1 事後核對待認領及進行中佇列皆空，本機無待復原紀錄。此派送已結案；後續查證可使用原 dispatch ID 唯讀對帳。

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
