# 拾音 Shiyin：任務

> 只列還沒完成的任務。做完、照「驗證」實際跑過，就從這裡刪掉，跑了什麼、結果如何寫在 commit 訊息。
> 舊的任務和驗證紀錄都在 git：3.4.0 以前 `git show 274516d:docs/tasks.md`（requirements、design 裡的舊任務編號都指那一份）；Windows 版的 W0～W9（含 T-W#）`git show df40135^:docs/tasks.md`；2026-11-29 整理前（等使用者在真的電腦上點、等回報者回覆的那些）`git show 8610f80:docs/tasks.md`。
>
> - `[ ]` 還沒做；`[~]` 程式完成，剩下的驗證要等使用者
> - 新任務照 SDD：先寫進 `requirements.md`、改 `design.md`，再加到這裡
> - 需求見 `requirements.md`，設計見 `design.md`（以下簡稱 §），Windows 見 `design-windows.md`

## 內容的寬度跟著視窗（R175，design §147、design-windows §11.93）

Mac、Windows 做完、驗過。

- [ ] **PW7 Windows「整理中」的橫幅在窄視窗、英文時字被切掉**（原本就有，design-windows §11.94 同一類）：`DetailView.StatusBanner` 整理中、輔助工作那兩列的說明還是橫的 `Ui.Row`（StackPanel 給無限寬、不換行），英文「Revising the meeting notes with … based on your answers…」在視窗窄於 930 左右時被切掉、沒有刪節號。改成 `new ShrinkRow(10, 1, 轉圈, 字)`。順便：`BannerPanel` 判斷放不放得下時留 1 點（同 `ShrinkRow.WidthSlack`，縮放不是 100% 時說明可能多折一行）。驗證：虛擬機英文介面、視窗 900 寬，用假的整理伺服器（`fake-llm-server.py` 加延遲）讓一場停在整理中，截圖看說明換行、「Cancel」完整；150% 縮放再看一次。
- [ ] **PW2 iPhone、iPad 合 main 時**：`Views/PageColumn.swift` 加進共用的原始碼清單；iPad 的閱讀寬度 820 裡，紀錄、逐字稿、提問原本自己再收到 680／760、靠左，合進來之後會填滿；`.environment(\.textScale, 1)` 搬進 `MeetingTop` 裡面了，iPhone 自己包 `MeetingTop` 的地方如果另外設倍率要一起看；最外層要不要加 `pageColumnSpace()`（iPad 沒有一直顯示的捲軸，不加就是照舊置中）。驗證：13 吋橫放截紀錄、逐字稿、提問，`PadLayoutTests` 通過；iPhone 跟原本一樣。

## 介面一致性（R160，design §135、design-windows §11.82）

- [~] **UX 剩下測試環境做不出來的**（Mac、Windows 其他的都在真的 app 上按過，見 2026-12-10 的提交說明）：分享彈窗的「誰打得開」「有效期限」「改期限」（要登入有分享的伺服器）；「與我分享」選到時按 Delete、Return 不會動到資料夾（要有別人分享的會議）。

## 拾音雲端（R136、R137，design §109、design-windows §11.67）

Mac、Windows 的帳號（拾音雲端／公司的伺服器／只用這台電腦）、方案和用量、額度用完、分享的密碼連結和只能看都做完了，接假的雲端（`scripts/dev/fake-cloud-server.py`）驗過；6.1.0（2026-12-14）電腦版開放（R136.12），剩 Windows 接真的雲端登入。

- [~] **CA7 Windows 接真的拾音雲端登入**（2026-12-14 6.1.0 打開雲端時 Mac 走完了：引導、舊用戶彈窗、帳號和用量、雲端轉錄和整理、分享、從連結匯入；Windows 虛擬機只驗了引導的雲端可以按、舊用戶彈窗跳一次，沒有瀏覽器登不進去）。驗證：有瀏覽器的 Windows（或虛擬機裝瀏覽器）登入拾音雲端，帳號頁的方案和用量、雲端轉錄一段、雲端整理、分享和從連結匯入各一次。

## 使用說明、官網

- [~] **IW1 官網的 iPhone 版**（W17、website.md §22）：程式做完、本機驗過（§22.8：連網和離線建置、三種語言、桌機和手機、深淺色、iPhone 訪客的首屏切換；頁首改成平台並排和 ☰ 選單、全站 320～1440 寬沒有橫向捲動）。剩下：App Store Connect 的行銷網址、支援網址改成 `/iphone/`、`/guides/iphone/`（下次送審時）；QR code 用手機掃一次；要分來源統計時 `/download/iphone` 加 `pt`、`ct`。

## 官網：定位、比較、準確度（W18、W19，website.md §23、§24）

- [ ] **W18a 定位文案**：首頁第一屏第二行、功能順序、Windows 頁開頭、企業版頁開頭、README 第一段，照 §23 的順序寫草稿給使用者看，同意後改 `content.mjs`（中英日）。驗證：本機預覽中英日、桌機和手機截圖。
- [ ] **W18b 比較文章更新**（中、英）：照 §23 加產品、用 2026-12-08 重新查證的資料，每一格附來源和日期。驗證：連結都打得開、`node site/build.mjs` 通過。
- [ ] **W19 準確度頁**：先跟使用者定測試資料（來源、授權），跑 `asr-eval.py`，寫中英兩篇。驗證：數字跑兩次一樣、頁面附重現方法。

## Windows 的 Claude Desktop 是 MSIX 套件（2026-12-10 做 R158 時發現）

- [ ] **CD1 「加到 Claude Desktop」寫到 MSIX 版讀得到的設定檔**（design-windows §11.12）：MSIX 版的 Claude Desktop 讀的是 `%LOCALAPPDATA%\Packages\Claude_<代號>\LocalCache\Roaming\Claude\claude_desktop_config.json`（AppData 被導向），拾音寫的 `%APPDATA%\Claude\…` 它可能看不到，加了也沒作用。要先確認：找得到 `Packages\Claude_*` 時寫那一份（兩份都寫？），找不到時照舊。驗證：裝 MSIX 版 Claude Desktop 的 Windows（虛擬機要先能下載安裝），按「加到 Claude Desktop」後重開 Claude Desktop，看得到拾音的工具、讀得到會議；寫入的工具照 §11.80 被擋下並回原因。
  - 讀的路徑也要看（5.9.0 發版前的 code review）：拾音沒開著（沒有 -wal、-shm）時 `OpenReadOnly` 會改用可寫的連線，在 MSIX 的程序裡新建的 -shm 會被導到套件自己的資料夾，之後拾音開著時 AI 工具用的是另一份 -shm，可能讀不到最新的內容。有套件身分時改成不建檔的開法（例如 `immutable=1`，只在沒有 -wal 時用），在 MSIX 版 Claude Desktop 叫起來的情況驗。

## 穩定期（2026-12-08 使用者選：接下來 1～2 版只修 bug、補回歸測試）

- [ ] **RG1 Windows 回歸測試腳本**：同 design §130 的步驟，在虛擬機用 `ctl.sh`、`uia.sh` 走一遍，查資料庫和 state。驗證：連跑兩次全過、跑完虛擬機的測試資料清乾淨。
- [ ] **PF1 Windows 播放中捲走就不跟**（R20.3.2、design §21.12；2026-12-14 GitHub #62 Mac 先做了）：Windows 的 `TranscriptTab.Follow` 每換一段就捲過去，使用者往前、往後看時一樣會被拉回來。換段時上一段、這一段都不在畫面上就不捲，右下角「回到播放位置」；跳過去的照樣捲。驗證：虛擬機播放長會議（`record-sim` 錄的或示範資料），捲走後不再被拉回、按「回到播放位置」和在時間軸點別的位置都恢復跟（`uia.sh`、`shot.sh`）。
- [~] **PF2 逐字稿捲動**（R20.3.4、design §141、GitHub #66）：找到主因（滑鼠停在內容上捲時整個視窗一直重新排版）、修好、量過。還差使用者用真的觸控板在長會議的逐字稿、紀錄、側欄捲一次：順、捲動中不出現「⋯」、停下來出現在游標底下那一列。
- [ ] **RG2 Mac 回歸測試補涵蓋**：編輯會議資訊（真的表單）、「+N」選單、段落拷貝（右鍵）、匯出 PDF／Word、會議連結。驗證：`scripts/dev/smoke.sh` 全過、不碰使用者的資料和設定。

## 從網址匯入的整理（5.8.0 發版前的 code review，不影響使用）

- [ ] **MI6 下載的狀態不要借用轉錄的**（design §131.5）：下載用的是 `MeetingStatus.transcribing／queued／cancelled`，側欄、會議頁、選單列、Windows 的 DetailView、MeetingDetail 各自再看 `latestJob?.kind == .download` 改字和按鈕，新的畫面很容易漏。改成自己的 `.downloading`（或狀態帶工作種類），兩邊一起；`LinkImport.resolveMedia` 的進度節流跟 `JobRunner.progressReporter` 重複，一起抽成共用的。驗證：smoke.sh、從網址匯入的下載中、排隊、取消、失敗四種狀態在側欄、會議頁、選單列的字和按鈕跟改之前一樣（截圖比對），Windows 測試全過。

## 架構整理（2026-12-01 對整個專案的審查）

三路審查（Mac 的狀態和畫面、Mac 的流程和服務、Windows）核對後的結論。第一批修正已經做完（見 commit「架構審查的修正（第一批）」、design §20.12、§20.13、design-windows §6）。
主幹是清楚的（選取 → `detail` → 局部重讀；工作佇列；兩邊靠標準答案對齊），問題集中在：生命週期的邊界（結束、取消、登出）、同一個事實存好幾份、主執行緒上的重工作、幾個太大的檔案、Mac 沒有單元測試。
不動的：清單／選取／目前會議那一群互相 `didSet` 的狀態、`FloatingMenu`／`sidebarClick`（繞過 List 行為的成果）、提示詞和匯出格式、已經出貨的 migration、Windows 不改成 XAML＋MVVM、不開測試的平行執行、不為了數字去消 `try?`／`assumeIsolated`（逐一看過沒問題）。

順序是先有測試、再搬檔、最後才拆狀態；每一項獨立提交，debug、release 兩種組態都要編（DebugControl 只在 DEBUG）。


- [ ] **AR1 Mac 的單元測試（接著補）**：架構已經有了（design §115：`Tests/ShiyinTests`、`swift test`、標準答案的自我比對、`mac-tests.yml`）。還沒寫的：`ServerTranscriber.parse`／`settings`、`WhisperEngine.prompt`、`QwenEngine.chunks`、`Diarizer.assignNumbering`、`LLMError` 的分類、`Segmenting`、`MCPServer.handle`、`CompanyPolicy`（標準答案的自我比對有帶到其中幾樣）。已經有的：時間和匯入、工作佇列、標準答案的自我比對、`Subprocess`、`NotesCache`、備份、選引擎的規則、設定的預設值、`SearchStore`、`PureLogicTests`（定時停止、編輯會議的時間軸、檔名日期、切段、詞彙順序、校正建議、名字沿用、agy 的輸出）。驗證：`swift test` 全過。第一次在 CI（`mac-tests.yml`）跑時看標準答案的自我比對在 GitHub 的機器上過不過（心智圖、文字辨識可能跟這台 Mac 不同，不同的話那幾個資料夾在 CI 上不比）。
- [~] **AR2 流程的可靠性：Windows 要真機才能試的**（其他的 2026-12-01 都在虛擬機驗過了，見那天的提交說明）：真的拖曳檔案進主視窗、藍牙麥克風的重新連接（#37），虛擬機做不到，要在真的 Windows 電腦上試。
- [ ] **AR5 AppModel 分區（剩下的）**：確認彈窗收成一個 `Confirmation`、搜尋搬成 `SearchStore` 做完了（design §120）。還沒分的：提問（`AskStore`）、詞彙（`GlossaryStore`）、分享（`ShareStore`），匯出那段改成吃 `db` 的 `enum MeetingExport`。這幾樣是整理、不是修正，等那一塊有功能要改時一起做，照 `SearchStore` 的寫法（只認資料庫、AppModel 留別名）。驗證：每個 store 搬完用 shiyinctl 走一次該功能、`swift test`、`dump-golden` 不變。
- [ ] **下次有資料庫結構變更時順便補索引**：`corrections(segment_id)`、`notes_versions(meeting_id)`、`bookmarks(meeting_id)`（design §118.1：現在量不出差別，不單獨為它加 migration）。

## 發布後

- [~] **藍牙耳機實測（GitHub #37，issue 已在 2026-12-01 關閉，回報者再回報會重新打開）**（§50.6）：麥克風改用 IO proc，這台 Mac 能測的都驗過（換預設輸入、別的 app 開關語音處理、改取樣率、換麥克風）。剩 AirPods 這類藍牙耳機：當麥克風錄音、錄音中切換通話模式、拔掉，要使用者或回報者實測。驗證：錄音中選單列的麥克風指示燈不閃、log 沒有一直出現 `microphone interrupted`、錄音檔的麥克風聲道連續。

## 照公司伺服器的設定做（R142、design §114）

- [~] **SM2～SM4 品牌、員工端的資料保留、匯出浮水印**（Mac、Windows）：做完了；剩 Windows 在虛擬機上看一次：設定「帳號」頁的 logo 和公司規定、會議頁的提示條、PDF 的頁尾和斜字（WebView2 的 `@page` 邊界盒）、Word 的頁首頁尾
  - 驗證：虛擬機的 DEBUG 版接 Mac 上的本機伺服器（品牌、保留、浮水印打開），截圖；匯出 PDF、Word 打開看每一頁

## 公司的伺服器用外部服務轉錄（R143、design §116）

- [~] **SM5 帳號頁寫出外部服務**（Mac、Windows）：做完了；剩 Windows 在虛擬機上看一次帳號頁的句子（跟 SM2～SM4 一起）
  - 驗證：虛擬機的 DEBUG 版接 Mac 上的本機伺服器（後台選機房自架或 OpenAI），帳號頁寫「再由伺服器切成小段送到 … 轉錄」；伺服器改回 Breeze、重開設定頁換回原本的句子

## 動態、公告、推播（R146、design §123、design-windows §11.74）

- [~] AC1 Mac：程式和 DEBUG 的驗證做完了（7fd97831）。剩使用者在真的 app 上點一次：鈴鐺打開 popover、點一條打開會議、右鍵刪除、點公告的系統通知打開動態。
- [ ] AC3 iPhone（ios 分支，design-ios）：鈴鐺、動態頁、推播的登記和點開、背景拿公司的公告。驗證：模擬器截圖；真機接雲端 staging 收到推播。
- [~] AC4 伺服器（伺服器專案）：拾音雲端做完、部署到 staging（公告 API、後台發公告、push/devices、APNs 排程送，2026-12-02）；公司的伺服器做完在伺服器專案的 announcements 分支（SR46），合進它的 main 之後用 Mac、Windows 接本機的公司伺服器走一次（伺服器專案的 C47）。
- [~] AC5 Apple 推播的設定：App ID 的推播（Xcode 自動加上）、APNs 金鑰（Key ID 7QUYXG8GZ9，Sandbox & Production、Team Scoped）2026-12-02 建好、放進雲端 staging 的 `.env`（`APNS_KEY_ID`、`APNS_PRIVATE_KEY`），真機收到 staging 發的推播。剩正式的雲端主機建好時，`.env` 也放同一把（.p8 使用者備份在 NAS）。

## 拾音雲端排隊時的方案優先（R167、design §36.3）

- [ ] **Q2 iPhone**（`ios` 分支合 main 之後）：iPhone 共用 `ServerTranscriber`、`MeetingDetailView`、`openCloudPricing`（iOS 打開 App 裡的訂閱），合了就有；`ServerNote` 在 `ios` 分支多了 `needsSignIn`、`cloudOff`，跟這次的 `upgrade` 同一個位置，合的時候兩邊都留。驗證：模擬器接假的雲端（`--plan free`／`pro`），會議頁的說明、「訂閱優先轉錄…」打開訂閱的畫面

## 依語系、語言選更準的轉錄（R166，design §138，D265～D269）

2026-12-17 使用者：「可以針對用戶語系 用不同語言轉錄，讓轉錄更精確 準」；選了簡體預設 Qwen、英文換模型、整場確認語言、粵語和國語自動分辨。英文、粵語的評估 2026-12-17 做完了：英文維持 Breeze（D267）、粵語和國語分不開（D268），兩項都不用改 app。日文、韓文的整句漏掉（R166.6、D269）2026-12-17 修了。使用者定的順序：LA7 → LA1 → LA4 → LA6。評估、GPU 工作一次一個，跑之前看 `audio/recording/` 有沒有在錄音。

- [ ] **LA6 iPhone 配合雲端的整場確認語言**（R166.5，`ios` 分支；Mac、Windows 送引擎偏好 2026-12-17 做完了）：iPhone 送雲端時，會議的 `language_source` 不是 `manual`、設定的自動偵測開著 → 帶 `detectLanguage: true`；狀態回 `detectedFrom` 時會議語言改成 `language`、`language_source = detected`、`detected_from`，會議頁頂部同 Mac 的提示條（「這場聽起來是…」「改回…」✕），「改回」照原本的語言、`manual`、不帶 `detectLanguage` 重新送。雲端那邊等雲端的 session 做 LA6.2（工人整場確認，換 submodule 後）。驗證：iPhone 模擬器接假雲端，回 `detectedFrom` 時出現提示、按「改回」重送且不帶 `detectLanguage`

## 匿名統計記整理工具的設定、「用拾音雲端整理」（R168，design §139、design-windows §11.86、D270）

2026-12-18 統計：有錄音、從沒試過整理的電腦（Windows 31／99、Mac 37／259）分不出是沒設定還是選了不整理；「用拾音雲端整理」的轉換看不到。

- [~] **ST4 發布後看數字**：程式做完（Mac、Windows、worker，2026-12-18 驗過、推上 main）；正式的 D1 已跑 `migrate-summarizer-state.sql`、worker 已部署（2026-12-18，version 957ecf3c，部署後舊版 app 送的照常收進來）；剩跟下一版一起發布
  - 驗證：發布後隔天 `SELECT platform, state_summarizer, COUNT(*) FROM usage_daily WHERE date >= <發布日> AND state_summarizer IS NOT NULL GROUP BY 1, 2` 有值；有錄音、沒拿過紀錄的那些電腦分得出還沒設定、不整理

## 更新在背景下載好、結束時換上（R169，design §142、design-windows §14.2，D277）

- [~] **AU1 Windows 的計量付費連線**：虛擬機上走完了背景下載、「準備好了」、「稍後」後結束換上（沒有自己重開）、「重新開啟並更新」、主視窗收在系統匣時打開才問（2026-12-22）；計量付費連線在虛擬機的有線網路設不了，只有單元測試（`MeteredNetworkAsksFirst`）。驗證：真的 Windows 把 Wi-Fi 設成計量付費連線，自動檢查跳「可以更新了」、沒有先下載。
- [~] **AU2 發布後看統計**：2026-12-28 看過：6.4.0 起 Mac 的 `failedDownload` 在 12/25、12/26 是 44、68 次（平常約 9 次），`checkFailed` 250～310 次，都是闔著的電腦（R169.11 已改）；有下載失敗的 39 台裡 36 台後來下載成功，但只有 12 台換到 6.4.2（要結束拾音才換上，連假沒人關）。還要看：(1) 12/28 起上班日的資料，那 39 台有沒有換上 6.4.2；(2) 有 R169.11 的版本發布後一週，Mac 的 `failedDownload`、`checkFailed` 回到平常、最新版的比例比以前（6.0.0 時 81～84% 在 5.5.3 以上）高；(3) Windows 的計時器如果不算睡眠的時間（design-windows §14.2，沒有實測），每天只開一下的電腦要好幾天才自動檢查一次：看 Windows 新版發布後幾天版本才換過去，比 Mac 慢很多的話把 `RunAutomaticChecks` 改成醒來後補看一次。
- [~] **AU3 沒有網路、睡著（R169.11）只差真的情況**：Mac 的端對端用 DEBUG 的 `updateoffline` 走過（design §142.7），「睡著過」只有單元測試和兩個時鐘的比對；Windows 只有單元測試。驗證：(1) Mac 背景下載中闔上蓋子幾分鐘再打開，紀錄是「update download paused: no network」、`usage.json` 沒有 `failed`；(2) 真的 Windows（沒有裝 WSL、Hyper-V、虛擬機軟體的；有虛擬網卡的電腦本來就會照樣試，design-windows §14.2）關掉 Wi-Fi，自動檢查的紀錄是「update check skipped: offline」，打開後兩分鐘內自己檢查（先寫一行「deferred」跳過一輪）。
- [ ] **AU4 闔著被叫醒時不要從頭下載**（等 AU2 的數字再決定；R169.11 之後剛醒來要連續醒著兩分鐘才試，闔著被叫醒幾秒的不會再試，應該少很多；被叫醒超過兩分鐘的還是會）：12/26 有一台 Mac `started` 10 次、`failed` 10 次——每次被叫醒檢查都成功、下載卻被睡眠切斷，一天從頭下載十次（每次最多 36 MB）。R169.11 之後不記失敗了，但流量照樣花。做法二選一：螢幕關著（`CGDisplayIsAsleep`）時不開始背景下載；或下載改成可以續傳（`Range`）。驗證：闔著蓋子過夜，伺服器紀錄裡 DMG 的請求不超過一次。

## 一鍵加到更多 AI 工具（R170，design §143，D278）

- [~] **MC4 在真的工具裡用得到**：Cursor（Grok Build）、VS Code 的 Copilot 列得出拾音、問得出這週的會議（要使用者開他的工具）。

## API key 貼錯家的提醒（R173，design §145，D284）

Mac、Windows 做完了。

- [ ] **KH1 iPhone、Android**（R173.7）：iPhone（`ios` 分支合 main 之後）`ProviderSettings`、`OnboardingView` 是同一份程式，合了就有，在手機寬度看提示的折行。Android（`android` 分支）的整理工具頁照 §145 的表和三句話做（表抄一份，測試比對 Mac 的 `Notes/APIKeyHint.swift`）。驗證：模擬器上貼假的 key 截圖（對不上有提示、貼對沒有、認不出沒有），深淺色。

## 轉得慢時推薦雲端、「先不用」不等於「不整理」、免費方案一場 60 分鐘（R176～R178，design §148、design-windows §11.95）

- [ ] **CS0a 免費方案一場 60 分鐘：伺服器**（R178.1、R178.2，雲端 session，design §148.5）：先記下改之前的數字（每週新訂閱分 iPhone 和網頁、免費用掉的分鐘、GPUtw 花費、用完每月額度的人數），再改 staging、正式。驗證：staging 用免費帳號送 59 分鐘的收、61 分鐘的回 403 `maxMeetingMinutes`、`max` 是 60；Standard、Pro 不變；正式的方案頁看到 60。
- [ ] **CS0b 免費方案一場 60 分鐘：官網和假雲端**（R178.3，CS0a 上正式之後）。驗證：`node site/build.mjs` 過；三種語言加簡體的方案頁、使用說明都是 1 小時，搜不到舊的 30 分鐘；手機寬度的卡片和比較表沒有跑版。
- [ ] **CS1 會議頁的「不整理」不再是死路**（R177.3～R177.5，Mac、Windows）。驗證：兩邊 DEBUG 版設成不整理，會議頁有「設定整理工具」「用拾音雲端整理」，按了照 R148 的確認走；登入公司時沒有雲端那顆。
- [ ] **CS2 引導的「先不用」和雲端選項**（R177.1、R177.2，Mac、Windows）。驗證：當成沒有 CLI（Mac `-debugNoCLI YES`、Windows `--set debugNoCli=YES`、暫存的 `SHIYIN_HOME`）點 ChatGPT → 不會自己跳瀏覽器 → 先不用 → 完成，設定沒有值、會議頁是「還沒設定整理工具」；點「不整理，只要逐字稿」才是不整理；有 CLI 時點「先不用」照舊是不整理。
- [ ] **CS3 雲端的 API**（雲端 session，design §148.4）：`account`、`info` 多方案的上限。驗證：staging 回得出來；假雲端同步加。
- [ ] **CS4 判斷和換過去**（R176.1～R176.8，Windows，要 CS3）。驗證：design-windows §11.95 的測試和虛擬機走法。
- [ ] **CS5 引導的說明**（R176.9，Windows）。驗證：虛擬機 `--set debugIntel=YES` 有那一行、NVIDIA 沒有。
- [ ] **CS6 匿名統計和隱私權政策**（R176.10）：先跑 migration、部署 worker（使用者跑），再發版；官網 `legal.mjs` 三種語言（統計多的兩種、轉得慢時會問拾音雲端的方案上限）、app 的「詳細…」。驗證：假的統計伺服器收得到、舊版送的照樣收。
- [ ] **CS7 發布後看成效**（發布後三週）：照 2026-12-28 的分組，比 Windows 新電腦第 2～3 週還在錄的比例（基準 55／156＝35%）、推薦出現 → 按下 → 確認 → 換過去各多少，再決定 Mac 要不要做。同時照 design §148.5 比免費方案改上限前後的訂閱和用量（CS0a 記的數字）。

## 同步少見的情況（6.4.2 發版前的審查，design §117.4、§124.7；要好幾件事剛好一起發生）

- [ ] **SY1 雲端紀錄和 iCloud 都開、三台**（Mac）：這台先套用 iCloud 上剪過的（錄音還在下載），又從雲端紀錄拉到另一台比較晚的完整版，iCloud 那一列還是等著下載，之後完整的逐字稿配到剪過的錄音。改法：照一邊套用、結果不是等著下載時，同一個交易把別的帳號的 `pending` 清掉。驗證：`CloudRecordsTests` 兩個帳號，改之前會紅。
- [ ] **SY2 同樣兩邊都開**（Mac）：剪過的錄音還在下載時改標題，雲端紀錄先推了「剪過的逐字稿＋沿用舊的錄音」，下載好之後檔名沒變、不會再傳。改法：`setCloudAudioFile` 把 `audio_sha` 不同的別的帳號標成要上傳。驗證：同上，會議要真的有錄音檔（現有的測試沒有，測不到）。
- [ ] **SY3 匯入的 wav 轉錄成功前沒有長度**（Mac、Windows、iPhone）：`sameRecording` 拿 0 秒比，判成不是同一份錄音，合併時不留這台的逐字稿。改法：有一邊沒有長度時量檔案，不當成 0 秒。驗證：兩邊各一個測試。
- [ ] **SY4 Windows 一場的錄音下載失敗就停下整輪**：`CloudRecords.DownloadAudio` 丟出來，後面的場都不下載；Mac 三次之後跳過那一場、列在側欄。改成同 Mac。驗證：假伺服器讓其中一場一直 500，其他場照樣下載好。
- [ ] **SY5 編輯停在一半的原始錄音過了 30 天也留著**（R107.13 最後一句，Mac、iPhone）：Windows 有（`OnlyRecording`），Mac、iPhone 到期就刪。要剛好在兩次搬檔之間被關掉、30 天內又沒有還原才會遇到。驗證：`MeetingEditTests` 做出搬到一半的樣子、過期，檔案還在。
- [ ] **SY6 Windows 匯出視窗的「錄音在雲端」不會更新**：正在下載了還寫「下載」，下載好也要關掉重開（`Dialogs.cs` 的 `CloudAudioRow`）；分享視窗、Mac 都會。改成同 `ShareDialog.CloudAudioRow`。驗證：虛擬機打開匯出、按「下載」，看它換成下載中、再變成可以選。
- [ ] **SY7 登出之後還是帶剪之前的錄音**（Mac、Windows、iPhone）：別台剪過、新的錄音還沒下載好就登出或關掉同步，分享、匯出照樣帶這台舊的（`audioOutdated` 只看登入中的帳號，design §117.4 現在這樣定，不然登出後這場的錄音永遠不能用）。要決定：照舊、擋住，或匯出前先問。

## 等使用者決定

- [ ] **Windows 的程式碼簽章**（design-windows §14.1）：要不要用自己的名義申請 SignPath Foundation 的免費簽章（申請下來前 SmartScreen 顯示「不明的發行者」）；申請下來後 CI 簽安裝檔，更新加上「新版的簽署者跟目前的相同」（§14.2）。驗證：下載的安裝檔「內容 → 數位簽章」看得到簽章、SmartScreen 顯示發行者；簽署者不同的更新被拒絕。
