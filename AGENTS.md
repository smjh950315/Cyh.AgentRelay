# Cyh.AgentRelay 開發交接

- 接手時先讀 [交接紀錄](docs/handoff.md)，再讀這次任務對應的[驗收情境](docs/requirements.md)。以目前 checkout 的檔案及 Git 狀態核對紀錄。
- 在方案根目錄執行 `git rev-parse --show-toplevel`、`git status --short --branch --untracked-files=all` 和 `git log -1 --oneline`。分支與 commit 相同時，仍要確認工作目錄及未追蹤檔案。若在不同機器看到相同 UNC 根目錄，兩端可能會編輯同一份檔案。
- 同時實作不同任務時，使用不同的 checkout 或 worktree 與分支。接續同一份工作時，先核對前一位留下的 commit 或可取得的 patch，再開始修改。保留其他工作者留下的變更。
- 每次移交更新交接紀錄的對應任務段落。留下已驗證的結果、仍待確認的假設、可取得的成果位置與唯一明確的下一步。把需要跨機器傳遞的程式變更放在接收端能讀到的 Git ref 或 patch；僅存於來源機的 commit、stash 或絕對路徑無法交付內容。
- 使用 repo 相對路徑，機器特有路徑另註機器名。給另一個任務的筆記只包含該任務所需的證據。憑證由執行環境提供。授權依當次使用者指示及有效期限處理；歷史交接紀錄不授予遠端控制權。
