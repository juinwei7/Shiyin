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

## 使用說明、官網

- [ ] **Windows 的官網截圖**：Mac 的已經照 website.md §16.5 重拍；Windows 版用同一份示範會議（`scripts/dev/site-shots/make-demo-*.py`）在虛擬機重拍（150%、`C:\ShiyinDemo`，website.md §16.4），分享預覽圖（`site/og.html`）跟著重產、`?v=` 加一。驗證：`node site/build.mjs` 建得起來、Windows 頁中英日看過。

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

- [ ] **DV2 簽章、公證（剩 CI 和實機）**（§112.2）：本機的做完了：`build-app.sh`（`SHIYIN_DEVELOPER_ID=1` 才用 Developer ID）、`Resources/Shiyin.entitlements`、`make-dmg.sh`（app 和 DMG 公證、釘上、檢查）、`export-signing-cert.sh --devid`（還沒實際跑：會跳鑰匙圈的詢問，要使用者在場）。剩：`release.yml`、`scripts/ci/import-signing-cert.sh` 接 Developer ID 和公證的 secrets（放 GitHub secrets 要使用者同意），用 repo 變數決定哪一版開始換；CI 手動執行一次（不發布）。驗證：Hardened Runtime 下使用者用 Developer ID 簽的版本真的錄一段（麥克風＋電腦聲音）、截一張圖、Qwen3-ASR 轉一場；CI 的 DMG 照 §112.2 的 `spctl`、`stapler validate` 都過。
- [ ] **DV3 鑰匙圈換 service**（§112.4）：驗證見 §112.4（要使用者在電腦前按一次允許）。
- [ ] **DV4 權限的說明、安裝說明、官網**（§112.5、§112.6）：一次的提示；安裝說明 PDF 重產；website.md 先改再改官網。驗證：`seedfixtures` 的 DEBUG 第一次打開看到提示，按「知道了」後重開不再出現，沒完成引導的不出現；PDF 只剩拖進應用程式；`node site/build.mjs` 建得起。
- [ ] **DV5 發布**：過渡版發布 → usage_daily 大部分人升上去 → Developer ID 版（DV2～DV4）；發布說明寫要重新允許權限、從太舊的版本更新要到官網下載一次。驗證：發布後用瀏覽器下載 DMG，在另一個使用者帳號打開，不被擋。

## 照公司伺服器的設定做（R142、design §114）

- [~] **SM2～SM4 品牌、員工端的資料保留、匯出浮水印**（Mac、Windows）：做完了；剩 Windows 在虛擬機上看一次：設定「帳號」頁的 logo 和公司規定、會議頁的提示條、PDF 的頁尾和斜字（WebView2 的 `@page` 邊界盒）、Word 的頁首頁尾
  - 驗證：虛擬機的 DEBUG 版接 Mac 上的本機伺服器（品牌、保留、浮水印打開），截圖；匯出 PDF、Word 打開看每一頁

## 公司的伺服器用外部服務轉錄（R143、design §116）

- [~] **SM5 帳號頁寫出外部服務**（Mac、Windows）：做完了；剩 Windows 在虛擬機上看一次帳號頁的句子（跟 SM2～SM4 一起）
  - 驗證：虛擬機的 DEBUG 版接 Mac 上的本機伺服器（後台選機房自架或 OpenAI），帳號頁寫「再由伺服器切成小段送到 … 轉錄」；伺服器改回 Breeze、重開設定頁換回原本的句子

## 動態、公告、推播（R146、design §123、design-windows §11.73）

- [~] AC1 Mac：程式和 DEBUG 的驗證做完了（72129a0e）。剩使用者在真的 app 上點一次：鈴鐺打開 popover、點一條打開會議、右鍵刪除、點公告的系統通知打開動態。
- [ ] AC3 iPhone（ios 分支，design-ios）：鈴鐺、動態頁、推播的登記和點開、背景拿公司的公告。驗證：模擬器截圖；真機接雲端 staging 收到推播。
- [~] AC4 伺服器（伺服器專案）：拾音雲端做完、部署到 staging（公告 API、後台發公告、push/devices、APNs 排程送，2026-12-02）；公司的伺服器做完在伺服器專案的 announcements 分支（SR46），合進它的 main 之後用 Mac、Windows 接本機的公司伺服器走一次（伺服器專案的 C47）。
- [~] AC5 Apple 推播的設定：App ID 的推播（Xcode 自動加上）、APNs 金鑰（Key ID 7QUYXG8GZ9，Sandbox & Production、Team Scoped）2026-12-02 建好、放進雲端 staging 的 `.env`（`APNS_KEY_ID`、`APNS_PRIVATE_KEY`），真機收到 staging 發的推播。剩正式的雲端主機建好時，`.env` 也放同一把（.p8 使用者備份在 NAS）。

## iCloud 同步（R147、design §124）

- [~] IC1 Mac：CloudKit 版做完、兩個 DEBUG 在真的 CloudKit 驗過（1195daef）。剩通知（要跟 iPhone 一起試）。
- [ ] IC4 雲端紀錄和 iCloud 一起用（R147.5、design §124.7、D238）：migration v26（`cloud_links`、`cloud_version`、`cloud_excluded`，Mac、Windows 一樣）、兩個 `CloudRecords`、同版本不算衝突、錄音沿用、介面。驗證：單元測試（搬資料、trigger、兩邊轉、同版本）、dump-golden 兩次一樣、Windows 測試；兩個 Mac DEBUG 都接假的雲端（`fake-cloud-server.py`）＋測試 zone，A 改了 B 從兩邊收到不衝突、iCloud 那邊的修改轉到雲端紀錄。
- [ ] IC2 iPhone（ios 分支，design-ios §26）：合進 icloud、entitlements、設定首頁的「iCloud 同步」、通知（背景也拉）、「雲端處理」的說明改成不送到拾音的伺服器（R147.4）。驗證：使用者的 iPhone 和 Mac DEBUG（design §124.6 的第三項）。
- [ ] IC3 發正式版之前：CloudKit Console 把 schema 部署到 Production；CI 放描述檔（DV2，放 secrets 前問使用者）；Developer ID 版實際打開 iCloud 同步看一次。

## 等使用者決定

- [ ] **Windows 的程式碼簽章**（design-windows §14.1）：要不要用自己的名義申請 SignPath Foundation 的免費簽章（申請下來前 SmartScreen 顯示「不明的發行者」）；申請下來後 CI 簽安裝檔，更新加上「新版的簽署者跟目前的相同」（§14.2）。驗證：下載的安裝檔「內容 → 數位簽章」看得到簽章、SmartScreen 顯示發行者；簽署者不同的更新被拒絕。
