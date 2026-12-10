# Cyh.AgentRelay.Worker 規格

## 目標與範圍

`Cyh.AgentRelay.Worker` 是在 Windows VM 執行的 .NET 10 Worker Service。WIN11-VM1 是首個驗收目標。Worker 透過 Relay HTTPS API 領取分派給指定既有 Codex 對話的工作，使用 VM 本機的 Codex App Server 續接該對話，並回報實際 turn 與結果。首版支援一個設定明確的任務、一次一筆派送。操作手順與交接見[實作指南](worker-implementation-guide.md)。

現有 API、PostgreSQL 遷移與 Python 單次派送工具見[第二階段操作](stage-two.md)。Host 已用 Codex Remote Control 把一筆 `codex_dev` 派送送進 WIN11-VM1 的「Test host message reception」，並核對活動與結果。這次要驗證的是 VM1 本機 Worker 路徑。VM 開機、醒來與登入仍由 Host 或使用者管理。首版範圍限於輪詢與既有對話，常駐服務安裝、多任務排程、WebSocket／SSE、重建對話留待後續階段。

## 身分、設定與執行環境

| 設定 | 規則 |
| --- | --- |
| Relay API URL | 正式使用 HTTPS。HTTP 僅允許操作機器本身的 loopback。跨機測試使用從 VM 可到達的測試 HTTPS URL，伺服器使用 `codex_dev`。 |
| 裝置及任務憑證 | 維持階段一的裝置 bearer token 與 `X-Relay-Task-Token`。同一裝置的其他任務仍需各自的 token。憑證由 VM 的執行環境提供。 |
| 目標綁定 | 明確設定 Relay task ID、`codexHostId` 與 `codexThreadId`。三者要與登記資料相符。綁定後維持原 Codex 對話與 checkout。 |
| 本機 Codex | 設定可執行檔路徑。以擁有目標對話的 Windows 使用者及其 Codex 資料目錄執行，沿用其 Codex 登入和核准設定。 |
| 執行選項 | 設定輪詢間隔、API 請求逾時、App Server 啟動逾時與可取消的 turn 等待時間。啟動時記錄非敏感的目標設定。 |

Worker 透過 API 取得工作與更新狀態，VM 端只需要 API 憑證及本機 Codex 登入。避免在設定檔範例、命令列、日誌、派送提示或本機復原紀錄中寫入秘密。預設驗證 Relay API 的 TLS 憑證；開發環境可用 Worker 的本機設定對指定 API 位址略過憑證驗證。拒絕會讓認證標頭轉送到其他位址的重新導向。啟動 Codex 子程序時，移除 Relay 憑證環境變數，保留本機 Codex 執行所需的環境。

## 工作發現與派送契約

以下路徑均在 `/api/v1/tasks/{taskId}/codex` 下。保留目前無查詢參數的 `GET /dispatches` 既有行為。此次新增 `GET /dispatches?state=queued&limit=20`，只回傳目前任務作為收件者且仍為 `queued` 的項目，以 `created_at`、`id` 升冪排序。限制 `limit` 為 1 至 100。這樣早期等待的派送即使排在最近 100 筆歷史紀錄之外，仍然可以被領取。

1. Worker 查詢佇列後先核對派送綁定，唯讀確認本機已存在同一個 Codex thread，且目前閒置。stdio 子程序讀到 `notLoaded` 時，先續接原 thread 並重讀，兩次回傳原 ID 與 `idle` 才可認領。忙碌時保留 `queued` 並在下個輪詢週期再查。
2. 產生並持久化一次性的 `claimId`，以既有 `POST /dispatches/{id}/claim` 原子認領。同一 thread 的其他認領者收到衝突後回到輪詢。
3. 認領後再次核對原 ID 與閒置狀態。若本次輪詢已在同一個 stdio 子程序續接未載入的對話，此處用 `thread/read` 重查；其餘一般輪詢沿用讀取後續接的檢查。若目標在認領後轉為忙碌，保存認領並等待再次確認閒置。只允許在核對成功後使用 `turn/start`，訊息帶有 `[AgentRelay dispatch <UUID>]` 標記。沿用現有 thread 的工作目錄與權限。 [Codex App Server](https://learn.chatgpt.com/docs/app-server)
4. 從 App Server 的回覆取得 turn ID 後回報 `accepted`。等待相同 thread 與 turn 的終止通知，或從該 thread 的歷史查到對應終止狀態。成功回報 `completed`，Codex 明確失敗或中斷回報 `failed`。超時、認可待補、無法確認結果或連線中斷時依復原規則處理。
5. 對 Worker 送出的回合，使用既有活動端點回報 `prompt_submitted`，並在終止後回報 `turn_stopped` 或 `turn_interrupted`。事件只帶 thread、turn 與事件類型。保存並重用事件 ID，讓重送同一個 HTTP 請求具備冪等性。手動開始的回合由 hooks 另行報告。首輪驗收只讓 Worker 負責其派送回合的報告，避免同一事件經兩條管道重複計入。活動與派送完成均獨立於 Relay 任務生命週期。

### 專用對話的單筆 stdio 確認碼驗收

僅在明確選用單筆驗收、已確認桌面無活動且各操作端同意本輪只有 Worker 輸入時，允許桌面保持載入。前景 Worker 在自己的 stdio 子程序執行 `thread/resume → thread/read`，兩次皆須核對原 ID 與 idle。預檢結果僅供回報就緒；實際執行的程序須重新核對，並在同一連線確認閒置後送出指定派送。此模式限於 Host 通知的單一 dispatch ID 與指南的固定確認碼提示；沿用任務綁定、認領、日誌及不確定送出後的對帳規則。

## 中斷與復原

在 VM 使用者專屬的本機目錄保存一筆處理中的派送紀錄，至少包含 dispatch ID、claim ID、目標綁定、送出階段、已取得的 turn ID、活動事件 ID 及待回報的結果。用原子替換寫入紀錄，在送出外部請求前先記錄意圖。單一程式關閉後，新執行個體優先處理遺留紀錄，再讀取新派送。

| 中斷位置 | 重啟時的處理 |
| --- | --- |
| 認領前，或認領回覆遺失 | 使用相同的 claim ID 重送原認領請求。只有讀回成功認領且目標一致才繼續。 |
| 已認領，尚未記錄送出意圖 | 再次核對相同 thread 與認領。只有可確定尚未送出時，才允許正常執行。 |
| 已記錄送出意圖，尚無 turn ID | 以訊息標記查閱同一個 thread 的近期歷史。找到唯一相符回合時採用其 turn ID。找不到或結果不明時標記 `needs_review`，交給操作人員。 |
| 已取得 turn ID 或終止結果 | 接續觀察同一回合，或重送原本的 API 結果及活動請求。回讀伺服器確認收到後才清掉本機紀錄。 |
| 本機紀錄遺失，伺服器仍顯示已認領 | 將該筆列為需人工對帳。操作人員可用 dispatch 標記查對話和結果，再決定後續處置。 |

認領與 HTTP 重送都可重試。從 PostgreSQL 到 Codex 並無共同交易，因此外部送出之前與之後的判斷必須依意圖紀錄和實際對話證據，避免用逾時或 lease 到期推定 Codex 未收到提示。

## 驗收

| 情境 | 通過條件 |
| --- | --- |
| 既有對話 | 在 VM1 本機以唯讀方式查到「Test host message reception」。未綁定、找不到或忙碌的 thread 不會收到新 turn。 |
| 離線佇列 | Worker 停止時派送維持 `queued`。啟動後取回最早的派送，歷史筆數超過 100 筆時也相同。 |
| 實機派送 | 對指定既有對話只送一次無檔案變更的測試訊息，收到指定回覆。兩端讀回 `queued → claimed → accepted → completed` 的結果，活動事件對應同一個 turn。 |
| 併發與隔離 | 兩個認領請求只有一個成功；錯誤裝置、任務 token、host ID 或 thread ID 無法認領或取得受保護內容。 |
| 中斷 | 模擬認領回覆遺失、送出後未取得 turn ID、終止後回報失敗。恢復時只允許重試 HTTP 或對帳，不重複送出同一個 Codex 提示。 |
| 本機約束 | 測試期間未改動目標對話的檔案。日誌可追查 dispatch 和 turn，並且沒有輔助程式印出的 token、連線字串或對話全文。 |
