# 拾音 Shiyin：任務

> 只列還沒完成的任務。做完、照「驗證」實際跑過，就從這裡刪掉，跑了什麼、結果如何寫在 commit 訊息。
> 舊的任務和驗證紀錄都在 git：3.4.0 以前 `git show 274516d:docs/tasks.md`（requirements、design 裡的舊任務編號都指那一份）；Windows 版的 W0～W9（含 T-W#）`git show df40135^:docs/tasks.md`；2026-11-29 整理前（等使用者在真的電腦上點、等回報者回覆的那些）`git show 8610f80:docs/tasks.md`。
>
> - `[ ]` 還沒做；`[~]` 程式完成，剩下的驗證要等使用者
> - 新任務照 SDD：先寫進 `requirements.md`、改 `design.md`，再加到這裡
> - 需求見 `requirements.md`，設計見 `design.md`（以下簡稱 §），Windows 見 `design-windows.md`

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
- [~] **AU2 發布後看統計**：背景下載要等「有這個改動的版本」之後再發一版才會用到。那一版發布後一週，看匿名統計的版本分布：最新版的比例比以前（6.0.0 時 81～84% 在 5.5.3 以上）高、`failedDownload` 沒有暴增。

## 一鍵加到更多 AI 工具（R170，design §143，D278）

- [~] **MC4 在真的工具裡用得到**：Cursor（Grok Build）、VS Code 的 Copilot 列得出拾音、問得出這週的會議（要使用者開他的工具）。

## 編輯過的會議、草稿紀錄（R107.12，design §81、§21.3，2026-12-24 檢查時發現；ED1、ED2 很少遇到）

- [ ] **ED1 別台編輯過、錄音同步過來之後的重試**：雲端紀錄、iCloud 換掉這台的錄音時（`setCloudAudioFile`，Windows 同名），這台失敗的轉錄工作還記著換掉之前的伺服器 id、「只轉到第幾秒」，按「重試」會拿回編輯前那一份。做法：在同一個交易裡做 `forgetTranscriptions`，伺服器上那份請它刪掉。驗證：假的雲端紀錄（`fake-cloud-server.py --records`）兩台登入同一個帳號，一台轉錄失敗、另一台剪過，同步之後按「重試」，逐字稿是剪過那份的長度。
- [ ] **ED2 還原時放回會議語言、分享的連結**：編輯後重新轉錄，整場確認語言（R166.3）換掉的語言還原後還留著；合併時清掉的 `shared_id` 也沒放回去。做法：`EditSnapshot` 加這兩個選填的欄位（舊的快照沒有就不動），標準答案跟著改。驗證：`db/` 的還原步驟，還原後語言和 `shared_id` 跟編輯前一樣。
- [ ] **ED3 草稿紀錄蓋住「轉錄失敗」**：錄音停止後先排轉錄、再排草稿紀錄（§21.3），清單和會議頁的狀態只看最後一個主要工作（`latestJob`），轉錄失敗時最後一個是草稿，看起來像做完了、沒有「重試」，上面還寫「正式轉錄完成後會自動更新」。做法：狀態用的那個工作跳過草稿（`meetingRows`、`meetingRow`、`latestJob` 三處一起，草稿在跑的時候照舊顯示整理中），四個平台、標準答案一起改。驗證：3 分鐘以上的錄音、轉錄弄失敗、草稿整理好，清單和會議頁都是「轉錄失敗」，按「重試」轉好之後照舊整理。

## Windows 編輯會議換錄音，很少遇到的（R107.13，design-windows §11.40，2026-12-24 檢查 6.4.1 時發現）

- [ ] **WE1 換到一半停下來、之後剛好又遇到別的事**：都要編輯時錄音檔搬不動或 app 剛好被關掉才會開始。(a) 資料庫改好、新的錄音沒放好，這場沒有錄音、編輯前的只剩 `audio\edits\` 那份，30 天到期照樣刪掉（`PurgeExpiredEdits`）；(b) 編輯前的還在 `audio\` 原位時，雲端同步下載別台改過的錄音來換，直接刪掉它（`AppController.Cloud.cs`，要跟 `ReplaceAudio` 同一個判斷）；(c) 還原時編輯前的搬不回來，雲端存成編輯前的逐字稿配編輯過的錄音，搬回來後沒有標成要上傳（`FinishRestore`）；(d) 分成兩場時後半的錄音最後才放，前面搬檔失敗那場就沒有錄音；(e) 公司規定刪錄音時 `audio\edits\` 的檔刪不掉，紀錄照樣刪掉，檔案留到會議永久刪除（`CompanyPolicy`）；(f) 雲端換內容時沒有避開正在套用編輯的那場（`MainWindow` 的 `AudioInUse`，Mac 有）。驗證：`MeetingEditTests` 每一種各停一次，編輯前的錄音都在。

## 沒有音效裝置的 Windows 電腦（design-windows §2，2026-12-24 量播放器時發現，6.4.0 就有）

- [ ] **WA1 點會議、換會議時畫面停約兩秒**：沒接喇叭、耳機的桌機上，`MediaPlayer` 換來源要等裝置失敗才回來。虛擬機（沒有音效裝置）量到 1.8～2.8 秒，每種格式都一樣；有喇叭的電腦還沒量。做法：`Player.Ready` 先看有沒有輸出裝置，沒有就不給來源，接上裝置後按播放時再給。驗證：虛擬機連點五場會議，每次不到 0.5 秒。

## Windows 壓縮完刪不掉原本的 wav（M§6.4，2026-12-24 發現，6.4.0 就有）

- [ ] **WC1 停在會議頁時，壓縮完 wav 還留著**：播放器放「麥克風＋電腦聲音」的錄音時一直開著 wav（`MixedAudioSource`，虛擬機量過：開著時刪除會失敗、放掉就刪得掉），`JobRunner.Compress` 先刪檔才發 `AudioReplaced`，刪不掉只寫一行 log，之後沒有地方再清，會議永久刪除時也只刪 m4a。做法：先發 `AudioReplaced` 讓播放器換檔，再照 `DeleteWithRetry` 重試；以前留下來的（同一個 id 已經有壓好的 m4a）啟動時怎麼清，先確認 m4a 完整再刪。驗證：虛擬機 `record-sim` 雙聲道、停在那一場等壓縮做完，`audio\` 只剩 m4a。

## 等使用者決定

- [ ] **Windows 的程式碼簽章**（design-windows §14.1）：要不要用自己的名義申請 SignPath Foundation 的免費簽章（申請下來前 SmartScreen 顯示「不明的發行者」）；申請下來後 CI 簽安裝檔，更新加上「新版的簽署者跟目前的相同」（§14.2）。驗證：下載的安裝檔「內容 → 數位簽章」看得到簽章、SmartScreen 顯示發行者；簽署者不同的更新被拒絕。
