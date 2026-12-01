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

- [ ] **AR1 Mac 的單元測試（接著補）**：架構已經有了（design §115：`Tests/ShiyinTests`、`swift test`、標準答案的自我比對、`mac-tests.yml`）。還沒寫的：`StopTimer`、`EditPlan`、`Importer.inferDate`、`EnterpriseShares.parse*`、`ServerTranscriber.parse`／`settings`、`WhisperEngine.chunks`／`prompt`、`QwenEngine.chunks`、`Diarizer.assignNumbering`、`JobRunner.oldToNew`／`inheritNames`、`LLMError` 的分類、CLI 輸出的解析（`AntigravityCLI.parse`、`ClaudeCLI.streamMessage`）、`TranscriptCorrection.validate`、`GlossaryOrder.rank`、`Segmenting`、`MCPServer.handle`、`CompanyPolicy`；用 `debugToolDirectory` 放假的 `claude`／`codex` 腳本測 `Subprocess` 的逾時和取消（AR2 第一項先寫成失敗的測試）。驗證：`swift test` 全過。第一次在 CI（`mac-tests.yml`）跑時看標準答案的自我比對在 GitHub 的機器上過不過（心智圖、文字辨識可能跟這台 Mac 不同，不同的話那幾個資料夾在 CI 上不比）。
- [ ] **AR2 流程的可靠性（第二批修正）**：
  - `Subprocess`：子程序結束了但孫程序還開著管線時 continuation 永遠不回來（整理卡住、取消和 20 分鐘逾時都沒用）。`terminationHandler` 後給讀取端 2 秒、逾時不看 `isRunning`、`run` 包 `withTaskCancellationHandler`。驗證：`debugToolDirectory` 放假的 `claude` 腳本（開一個背景 `sleep` 佔著 stdout 就結束），整理要在逾時內失敗、取消有用。
  - 等企業伺服器：等的時候放掉擋睡眠的 activity、登出時把執行中的伺服器工作改成本機、說話者辨識做完放掉整段樣本。驗證：假伺服器回登入失效 → `pmset -g assertions` 沒有拾音；登出後工作改在本機轉完。
  - token 更新：先設記憶體再寫鑰匙圈（寫失敗不丟掉新 token）、`loginGeneration`（重新登入時進行中的更新不刪掉新的 token）。伺服器的結果拿到後，等 `saveTranscript` 成功才刪伺服器上的工作。伺服器回不認得的狀態時重建最多 2 次（Mac、Windows）。Qwen 的 context 算進結束時要等的數目。
  - Windows（已經做的：`JobRunner.Loop` 包住 `Execute`、設定和引導視窗關掉時取消訂閱、封包匯入接住所有例外、`Recorder.Stop` 移到鎖外面）。還沒做的：`MainState.MarkDirty` 加最長等待、`Models.Changed` 不觸發整份重讀；其他 `async void`（`SettingsWindow` 的 Check、Load、RunTest，`MainWindow.ShowShared`，`NotesTabs`、`OtherWindows` 的 Submit）最外層接 `Exception`；設定視窗裡 8 處直接 `ShowAsync()` 的對話框改走 `Dialogs.Show`（閘門改成每個 `XamlRoot` 一個）；`RestartSource` 移到鎖外面。驗證：`dotnet test`、虛擬機。
  - [~] Windows 更新詢問、結束確認改走 `Dialogs.Show`（`Program.cs`）：程式改好、編譯和測試過了，還差在虛擬機點一次：主視窗開著匯出或確認的對話框時觸發更新詢問（`ctl` 的 `checkupdate`）和系統匣的「結束拾音」，要排在後面出現，不是沒反應。
- [ ] **AR3 畫面的效能**：搜尋延後 0.2 秒、放背景（中文兩個字走全表 LIKE，每個按鍵都在主執行緒查）；`reload()` 分級（`perform` 預設不再整份重讀、`runner.onChange` 帶會議 id、`detail` 沒變不指派）；view 的 body 裡不查資料庫（`FolderRuleSheet`、`mergeCandidates` 的 N+1、「有我的待辦」每次重解 JSON、`cleaningProgress`）；`UserDefaults` 任何寫入都查鑰匙圈（只在相關的鍵變了才重算）；啟動時掃第二版的資料夾、重建搜尋索引放背景；升級前的資料庫備份只留 3 份；`saveTranscript`、永久刪除放背景；補索引 v25（`corrections(segment_id)`、`notes_versions(meeting_id)`、`bookmarks(meeting_id)`，要加 Windows 的 migration、重跑 dump-golden）。驗證：`shiyinctl metrics`（`reloadList`、`reloadDetail`、`transcriptBody`、`maxMainGapMs`）前後比；v25 用正式資料庫的複本開一次。
- [ ] **AR4 純搬移的拆檔**（行為不變，一個檔一個提交）：
  - Mac（已經做的：`AppSettings.swift`、`JobPayloads.swift`、`Log.swift` 從 `JobRunner.swift` 搬出來；`AppDatabase` 拆成 `+Migrations`／`+Meetings`／`+Transcript`／`+Documents`／`+Notes`／`+Search`／`+Jobs`／`+Glossary`／`+Shares`；設定的六頁搬到 `Views/Settings/`）。還沒做的：`JobRunner.swift`（684 行）的各種工作拆成 `+Transcribe`／`+Rediarize`／`+Assist`／`+Summarize`／`+Compress`；`AppModel.swift` 裡沒有狀態的大段（匯出、匯入）搬成 extension 檔；`MainWindow.swift`、`TranscriptTab.swift`、`NotesTabs.swift`、`MeetingEditSheet.swift`、`RecordingView.swift` 把獨立的 struct 各自成檔；`Recorder.swift` 的 `LevelHint`、`MixTap`、DEBUG 模擬搬檔。不能搬、不能改名的（Windows 的測試用路徑讀）：`Views/SettingsView.swift`（`SettingsPage`）、`Notes/Backends/CLIBackends.swift`、`Store/Shares.swift`。
  - Windows：`MainWindow.cs`（2638 行）、`AppController.cs`（1527 行）照功能拆成 partial 檔（專案已有 `AppController.Shares.cs` 的慣例）。
  - 驗證：`swift build`（debug、release）、`dump-golden` 跟 `shared/golden/expected` 完全相同、`l10n.py check`／`windows-check`、`dotnet test`、`git diff --stat` 只有搬移；做完看行數和 iCloud 的「 2.swift」。
- [ ] **AR5 AppModel 分區**（2700 行、約 125 個狀態；有測試、拆完檔才做）：照 `ReviewDraft` 的寫法搬成獨立的 `@Observable`：`SearchStore`（2 個屬性，View 8 處）、`AskStore`（6 個，問答帶 `meetingId`，`askBlocks` 放背景）、`GlossaryStore`（8 個，自己的 `reload()`）、確認彈窗 11 個旗標收成 `var confirmation: Confirmation?`、最後 `ShareStore`；匯出那段沒有狀態，搬成吃 `db` 的 `enum MeetingExport`。驗證：每個 store 搬完用 shiyinctl 走一次該功能、截圖比對、`dump-golden` 不變。
- [ ] **AR6 依賴方向**：Services／Capture 不直接用 `AppModel.shared`（`JobRunner` 3 處、`ModelStore`、`EnterpriseServer`、`EnterpriseJoin`、`Recorder`、`Updater`、`VoiceEnrollment`），改成 `JobRunner` 已經在用的回呼，在 `AppModel.init` 接線。驗證：`git grep AppModel.shared -- Sources/Shiyin/Services Sources/Shiyin/Transcribe Sources/Shiyin/Capture` 是空的；模型下載完自動開始轉錄、企業伺服器關掉轉錄各走一次。
- [ ] **AR7 設定和引擎的選擇**：`AppSettings` 的預設值每個只寫一次（`liveTranslation` 現在有 7 處 `@AppStorage` 各寫一次預設）、散落的鍵（`hasCompletedOnboarding`、`hasSeenGuide`、`accountLocalEngine`、`accountPreviousProvider`）收進來、引擎從字串改成 enum（存的值不變）；`TranscriptionOptions.current` 選引擎的規則抽成純函式 `resolve(EngineInputs)`，先把現在的行為寫成表格式的測試再搬（R50.9 最近兩次修的都是這裡）；`ServerTranscriber`、`EnterpriseShares` 兩份續傳上傳合成一份。驗證：AR1 的測試、`defaults read` 前後相同、`dotnet test`（Windows 讀 `SettingsView.swift`）。
- [ ] **AR8 兩邊一致的保證**：（標準答案是不是最新的已經有 `GoldenTests` 在顧）Windows 加一個讀 `ModelStore.swift` 的測試比模型的網址和 SHA-256；`dump-golden` 多輸出伺服器 info 的解析和「要不要走伺服器」的決策表（R50.9 兩邊各寫各的測試）。驗證：故意改一個 Mac 的常數，Windows 的測試要紅。
- [ ] **AR9 Windows 測試的整理**：共用的 `Eventually(條件, 逾時)`、每個測試自帶 30 秒的 `CancellationToken`（`ServerTranscriber` 遇到登入失效是設計成一直等）、在 Windows 上直接 `return` 的 7 個測試改成 `Assert.Skip`、`ModelStore` 給假的 catalog（現在有測試會真的連 huggingface.co）、沒 Dispose 的 `AppDatabase`、`AppTests.cs:213` 的阻塞等待。驗證：把假伺服器改成不回應，測試在 30 秒內失敗而不是卡住。

## 發布後

- [ ] **回覆 GitHub #31**（smilehappy126）：詞彙表的群組（R126）、轉錄時先放有關的詞（R124）都做好了，說是哪一版。
- [~] **GitHub #37 藍牙耳機實測**（§50.6）：麥克風改用 IO proc，這台 Mac 能測的都驗過（換預設輸入、別的 app 開關語音處理、改取樣率、換麥克風）。剩 AirPods 這類藍牙耳機：當麥克風錄音、錄音中切換通話模式、拔掉，要使用者或回報者實測。驗證：錄音中選單列的麥克風指示燈不閃、log 沒有一直出現 `microphone interrupted`、錄音檔的麥克風聲道連續。

## Developer ID 簽章（R140，design §112）

- [ ] **DV0 帳號、憑證、金鑰**（使用者）：帳號啟用後把 Team ID 填進 §112.1、§112.3；Xcode 建「Developer ID Application」憑證；App Store Connect 建 API 金鑰、`notarytool store-credentials shiyin-notary`。放進 GitHub secrets 要使用者同意。驗證：`security find-identity -v -p codesigning` 看得到 Developer ID；`xcrun notarytool history --keychain-profile shiyin-notary` 不報錯。
- [ ] **DV1 過渡版的 app 內更新**（§112.3）：`checkSignature` 也接受 Developer ID 的條件，跟下一次發布一起出。驗證見 §112.3（DEBUG 用 Developer ID 簽的假新版裝得上，ad-hoc 和別的 Team ID 簽的被擋）。
- [ ] **DV2 簽章、公證**（§112.2）：`build-app.sh`、`make-dmg.sh`、`release.yml`、`Resources/Shiyin.entitlements`、`export-signing-cert.sh --devid`、`scripts/ci/` 匯入 Developer ID。驗證：本機 `make-dmg.sh` 的 DMG 照 §112.2 的 `spctl`、`stapler validate` 都過；Hardened Runtime 下 DEBUG `record-sim`、轉錄（Breeze、Qwen3-ASR）、說話者辨識照常；使用者用正式版真的錄一段（麥克風＋電腦聲音）、截一張圖；CI 手動執行一次（不發布）。
- [ ] **DV3 鑰匙圈換 service**（§112.4）：驗證見 §112.4（要使用者在電腦前按一次允許）。
- [ ] **DV4 權限的說明、安裝說明、官網**（§112.5、§112.6）：一次的提示；安裝說明 PDF 重產；website.md 先改再改官網。驗證：`seedfixtures` 的 DEBUG 第一次打開看到提示，按「知道了」後重開不再出現，沒完成引導的不出現；PDF 只剩拖進應用程式；`node site/build.mjs` 建得起。
- [ ] **DV5 發布**：過渡版發布 → usage_daily 大部分人升上去 → Developer ID 版（DV2～DV4）；發布說明寫要重新允許權限、從太舊的版本更新要到官網下載一次。驗證：發布後用瀏覽器下載 DMG，在另一個使用者帳號打開，不被擋。

## 照公司伺服器的設定做（R142、design §114）

- [~] **SM2～SM4 品牌、員工端的資料保留、匯出浮水印**（Mac、Windows）：做完了；剩 Windows 在虛擬機上看一次：設定「帳號」頁的 logo 和公司規定、會議頁的提示條、PDF 的頁尾和斜字（WebView2 的 `@page` 邊界盒）、Word 的頁首頁尾
  - 驗證：虛擬機的 DEBUG 版接 Mac 上的本機伺服器（品牌、保留、浮水印打開），截圖；匯出 PDF、Word 打開看每一頁

## 公司的伺服器用外部服務轉錄（R143、design §116）

- [~] **SM5 帳號頁寫出外部服務**（Mac、Windows）：做完了；剩 Windows 在虛擬機上看一次帳號頁的句子（跟 SM2～SM4 一起）
  - 驗證：虛擬機的 DEBUG 版接 Mac 上的本機伺服器（後台選機房自架或 OpenAI），帳號頁寫「再由伺服器切成小段送到 … 轉錄」；伺服器改回 Breeze、重開設定頁換回原本的句子

## 雲端紀錄（R144、design §117、D230；伺服器專案的 SR45、design §18）

順序：伺服器的 API 和假的伺服器 → Mac → 網頁版（伺服器）→ Windows。拾音雲端照同一份 API 做（雲端的 session）。

- [ ] **CR1 假的伺服器**：`scripts/dev/fake-cloud-server.py` 加 §117.1 的 `/records`（記憶體裡存；可以設回 409、413、5xx、上傳到一半斷線）
  - 驗證：用 curl 走一次新增、更新（只改 meta、只改內容、換錄音）、409、刪除、changes 的 cursor
- [ ] **CR2 Mac 的資料和同步**（§117.2～§117.4）：migration（`cloud_*` 欄位、`cloud_state`、trigger）、`CloudRecords`（拉、推、資料夾、錄音轉 AAC、下載錄音）、`Package.apply(_:into:)`、衝突
  - 驗證：`swift test`（trigger、套用不留 dirty、衝突三種、資料夾合併）；兩個 DEBUG 版接假的伺服器跑 §117.6 的流程；dump-golden 不變
- [ ] **CR3 Mac 的介面**（§117.5）：帳號頁的「雲端紀錄」、第一次打開的說明和「現有的也存上去嗎」、側欄的同步狀態、會議頁的雲朵和衝突提示條、「⋯」和右鍵的「存到雲端」「不再同步這場…」、刪除的說明
  - 驗證：淺色、深色截圖；按鈕都真的按過；英文介面（`l10n.py check`）
- [ ] **CR4 接公司的伺服器**：伺服器的 C37～C39 做完後，Mac DEBUG 接本機的伺服器走 §117.6；網頁版用手機寬度看同一個帳號的會議
- [ ] **CR5 Windows**（R28）：同 CR2、CR3（migration 逐字相同、`CloudRecords.cs`、`Package.Apply`、帳號頁、側欄、會議頁）
  - 驗證：Windows 的單元測試；虛擬機登入同一個帳號，跟 Mac 互相同步一場（含衝突）

## 等使用者決定

- [ ] **Windows 的程式碼簽章**（design-windows §14.1）：要不要用自己的名義申請 SignPath Foundation 的免費簽章（申請下來前 SmartScreen 顯示「不明的發行者」）；申請下來後 CI 簽安裝檔，更新加上「新版的簽署者跟目前的相同」（§14.2）。驗證：下載的安裝檔「內容 → 數位簽章」看得到簽章、SmartScreen 顯示發行者；簽署者不同的更新被拒絕。
