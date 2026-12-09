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
