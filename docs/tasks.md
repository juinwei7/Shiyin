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
- [~] **AR2 流程的可靠性：Windows 剩下沒點到的**（其他的 2026-12-01 都在虛擬機驗過了，見那天的提交說明）：
  - 更新詢問：虛擬機沒辦法讓它出現（沒有可以換掉更新來源的測試指令）。它跟結束確認走同一個 `Dialogs.Show`、同一個視窗，結束確認驗過會排在開著的對話框後面。要驗的話先加一個換更新來源的 DEBUG 指令（Mac 有 `setupdateurl`）。
  - 提問送出、分享對話框：測試資料的整理工具沒登入、沒有登入伺服器，按鈕是停用的。要用假的整理工具（`llmurl`＋通道接到 Mac 的 `fake-llm-server.py`）和登入著的伺服器再點一次。
  - 真的拖曳檔案進主視窗、藍牙麥克風的重新連接：虛擬機做不到，要在真的 Windows 電腦上試。
- [ ] **AR5 AppModel 分區（剩下的）**：確認彈窗收成一個 `Confirmation`、搜尋搬成 `SearchStore` 做完了（design §120）。還沒分的：提問（`AskStore`）、詞彙（`GlossaryStore`）、分享（`ShareStore`），匯出那段改成吃 `db` 的 `enum MeetingExport`。這幾樣是整理、不是修正，等那一塊有功能要改時一起做，照 `SearchStore` 的寫法（只認資料庫、AppModel 留別名）。驗證：每個 store 搬完用 shiyinctl 走一次該功能、`swift test`、`dump-golden` 不變。
- [ ] **下次有資料庫結構變更時順便補索引**：`corrections(segment_id)`、`notes_versions(meeting_id)`、`bookmarks(meeting_id)`（design §118.1：現在量不出差別，不單獨為它加 migration）。

## 雲端紀錄開放前要修的（5.5.3 發布前的 code review，2026-12-01）

雲端紀錄（R144）的程式在 5.5.3 裡，但要伺服器回報有開這個模組才會出現，目前沒有任何正式的伺服器開著。下面是讀程式推出來的，還沒實際重現；開放（公司伺服器打開模組、拾音雲端上線）之前要逐項確認、修掉。

- [ ] **CRV1「刪除雲端上的紀錄…」會讓其他裝置把本機的會議永久刪掉**（`CloudRecords.swift` 的刪除、Windows `CloudRecords.cs`）：伺服器逐筆刪除會留下 deleted 的墓碑，別台下一輪 pull 就照「別台永久刪掉了」處理（`deleteFromCloudSync`，不進垃圾桶）。確認文字寫的是「其他裝置不再同步」。驗證：兩台都開雲端紀錄，A 按刪除雲端紀錄，B 的會議要留著。
- [ ] **CRV2「存到雲端」的選單項不會出現**（`CloudRecordsViews.swift` 的 `cloudMenuEntries`、Windows 同）：先要求 `status(id)` 不是 nil，但還沒算這個帳號的會議（選「只存之後的」時的舊會議、按過「不再同步這場」的）`status` 就是 nil。驗證：選「只存之後的」後，舊會議的「⋯」有「存到雲端」。
- [ ] **CRV3 Windows 的內容封包不讀不寫畫面的時間 `at`**（`AppController.Cloud.cs`、`Importers.cs` 的 `DocumentInfo`）：Mac 有「會議中的畫面」的會議經過 Windows 改一次再同步回來，畫面全變成一般的參考文件。驗證：Mac 有畫面的會議，Windows 改標題後同步回 Mac，畫面和時間點還在。
- [ ] **CRV4 Mac 的 `changed()` 會取消正在跑的同步**：同步是在 `soon` 這個 Task 裡跑的，套用一筆後的 `reload()` 又回頭叫 `changed()` 取消自己，每輪只套用一筆；上傳長錄音時任何重讀都會中斷重來。驗證：一次拉 10 筆，一輪做完；上傳中改別場的筆記，上傳不中斷。
- [ ] **CRV5 pull 裡一筆壞的紀錄會讓這台永遠不同步**（兩邊）：一筆 `apply` 丟錯整輪失敗、cursor 不前進，push 排在後面也做不到。push 有「三次跳過」，pull 沒有；跳過的也沒有照 design §117.3 在側欄列出來。驗證：假伺服器放一筆解不開的，其他的照樣同步、側欄寫出有一場失敗。
- [ ] **CRV6 pull 新增會議時照封包裡的資料夾名字建資料夾**（`importPackage`，兩邊）：資料夾改名後雲端的封包還是舊名字，新電腦會多建一個舊名字的空資料夾、再推給所有裝置。
- [ ] **CRV7 `MeetingPackage.apply` 不是一個交易**（design §117.3 寫的是同一個交易）：套用到一半結束 app、複製文件失敗時，下一輪會判成兩邊都改過的假衝突；也沒有做「編輯器開著時先不套用」。
- [ ] **CRV8 官網登入頁的 `return` 是開放轉址**（`site/src/cloud.ts`）：只檢查「/ 開頭、不是 // 開頭」，`/\evil.com` 擋不住。目前這幾頁只在 staging 產生。
- [ ] **CRV9 `CloudRecords.enabled`、`status(id)` 每次畫面重算、每次 `reload()` 都查資料庫**（跟 design §118.3「畫面裡不查資料庫」不一致，嚴重度低）。

## Windows 跟上 Mac

- [ ] **W-PEEK 資料夾展開的列顯示狀態**（R101.7、design §75；Mac 做了，GitHub #38）：`MainWindow.Sidebar.cs` 的 `PeekRow` 只有標題。錄音中、排隊、轉錄、整理、失敗時標題下面多一行狀態、錄音中前面加紅點；狀態的字每秒在變，不能放進 `scopesSignature`（整段重建），要像 `StylePeeks` 一樣就地更新。驗證：虛擬機 `record-sim` 錄在展開的資料夾裡，那一列有紅點和「錄音中」，停止後變成「轉錄中 N%」，做完只剩標題。

## 發布後

- [ ] **回覆 GitHub #31**（smilehappy126）：詞彙表的群組（R126）、轉錄時先放有關的詞（R124）都做好了，說是哪一版。
- [~] **GitHub #37 藍牙耳機實測**（§50.6）：麥克風改用 IO proc，這台 Mac 能測的都驗過（換預設輸入、別的 app 開關語音處理、改取樣率、換麥克風）。剩 AirPods 這類藍牙耳機：當麥克風錄音、錄音中切換通話模式、拔掉，要使用者或回報者實測。驗證：錄音中選單列的麥克風指示燈不閃、log 沒有一直出現 `microphone interrupted`、錄音檔的麥克風聲道連續。

## Developer ID 簽章（R140，design §112）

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

順序：伺服器的 API → Mac → 網頁版（伺服器）→ Windows（Mac 直接接本機的公司伺服器測，不另外做假的伺服器）。拾音雲端照同一份 API 做（雲端的 session）。

- [~] **CR3 Mac 的介面**（§117.5）：做完了；剩在真的 app 上按一次按鈕（要借前景）：帳號頁的開關和第一次的說明（全部存上去、只存之後的）、衝突提示條的三個按鈕、「⋯」的「存到雲端」「不再同步這場…」、刪除雲端上的紀錄
  - 驗證：借前景時用 mouseat clickq 按；按完看 shiyinctl cloud state 跟用 cloud 指令做的結果一樣

## 等使用者決定

- [ ] **Windows 的程式碼簽章**（design-windows §14.1）：要不要用自己的名義申請 SignPath Foundation 的免費簽章（申請下來前 SmartScreen 顯示「不明的發行者」）；申請下來後 CI 簽安裝檔，更新加上「新版的簽署者跟目前的相同」（§14.2）。驗證：下載的安裝檔「內容 → 數位簽章」看得到簽章、SmartScreen 顯示發行者；簽署者不同的更新被拒絕。
