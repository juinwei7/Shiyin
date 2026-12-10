# 拾音 Shiyin：任務

> 只列還沒完成的任務。做完、照「驗證」實際跑過，就從這裡刪掉，跑了什麼、結果如何寫在 commit 訊息。
> 舊的任務和驗證紀錄都在 git：3.4.0 以前 `git show b621ed6:docs/tasks.md`（requirements、design 裡的舊任務編號都指那一份）；Windows 版的 W0～W9（含 T-W#）`git show 0419550^:docs/tasks.md`；2026-11-29 整理前（等使用者在真的電腦上點、等回報者回覆的那些）`git show ac1c30b:docs/tasks.md`。
>
> - `[ ]` 還沒做；`[~]` 程式完成，剩下的驗證要等使用者
> - 新任務照 SDD：先寫進 `requirements.md`、改 `design.md`，再加到這裡
> - 需求見 `requirements.md`，設計見 `design.md`（以下簡稱 §），Windows 見 `design-windows.md`

## 介面一致性（R160，design §135、design-windows §11.82）

- [~] **UX1 Mac 第一批**（R160.1～R160.14）：程式完成、能用鍵盤和控制通道驗的都驗過（2026-12-10 提交說明）。剩下要點擊的：重新命名說話者的「合併到」「不是他」「復原」，設定頁的「刪除我的聲音…」「刪除範本…」「刪除模型…」的確認（測試版在背景時第一下點擊收不到，要借前景或使用者點一次）。
- [~] **UX2 Windows 第一批**（design-windows §11.82）：程式完成（d6717bc6），2026-12-10 虛擬機驗過重新命名說話者（改名、儲存停用、存檔）、Delete 直接移到垃圾桶加提示、停用按鈕的提示（Ui.Reasoned 外框，滑過出現「還沒有逐字稿」）、提問的例子（整理工具不能用時停用）、人物頁空白頁、用詞修正的處數。剩下：設定頁的三個刪除確認、編輯會議資訊的儲存、合併會議清單的灰底、選單的用詞、淺色截圖。
- [~] **UX3 Mac 第二批**（R160.15～R160.20）：程式完成、能用控制通道驗的都驗過（2026-12-10 提交說明）。剩下：分享彈窗的「誰打得開」「有效期限」「改期限」（要登入有分享的伺服器才看得到）、逐字稿段落滑過出現的「⋯」（模擬不到滑過）、詞彙建議的「再看 N 條」「全部加入」「全部忽略」按一次、「與我分享」選到時按 Delete 不會跳刪除資料夾（要有分享項目）。
- [~] **UX4 Windows 第二批**（e5f3548c）：虛擬機驗過逐字稿滑過出現「⋯」、詞彙建議 5 條／再看 7 條／收起（記在 settings.json）、全部忽略與全部加入在標題列。剩下：詞彙群組的「⋯」（測試資料沒有群組）、「與我分享」的 Enter／Delete（要有分享項目）。

## 拾音雲端（R136、R137，design §109、design-windows §11.67）

Mac、Windows 的帳號（拾音雲端／公司的伺服器／只用這台電腦）、方案和用量、額度用完、分享的密碼連結和只能看都做完了，接假的雲端（`scripts/dev/fake-cloud-server.py`）驗過；剩下等伺服器和上線。

- [ ] **CA6 伺服器那邊**（私人伺服器專案的雲端版，另一個 session）：§109.2 的 API（雲端版的 `info.cloud`、`account`、`X-Shiyin-Workspace`、`quota_exceeded` 的欄位；公司版、雲端版的 `linkAccess`、`viewOnly`、密碼連結和 `X-Shiyin-Share-Password` 的百分比編碼）。驗證：Mac DEBUG（`-cloudServerURL`）、Windows 虛擬機（`--set cloudServerURL=`）接真的雲端伺服器走一次引導、舊用戶的彈窗、帳號頁、額度用完、分享、從連結匯入。
- [ ] **雲端上線**（R136.8、R136.9）：Mac `CloudService.released`、Windows `CloudService.Released` 改成 true，`defaultURL`／`DefaultUrl` 換成定下來的網址（伺服器專案 Q8）；官網的隱私段落、使用說明加拾音雲端（website.md 先寫）。驗證：正式版（不帶 DEBUG 參數）的引導有帳號那一步、舊用戶跳一次彈窗；`node site/build.mjs` 建得起來。

## 使用說明、官網

- [~] **IW1 官網的 iPhone 版**（W17、website.md §22）：程式做完、本機驗過（§22.8：連網和離線建置、三種語言、桌機和手機、深淺色、iPhone 訪客的首屏切換；頁首改成平台並排和 ☰ 選單、全站 320～1440 寬沒有橫向捲動）。剩下：App Store Connect 的行銷網址、支援網址改成 `/iphone/`、`/guides/iphone/`（下次送審時）；QR code 用手機掃一次；要分來源統計時 `/download/iphone` 加 `pt`、`ct`。
- [ ] **Windows 的官網截圖**：Mac 的已經照 website.md §16.5 重拍；Windows 版用同一份示範會議（`scripts/dev/site-shots/make-demo-*.py`）在虛擬機重拍（150%、`C:\ShiyinDemo`，website.md §16.4），分享預覽圖（`site/og.html`）跟著重產、`?v=` 加一。驗證：`node site/build.mjs` 建得起來、Windows 頁中英日看過。

## 官網：定位、比較、準確度（W18、W19，website.md §23、§24）

- [ ] **W18a 定位文案**：首頁第一屏第二行、功能順序、Windows 頁開頭、企業版頁開頭、README 第一段，照 §23 的順序寫草稿給使用者看，同意後改 `content.mjs`（中英日）。驗證：本機預覽中英日、桌機和手機截圖。
- [ ] **W18b 比較文章更新**（中、英）：照 §23 加產品、用 2026-12-08 重新查證的資料，每一格附來源和日期。驗證：連結都打得開、`node site/build.mjs` 通過。
- [ ] **W19 準確度頁**：先跟使用者定測試資料（來源、授權），跑 `asr-eval.py`，寫中英兩篇。驗證：數字跑兩次一樣、頁面附重現方法。

## Windows 的 Claude Desktop 是 MSIX 套件（2026-12-10 做 R158 時發現）

- [ ] **CD1 「加到 Claude Desktop」寫到 MSIX 版讀得到的設定檔**（design-windows §11.12）：MSIX 版的 Claude Desktop 讀的是 `%LOCALAPPDATA%\Packages\Claude_<代號>\LocalCache\Roaming\Claude\claude_desktop_config.json`（AppData 被導向），拾音寫的 `%APPDATA%\Claude\…` 它可能看不到，加了也沒作用。要先確認：找得到 `Packages\Claude_*` 時寫那一份（兩份都寫？），找不到時照舊。驗證：裝 MSIX 版 Claude Desktop 的 Windows（虛擬機要先能下載安裝），按「加到 Claude Desktop」後重開 Claude Desktop，看得到拾音的工具、讀得到會議；寫入的工具照 §11.80 被擋下並回原因。
  - 讀的路徑也要看（5.9.0 發版前的 code review）：拾音沒開著（沒有 -wal、-shm）時 `OpenReadOnly` 會改用可寫的連線，在 MSIX 的程序裡新建的 -shm 會被導到套件自己的資料夾，之後拾音開著時 AI 工具用的是另一份 -shm，可能讀不到最新的內容。有套件身分時改成不建檔的開法（例如 `immutable=1`，只在沒有 -wal 時用），在 MSIX 版 Claude Desktop 叫起來的情況驗。

## 穩定期（2026-12-08 使用者選：接下來 1～2 版只修 bug、補回歸測試）

- [ ] **RG1 Windows 回歸測試腳本**：同 design §130 的步驟，在虛擬機用 `ctl.sh`、`uia.sh` 走一遍，查資料庫和 state。驗證：連跑兩次全過、跑完虛擬機的測試資料清乾淨。
- [ ] **RG2 Mac 回歸測試補涵蓋**：錄音中（`record-sim`、標記重點、停止後轉錄）、編輯會議資訊（真的表單）、「+N」選單、段落拷貝（右鍵）、匯出 PDF／Word、會議連結。驗證：`scripts/dev/smoke.sh` 全過、不碰使用者的資料和設定。

## 從網址匯入的整理（5.8.0 發版前的 code review，不影響使用）

- [ ] **MI6 下載的狀態不要借用轉錄的**（design §131.5）：下載用的是 `MeetingStatus.transcribing／queued／cancelled`，側欄、會議頁、選單列、Windows 的 DetailView、MeetingDetail 各自再看 `latestJob?.kind == .download` 改字和按鈕，新的畫面很容易漏。改成自己的 `.downloading`（或狀態帶工作種類），兩邊一起；`LinkImport.resolveMedia` 的進度節流跟 `JobRunner.progressReporter` 重複，一起抽成共用的。驗證：smoke.sh、從網址匯入的下載中、排隊、取消、失敗四種狀態在側欄、會議頁、選單列的字和按鈕跟改之前一樣（截圖比對），Windows 測試全過。

## 架構整理（2026-12-01 對整個專案的審查）

三路審查（Mac 的狀態和畫面、Mac 的流程和服務、Windows）核對後的結論。第一批修正已經做完（見 commit「架構審查的修正（第一批）」、design §20.12、§20.13、design-windows §6）。
主幹是清楚的（選取 → `detail` → 局部重讀；工作佇列；兩邊靠標準答案對齊），問題集中在：生命週期的邊界（結束、取消、登出）、同一個事實存好幾份、主執行緒上的重工作、幾個太大的檔案、Mac 沒有單元測試。
不動的：清單／選取／目前會議那一群互相 `didSet` 的狀態、`FloatingMenu`／`sidebarClick`（繞過 List 行為的成果）、提示詞和匯出格式、已經出貨的 migration、Windows 不改成 XAML＋MVVM、不開測試的平行執行、不為了數字去消 `try?`／`assumeIsolated`（逐一看過沒問題）。

順序是先有測試、再搬檔、最後才拆狀態；每一項獨立提交，debug、release 兩種組態都要編（DebugControl 只在 DEBUG）。

- [ ] **AR1 Mac 的單元測試（接著補）**：架構已經有了（design §115：`Tests/ShiyinTests`、`swift test`、標準答案的自我比對、`mac-tests.yml`）。還沒寫的：`StopTimer`、`EditPlan`、`Importer.inferDate`、`EnterpriseShares.parse*`、`ServerTranscriber.parse`／`settings`、`WhisperEngine.chunks`／`prompt`、`QwenEngine.chunks`、`Diarizer.assignNumbering`、`JobRunner.oldToNew`／`inheritNames`、`LLMError` 的分類、CLI 輸出的解析（`AntigravityCLI.parse`、`ClaudeCLI.streamMessage`）、`TranscriptCorrection.validate`、`GlossaryOrder.rank`、`Segmenting`、`MCPServer.handle`、`CompanyPolicy`。已經有的：時間和匯入、工作佇列、標準答案的自我比對、`Subprocess`、`NotesCache`、備份、選引擎的規則、設定的預設值、`SearchStore`（33 個）。驗證：`swift test` 全過。第一次在 CI（`mac-tests.yml`）跑時看標準答案的自我比對在 GitHub 的機器上過不過（心智圖、文字辨識可能跟這台 Mac 不同，不同的話那幾個資料夾在 CI 上不比）。
- [~] **AR2 流程的可靠性：Windows 要真機才能試的**（其他的 2026-12-01 都在虛擬機驗過了，見那天的提交說明）：真的拖曳檔案進主視窗、藍牙麥克風的重新連接（#37），虛擬機做不到，要在真的 Windows 電腦上試。
- [ ] **AR5 AppModel 分區（剩下的）**：確認彈窗收成一個 `Confirmation`、搜尋搬成 `SearchStore` 做完了（design §120）。還沒分的：提問（`AskStore`）、詞彙（`GlossaryStore`）、分享（`ShareStore`），匯出那段改成吃 `db` 的 `enum MeetingExport`。這幾樣是整理、不是修正，等那一塊有功能要改時一起做，照 `SearchStore` 的寫法（只認資料庫、AppModel 留別名）。驗證：每個 store 搬完用 shiyinctl 走一次該功能、`swift test`、`dump-golden` 不變。
- [ ] **下次有資料庫結構變更時順便補索引**：`corrections(segment_id)`、`notes_versions(meeting_id)`、`bookmarks(meeting_id)`（design §118.1：現在量不出差別，不單獨為它加 migration）。

## 發布後

- [~] **藍牙耳機實測（GitHub #37，issue 已在 2026-12-01 關閉，回報者再回報會重新打開）**（§50.6）：麥克風改用 IO proc，這台 Mac 能測的都驗過（換預設輸入、別的 app 開關語音處理、改取樣率、換麥克風）。剩 AirPods 這類藍牙耳機：當麥克風錄音、錄音中切換通話模式、拔掉，要使用者或回報者實測。驗證：錄音中選單列的麥克風指示燈不閃、log 沒有一直出現 `microphone interrupted`、錄音檔的麥克風聲道連續。

## Developer ID 簽章（R140，design §112）

- [ ] **DV5 發布**：過渡版（5.5.3）發布 → usage_daily 大部分人升上去（2026-12-03 是 56%，約一週後再看）→ Developer ID 版（DV2～DV4）；repo 變數 `SHIYIN_DEVELOPER_ID=1` 之後推 tag，DMG 的安裝說明、官網的安裝步驟跟著換（§112.6、website.md §6.2）；README 的安裝段落、website.md §1、§6.1、design §12 的簽章段落同一版改寫；發布說明第一條寫要重新允許權限、比 5.5.3 舊的版本要到官網下載一次。驗證：發布後用瀏覽器下載 DMG，在另一個使用者帳號打開，不被擋。

## 照公司伺服器的設定做（R142、design §114）

- [~] **SM2～SM4 品牌、員工端的資料保留、匯出浮水印**（Mac、Windows）：做完了；剩 Windows 在虛擬機上看一次：設定「帳號」頁的 logo 和公司規定、會議頁的提示條、PDF 的頁尾和斜字（WebView2 的 `@page` 邊界盒）、Word 的頁首頁尾
  - 驗證：虛擬機的 DEBUG 版接 Mac 上的本機伺服器（品牌、保留、浮水印打開），截圖；匯出 PDF、Word 打開看每一頁

## 公司的伺服器用外部服務轉錄（R143、design §116）

- [~] **SM5 帳號頁寫出外部服務**（Mac、Windows）：做完了；剩 Windows 在虛擬機上看一次帳號頁的句子（跟 SM2～SM4 一起）
  - 驗證：虛擬機的 DEBUG 版接 Mac 上的本機伺服器（後台選機房自架或 OpenAI），帳號頁寫「再由伺服器切成小段送到 … 轉錄」；伺服器改回 Breeze、重開設定頁換回原本的句子

## 動態、公告、推播（R146、design §123、design-windows §11.74）

- [~] AC1 Mac：程式和 DEBUG 的驗證做完了（72129a0e）。剩使用者在真的 app 上點一次：鈴鐺打開 popover、點一條打開會議、右鍵刪除、點公告的系統通知打開動態。
- [ ] AC3 iPhone（ios 分支，design-ios）：鈴鐺、動態頁、推播的登記和點開、背景拿公司的公告。驗證：模擬器截圖；真機接雲端 staging 收到推播。
- [~] AC4 伺服器（伺服器專案）：拾音雲端做完、部署到 staging（公告 API、後台發公告、push/devices、APNs 排程送，2026-12-02）；公司的伺服器做完在伺服器專案的 announcements 分支（SR46），合進它的 main 之後用 Mac、Windows 接本機的公司伺服器走一次（伺服器專案的 C47）。
- [~] AC5 Apple 推播的設定：App ID 的推播（Xcode 自動加上）、APNs 金鑰（Key ID 7QUYXG8GZ9，Sandbox & Production、Team Scoped）2026-12-02 建好、放進雲端 staging 的 `.env`（`APNS_KEY_ID`、`APNS_PRIVATE_KEY`），真機收到 staging 發的推播。剩正式的雲端主機建好時，`.env` 也放同一把（.p8 使用者備份在 NAS）。

## 從使用統計看到的三項改進（R148～R150，design §125、design-windows §11.74）

- [~] **ST3 更新失敗的原因**（R149.4、§125.2、design-windows §11.74）：程式做完（Mac、Windows、worker）；正式的 D1 加了五欄、worker 已部署（2026-12-09，version f1c9a8c8，部署後照常收到資料）；5.8.0（2026-12-09）發布了，等資料
  - 驗證：發布後隔天 `SELECT platform, SUM(update_failed), SUM(update_failed_busy), SUM(update_failed_permission), SUM(update_failed_download), SUM(update_failed_signature), SUM(update_failed_other) FROM usage_daily WHERE date >= <發布日> AND app_version >= '<新版>' GROUP BY platform`：原因有值、加起來等於 `update_failed`

## 等使用者決定

- [ ] **Windows 的程式碼簽章**（design-windows §14.1）：要不要用自己的名義申請 SignPath Foundation 的免費簽章（申請下來前 SmartScreen 顯示「不明的發行者」）；申請下來後 CI 簽安裝檔，更新加上「新版的簽署者跟目前的相同」（§14.2）。驗證：下載的安裝檔「內容 → 數位簽章」看得到簽章、SmartScreen 顯示發行者；簽署者不同的更新被拒絕。
