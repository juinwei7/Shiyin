# 拾音 Shiyin：任務

> 只列還沒完成的任務。做完、照「驗證」實際跑過，就從這裡刪掉，跑了什麼、結果如何寫在 commit 訊息。
> 舊的任務和驗證紀錄都在 git：3.4.0 以前 `git show b621ed6:docs/tasks.md`（requirements、design 裡的舊任務編號都指那一份）；Windows 版的 W0～W9（含 T-W#）`git show 0419550^:docs/tasks.md`；2026-11-29 整理前（等使用者在真的電腦上點、等回報者回覆的那些）`git show ac1c30b:docs/tasks.md`。
>
> - `[ ]` 還沒做；`[~]` 程式完成，剩下的驗證要等使用者
> - 新任務照 SDD：先寫進 `requirements.md`、改 `design.md`，再加到這裡
> - 需求見 `requirements.md`，設計見 `design.md`（以下簡稱 §），Windows 見 `design-windows.md`

## 拾音雲端（R136、R137，design §109、design-windows §11.67）

Mac、Windows 的帳號（拾音雲端／公司的伺服器／只用這台電腦）、方案和用量、額度用完、分享的密碼連結和只能看都做完了，接假的雲端（`scripts/dev/fake-cloud-server.py`）驗過；剩下等伺服器和上線。

- [ ] **CA6 伺服器那邊**（私人伺服器專案的雲端版，另一個 session）：§109.2 的 API（雲端版的 `info.cloud`、`account`、`X-Shiyin-Workspace`、`quota_exceeded` 的欄位；公司版、雲端版的 `linkAccess`、`viewOnly`、密碼連結和 `X-Shiyin-Share-Password` 的百分比編碼）。驗證：Mac DEBUG（`-cloudServerURL`）、Windows 虛擬機（`--set cloudServerURL=`）接真的雲端伺服器走一次引導、舊用戶的彈窗、帳號頁、額度用完、分享、從連結匯入。
- [ ] **雲端上線**（R136.8、R136.9）：Mac `CloudService.released`、Windows `CloudService.Released` 改成 true，`defaultURL`／`DefaultUrl` 換成定下來的網址（伺服器專案 Q8）；官網的隱私段落、使用說明加拾音雲端（website.md 先寫）。驗證：正式版（不帶 DEBUG 參數）的引導有帳號那一步、舊用戶跳一次彈窗；`node site/build.mjs` 建得起來。

## 即時翻譯（R132，design §106、D222、D223；2026-11-29 使用者選了錄音畫面加浮動字幕、會議頁也能看翻譯、第一次問之後記住）

- [ ] **TR1 錄音畫面和字幕視窗**（R132.1～R132.8、§106.2～§106.5）：設定、辨識中的那一行先翻、`LiveTranscriptHeader`、`TranslationMenu`、三種顯示方式、第一次問、語言切換的提示列、錄音按鈕的選單、控制列的「字幕」、`SubtitlePanel`、⌃⌥⌘T、選單列。驗證：§106.8 的錄音、字幕。
- [ ] **TR2 會議頁和匯出**（R132.9、R132.10、§106.6、§106.7）：`TranscriptTranslation`、快取檔、永久刪除時刪、匯出的「附上翻譯」。驗證：§106.8 的會議頁、匯出。

## 使用說明、官網

- [ ] **新功能寫進使用說明和官網**：分享會議（R125.8：企業伺服器那一段、隱私段落）、用 email 寄出（R125.11）、從連結匯入（R135）、會議中的畫面（R109：快捷鍵 ⌘⇧S、⌃⌥⌘S，Windows Ctrl+Shift+S、Ctrl+Alt+Shift+S）；Mac、Windows 的使用說明一起改，官網功能列表各加一條（website.md 先寫）。驗證：`l10n.py check`、`windows-check` 沒有缺的英文；`node site/build.mjs` 建得起來。
- [ ] **Windows 的官網截圖**：Mac 的已經照 website.md §16.5 重拍；Windows 版用同一份示範會議（`scripts/dev/site-shots/make-demo-*.py`）在虛擬機重拍（150%、`C:\ShiyinDemo`，website.md §16.4），分享預覽圖（`site/og.html`）跟著重產、`?v=` 加一。驗證：`node site/build.mjs` 建得起來、Windows 頁中英日看過。

## 發布後

- [ ] **回覆 GitHub #31**（smilehappy126）：詞彙表的群組（R126）、轉錄時先放有關的詞（R124）都做好了，說是哪一版。
- [ ] **關 GitHub #32**：說已經發布、關閉。

## 等使用者決定

- [ ] **Windows 的程式碼簽章**（design-windows §14.1）：要不要用自己的名義申請 SignPath Foundation 的免費簽章（申請下來前 SmartScreen 顯示「不明的發行者」）；申請下來後 CI 簽安裝檔，更新加上「新版的簽署者跟目前的相同」（§14.2）。驗證：下載的安裝檔「內容 → 數位簽章」看得到簽章、SmartScreen 顯示發行者；簽署者不同的更新被拒絕。
