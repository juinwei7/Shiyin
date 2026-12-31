# 拾音官網：需求與設計（已上線 https://shiyin.weibuilds.com）

## 需求

使用者要讓拾音更產品化：有一個正式的官網介紹產品、提供下載、列出每次更新的內容，並且推上 GitHub 後自動部署到 Cloudflare。

給誰看：
- **主要**：在 Mac 上工作、開會講台灣中文夾英文（或日文）、在意會議內容不外流的人。例如 PM、工程師、顧問、公司不允許雲端錄音機器人的人。
- **次要**：在 Threads、社群看到分享點進來的人，先要在 10 秒內看懂「這是什麼、跟別的有什麼不一樣、能不能用」。

網站要做到的事（依重要性）：

- W1 一眼看懂：首頁第一屏就要說清楚「Mac 上的會議紀錄 app，錄音不出電腦，每一條紀錄都點得回原話」，並且可以直接下載。
- W2 說清楚跟其他工具哪裡不同：錄音留在本機、台灣中文夾英文、AI 會標出它沒把握的地方、用你已經有的 Claude 或 ChatGPT 訂閱。
- W3 下載：按鈕永遠指向最新版的 DMG；旁邊寫清楚系統需求（macOS 26、Apple Silicon）和第一次打開要怎麼做（§6.2：6.0.0 起經過 Apple 公證，macOS 問要不要打開時按「打開」就好）。
- W4 版本說明：每一版的更新內容，最新的在最上面。**發布新版後自動出現在網站上，不用另外改網站。**
- W5 隱私說明：哪些東西留在這台 Mac、哪些文字會送到你選的整理工具，講清楚。登入公司的企業伺服器時錄音、逐字稿送到哪裡另寫一段（R52.1，Mac 首頁和 Windows 頁共用）。
- W6 繁體中文、英文、日文三種語言，預設繁體中文；頁首用下拉選單切換。app 介面有繁中、簡中、英文（日本的 macOS 會顯示英文），會議可以是中英日文，所以日文版要寫清楚介面是英文。
- W7 自動部署：推到 main（改了網站）或發布新版時，自動部署到 Cloudflare Pages，不用手動上傳。
- W8 分享出去好看：在 Threads、Facebook、LINE 貼連結時有標題、說明和預覽圖。
- W9 基本品質：手機也能看、鍵盤可以操作、開啟速度快、不用 cookie（只有拾音雲端的網頁登入時用，§4.12）、不追蹤訪客。白、黑兩個主題，跟著瀏覽器的深淺色自動換（W23）。
- W10 首屏的示範：第一屏左邊是標題和下載，右邊是重刻的拾音視窗（視窗窄的時候上下排、畫成一台筆電，§29.2）：一打開會議正在錄，講完停下來，紀錄自己寫好（§29.2）；按「看它怎麼做出來的」從錄音、草稿、正式版（說話者名字）、待確認演到提問，演完可以自己點（§10）。看的人不用下載，就知道錄完會得到什麼、時間點、待確認和提問怎麼用。**app 加了看得到的新功能，示範要跟著補**（§10.1）。
- W11 GitHub 數據：累計下載次數寫在下載區的說明裡，GitHub 星星數在點星的按鈕上（第一屏、下載區），讓準備下載的人知道已經有人在用（§11）。
- W12 鼓勵點星：讓喜歡拾音的人容易到 GitHub 點星，增加星星數（§12）。不在官網代替使用者登入 GitHub 點星、不用「點星才能下載」「點星送東西」這類做法。
- W13 不放贊助、捐款（requirements R13.3，§13）：官網和它連到的 README、GitHub 都沒有贊助、捐款、打賞的連結或文字。
- W14 搜尋和 AI 找得到：在 Google、Bing 搜「會議記錄 app」「逐字稿」「本機轉錄」這類詞，以及在 ChatGPT、Perplexity、Gemini 問「Mac 上推薦的會議記錄工具」時，拾音要出現、被引用（§14）。要量得到成效：Search Console 的曝光、點擊、收錄數，和固定一組問題問 AI 的被提到次數。不用買連結、不灌評論、不寫假的比較。
- W15 介紹影片：首頁放一支短的介紹影片，沒時間玩示範的人看完就知道拾音在做什麼（§15）。中文首頁是 24 秒的「開完會，紀錄就寫好了」，英文、日文首頁是 52 秒的英文版。
- W16 企業版的洽詢：想在公司導入企業伺服器的人知道找誰（§17）。只放信箱，不放價格、表單（2026-11-26 使用者評估收費時決定先測有沒有公司來問）。
- W17 iPhone 版（2026-12-07，§22）：官網可以下載 iPhone 版（App Store），有自己的介紹頁；講清楚 iPhone 版的轉錄、整理在伺服器做（跟電腦版不同），法律頁、方案頁、指南跟著補。
- W18 定位（2026-12-08，§23）：官網講清楚拾音的特點（Mac 和 Windows 都在自己的電腦上處理、台灣華語和中英夾雜、每一條都能回到原話查證和待確認、公司可以自架），比較文章用重新查證過的資料更新。
- W19 準確度（2026-12-08，§24）：公開拾音各轉錄引擎在台灣華語、中英夾雜、粵語、日文的錯字率和測試方法，換模型時更新。
- W20 讓人想付費（2026-12-17，§25）：方案頁、個人頁、結帳頁要讓看的人看懂拾音雲端值多少、放心付款；登入後頁首看得到自己的帳號。只用真的數字，不做假稀缺、倒數計時、預設勾選這類手法。
- W21 手機看得清楚、常用的事做得到（2026-12-22 使用者：「官網自我迭代 優化UIUX & 功能 ＆ 風格」「自行盤點用戶可能會喜歡的」，§26）：從社群點進來的人多半用手機，首屏示範和畫出來的圖要在手機上讀得到、不裁掉；手機上看到的人可以把下載連結傳到電腦；找得到某個功能是哪一版加的、訂閱更新；方案不知道選哪個時有建議；隱私一眼看懂什麼留在電腦。
- W22 右邊的小精靈（2026-12-28 使用者：「右邊的小精靈 贈送20天的會員」，§28）：一隻可愛的小精靈躲在畫面右邊，點了送 20 天的拾音雲端會員，讓第一次來的人有理由試用。不自動彈出、不蓋住內容、不追蹤誰點了；送的東西照後台設的寫，結束了、兌滿了就不出現（不寫假的期限和名額，同 W20）。
- W23 全站換新的外觀（2026-12-28～29，§29）：使用者看了原本的官網說「綠綠的 感覺ai味道偏重」「可能要大改」，看過新的首頁之後「可 包含win ios 全部一起改」「全部做完給我看 包含會員相關 都要完整」。每一頁（首頁、Windows、iPhone、方案、企業版、版本說明、指南、法律頁、拾音雲端的每一個網頁、分享的會議、404、分享預覽圖）都是同一套：大標題、真的產品畫面放大，一段只講一件事。跟著瀏覽器的深淺色，白主題白底黑字、黑主題黑底白字，每一頁都有（2026-12-29 使用者：「根據瀏覽器色系 會有 黑主題 白主題」）；一塊一塊的底要一眼看得出來（同一天：「背景顏色過於相似」「看不出來有背景」）。不要樣板感：青瓷綠、標題上的小標籤、打勾清單、一排數字、一樣的圓角卡片、每一段都淡入、一段灰底一段白底交替。
- W24 新外觀的搜尋和 AI（2026-12-29 使用者：「官網大改版 一樣做seo geo優化」，§30）：換了外觀之後，搜尋引擎和 AI 讀到的內容要跟現在的產品一致（iPhone 版、拾音雲端、Windows），每一頁的主要內容要多過目錄，比較文章用當天重新查證的資料。

| 頁面 | 網址 | 內容 |
|---|---|---|
| 首頁 | `/`、`/en/`、`/ja/` | 一句話和旁邊的示範、一條聲音、開會時的幾張圖、詞彙、整理工具、隱私、影片、還有這些、下載、常見問題（§29） |
| 版本說明 | `/changelog/`、`/en/changelog/`、`/ja/changelog/` | 每一版的更新內容，附發布日期和下載連結（日文版顯示英文的更新內容） |
| 下載 | `/download`、`/download/windows`、`/download/windows-arm64` | 直接轉到最新版的 DMG、Windows 的 x64、ARM64 安裝檔（固定的版本，§7），給 README、社群貼文用的固定連結 |
| Discord | `/discord` | 轉到 Discord 社群的邀請連結（`content.mjs` 的 `DISCORD`，永久的邀請）；頁尾「資源」那一欄連這裡 |
| Windows 版 | `/windows/`、`/en/windows/`、`/ja/windows/` | Windows 版的介紹、需求、下載和安裝步驟（§16） |
| iPhone 版 | `/iphone/`、`/en/iphone/`、`/ja/iphone/` | iPhone 版的介紹、轉錄在哪裡做、方案、下載（App Store）和開始用的步驟（§22） |
| 方案 | `/pricing/`、`/en/pricing/`、`/ja/pricing/` | 拾音雲端的三個方案、比較、保證、常見問題（§25.2） |
| 企業版 | `/enterprise/`、`/en/enterprise/`、`/ja/enterprise/` | 公司自己架的拾音伺服器（§18） |
| 指南 | `/guides/`、`/guides/<slug>/`（英文、日文加 `/en`、`/ja`） | 教學和比較（§14.2）、說明文件（§19） |
| 法律頁 | `/privacy/`、`/terms/`、`/refund/`、`/cookies/`（三種語言） | 隱私權政策、使用條款、退款政策、Cookie 政策（§4.12） |
| 拾音雲端的網頁 | `/signin/`、`/account/…`、`/checkout/`、`/s/`、`/shares/`、`/redeem/`（三種語言） | 登入、會員中心、結帳、分享的會議、兌換碼（§20） |
| 找不到頁面 | 404 | 說明找不到，給回首頁和版本說明的連結 |

不做：
- 部落格（有「指南」，§14.2：只寫回答具體問題的教學和比較，不寫動態、心得文）、留言、電子報訂閱
- 網站分析（可以之後加 Cloudflare Web Analytics，它不用 cookie）

## 4. 文案和共同的規矩

樣子（顏色、字、版面、動畫）照 §29；這一節是不管樣子怎麼換都要守的。

- 首頁的標題（`<h1>`，搜尋看的）：**Mac 上的會議紀錄 app**，英文 **A meeting-notes app for your Mac**，日文 **Mac の議事録アプリ**。畫面上的大字是標語「專心開會，紀錄交給拾音。」（英文 Focus on the meeting. Shiyin takes the notes.、日文 会議に集中。議事録は拾音に。），標題放在它下面那一段的開頭（§14.3）。
- 講清楚做什麼，不堆形容詞，不寫「革命性」「無縫」這種字；跟 app 用同樣的詞（「整理工具」「待確認」「逐字稿」「標記重點」）。
- 一段只講一件事：標題一句話，說明最多兩句。細節放指南（§19），旁邊一個連結。
- 標題上面不放小標籤，不用中黑點串接，連結後面不加「→」「›」。數字編號只用在真的有順序的步驟。
- 只寫查得到、量過的事，別人的數字附來源。「免費、開源」「錄音不出電腦」只寫在 Mac、Windows 旁邊（§22）。
- 沒有 JavaScript 時內容都看得到：語言切換是連結，選單、常見問題用 `<details>`。
- 改版、拿掉任何一段之前，先對一次上面的 W1～W23，每一條還在才算完成。

### 4.4 版本說明頁

最新的在最上面。每一版：「拾音 3.2.0」、發布日期、（最新版）下載連結、GitHub Release 連結；有副標就放副標，再列每一條。每一版有自己的錨點（`#v3.2.0`），首頁和 app 都可以直接連過來。搜尋、月份清單、只列最新 10 版見 §26.2，樣子見 §29.13。

### 4.12 頁首、公告列、頁尾、法律頁

- 頁首：固定在上方、高 52、半透明（`backdrop-filter`），捲動後加一條細線；導覽和窄螢幕的 ☰ 選單見 §22.2，登入狀態見 §25.3。
- 頂部公告列：頁首上面一細條，「拾音 5.5.0：<Release 標題冒號後面那段>」連到版本說明的那一版；跟著最新的 Mac Release 自動換，不用手動改。可以關掉（記在 localStorage，換了版本再出現；沒有 JavaScript 時一直顯示）。
- 首屏自動判斷平台（`platform.js`）：首頁用 Windows 的訪客，首屏的按鈕換成「免費下載 Windows 版」（連到 Windows 頁的下載區，那裡有 Windows 的需求和 SmartScreen 的步驟），標題、小字、旁邊兩個平台的連結跟著換；用 iPhone 的訪客換成 App Store（§22.2）。**Windows 頁用 Mac 看也不換**（2026-12-29 起）：走到那一頁的人要的就是 Windows 版，旁邊有「Mac 版」。沒有 JavaScript、判斷不出來時照原本的。
- 頁尾：品牌一句（「個人開發的會議紀錄 app。Mac、Windows 版開源。」）和四欄（產品：功能、下載、Windows 版、iPhone 版、企業版、方案、版本說明；資源：指南、教學文章、GitHub、Discord、回報問題；關於：隱私權政策、使用條款、退款政策、Cookie 政策、授權（AGPL-3.0）、聯絡我們、Wei Builds；語言），最下面一行「© 2026 拾音 Shiyin」。
- 隱私權政策（`/privacy/`）、使用條款（`/terms/`）、退款政策（`/refund/`）、Cookie 政策（`/cookies/`，2026-12-02 使用者要的）：三種語言，照 app 和網站實際的做法寫（`site/src/legal.mjs`）；條款是草稿，法律用語由使用者確認。上面有這一頁的段落清單。
  - Cookie 政策：網站本身不用 cookie；拾音雲端的網頁只用登入和安全必要的（`__Host-shiyin` 7 天、Google／Apple 登入時的幾個 15 分鐘內刪、`shiyin-restore` 15 分鐘、`shiyin-unlock-…` 12 小時，名稱和期限照雲端 api 的程式），結帳頁的 Paddle、Cloudflare 的安全 cookie 照它們的政策。都是必要的，所以**不放 cookie 同意的視窗**；之後加了分析、廣告的 cookie 才要加。雲端的 api 加了新的 cookie 要跟著改這一頁。
  - 拾音雲端（2026-12-01，使用者看過中文草稿）：使用條款寫提供者 CHUN WEI CHANG（個人、臺灣）、Paddle 是賣方、自動續訂、取消、換方案、調價和停止服務前 30 天通知、合理使用、可用性、刪帳號；隱私權政策寫雲端收到哪些資料、留多久（錄音和結果最多 2 天、整理的內容不存、IP 90 天、log 14 天、刪帳號 60 天內可以復原）、交給誰（Google、Cloudflare、GPUtw、AI 服務、Paddle）；退款政策：第一次付款 7 天內寫信全額退款，續訂和升級的差額不退。

## 6. 技術

- **不用框架，一支沒有相依套件的 Node 程式**（`site/build.mjs`，只用 Node 內建功能）產生靜態網頁到 `site/dist/`。專案放在有 iCloud 同步的桌面，不要帶進 `node_modules`。
  - 本機需要 Node 22.13 以上（`node:module` 的 `stripTypeScriptTypes` 把 TypeScript 轉成 JavaScript，不用裝 TypeScript；只拿掉型別，不轉語法，所以不用 enum、namespace 這類）；CI 用 `actions/setup-node` 指定 Node 24。
- 檔案（樣式建置時直接寫進每一頁，少一個請求；script 複製到根目錄，網址帶內容的雜湊）：
  - `site/src/content.mjs`：中文、英文、日文三種語言共用的文字（頁首頁尾、下載、常見問題、版本說明、Windows 頁的需求和安裝）
  - `site/src/pages.mjs`：每一頁的外框、頁首頁尾、下載區、截圖、點星，把各頁的版面組起來
  - `site/src/look.mjs`、`look.ts`、`look.css`：介紹頁共用的零件（§29.1）；`style.css` 是全站的底；`theme.mjs`：樣式裡的 `theme(白, 黑)` 展開成兩個主題（§29）
  - `home.mjs`（版面）、`home-text.mjs`（文字）、`home.ts`、`home.css`：首頁（§29.2～29.8）
  - `windows.mjs`、`windows.css`（§29.9）；`iphone.mjs`（文字、App Store 的網址和備用的版本資料）、`iphone-page.mjs`、`iphone.css`（§29.10）；`pricing.mjs`、`pricing.css`、`plans.css`（§29.11）；`enterprise.mjs`（文字）、`enterprise-page.mjs`、`enterprise.css`（§29.12）
  - `demo-content.mjs`、`demo-markup.mjs`、`demo.css`、`demo.js`：首屏示範的文字、HTML、樣式、播放（§10）
  - `guides.mjs`（教學、比較，§14.2）、`docs.mjs`、`docs-search.ts`、`docs.css`（說明文件，§19）
  - `changelog.ts`（§26.2）、`legal.mjs`（§4.12）、`releases.mjs`：讀取、檢查 GitHub Releases（Mac 和 Windows 分開，§7）
  - `cloud.mjs`、`cloud.ts`、`cloud.css`：拾音雲端的網頁（§20）
  - `sprite.mjs`、`sprite.ts`、`sprite.css`：右邊的小精靈（§28）
  - `motion.ts`：頁首的選單、登入狀態、公告列、傳到電腦（每一頁都有）；`platform.js`：照訪客的平台換按鈕（§22.2）
  - `seo.mjs`：結構化資料（JSON-LD）、`/llms.txt`、IndexNow 的金鑰（§14.1）
  - `site/public/`：圖示、分享預覽圖、截圖的 AVIF、桌布（`images/home/`）、介紹影片（`videos/`，§15）、`_headers`、Search Console 的驗證檔，原樣複製
  - `site/serve.mjs`：本機預覽，會照 `_redirects` 轉址、找不到時回 404 頁
  - `site/indexnow.mjs`：部署後把 sitemap 的網址送給 IndexNow（§14.1）
  - `site/make-images.sh`：把 `docs/images` 的截圖轉成 AVIF（macOS 的 `sips`）、產生 favicon、用 `site/og.html` 截分享預覽圖，截圖或圖示更新時跑一次
  - `site/make-walls.py`：算出桌布（§29.1，numpy、Pillow、`sips`），改配色才要跑；`site/make-qr.swift`：iPhone 下載的 QR code（§22.1）
- 截圖：只有一份來源，是 README 用的 `docs/images`（英文版用 `docs/images/en`）。建置時複製 PNG 當備援；網頁優先用 AVIF（原尺寸和 960 寬兩種，品質 60，大小約原本的四分之一，文字看不出差別）。截圖淺色、深色各一張（`<name>-dark.png`，§16.5、§22.1），網頁照瀏覽器的深淺色放，只下載用到的那一張。缺 AVIF 時建置失敗，提醒先跑 `make-images.sh`。**網頁裡的圖片網址都加 `?v=<內容雜湊前 10 碼>`**（`build.mjs` 的 `stampImages`，樣式裡的背景圖也加）：圖片在瀏覽器和 Cloudflare 都快取一天，2026-12-29 換完截圖發現網址沒變，部署好了訪客看到的還是舊圖。結構化資料裡的網址不加。
- 指南的連結都從 `docPath` 產生：連到沒有的小頁時建置失敗，不會部署壞掉的連結。
- 網址（英文、日文在前面加 `/en`、`/ja`）：
  - 頁面：見「需求」的表；`/windows/` 有 Windows 版才有，指南只有寫了的語言才有，404 頁是 `/404.html`
  - 轉址（`_redirects`）：`/download`（最新的 DMG）、`/download/windows`、`/download/windows-arm64`（固定的 Windows 安裝檔，§7）、`/download/iphone`（App Store），三種語言都有；`/discord`（Discord 社群的邀請連結，只有這一個網址）
  - 其他（只有根目錄）：`/robots.txt`、`/sitemap.xml`、`/llms.txt`、`/<IndexNow 的金鑰>.txt`、各支 script、`/stage/`（§10.7）、`/images/`、`/videos/`
- 日文版：介面名稱照 app 的英文寫（「Record」「To confirm」），常見問題和下載區寫清楚 app 只有英文、繁體中文介面；截圖用英文版的；字體改用 Hiragino Sans（`:lang(ja)`），不然漢字會用蘋方的中文字形。
- SEO：每頁的標題和說明、canonical、`hreflang`（三種語言互相指向，x-default 指中文）、`sitemap.xml`、分享預覽（Open Graph、1200×630 的圖）。網站網址從環境變數 `SITE_URL` 讀，預設 `https://shiyin.weibuilds.com`。
- Google Search Console：用 HTML 檔驗證網站擁有權，驗證通過後也要一直留著，刪掉會失去驗證。檔名要多一個 `.html`（`site/public/google<代碼>.html.html`）：Cloudflare Pages 會把 `.html` 結尾的網址 308 轉址到沒有副檔名的網址，而且不能關；多一個副檔名，`/google<代碼>.html` 才會直接回 200。sitemap 在 Search Console 送出 `/sitemap.xml`。
- `_headers`：`nosniff`、Referrer-Policy、CSP（script 只允許自己網站的檔案，不允許 inline script；圖只允許自己網站的，**`data:` 的圖會被擋**，樣式裡用的小圖示要放成檔案，例如 `/images/search.svg`）、圖片快取一天。拾音雲端的網頁另外一份（§20）。

### 6.2 第一次打開的步驟、Apple 認證的簽章（6.0.0 起，design §112.6）

`SHIYIN_DEVELOPER_ID=1`（`site.yml` 帶 repo 變數 `vars.SHIYIN_DEVELOPER_ID`，同 release.yml 換簽章用的那一個）時，官網照 Developer ID 版寫；沒設照自簽版寫三個步驟（先按「完成」、到系統設定按「強制打開」、再按一次）。官網在「打包」跑完後會重建，2026-12-12 設好變數、推 v6.0.0 之後跟著新版一起換。

- 首頁下載區的步驟（中、英、日）剩兩步：① 打開 DMG，把拾音拖進「應用程式」；② 第一次打開時 macOS 會問「這是從網路下載的 app，確定要打開嗎？」，按「打開」就好（拾音經過 Apple 公證）。
- 使用說明「開始使用」的安裝（中、英）同樣剩兩步。
- 使用說明目錄裡「安裝和第一次打開」的說明（中、英）拿掉「第一次打開被擋下來時怎麼辦」；`llms.txt` 的限制改寫成 Mac 經過公證、只剩 Windows 的 SmartScreen 要多一步（2026-12-12 發 6.0.0 前試建時找到漏掉的）。
- 疑難排解的「第一次打開被擋下來」（中、英，錨點照舊 `blocked`）換成「更新時說『新版的簽章不符』」：比 5.5.3 舊的拾音不認得新的簽章，app 裡的更新會停在這句；到官網下載最新的 DMG，拖進「應用程式」取代一次就好，會議資料都會保留，之後的更新照常在 app 裡完成。

## 7. 版本說明自動更新

**只有一個來源：GitHub Release。** 發布時 tag 的說明文字會變成 Release 的內容，網站在建置時讀 GitHub Releases API 產生版本說明。

- 發布流程不用改，不會有兩份內容要對
- 只有真的發布出去的版本才會出現（草稿和預先發布的版本不列）

格式：

```
拾音 3.3.0：日文會議、自動偵測會議語言
- 第一條
- 第二條

Shiyin 3.3.0: Japanese meetings and automatic language detection
- First item
- Second item
```

中文一段、空一行、英文一段；第一行是標題（「：」或「: 」後面是副標，可以省略），版本號要跟 tag 一致，後面每行一條 `- `。格式不對時建置失敗並指出是哪一版哪一行，不會部署壞掉的頁面。

日文版的版本說明頁直接用英文那一段（標上 `lang="en"`），頁面上說明更新內容是英文，不要求每次發布多寫一段日文。

最新一版一定要有 `Shiyin-<版本>.dmg`。`/download` 在建置時產生轉址（Cloudflare Pages 的 `_redirects`），永遠指向最新版。網頁上的下載按鈕直接連到 DMG。

本機測試可以用 `--releases <檔案>` 讀一份跟 API 同樣格式的 JSON，不連網路。

**Windows 版**（design-windows §14.3、§14.4）：tag 是 `win-vX.Y.Z`，標題是「拾音 Windows X.Y.Z」「Shiyin for Windows X.Y.Z」（其他格式同上）；安裝檔叫 `Shiyin-<版本>-win-x64-Setup.exe`、`Shiyin-<版本>-win-arm64-Setup.exe`，固定給新用戶的那一版（見下面）兩個都要有，其他版本可以沒有。

- Mac 的版本、更新紀錄、`/download` 都不變（`win-v` 開頭的 release 不算 Mac 的版本）。還沒有 Windows 版時，網站跟現在一模一樣
- 有 Windows 版時：`/download/windows` 轉到 x64 安裝檔、`/download/windows-arm64` 轉到 ARM64；下載次數加上兩個安裝檔；首頁下載區和 Windows 版的頁面見 §16
- Windows 版的更新紀錄先不列在網站上（只在 GitHub Release），之後跟 Mac 一起決定要不要分頁
- **Windows 的下載固定在一個版本，發新版不跟著換**（2026-12-30 使用者：「win 就固定大版號，小版號不上下載點，讓用戶抓到後自己更新」；`releases.mjs` 的 `WINDOWS_INSTALLER`，design-windows D301）：安裝檔沒有簽章，Windows 是照「這一個檔案」累積信譽，每版都換就每次從零開始。下載按鈕、`/download/windows`、`/download/windows-arm64` 都給固定的那一版（現在是 6.5.0：2026-12-30 正式打包的 6.6.3 的 x64 安裝檔又被 Microsoft Defender 誤判，6.5.0 的沒有），裝好後 app 自己在背景更新（R169）；「新功能」的連結、結構化資料、`/llms.txt` 的版本照舊是最新版。Windows 頁和說明文件寫明安裝檔不一定是最新的、裝好會自己更新
  - **什麼時候換**：換大版號（X.0.0）之後挑一個穩定的版本，或固定的那一版有嚴重的問題、被防毒軟體誤判。換之前要 `release-draft.sh check` 通過、在虛擬機從那一版更新到最新版走過一次
  - 固定的那一版沒有兩個安裝檔時建置失敗；`--releases` 給的檔案裡沒有那一版時只提醒、改用裡面最新的

## 8. 自動部署

`.github/workflows/site.yml`，用 GitHub Actions 加 Cloudflare 的 wrangler 部署到 Cloudflare Pages：

| 什麼時候 | 怎麼觸發 |
|---|---|
| 推到 main，改到 `site/`、`docs/images/` 或這個 workflow | `push` |
| 發布新的 Mac 版 | `workflow_run`：「打包」流程跑完、而且是推 tag 觸發的才部署（手動只建置的不部署） |
| 公開新的 Windows 版 | `release`（`published`）：Windows 版先建成草稿，檢查過才公開（design-windows §14.3），公開的那一下部署 |
| 手動 | Actions 頁面按「Run workflow」 |
| 每天一次 | `schedule`：台灣時間早上 9 點重新建置部署，讓 GitHub 數據（§11）保持最新 |

- 不用改 `release.yml`。Mac 的 Release 是用 `GITHUB_TOKEN` 建立的，不會觸發 `release` 事件，所以用「打包流程跑完」當觸發點；Windows 的草稿是用自己的帳號公開的（`release-draft.sh publish`），會觸發。
- 不用 Cloudflare 後台的「連接 GitHub」：那種方式只有推 commit 才會建置，發布新版不會觸發。
- 讀 Releases API 時帶 `GITHUB_TOKEN`，避免沒登入的次數限制。
- Pages 專案不存在時自動建立（production branch 是 `main`）。
- 還沒設定 Cloudflare 的 secrets 時，只建置、跳過部署，不會讓每次推 main 都失敗。

設定（2026-10-17 設好，只有使用者能改）：

- GitHub repo → Settings → Secrets and variables → Actions 的 Secrets：`CLOUDFLARE_API_TOKEN`（Cloudflare 後台 → My Profile → API Tokens，權限只有「Cloudflare Pages：編輯」。這個權限沒辦法限定到單一專案，帳戶裡其他 Pages 專案也在範圍內）、`CLOUDFLARE_ACCOUNT_ID`
- `shiyin.pages.dev` 已經被別人用了，網址用使用者的網域 `shiyin.weibuilds.com`：Pages 專案的 Custom domains 加上這個網域；Variables 的 `SHIYIN_SITE_URL` 設成 `https://shiyin.weibuilds.com`，`build.mjs` 的預設也是這個

## 9. 品質

- 每一種頁面在手機（390）、桌機（1440）截圖檢查；320、360、390、700、768、880、1024、1440 都不能左右捲（用 Chrome 找出右邊超過視窗的元素）
- 白、黑兩個主題（§29）每一頁都看：截圖、桌布、表單、捲軸跟著換，字讀得清楚，每一塊底色跟後面那一層分得出來
- 鍵盤可以操作所有連結，看得到焦點框；顏色對比符合 WCAG AA；每一頁最前面一個「跳到內容」（§26.6）
- 不載入追蹤程式、不用 cookie（拾音雲端的網頁除外，§4.12）；script 都是自己網站的
- 桌機第一屏要完整放得下：1456×868 的視窗看得到標題、下載、整個示範和它下面的按鈕、說明；1366×650 看得到標題、下載和整個示範
- 打開之後版面不會再跳（CLS 0.05 以下），會員頁讀到資料時也一樣
- Chrome 和 Safari 的引擎（WebKit）都看
- 示範照 §10.6 檢查；Lighthouse 效能、無障礙、SEO 都 95 分以上

## 10. 首屏示範

第一屏的示範是用 HTML 重刻的拾音視窗（§29.2），按「看它怎麼做出來的」自動播一場 52 秒的會議。條件：
- 重刻要做到跟真的 app 分不出來：顏色、字體、尺寸照 app 的截圖和 `Theme.swift` 量，介面用詞照 app 的翻譯表；做不到這個程度就退回截圖
- 示範的內容要具體（真的會發生的會議、會改字的即時逐字稿、會問「下週三是哪一天」的待確認），不寫形容詞
- 示範裡的動畫都是 app 本身會發生的事（逐字稿出現、進度、切分頁）

### 10.1 示範的會議

「Lumio 秋季新品上市時程會議」，跟 README 截圖用的示範會議同一場：三個人、中英夾雜、有日期和負責人。三種語言的版本跟 app 實際的樣子一樣：

| 網站 | 介面 | 會議內容 | 正式轉錄 |
|---|---|---|---|
| 中文 | 繁體中文 | 中文夾英文 | Breeze ASR 25 |
| 英文 | 英文 | 英文 | Breeze ASR 25 |
| 日文 | 英文（app 沒有日文介面） | 日文（說話者是「話者 1」，標題用ヒラギノ明朝） | Whisper |

介面用詞照 app 的 `Resources/Localizable.xcstrings` 和 `Sources/Shiyin/Views`；**app 的介面或用詞改了，`site/src/demo-content.mjs` 要跟著改**（例如分頁名稱、按鈕、待確認的說明、狀態文字）。

app 加了在主視窗看得到的功能時，示範也要補上，不然官網的介紹文字和示範說法會不一致。不在主視窗裡的功能（偵測會議的浮動提醒、全域快捷鍵、回報問題）不放進示範，寫在下面的介紹文字。

說話者：說話者 1 是錄音的人自己，之前取過名字，聲紋自動帶入（後面標「自動」）；說話者 2 在 00:24 被說話者 1 叫名字（「謝謝家豪」），整理工具猜出名字、按「套用」；說話者 3 沒有線索，維持「說話者 3」（寧可少猜）。

| 網站 | 說話者 1（自動） | 說話者 2（猜的） |
|---|---|---|
| 中文 | 怡君 | 家豪 |
| 英文 | Grace | Kevin |
| 日文 | 田中 | 佐藤 |

示範把時間壓縮了：整場會議 52 秒、停止後 1 秒就有草稿。app 實際上錄音滿 3 分鐘才整理草稿，草稿要等整理工具回應，正式轉錄看錄音長度（design §21.3）。

### 10.2 五個段落

| 段落 | 畫面上發生的事 | 下面的說明（中文版） |
|---|---|---|
| 錄音 | 游標按「錄音」；即時逐字稿一個字一個字出現，先是灰色的暫定文字，確定時會改字（「定按」→「定案」、「十月一號」→「10 月 1 號」）；麥克風、電腦聲音兩個音量表依誰在說話跳動；在「我的筆記」打一行，自動加上時間；按「標記重點」跳出提示；按「停止並轉錄」 | 按「錄音」就開始。逐字稿邊講邊出現，Zoom、Meet 裡對方的聲音也錄得到；筆記每換一行，會自動記下當時的錄音時間。 |
| 草稿 | 提示列「準備轉錄…」→「轉錄中 N%」，側邊欄也顯示進度；轉錄還在跑，標題就換成會議名稱，出現「草稿：用錄音中的即時逐字稿整理的…」提示、播放列，摘要、決議、待辦一條條出現 | 停止後，馬上用錄音中的即時逐字稿整理出草稿：摘要、決議和待辦。整理用你選的 Claude、ChatGPT 或 Gemini，錄音檔不會送出去。 |
| 正式版 | 轉錄跑到 100%→「辨識說話者…」，資訊列出現說話者（「怡君」後面標「自動」）→「正在用 Claude 整理會議紀錄…」→草稿提示消失，會議紀錄換成正式版→「正在用 Claude 猜說話者的名字…」→「從對話內容猜到 1 位說話者的名字」，按「查看」，彈出視窗寫「說話者 2 → 家豪」和根據（00:24），按「套用」 | 同時在這台 Mac 上用 Breeze ASR 25 重新轉錄、分出說話者，好了自動換成正式版，錄音不會上傳。認得的聲音自動帶入名字，其他人從對話內容猜，你按「套用」才改。 |
| 待確認 | 游標點紀錄頂部的「還有 2 題待確認」展開（4.1 起沒有待確認分頁，M§33.1），第 1 題「下週三是 10/21 還是 10/28」回答 10/28，第 2 題略過，按鈕變成「送出 1 題回答、略過 1 題」；送出後條消失，期限改成 2026-10-28 並閃一下 | 沒把握的人名、日期會先問你。回答完，再依你的答案修正會議紀錄。 |
| 提問 | 切到「提問」，輸入「包裝設計誰負責？什麼時候要給？」按「提問」→「正在用 Claude 回答…」→回答附上 `00:09` 和原話；點 `00:09`，播放列跳過去開始播；切到逐字稿，正在播的那段反白；暫停 | 對這場會議直接提問，回答附上時間點。點一下就從那裡播，逐字稿會標出正在播的那一段。 |

播完顯示「換你試試：點時間點、切換分頁都可以。」，可以自己切分頁、點時間點播放、點播放列。分頁是 4.1 的三個（紀錄、逐字稿、提問）；議題在紀錄的待辦下面，我的筆記收在逐字稿頂部的一列。

### 10.3 操作

- 一打開是開場（§29.2），停在整理好的紀錄。下面只有一顆「看它怎麼做出來的」和一句說明；按了從錄音開始演，換成暫停／繼續（演完變成重播）、五個段落的按鈕（顯示進度，點了從那一段開始）、這一段的說明。
- 捲走就暫停，捲回來接著播；自己按的暫停不會被接著播。
- 按了開始演、按了段落：示範沒有整個露出來就捲過去；放不下時控制那一列黏在畫面下緣，捲到哪都按得到。
- 播到一半點視窗：直接跳到播完的樣子，換使用者自己點。
- 按 ⌃⌥⌘R（app 的全域快捷鍵）從頭開始錄。
- 系統開了「減少動態效果」：不播動畫，停在整理好的紀錄，段落按鈕切換每一段結束的畫面。
- 沒有 JavaScript：藏起示範，同一個位置放會議紀錄的截圖（`<noscript>`）。
- 示範的視窗對螢幕閱讀器隱藏（`aria-hidden`）；同樣的資訊在下面的說明文字裡。段落按鈕、暫停是真的按鈕，可以用鍵盤操作。

### 10.4 尺寸、手機

- 視窗 960 寬（照 app 截圖量的 pt），高 672（筆電擺在畫面中間、畫面又矮的時候 600），依寬度等比例縮放。
- 700 以下筆電換成一塊圓角的手機螢幕，裡面是直式的視窗：400 寬、沒有側邊欄（紅綠燈和錄音鈕留在最上面一列），分頁列佔整排，錄音中逐字稿在上、我的筆記在下，資訊列的選單換行，照寬度縮放、不裁切。
- 資訊列放不下時（英文三位說話者），範本、語言選單改到下一行，跟 app 的 `ViewThatFits` 一樣；英文的錄音按鈕列放不下時，「暫停」「標記重點」只留圖示。

### 10.5 技術

- `site/src/demo-content.mjs`：三種語言的介面用詞、劇本、說明文字
- `site/src/demo-markup.mjs`：產生視窗的 HTML（還沒開始錄音的畫面），和給 script 用的 JSON（`<script type="application/json" id="demo-data">`，不會執行，CSP 不擋）
- `site/src/demo.js`：播放。每一段有 `play`（播動畫）和 `jump`（直接變成這一段結束的樣子）；跳到第 n 段＝重設畫面、依序 `jump` 前面幾段，再從第 n 段播。所有等待都走同一個可以暫停的時鐘（`requestAnimationFrame`，分頁在背景時自動停）。不用任何套件
- `site/src/demo.css`：建置時接在 `style.css` 後面，只寫進首頁

### 10.6 檢查

- 網址加 `?ch=n` 直接顯示第 n 段結束的樣子（`?ch=5` 是播完、可以自己點），截圖檢查用
- 三種語言、桌機和手機寬度（390px）都要看過整段播放
- 沒有 JavaScript 時顯示截圖；加上正式的 CSP 時示範可以播
- app 的介面改版時，對照 app 的截圖檢查重刻的視窗

### 10.7 示範的字不放在網頁裡（2026-12-24）

首屏示範和每一段畫出來的圖都是假的會議，字數比介紹還多，搜尋引擎會把它當成這一頁的內容。

- 產生網頁時把 `<!--stage-->…<!--/stage-->` 之間的 HTML 切出來，放進 `/stage/<雜湊>.js`，在其他 script 之前放回原位（`build.mjs` 的 `splitStage`，首頁、Windows、企業版）。訪客看到的畫面、操作都不變。
- `robots.txt` 有 `Disallow: /stage/`：會執行 script 的爬蟲也讀不到示範，只讀到介紹文字。
- 沒載入時（爬蟲、沒有 JavaScript、那一支 script 沒抓到）：首屏示範換成截圖，畫出來的圖整塊不顯示，左右各一半的段落只剩字、靠左排成一欄（沒有 JavaScript 用 `<noscript>` 的樣式，沒抓到由 `look.ts` 的 `bare` 拿掉空的框）。

## 11. GitHub 數據

- 下載次數寫在下載區標題下面的說明裡（中文「已經下載 7,568 次。」），星星數在點星的按鈕上（§12）。數字依語言加千分位。
- 星星數讀 GitHub API 的 repo（`stargazers_count`）；下載次數是所有版本的 `Shiyin-<版本>.dmg` 和 Windows 安裝檔的下載次數加總（Releases API 本來就有，含 app 內更新下載的），不另外計數、不用 cookie、不載入任何 script。
- 建置時讀，網頁本身是靜態的。數字靠每天一次的自動部署更新（§8），推 main、發布新版時也會更新。
- 讀不到星星數（API 次數用完、網路問題）時點星按鈕不顯示數字，建置不失敗；下載次數是 0 時那一句不寫。本機用 `--releases` 測試時，可以再給 `--repo <檔案>`（跟 API 同樣格式）。

## 12. 鼓勵點星

不在官網登入 GitHub 直接點星：要對方授權 `public_repo`（可以寫入他所有的公開 repo），要另外架後端保管 OAuth 金鑰；GitHub 也不允許灌星（用條件或獎勵換星星）。

讓點星這件事在官網上很顯眼，點了直接到 repo 頁面（沒登入時 GitHub 會先請他登入，再按右上角的 Star）：

| 位置 | 內容 |
|---|---|
| 首頁、Windows 頁的第一屏 | 下載按鈕旁邊一顆灰色的「★ 在 GitHub 點星 255」（英文 Star on GitHub、日文 GitHub でスター），星星是金色的，星星數當社會證明。2026-12-29 改版時一度拿掉，使用者馬上發現（「我的 github 不見了」），**之後改版第一屏都要留著**。寬 640 以下不放：手機的第一屏留給示範，下載區那一顆還在 |
| 首頁、Windows 頁下載區的最後 | 「拾音是個人的開源專案。覺得好用的話，到 GitHub 點一顆星，能讓更多人看到它。」加同一顆按鈕（小一點）。用過、準備下載的人最可能點 |
| 版本說明頁 | 開頭說明後面加一句：想第一時間知道新版本，可以到 GitHub 點星或按 Watch（連到 repo） |

- iPhone 頁不放（那一版不開源，§22）。
- 星星圖示用內嵌的 SVG，不載入 GitHub 官方的按鈕 script（CSP 只允許自己的 script，也不想讓訪客連到第三方）
- 還沒決定：app 裡要不要也提醒點星（例如「輔助說明」選單、用了一陣子之後問一次），之後再跟使用者確認

## 13. 贊助

官網不放贊助（2026-12-01 起）：Paddle 正式帳號的網域審核把網站歸成「捐款（Other/Donations）」退件，捐款是 Paddle 不接的類別；使用者選了拿掉官網的贊助、讓拾音雲端（付費訂閱）成為網站上唯一的付費項目，再請 Paddle 重審。2026-12-07 申請金流時連 GitHub 的 README、`FUNDING.yml`（Sponsor 按鈕）、app 的「關於拾音」也都拿掉了（R13.3）。之後不要在官網、README、app 加贊助、捐款的連結或文字。iPhone 打賞的感謝名單也不放官網（2026-12-07 使用者：「那先拿掉」；做好的 `/thanks/` 在 `thanks-page` 分支，不合 main；雲端專案 CD47）。

## 14. 搜尋和 AI 找得到

### 14.1 技術面

- **結構化資料（JSON-LD）**：首頁放 `WebSite`、`SoftwareApplication`（名稱、作業系統、類別、免費、版本、下載網址、授權、作者、GitHub）、`FAQPage`（照首頁的常見問題）；版本說明放 `WebPage`。不放評分（`aggregateRating`）：沒有真的評分就不寫。JSON-LD 是資料區塊，不會執行，CSP 不用改；`<` 寫成 `\u003c`，避免內容提前關掉 `<script>`。
- **`/llms.txt`**：給 AI 讀的 Markdown（llmstxt.org 的格式）：拾音是什麼、跟其他工具不同的地方、系統需求、價格、最新版本，和各頁的連結。英文為主，附繁中摘要。版本號、日期從 GitHub Releases 帶入；**app 加了重要功能時要跟著補**（跟首屏示範 §10.1 一樣）。
- **sitemap**：每個網址加上 `lastmod`（首頁、版本說明用最新版的發布日期），跟 HTML 一樣加上 `x-default`。
- **IndexNow**：Bing 的索引也供 ChatGPT 搜尋、Copilot 用。根目錄放金鑰檔（`/<金鑰>.txt`），部署後把 sitemap 裡的網址送給 `api.indexnow.org`；每天的自動重建不送（內容沒變，只有 GitHub 數字變）。送失敗只記警告，不讓部署失敗。
- **`/favicon.ico`**：搜尋引擎不看 `<link rel="icon">` 也會直接抓這個網址（2026-10-21～11-03 Googlebot 抓了 5 次都是 404），`make-images.sh` 用 sips 從 icon.png 產生 48×48 的 ICO。
- **作者**：結構化資料的作者（`Person`）網址是作者的網站 `https://www.weibuilds.com/`，`sameAs` 連 GitHub；頁尾有「Wei Builds」連過去（那邊的作品頁、文章也連回官網），讓搜尋引擎知道兩個網站是同一個人的。
- **`*.pages.dev`**：Pages 專案自己的網址內容跟正式網域一樣，`_headers` 對它加 `X-Robots-Tag: noindex`。
- **staging**：`shiyin-staging.weibuilds.com` 也是整份官網，`SITE_URL` 不是正式網址時 `build.mjs` 在 `_headers` 加全站的 `X-Robots-Tag: noindex`（robots.txt 照樣允許，Google 才看得到 noindex）。2026-12-22 以前沒有，Google 還沒收它（`site:` 0 筆）。
- **爬蟲**：robots.txt 維持全部允許。搜尋用（OAI-SearchBot、PerplexityBot、Claude-SearchBot）和訓練用（GPTBot、ClaudeBot）都不擋：拾音是開源專案，被 AI 學到、推薦是好事。

### 14.2 指南（教學、比較）

| 網址（`/guides/<slug>/`） | 中文 | 英文 | 日文 | 回答的問題 |
|---|---|---|---|---|
| `google-meet-transcript` | ✓ | | | Meet 中文逐字稿怎麼做（英日文 Meet 內建就有，不寫） |
| `record-online-meetings-mac` | ✓ | ✓ | | Mac 怎麼錄 Zoom、Teams、Meet，不用 BlackHole、不用機器人 |
| `mandarin-english-transcription` | ✓ | | | 中英夾雜怎麼轉才準（Breeze ASR 25 的數字） |
| `offline-transcription-mac` | ✓ | ✓ | ✓ | 錄音不上傳、離線轉錄，哪些步驟會連網 |
| `chatgpt-claude-meeting-notes` | ✓ | ✓ | | 用自己的 ChatGPT、Claude 訂閱整理會議記錄 |
| `meeting-notes-apps-compared` | ✓ | ✓ | | 中文比 Notta、Otter、Granola、雅婷、Meetily；英文比開源的 Meetily、Anarlog、Minutes 和 Granola、Otter |
| `icloud-sync-mac-iphone` | ✓ | | | Mac 和 iPhone 怎麼用自己的 iCloud 同步會議記錄、會同步什麼、誰讀得到（Apple 的進階資料保護才是端對端） |

- 版型：麵包屑、標題、說明、最後更新日期、內文、常見問題、下載區塊、其他指南。表格可以比內文寬（桌機最多 960px），手機上在框裡左右滑，整頁不會左右晃。
- 結構化資料：`Article`（作者、發布和更新日期）、`BreadcrumbList`，有常見問題時加 `FAQPage`。
- 語言：每篇只有寫了的語言才有頁面；hreflang、語言選單只連到有的語言，沒有的語言連到那個語言的首頁。
- 內部連結：首頁最後加「更多說明」列出該語言的指南；頁首（手機上隱藏）和頁尾加「指南」；指南之間互相連結。
- 寫法：
  - 跟 §4 的文案原則一樣講清楚、不堆形容詞，跟 app 用同樣的詞（英文照翻譯表的英文介面名稱）；不用破折號、「在這個…的時代」這類 AI 腔。內文一律寫「拾音 Shiyin」：「拾音」單獨搜會跑出拾音燈、拾音器。
  - 每個數字、別人的功能和價格都附來源連結和查證日期（2026-10-21）。比較要公平：寫出別人的優點和拾音不適合的情況（要 macOS 26 或 Windows 11、沒有 Linux 和手機版、不支援台語、語言少），別人也做得到的不寫成只有拾音做得到（例如 Minutes 也能用 Claude 訂閱）。沒有用同一批錄音測過，就不排準確度名次。沒查證到的不寫（例如雅婷的價格各來源不一致，只連官網）。
  - 不大量產生相似的頁面：每篇都要回答一個具體的問題。
- 維護：app 的功能、價格、系統需求變了，或別人的價格變了，要改內容和 `updated`。比較頁每季重新查證一次。

### 14.3 首頁的標題和說明

§4 的首頁標題（H1）不變，只改 `<title>` 和 description，放進大家會搜的詞（會議記錄、逐字稿、免費、錄音不上傳；英文 local、free、open source、no bot）：

- 中文：「拾音 Shiyin｜Mac 會議記錄、逐字稿 app，免費開源、錄音不上傳」（標題用「記錄」，內文照 app 用「紀錄」，兩種寫法都搜得到）
- 英文：「Shiyin: Free Meeting Notes App for Mac, Transcribed Locally」
- 日文：「拾音 Shiyin｜Mac の議事録・文字起こしアプリ（無料、ローカル処理）」

### 14.4 站外（每一個都要使用者同意才做）

被 AI 引用最有效的是第三方的清單和目錄。這些都是用使用者的名義公開發布，**每一個做之前都要問過使用者**：

| 平台 | 收錄方式 | 備註 |
|---|---|---|
| AlternativeTo | 登錄 app，加到 Otter、Granola、MacWhisper、Meetily 的替代清單 | 要驗證 email |
| OpenAlternative | 表單送出 | 要登入 |
| open-source-mac-os-apps | 改 applications.json 發 PR | 2026-10-21 發了 serhii-londar/open-source-mac-os-apps#1730，2026-11-22 合併 |
| Product Hunt、Show HN | 本人發、本人回應 | 不能拉票 |
| 台灣媒體、社群 | 寄給報導過 Breeze ASR 25 的 INSIDE、TechNews；PTT MAC 板 | |
| awesome-whisper、awesome-macOS | 發 PR | 2026-12-05 都送不進去：sindresorhus/awesome-whisper（2026-09 起）、iCHAIT/awesome-macOS（2026-10-21 起）只讓協作者、以前的貢獻者開 PR |
| awesome-privacy | Speech to Text 分類 | pluja/awesome-privacy 要專案滿 6 個月、有穩定版，2027-04 以後再送 |

不做：awesome-selfhosted（只收網路服務）、Homebrew 官方 cask（要公證）、買連結、灌評論、用多個帳號推薦。

已經做了的：GitHub repo 的說明和 20 個 topics（local-first、offline、meeting-transcription、granola-alternative、otter-alternative…）；英文 README 放在 `.github/README.md`，GitHub 首頁顯示英文（open-source-mac-os-apps 這類清單不收 README 不是英文的專案），中文的在根目錄的 `README.md`，兩份要一起改。awesome-mac 收錄在 Audio Record and Process（jaywcjlove/awesome-mac#3711，2026-10-22 合併）。中英文 README 的「開發筆記」連到作者部落格 weibuilds.com 上拾音的技術文章（2026-11-27）。

### 14.5 量成效

- **基準（2026-10-21）**：搜「拾音 app」「Shiyin meeting notes」都找不到官網；網站 6 個網址；GitHub 62 顆星、累計下載 202 次。
- **Search Console**：每週看曝光、點擊、平均排名、已編入索引的網頁數。目標：4 週內 20 個網址都編入索引；8 週內指南頁開始有曝光。
- **2026-11-18 的狀況**（上線 4 週）：
  - Google：sitemap 讀取成功、23 個網址都知道，**編入索引 0 個**（「已檢索 - 目前尚未建立索引」10 個，含三種語言的首頁；「已找到 - 目前尚未建立索引」13 個），曝光 0。網址審查：允許檢索、擷取成功、允許編入索引、標準網址是自己，沒有技術問題。Googlebot 10-27 之後沒再來抓頁面，4 週只抓了 72 次。
  - 原因在網域：`weibuilds.com` 是 2026-04-21 註冊的新網域，Search Console 的網域資源顯示**外部連結 0**，整個網域 34 個網址只收了 2 個（都是 www）。GitHub 上的連結（repo 首頁、README、awesome-mac）都是 `nofollow`，Google 不算。
  - 所以 Google 這邊要靠 §14.4 的站外連結和在 Search Console 手動「要求建立索引」（一天約 10 個），再改站內的字幫助不大。2026-11-18 送了 7 個：三種語言的首頁、Windows 頁、指南列表、比較（中文）、Google Meet 逐字稿。
  - Bing 這邊（ChatGPT 搜尋、Copilot、DuckDuckGo 用它的索引）：DuckDuckGo 搜 `site:shiyin.weibuilds.com` 有首頁、英日文首頁、Windows 頁和 5 篇指南，IndexNow 有用。
  - 用各家爬蟲的 User-Agent（Googlebot、bingbot、GPTBot、OAI-SearchBot、ClaudeBot、PerplexityBot、ChatGPT-User、Claude-User）抓首頁、指南、llms.txt 都是 200，Cloudflare 沒有擋。
- **2026-12-05 的狀況**（上線 6 週半）：
  - Google：sitemap 12-04 讀取成功、155 個網址，**編入索引仍是 0**（索引報表還停在 23 個：已檢索未建立索引 10、已找到未建立索引 13）。首頁 11-19 被抓過（11-18 要求建立索引之後）還是沒收；即時測試「Google 可為網址建立索引」、轉譯畫面正常；沒有人工判決處罰、安全性問題。90 天只抓 105 次，404 只有 11-03 以前的 `/favicon.ico`。外部連結仍是 0。
  - 整個網域 Google 只收了 `www.weibuilds.com` 首頁，而那一頁沒有直接連到官網（只連到部落格自己的 `/projects/shiyin/`，那頁沒收）。
  - 第三方的目錄 veryearth.com 從 awesome-mac 自動收錄了官網，整段照抄標題和說明，Google 已經收了它的 4 頁。README 和首頁只有一句一樣，不是跟 GitHub 重複。
  - 搜「拾音 Shiyin」Google 會改搜「十音 Shiyin」（同名的影片創作者），AI 摘要有提到拾音，引用的是工具目錄 heooo.com。
  - 11-30 指南拆成短頁後，網站從 23 頁變成 152 頁可收錄，其中 93 頁正文不到 800 字（50 頁不到 400 字）。
  - 12-05 重新要求建立索引 11 個：三種語言的首頁、Windows 頁（中、英）、指南列表（中）、比較（英）、離線轉錄（中）、錄線上會議（英）、中英夾雜、ChatGPT／Claude（英）。第 12 個就「超過配額」；網址前綴和網域兩個資源共用同一份額度。
  - 12-05 做了 §14.6 的收斂：可收錄的頁面 152 → 29；部落格首頁「施工中」的拾音直接連到官網。
- **Bing**：使用者到 Bing Webmaster Tools 從 Search Console 匯入網站（ChatGPT 搜尋、Copilot 用 Bing 的索引）。
- **AI 回答**：固定一組問題，每月各問 3 次（ChatGPT、Perplexity、Gemini、Google AI 摘要），記錄拾音被提到幾次（例如 2/3）、被引用的是哪一頁：
  - 中文：「Mac 上推薦的會議記錄 app」「Google Meet 中文逐字稿怎麼做」「不上傳的會議逐字稿工具」「中英夾雜的逐字稿工具」
  - 英文：「open source Granola alternative for Mac」「local meeting transcription app for Mac」「meeting notes app that uses my ChatGPT subscription」
  - 日文：「Mac 議事録 アプリ 無料 ローカル」
- **Cloudflare 流量**：參照來源主機（google、bing、chatgpt.com、perplexity.ai）。

### 14.6 Google 收錄之前先收斂

官網上線 6 週半 Google 一頁都沒收（§14.5），網址審查、即時測試都沒有技術問題。Google 的說明和實務文章對這種狀況的做法一致：

- 「已檢索 - 目前尚未建立索引」常常是看整個網站的品質，不是單一頁。Google 對網站整體的判斷說過：沒幫助的內容比例高，其他頁面也會受影響，拿掉沒幫助的內容可以幫其他頁面。
- 新網站先求少而扎實：先讓首頁收錄，Google 再從首頁往下收。
- 從 Google 已經收錄的頁面連過來，比只在 sitemap 裡有力。

所以 2026-12-05 起：

- **只開放 29 頁給搜尋引擎**：三種語言的首頁、版本說明、Windows 頁、企業版、方案、指南列表，和 §14.2 的 11 篇教學、比較。這些在 sitemap 裡。
- **指南的主題總覽、小頁（§19，126 頁）和法律頁（隱私權、條款、退款、Cookie）`noindex, follow`、不放 sitemap**：小頁一頁講一件事，正文多半只有兩三百字；法律頁對搜尋沒有幫助。頁面照常顯示、連結照常可以點，canonical、分享預覽照舊（`layout` 的 `holdIndex`）。`llms.txt` 照樣列出每一頁（給 AI 工具讀，跟 Google 收錄無關）。
- **作者的部落格首頁（Google 唯一收錄的頁面）直接連到官網**：「施工中」的拾音原本連到部落格的 `/projects/shiyin/`，改成 `https://shiyin.weibuilds.com/`。
- 部署後每天在 Search Console 對這 29 頁要求建立索引，額度用完隔天繼續。

**什麼時候加回來**：首頁、教學文章開始編入索引（Search Console 的「已編入索引」大於 0，且維持兩週）之後，先把主題總覽加回 sitemap、拿掉 noindex，再一批一批加小頁；正文太短的小頁先補內容或併到總覽再加。

## 15. 介紹影片

兩支介紹影片，都是 1080p、畫面是示範會議，沒有真實會議的資料：

| 檔名 | 放在 | 長度 | 內容 |
|---|---|---|---|
| `shiyin-promo-zh` | 中文首頁 | 24 秒 | 「開完會，紀錄就寫好了」（2026-12-27 換上）：開完會還要寫紀錄 → 按一下錄音 → 邊聽邊記、分出誰說了什麼 → 會一開完摘要、決議、待辦就寫好了 → 點待辦放原話 → 開源、錄音不上傳 → 下載 |
| `shiyin-promo-en` | 英文、日文首頁 | 52 秒 | 2026-10-21 的英文版（虛構的 Lumio 新品會議），日文首頁寫明是英文版 |

每支的長度、上線日期寫在 `content.mjs` 的 `video.seconds`、`video.uploaded`，封面按鈕、說明裡的秒數、結構化資料都跟著這兩個值。`build.mjs` 會讀影片檔的實際長度（mp4 的 `mvhd`）跟 `seconds` 比，也看說明有沒有寫這個秒數，不一樣就建置失敗：換了影片忘了改字時擋得下來。

- **檔案**：放在 `site/public/videos/shiyin-promo-<zh|en>.mp4`，封面是同名的 JPG（1280 寬）。原檔太大（24 秒那支的 4K 橫式約 52 MB，超過 Cloudflare Pages 單檔 25 MiB 的上限），也不適合放進 git，一律重壓成 H.264 1080p、30fps、`faststart`，檔名不變。
  - 英文版（各約 4.8 MB，封面是第 6.3 秒）：
    ```
    ffmpeg -i 原檔.mp4 -c:v libx264 -preset slow -crf 28 -r 30 -pix_fmt yuv420p -profile:v high -c:a aac -b:a 128k -movflags +faststart shiyin-promo-en.mp4
    ffmpeg -ss 6.3 -i 原檔.mp4 -frames:v 1 -vf scale=1280:-2 -q:v 3 shiyin-promo-en.jpg
    ```
  - 中文版（5.4 MB，封面是第 10.3 秒「會一開完 紀錄就寫好了」加摘要、決議、待辦三張卡）：從橫式 4K 那支縮小。底是很暗的漸層，CRF 28 會壓出一塊一塊的色階，改成 CRF 25 加 `aq-mode=3`（位元多分給暗部），把暗部拉亮比過，跟原檔看不出差別；聲音照搬原檔的 AAC 256 kbps，不再編碼一次。
    ```
    ffmpeg -i 原檔-4K.mp4 -vf scale=1920:1080:flags=lanczos -c:v libx264 -preset slow -crf 25 -x264-params aq-mode=3 -r 30 -pix_fmt yuv420p -profile:v high -c:a copy -movflags +faststart shiyin-promo-zh.mp4
    ffmpeg -ss 10.3 -i 原檔-4K.mp4 -frames:v 1 -vf scale=1280:-2:flags=lanczos -q:v 4 shiyin-promo-zh.jpg
    ```
- **配樂**：
  - 中文版：放克流行的〈It's A Cool Thing〉（Michael Ramir C.，電吉他、貝斯、鼓、銅管，沒有人聲），來自素材庫 Mixkit，依 Mixkit Stock Music Free License 使用：可以商用、放在網站和線上影片，不用標註；不能放進 CD、電視廣播、電玩，不能拿去登記版權管理服務，也不能再授權給別人。所以這支影片的配樂不在這個 repo 的 AGPL-3.0 範圍內，README 的「授權」寫明了；收到版權聲明時把內容轉給 Mixkit（`team@mixkit.co`）。整首從 115 變速到 120 BPM 對上畫面的拍子，中間不剪接；另外加了兩下按鈕的點擊聲（Mixkit 的音效，授權可以商用）。音量 -14 LUFS、真峰值 -1.5 dBFS。
  - 英文版：有推進感的電子配樂（D 大調、120 BPM，四拍大鼓、合成器主旋律），用 numpy 合成，不用外部音樂。
  - 都不用 AI 配音（macOS 內建、微軟的神經網路語音）：聽起來太機械，而且授權不能公開散布。
  - 影片的原稿（畫面的 HTML、配樂的原檔網址和剪法）不進 git。
- **快取**：影片、封面換了檔名不變，網址加 `?v=<雜湊前 10 碼>`（`build.mjs` 把影片和封面一起算），瀏覽器才不會繼續用快取裡的舊影片、舊封面。結構化資料裡的網址不加。
- **位置**：隱私後面、「還有這些」前面，一塊圓角的大封面：桌布上一句話「開完會，還要寫半小時會議紀錄？」和一顆「播放 24 秒的介紹影片」，不另外放標題（§29.7）。
- **播放**：按了封面才載入、開始播（影片有配樂，不自動播放、不先下載），播完封面回來。沒有 JavaScript 時是一般的 `<video controls preload="none" playsinline>`，影片的畫面當底圖（只有這時候才下載）。影片只有配樂，畫面上的字已經說明內容，不另外做字幕。
- **CSP**：`_headers` 加 `media-src 'self'`，不然影片會被擋。`/videos/*` 快取一天，跟圖片一樣。
- **結構化資料**：首頁的 JSON-LD 加 `VideoObject`（名稱、說明、封面、上傳日期、長度、影片網址），讓 Google 的影片搜尋找得到。

## 16. Windows 版的頁面

**首頁維持以 Mac 為主，另外做一頁 Windows 版**：首頁的標題、說明是照「Mac 會議記錄」優化過的（§14.3），改成兩個平台各半會影響 Mac 的搜尋，對現有使用者也比較亂。

沒有 Windows 版的 release 時（例如 `--releases` 只給 Mac 的版本試建置），不產生 Windows 的頁面、首頁不出現 Windows 的連結、常見問題寫「開發中」（4.0.0 以前的樣子，同 §7）。

### 16.1 Windows 版的頁面（`/windows/`、`/en/windows/`、`/ja/windows/`）

版面、每一段在 §29.9。內容的規矩：

- 只寫 Windows 版有的：Windows 沒有即時翻譯和字幕視窗，這一頁不提；快捷鍵寫 Windows 的。
- 效能只寫量過或確定的事：40 分鐘的會議 RTX 3060 約 8 分鐘、同一台只用 CPU 約 30 分鐘（requirements R27 R4.6、N2 的實測）；NVIDIA 顯示記憶體 4 GB 以上最好、驅動 527 版以後；AMD（含內顯）直接用；Intel 先跟 CPU 比過一次，真的比較快才用；只用 CPU 時筆電可能比會議本身還久，等不及改用「快速辨識」。不寫沒量過的 CPU 等級、顯示卡型號清單；有更多電腦的實測再補。
- 下載：系統、記憶體、磁碟空間（模型約 2 GB，NVIDIA 另外約 1.1 GB、AMD 另外約 60 MB）、顯示卡；x64 的下載按鈕、ARM 的連結；安裝三步；SmartScreen 的示意圖（§16.3）；智慧型應用程式控制的說明。
- 常見問題：要付費嗎、沒有訂閱能整理嗎、沒有 NVIDIA 顯示卡可以用嗎、為什麼 Windows 會擋下來、Mac 和 Windows 的會議可以互通嗎（.shiyin 封包，聲紋不互通）、需要網路嗎、支援 Windows 10 嗎。
- 截圖（Windows 版真的畫面，跟 Mac 的截圖同一份示範資料）：`docs/images/windows/`、`docs/images/en/windows/`（日文版用英文的）。網頁只用 **summary**（首屏、下載區、方案頁；淺色、深色各一張，跟著主題換），其他四張（recording、transcript、mindmap、organize，5.0）只有 README 用。summary 是虛擬機 150%（桌面 1920×1200，§16.4）、視窗 1200×720 拍的，截出來 1782×1071，裁掉四周 2 px 的視窗邊框、上下再各裁到 960 寬是偶數，成為 1778×1064；四角照 Windows 11 的圓角（8 DIP）改成透明。**整個視窗要在工作列上面**（`snapwin.ps1 place` 的 `-Top`，預設 6）：壓到工作列時底部會被蓋住，裁掉之後播放鍵像被切掉。**長寬要是偶數（960 寬的版本也是；`make-images.sh` 看轉出來的實際檔案）**：sips 轉奇數尺寸的圖會產生壞掉的 AVIF（grid 不對），Chrome 看得到，Safari 和用 libavif 的瀏覽器一片空白。`make-images.sh` 遇到奇數尺寸會停下來。心智圖（mindmap）例外：Windows 的側欄不能收，960 寬放不下整張圖，改在 125% 拍 1340×780 的視窗，裁成 1656×960。
- 結構化資料：`SoftwareApplication`（operatingSystem 是 Windows 11、下載網址是 x64 的安裝檔、截圖是 Windows 的）、`FAQPage`。sitemap 加這三頁（lastmod 用 Windows 版的發布日期）。

### 16.2 首頁和其他頁（有 Windows 版時）

- 首屏按鈕旁邊、導覽、下載區、頁尾都有 Windows 版的入口；用 Windows 的訪客首屏換成 Windows 版（§4.12、§22.2）。
- 常見問題「有 Windows 版或手機版嗎？」：有 Windows 版（Windows 11，x64 和 ARM），功能跟 Mac 版一樣，連到 Windows 頁。結構化資料的 FAQ 跟著。
- `/llms.txt`：寫出 Windows 版的版本、需求和頁面連結。

### 16.3 SmartScreen 的示意圖

Windows 使用者最容易卡住的是第一次執行時的 SmartScreen（拾音還沒有程式碼簽章，§14.1 of design-windows）。用 CSS 畫兩格簡化的示意圖，不用截圖（截圖只有虛擬機的中文畫面，英文、日文版也要能用）：左邊是藍色的「Windows 已保護您的電腦」框，標出「其他資訊」；右邊是展開後的框，標出「仍要執行」按鈕。下面各一句寫要按什麼。文字照 Windows 各語言的介面（中文「其他資訊」「仍要執行」、英文 More info、Run anyway、日文 詳細情報、実行）。手機上上下排。

### 16.4 截圖怎麼拍（虛擬機）

- 示範資料：Mac 的 `~/Library/Caches/ShiyinDemo/home`（中文）、`ShiyinDemoEN/home`（英文）的資料庫用 `sqlite3 .backup` 複製，加上 `audio/`；中文的拿掉 Mac 截圖裡沒有的兩場（12、14）。兩邊的資料庫結構相同（requirements R28.5），直接放進虛擬機的 `C:\ShiyinDemo`、`C:\ShiyinDemoEN`，模型用硬連結。
- 解析度和縮放：UTM 會把高度定在視窗的高度（1044），這個高度最多 150%。用 `DisplayConfigSetDeviceInfo`（設定 app 用的同一個）改縮放，app 不用重開。截圖用 DWM 的外框（`DWMWA_EXTENDED_FRAME_BOUNDS`）和 `CopyFromScreen`，截圖的程式要宣告支援高 DPI（`SetThreadDpiAwarenessContext`），不然座標會被換算。
- 專案在有 iCloud 同步的桌面：`make-images.sh` 短時間內重寫同一個檔案時，iCloud 會留下「summary 2.avif」這種衝突副本（舊的內容），commit 前用 `git status` 看有沒有沒加進 git 的副本，刪掉。
- 工具在 `scripts/windows/vm/ps/`：`display.ps1`（解析度）、`dpi.ps1`（縮放）、`snapwin.ps1`（放好視窗、截圖）、`clickname.ps1`（用虛擬機的滑鼠點元件）、`setnotes.ps1`（填輸入框），用 `insession.sh` 在桌面跑。截完把縮放改回 100%、解析度改回 1024×768。
- 首屏的 summary（2026-12-22；2026-12-29 照同一個做法用 6.6.1 重拍）：示範資料用 Mac 的 `~/Library/Caches/ShiyinDemo2/home`、`ShiyinDemo2EN/home`（`sqlite3 .backup` 加 `audio/`，`models` 做連結），放虛擬機 `C:\ShiyinShoot`、`C:\ShiyinShootEN`；`settings.json` 要有 `hasCompletedOnboarding`、`hasSeenGuide`、`accountPromptShown`、`accountPromptCloud`（不然會跳帳號的提示）。`select 1`、`seekitem 252 summary:2`（英文 210）讓「上市日期延後」那條亮起來，點一下「紀錄」分頁（螢幕座標 566,295）讓標題列是使用中、焦點框收起來。右下角的 OneDrive「開啟 Windows 備份」提示要按「不，謝謝」，只關程序不會消失。拍完刪掉兩個資料夾（先 `cmd /c rmdir` 掉 `models` 連結）、縮放和解析度、深淺色改回原本的。虛擬機留著別的分支的原始碼時，先刪 `C:\src\windows`、`C:\src\shared` 再 `sync.sh`。
- 紀錄：點「紀錄」分頁讓焦點離開搜尋框（Lumio 那場，英文是 Kickoff 那場）；逐字稿：點 00:24（英文 00:22）那一段的時間，**再點一次「逐字稿」分頁**讓「從 00:24 開始播放」的提示框消失（只把滑鼠移開，提示框會留著）；錄音：`record-sim` 用 Lumio 的錄音（英文用定價那場），筆記用 UI Automation 填兩行，再點側欄讓筆記框沒有焦點，約 30 秒時截（4.1 的錄音畫面沒改，錄音的截圖沿用）。點擊用虛擬機裡的滑鼠（只送進虛擬機）。紀錄的播放位置 `seek 27.5`（英文 125），讓議題帶中間的一段亮起來（4.6）。
- 心智圖（4.6）：`notesview mindmap`，`dpi.ps1 125`、`snapwin.ps1 place … -Width 1340 -Height 780`（125% 時視窗最高約 780），中文 `select 3`、英文 `select 2`，`seek 100`；點「心智圖」（英文 Mind map）讓焦點離開搜尋框，`ps/wheel.ps1 1620 450 -6 1722 600` 捲到底（整張圖露出來，滑鼠移到視窗外，捲軸和提示框才會收起來），截完 `dpi.ps1 150` 或 100。裁切：`python3 scripts/windows/vm/crop-shot.py <截圖> <輸出> 1.25`（150% 的不用給縮放；會自動湊成偶數、四角透明）。拍完把兩個示範資料夾的 `notesView` 改回 list。
- 解析度（2026-11-17 起）：UTM 的視窗變小後虛擬機只有 1280×908，150% 放不下，拍之前 `display.ps1 set 1920 1200`（第一次有時會被釘回 908 高，再設一次並確認）；150% 時工作區底在 1128、125% 在 1140。拍完改回：先 `set 1280 1024` 才會變回 1280×908（直接 `set 1280 908` 回 -1）。（以前桌面是 1728×1044，`-Top 6` 整個在工作列上面。）OneDrive 的「開啟 Windows 備份」提示框會蓋在右下角、被截進去：`Stop-Process -Name OneDrive`，並把 `HKCU\…\Run` 的 OneDrive 拿掉（2026-10-25 已拿掉）。
- Mac 的截圖：見 §16.5（2026-11-29 起淺色、深色各一套，新的示範會議）。
- 截完檢查每張的透明度：視窗剛出現、切換時有淡入，太早截會截到半透明（幾乎全白）的畫面（中間的像素 alpha 要是 255）。
- 5.0 的 Windows 截圖（跟上面不一樣的地方）：
  - 資料：Mac 拍攝用的複本（`ShiyinDemo/shoot`、`ShiyinDemoEN/shoot`）`sqlite3 .backup` 加 `audio/` 放進 `C:\ShiyinShoot`、`C:\ShiyinShootEN`（模型硬連結），Windows 版直接開得起來；拍完刪掉。
  - 深色：虛擬機平常是淺色，開 app 前 `ps/theme.ps1 dark`（`AppsUseLightTheme`、`SystemUsesLightTheme` 設 0、廣播 `ImmersiveColorSet`），拍完 `light`。
  - 標題列要是使用中的樣子：點擊和 `snapwin snap` 要在同一次 `insession` 裡跑（下一個 PowerShell 一開就搶走前景，標題列變灰）；捲動之後點標題列空白處（150% 點 (700,25)、125% 點 (700,20)），等約 6 秒讓捲軸收起來再截。
  - 側欄：`sidebarexpand "folder:<名稱>" on|off`；`select` 會自動展開那場所在的資料夾，其他的要自己收回去。
  - 逐字稿：上方多了說話者頭像和「原文／精簡」，原地放會把 00:24（英文 00:22）那段切掉。改成 `seek 24.5`／`23.5`（同 Mac）、不點時間，用 `ps/scroll.ps1` 以 UI Automation 的 ScrollPattern 設清單的捲動位置（中文 4.97%，00:04 在最上面；英文 7.63%，00:12 在最上面）。滾輪捲一格會把第一段切一半。
  - 錄音：錄音島會擋在螢幕上方中間，視窗改放 `snapwin place … -Top 80`；會議名稱照 Mac 改成「Lumio 新品週會」「Pricing check-in」（`renamemeetingui <id>`，UI Automation 填名稱、按儲存）；`record-sim` 中文用 `audio\2.m4a`、英文 `audio\3.m4a`；截圖約要 4～5 秒，elapsed 26.5 秒（英文 28.5）開始截（音量條要亮，停在句子之間的停頓就重拍）；停止後會排正式轉錄，用 `purge <id>` 刪掉那場。
  - organize：`ps/org.ps1` 一次做完（用虛擬機的滑鼠右鍵點那一列、慢慢滑到「移到資料夾」、等 1.5 秒子選單展開、先水平滑進子選單再滑到那一項、同一個程序裡截主視窗）。視窗放 `-Top 168`（底邊貼齊工作區），WinUI 才會把子選單往上推進視窗裡；`-Top 6` 時子選單超出視窗底約 80 px。
  - `insession.sh` 用 here-string 包內容，腳本裡有 `'@`（Add-Type）時要寫成檔案再呼叫。

### 16.5 Mac 的截圖（2026-11-29 起；2026-12-29 用 6.6.1 重拍）

使用者覺得官網的截圖比較亂：原本的截圖是 960×672 的小視窗（字相對視窗大、擠）、只有深色、中文版的逐字稿是英文的 AMI 會議、說話者叫「說話者 1」、紀錄那場只有 1 分鐘。改成：

- **大小**：視窗 1200×780（`windowsize 1200 780`），截出來 2400×1560。官網最多顯示 960 寬，再大字會小到看不清楚（1280 寬時網頁上的字約 10 px）。
- **淺色、深色各一套**：`docs/images/<name>.png` 是淺色、`<name>-dark.png` 是深色（英文在 `docs/images/en/`）。官網、README 都用 `<picture>` 依系統選。Windows 的截圖只有 summary 有淺色、深色兩張（§16.1）。
- **示範會議**：`scripts/dev/site-shots/make-demo-zh.py`、`make-demo-en.py` 產生 fixtures 格式的 JSON（`python3 -I make-demo-zh.py demo-zh.json`）：虛構的「Lumio 秋季新品上市規劃會議」（英文 Lumio Fall Launch Planning），四個人都有名字（林佳怡、陳志明、王建宏、張雅婷；Emma Lin、Daniel Chen、Kevin Wang、Grace Chang），約 18／14 分鐘、65 段逐字稿、五個議題，中文版中文夾英文（Instagram、KOL、Oatly、PayLink、POS、Uber Eats…）；紀錄照 app 的格式寫好（摘要、決議、待辦、未決問題、議題、每個人的重點、兩題待確認）。另外九場只有標題和兩句的會議，分進「Lumio 新品上市」「客戶訪談」「設計評審」三個資料夾和「其他會議」。舊的 `organize-*.sql`（資料夾還是名字的時候）拿掉。
- **資料夾**：`~/Library/Caches/ShiyinDemo2/home`（中文）、`ShiyinDemo2EN/home`（英文），`models` 連到正式的資料夾。DEBUG 版用這個 `SHIYIN_HOME` 開（英文加 `-AppleLanguages "(en)" -defaultMeetingLanguage en`，共用設定的預設會議語言是中文時錄音會先當中文），`seedfixtures <demo.json>`；主角會議的錄音放一段同長度的靜音 `audio/1.m4a`（只為了播放條、時間點能點）。
- **什麼時候要重拍**：這幾張圖上看得到的畫面改了就要拍（2026-12-29 這次是 6.5.0 起內容會跟著視窗變寬，舊圖右邊空一大塊）。
- **拍法**：`scripts/dev/site-shots/shoot.sh zh|en`，五張、淺色深色各一張，兩種語言可以同時拍，約 2 分鐘；只重拍其中幾張就把名稱寫在後面（`shoot.sh zh recording`）。用建好的 DEBUG 版做一份測試版（自己的 bundle id、示範資料的複本、視窗放在桌面層），不會動到使用者的設定和資料。拍完自己檢查尺寸和透明度，**每一張還是要打開看過**。腳本裡做的事：
  - 側欄：中文 264（標題下面那一列剛好一行）、英文 280（預設；英文本來就會折成兩行）。
  - 紀錄：`seekitem <決議第 3 條的秒數> decisions:2`（那一條亮起來、播放條停在同一個時間）。
  - 逐字稿：`seek 60.5`（英文 48.5），正在播放的那一段在畫面裡。
  - 心智圖：收起側欄、`mindmapzoom` 縮到整張放得下（中文 0.79、英文 0.56，再小右上角的縮放鈕會露出一半；設好之後要切一次顯示方式才會重畫）、`livescroll 1` 捲到底。Windows 頁只放圖裡面的一塊（`windows.css` 的 `.map-only`），換了圖要跟著調位置。
  - 資料夾：在「其他會議」第一場按右鍵（`mouseat rightq 130 504`），`keyat down` 四次、`right`、`down` 兩次；選單是另一個視窗，主視窗和選單各截一張，照視窗的位置（點 ×2）疊起來。
  - 錄音：`record-sim <聲音檔> 1 0`，只錄麥克風（同時錄兩邊會多一條音量，按鈕只剩圖示）；麥克風的名字挑短的（「AirPods」），長的會被縮成「Ma…克風」。逐字稿是當場真的辨識出來的，每次會差一點，聽錯了就只重拍這一張。
  - 錄音用的聲音檔：中文是 `ShiyinDemo2/lumio-live-2.m4a`（`say -v Meijia` 念的六句，句子之間停一下，才會一句一行），英文是 `ShiyinDemo2EN/pricing-live.m4a`（AMI 的定價片段 ES2004a）。
- 出處：中文版的截圖全是虛構的示範會議，不寫 AMI；英文、日文版的錄音畫面是 AMI 的片段，出處寫在錄音那張下面。
- 拍完照 §6 跑 `site/make-images.sh`（AVIF、分享預覽圖），分享預覽圖變了就把 `site/src/content.mjs` 的 `og*.png?v=` 加一；拍之前先存一份 `defaults read com.weiwei.shiyin`，拍完比對沒有變。最後清掉 `~/Library/Caches/ShiyinBuild-siteshots` 和測試版在 `~/Library` 底下留的 `com.weiwei.shiyin.siteshots-*`。

## 17. 企業版的洽詢

信箱 `shiyin@weibuilds.com`：Cloudflare Email Routing 轉到作者的 Gmail，不公開作者自己的信箱（`site/src/content.mjs` 的 `CONTACT`）。

| 位置 | 內容 |
|---|---|
| Mac 首頁、Windows 頁的隱私區塊 | 企業伺服器那一段後面加一句「想在公司導入、架自己的企業伺服器，看企業版的說明，或寫信到…」（英文、日文同義），「企業版的說明」連到 §18 的分頁，信箱是 `mailto:` 連結 |
| README 的「企業伺服器」 | 最後加同一句 |

- 不寫價格、方案、「聯絡業務」這類字，語氣跟贊助一樣是順帶一提
- 不做表單：官網沒有後端，也不收訪客的資料

## 18. 企業版的分頁（`/enterprise/`、`/en/enterprise/`、`/ja/enterprise/`）

- 導覽列、頁尾有「企業版」（英文 Enterprise、日文 企業向け）；首頁隱私區塊的「想在公司導入…」連到這一頁。
- 只寫公司自己架的伺服器，不提拾音雲端；不寫價格、方案、「聯絡業務」；不放任何一家公司的資料。
- 內容（版面在 §29.12）：
  1. 首屏：「會議資料不出公司。」、一句說明、按鈕「寫信洽詢」（`mailto:`）和「跟個人版差在哪」。
  2. 錄音、逐字稿都留在公司：公司的顯示卡轉錄、轉完就刪、整理用公司選的模型、管理者只看得到數字。
  3. 分享給同事（期限、存取紀錄）；敏感資料整理前換成代號、資料庫可以加密；管理後台（用量、公司帳號登入、詞彙表、公司的規定、匯出浮水印、稽核紀錄、雲端紀錄〔§21 的開關〕）；員工照常用拾音；一個指令裝在公司的主機。
  4. 授權：授權碼（公司名稱、人數、到期日，伺服器自己驗證；人數算啟用中的員工）、需要的功能再打開（模組）、到期也不鎖資料（寬限 14 天，之後擋新的轉錄、整理，已有的照常看）。
  5. 怎麼導入：三步（寫信 → 在公司的主機裝伺服器 → 員工登入）。
  6. 個人版和企業版差在哪（2026-12-12 使用者：「企業版 官網可以寫詳細點 區分一般跟企業」，錨點 `#compare`）：一張對照表（`enterprise.mjs` 的 `compare.rows`）：前幾列用一句話寫資料放哪、轉錄、整理、分享、管理，後面逐項有沒有。
  7. 常見問題：要什麼主機、沒有顯示卡可以嗎、轉錄能不能交給外部的服務、資料會不會送到拾音、管理者看得到內容嗎、員工電腦上的會議留多久、雲端紀錄、整理用哪個模型、授權怎麼算、可以只用部分功能嗎、身分證和電話會不會送到模型、伺服器的資料有沒有加密、iPhone 可以用嗎、可以用 Microsoft 365／AD 登入嗎（目前只有 Google Workspace 和帳號密碼，其他寫信問）、跟個人版的差別、可以先試用嗎。
  8. 最後一段再放一次「寫信洽詢」和信箱。
- 功能照私人伺服器專案的公司版寫（`docs/requirements.md` 的 SR*），只寫已經做好、員工的拾音也接上的；還沒做的（公司聲紋庫、公告、兩步驟驗證、AD／LDAP、SAML、部門、角色分權…）和還沒在真的環境測過的（Microsoft 365 登入、內建整理模型）不寫，也不列「規劃中」（2026-12-12 使用者選「只寫做好的」）；價格照舊寫信洽詢。
- 畫面都是照真的後台畫的示意（虛構的 Lumio），員工人數、用量不寫成真的客戶。後台改版時對照著改。
- SEO：自己的標題、說明、canonical、hreflang、sitemap。內容改了要改 `enterpriseUpdated`（sitemap、結構化資料的日期）。

## 19. 指南做成說明文件（`/guides/`、`/en/guides/`；2026-11-30 使用者：「做一個像是 wiki 文件」「指南就可以做成文件，裡面可以寫各種詳細功能細節」「指南部分 UIUX 重新規劃，左邊有框線框起來，且分主題」，選了「主題→小頁，拆成短頁」）

- 導覽列照舊叫「指南」。指南照主題分，每個主題一個總覽頁（`/guides/<主題>/`：名稱、一句話、每個小頁一列），底下是一頁講一件事的小頁（`/guides/<主題>/<小頁>/`）；原本的教學文章網址不變（`/guides/<slug>/`）。
- 主題（id）：開始使用（`getting-started`）、錄音（`recording`）、轉錄（`transcription`）、會議紀錄（`notes`，含提問）、整理和分享（`organize`，含匯出、分享、email、MCP）、公司和帳號（`account`）、隱私和資料（`privacy`）、參考（`reference`：快捷鍵、Windows 版、Windows 版不同的地方、常見問題）、教學文章。首頁、Windows 頁、企業版的「了解細節」連到 recording、transcription、notes、organize、privacy、account 的總覽。
- 版面（樣子見 §29.13）：
  - 電腦上左邊是目錄，跟著捲動、太高時自己捲；最上面「搜尋指南」，下面每個主題一個 `<details>`（名稱是總覽的連結、右邊小箭頭），目前這頁所在的主題預設打開，目前這頁的字變深、變粗。
  - 中間內容最寬 720：麵包屑「指南 / 主題 / 小頁」、h1、一句話（小頁的 `desc`）、最後更新、內容；小頁只有一段時沒有 h2，好幾段時每段一個有錨點的 h2，寬度 1240 以上右邊列出「這一頁」。下面「上一頁／下一頁」照目錄的順序（主題的總覽、它的小頁，最後教學文章），跨主題連續。
  - 主題的總覽：標題、一句話，小頁一列一列。
  - 指南首頁：沒有側欄，大標題、大的搜尋框，下面一張攤開的目錄：每個主題一列，左邊名稱和一句話，右邊它的每一頁。
  - 手機：目錄收成內容上面的下拉（`<details>`，不用 JavaScript），搜尋框在裡面。
- 搜尋（`site/src/docs-search.ts`，建置時用 `stripTypeScriptTypes` 轉成 `/docs-search.js`）：索引是另外的 `/docs-index-<語言>.js`（§30.1）：每一頁的標題、主題、一句話、小標題、內文。每個詞都要出現，標題最重要，再來小標題、一句話、內文；最多八筆，打的詞標出來，對到小標題時連到那一段。↑↓ 選、Enter 或點了過去、Esc 清掉（輸入法選字的 Enter 不算）；打了字時目錄收起來、只列結果。沒有 JavaScript 時搜尋框藏著。
- 內容：`site/src/docs.mjs` 的 `DOCS` 是段落的材料（照 5.5.0 已經發布的功能寫，README、app 的使用說明、規格；還沒上線的拾音雲端不寫），`TOPICS` 是主題和小頁：每個小頁用 `from` 指定拿哪幾段、寫一句話的 `desc`（好幾段併一頁時另外寫 `h1`）。段落裡「`../舊的頁/#段落`」的連結產生時換成新的網址。Mac 為主，Windows 不同的地方各頁用灰色的「Windows」標出來，另外集中在參考的兩頁。錄音截圖的 AMI 出處跟著截圖。
- 語言：主題、小頁有中文、英文；日文版的指南首頁、面板列出日文的教學文章，主題、小頁連到英文（標「English」），日文之後再補。教學文章照舊只有寫了的語言。
- 樣式只寫進指南的頁面（`site/src/docs.css`）；`llms.txt`（英文的主題和小頁）列出每一頁，sitemap 在 Google 收錄官網之前先不放主題和小頁（noindex，§14.6）；結構化資料：小頁 `TechArticle`、總覽 `CollectionPage`，麵包屑到主題、小頁。頁面標題「小頁｜主題｜拾音指南」（英文「小頁 – 主題 | Shiyin Guides」）。

## 20. 拾音雲端的網頁（`/signin/`、`/account/…`、`/checkout/`、`/s/`、`/shares/`、`/redeem/`；2026-12-01 使用者：「後台應該只能提供api，頁面全部由官網處理」）

拾音雲端（app 設定「帳號」頁登入的雲端服務）給人看的頁面都在官網；雲端那邊只給 API（`/web/v1`，JSON）、檔案（錄音、`.shiyin` 封包、下載我的資料）和轉址（Google 登入、回到 app、舊的網址轉到這裡）。

- 網址（2026-12-02 上線前資安 review）：連結的 `href`、`src` 和轉址（`go()`）只用 `https:`、`shiyin:`、`blob:`（自己產生的下載）和站內的路徑，API 給的網址就算被弄壞了也不會變成 `javascript:`（`safeUrl()`；本機開發的 http 頁面才收 `http:`）。雲端紀錄頁的 `#` 有壞掉的 `%` 時當成沒有，不會卡在載入中。

- 頁面：每種語言（中文、`/en`、`/ja`）各一份，`site/src/cloud.mjs` 產生外框和文字（`CLOUD_PAGES`），`site/src/cloud.ts`（建置時 `stripTypeScriptTypes` 成 `/cloud.js`）依 `data-page` 向 API 拿資料畫：
  | 網址 | 內容 |
  |---|---|
  | `/signin/` | 「使用 Google 帳戶繼續」「透過 Apple 繼續」（`GET /web/v1/session` 的 `signin.google`、`signin.apple` 是 true 才放；Apple 的照它的規定黑底白字、左邊放標誌）：連到 API 的 `/web/v1/signin/<google|apple>?return=<這裡的路徑>`；app 的登入（`?app=1&state=…&challenge=…`，API 的 `/login` 有不只一種登入方式時轉過來）改成帶 `state`、`challenge`、`return=<語言的前綴>/`，登入完 API 轉到 `/signin/app/`。`signin.review` 是 true 而且是 app 的登入（`?app=1`）時下面多一個收起來的「審核人員登入」（信箱、密碼，`POST /web/v1/signin/review`，App Store 審核用，雲端的 design §6.9；審核人員從 iPhone app 進來，直接開官網登入的人看不到，2026-12-17 使用者問「這是啥」後改的）。失敗的原因多 `cancelled`（不是紅字）、`provider`；登入失敗的原因、刪除 30 天內「要復原帳號嗎？」（參數放在 `#` 後面，讀完從網址拿掉）；開發用的信箱登入（API 說 `signin.dev` 時） |
  | `/signin/app/` | app 登入完成：打開 `#url=` 的 `shiyin://auth?…`，另外放「打開拾音」；失敗時說明原因 |
  | `/account/`、`/account/devices/`、`/account/shares/`、`/account/plans/`、`/account/delete/` | 我的訂閱（方案和用量、訂閱、付款和收據、換方案、取消、繼續、下載我的資料）、已登入的電腦、我的分享、方案（價格向 API 拿，這裡不寫死）、刪除帳號 | 在 iPhone 用 Apple 訂閱的（`subscription.managedBy` 是 `app_store`）：我的訂閱只寫續訂日和「請到 iPhone 的『設定 → Apple 帳號 → 訂閱項目』或 App Store 管理」、連到 `manageUrl`，不放換方案、取消、付款和收據；方案頁不放購買按鈕、上面一行說明；結帳等 API 回 409 `apple_subscription` 時說同一句；刪除帳號時 Apple 的訂閱還會自動續訂，上面多一段說拾音取消不了、要先去 iPhone 取消，要另外勾「我知道…照樣刪除」才送 `acknowledgeAppleBilling`（雲端的 design §10.6.7、CD36；頁面打開之後才知道的，從 409 的內容補上那一段）。刪除、復原的說明不寫死 Google。刪除 60 天內再登入：登入頁的「要復原帳號嗎？」多「下載我的資料（不復原）」（`POST /web/v1/restore/data`，同一個 token，回來的檔案用 blob 存成 `shiyin-cloud-data.json`，帳號照樣是刪除的；雲端的 design §6.5；2026-12-02 從 30 天改成 60 天） |
  | `/checkout/?plan=&interval=` | 還沒訂閱：載入 Paddle.js 開結帳視窗；已經訂閱：換方案的確認。第一次訂閱的月繳有首月價（API 給 `intro`）：寫「首月 NT$199，第二個月起 NT$299／月」，付款前先 `POST /web/v1/checkout/transaction` 拿 `transactionId` 再開（折扣只有 API 建的交易帶得上，雲端的 design §10.1）；方案頁的月繳價下面也寫首月價 |
  | `/account/records/` | 雲端紀錄（R144.7、R144.10；`/web/v1/records`）：只看不改。列表照日期分組（標題、長度、資料夾；app 送來的會議只有日期，沒有幾點），上面一行用量；搜尋標題、逐字稿、會議紀錄（邊打邊找，符合的句子列在那一場下面、點了開那一場並捲到那一句；`partial` 是伺服器一次搜尋的時間用完了，說只找了比較新的、先選資料夾再找）；資料夾和垃圾桶用下拉選。一場會議是同一頁的 `#<id>`（`#<id>/<第幾段>` 是從搜尋點進來的那一句）：錄音、會議紀錄、逐字稿（點時間跳播）、參考文件的檔名，畫法跟分享的網頁版共用（`meetingBody`）。方案沒有雲端紀錄：雲端上也沒有東西時只說這個方案沒有、給「看方案」；還留著紀錄時上面寫保留到哪一天。我的訂閱多「雲端紀錄的空間」一列和到期的提醒，方案頁每個方案多一項（`recordsGB`，0 寫「沒有雲端紀錄」） |
  | `/s/#<代碼>`、`/shares/#<id>` | 分享的網頁版（連結、名單上的人）。給人的連結是 API 的 `/s/<代碼>`（app 的「從網址匯入」解析那個網址），打開時轉到這裡 |
  | `/redeem/#<碼>` | 兌換碼（雲端的 requirements CR15、design §21.4；2026-12-21 使用者要用兌換碼推廣 app）：碼放在 `#` 後面（不進伺服器的紀錄）。`POST /web/v1/redeem/check` 拿標題（照語言，沒填用中文）、能拿到什麼（會員幾天或到哪天、加額度和有效天數）、剩幾個名額、截止時間；沒登入的放「登入後領取」（按下去才把碼放進那個分頁的 `sessionStorage`，到 `/signin/?return=/redeem/`，登入完回來再拿出來放回 `#`：登入的網址不帶碼），登入了放「領取」（`POST /web/v1/redeem`）和「用 某某@信箱 領取 · 換帳號」（信箱從 `/web/v1/session` 拿）。不合條件的照錯誤的種類說明（`not_started`、`has_redeemed` 帶日期）：領過了、有方案、兌換的還沒到期、還沒開始是灰底的說明，其他是紅字、獎勵淡一點；兌過的、有方案的多一個「看我的訂閱」，其他的多一個「換一個兌換碼」。沒帶碼的是輸入框；只換了 `#` 也重新查。樣子（2026-12-21 使用者：「兌換碼的輸入匡好醜」「兌換後的動畫 這些都要考慮進去」；2026-12-29 換成 §29.15 的一張票）：輸入框是等寬的大字、大寫顯示、置中，空的時候「下一步」不能按，查的時候按鈕原地轉圈（不整頁換成載入中），打錯寫在框的下面、紅框、左右晃一下。從連結打開先畫骨架（0.25 秒後才淡入，很快回來就不會閃）。查到了：桌布上一張白色的票，能拿到什麼一項一行大字、一行灰字寫多久，撕線下面是兌換碼和「換一個」，再下面寫名額和截止。領取中按鈕轉圈，領取時才發現的錯誤寫在按鈕下面（滿了、用過了的按鈕關掉）。領到了跟付款完成同一個動畫（聲波長出來，字和每一項依序浮上來）、開始使用的兩步（第一步寫登入哪個信箱），「前往我的訂閱」「下載拾音」。減少動態效果時不動、不晃。我的訂閱：兌換來的會員寫「兌換的會員（標題），到 M/D，之後回到免費方案」、按鈕換成「訂閱方案」，最下面有「兌換碼」的輸入框（送出到這一頁）；方案頁：兌換來的會員每個方案都買得到，上面一行「訂閱之後，兌換的會員會換成你訂的方案」（API 的 `redeemed`）；加額度寫「每月多…」（有效期間內每一期的上限多）；退訂頁、我的訂閱的開關說明改成「提醒信」（額度、兌換的會員快到期）。方案頁（`/pricing/`，Mac、Windows 的「升級方案…」打開的）和登入後的方案頁，方案下面一行「有兌換碼嗎？在這裡兌換」連到這裡：入口都在官網，app 不用改。iPhone app 不連到這裡（App Store 不准 app 裡用自己的兌換碼解鎖） |
- 網頁付款（Paddle）還沒開時（R136.12）：結帳 API 回 503 `payments_unavailable`，`/checkout/` 說「網頁付款還在準備中。現在可以在 iPhone 的拾音訂閱：用同一個帳號登入，電腦上也會套用。」，按鈕從「再試一次」換成「看 iPhone 版」（`/iphone/`）。網頁付款開了就不會再出現，不用改頁面。
- 文字：三種語言都寫在 `cloud.mjs`，放成頁面裡的 JSON（`<script type="application/json" id="cloud-text">`，不會被執行）；API 的錯誤是代碼（`{ error: { kind } }`），這裡依語言顯示。
- 安全：登入狀態是 API 網域的 cookie（官網和 API 同一個 site，`fetch` 帶 `credentials: 'include'`；API 只允許官網的 Origin）。使用者、會議的資料一律用 `textContent` 放；只有分享的會議紀錄是 API 轉好、escape 過的 HTML。
- 建置：`SHIYIN_API_URL`（預設 `https://shiyin-api.weibuilds.com`；staging、本機換掉）。`_headers` 後面加上這幾頁的規則：先 `! Content-Security-Policy` 拿掉全站的，再換成多放行 API（`connect-src`、`media-src`）的；`/checkout/*` 另外放行 Paddle.js 和它的結帳視窗（`cdn.paddle.com`、`*.paddle.com`）。
- 還沒上線：建置時要 `SHIYIN_CLOUD_PAGES=1` 才產生這幾頁（2026-12-01 使用者：「mac app 要先上，官網才能上」）：staging 的 workflow 設了，正式的 `site.yml` 讀 GitHub 的變數 `vars.SHIYIN_CLOUD_PAGES`，app 發版開放雲端時才設成 1。產生了也不進選單和頁尾、`noindex`（`<meta>`、`X-Robots-Tag`）、不在 sitemap 和 `llms.txt`；入口等上線時再加。
- staging：`.github/workflows/site-staging.yml`，推 `site-staging` 分支就建置（`SHIYIN_API_URL` 指 staging 的 API）、部署到同一個 Pages 專案的 `staging` 分支（自訂網域 `shiyin-staging.weibuilds.com`），不動正式的官網。
- 本機測：API 跑在 `http://localhost:18100`（`SITE_URL` 設成官網的網址，CORS 才放行），`SHIYIN_CLOUD_PAGES=1 SHIYIN_API_URL=http://localhost:18100 node site/build.mjs`、`node site/serve.mjs`；兩邊都用 `localhost`（同一個 site，cookie 才帶得到）。

- 精簡模式（2026-12-01）：網址帶 `?embed=1` 時，這個分頁裡雲端的頁面不顯示整站的公告列、頁首、頁尾，也不顯示「我的訂閱」上面的選單（`sessionStorage` 記著，去登入再回來照舊）。給只需要做一件事的入口用，例如直接開 `/account/delete/?embed=1` 刪除帳號。

## 21. 還沒開放的功能先寫好、用開關關著：雲端紀錄（2026-12-01 使用者選「先把文字和頁面寫好，先不放上正式官網」）

雲端紀錄（R144）要公司的伺服器打開模組才看得到，目前沒有正式的伺服器開著；官網的內容先寫好，開放那天打開開關就上線。

- 開關：建置時的環境變數 `SHIYIN_CLOUD_RECORDS=1`。staging（`site-staging.yml`）設了；正式的 `site.yml` 讀 GitHub 的變數 `vars.SHIYIN_CLOUD_RECORDS`，開放時設成 1、重新部署。跟 §20 的 `SHIYIN_CLOUD_PAGES` 分開（那是拾音雲端自己的網頁；雲端紀錄公司的伺服器先有）。
- 方案頁（`pricing.mjs`）拾音雲端的對照表多「雲端紀錄」一列（Free 沒有、Standard 10 GB、Pro 50 GB）也用這個開關。
- 關著時：頁面、側欄、搜尋索引、sitemap、`llms.txt` 都沒有這些內容（`grep -r 雲端紀錄 site/dist` 是空的）。
- 內容：
  - 企業版的管理後台多一張「換一台電腦，會議都還在」（加密存在公司的伺服器、登入就同步、手機用瀏覽器看）；常見問題多一題「雲端紀錄存了什麼？管理者看得到嗎？」。`enterprise.mjs` 的常見問題標第三個元素 `'records'`，後台那一張在 `enterprise-page.mjs` 的 `TILES`。
  - 指南「公司和帳號」多一頁「雲端紀錄」（`/guides/account/cloud-records/`）：怎麼打開、存什麼不存什麼、每台都能改和多久同步、兩台同時改到同一場、手機的網頁版、關掉和登出、公司看得到什麼。`docs.mjs` 的段落、小頁標 `unreleased: true`，模組載入時沒開開關就濾掉。
- 還沒寫的（開放前補）：首頁要不要提、拾音雲端版的說法（空間照方案）、日文的指南。別台永久刪除時這台怎麼處理還沒定案，頁面先不寫。
- 驗證：不帶開關建置，`site/dist` 裡找不到「雲端紀錄」「Cloud records」「クラウド記録」；帶 `SHIYIN_CLOUD_RECORDS=1` 建置，企業版三種語言有那一張、那一題，指南中英有那一頁。

## 22. iPhone 版（2026-12-07 使用者：「官網要更新 可以下載iphone 版本，規劃一下」「還有相關介紹也要規劃」）

iPhone 版 2026-12-04 上架 App Store（Apple ID `6841512998`，iOS 26 以上，6.3.2 起也有 iPad（iPadOS 26 以上），147 個國家或地區，不含歐盟和中國大陸）。iPhone 版跟電腦版有幾個不同，官網的說法要跟著分開：

- 正式轉錄、說話者辨識、整理都在伺服器做（拾音雲端或公司自己的拾音伺服器）；手機上只有錄音和即時逐字稿。「雲端處理」預設關著，登入時才問；關著時什麼都不送，只是不轉錄、不整理。
- 不開源。官網不主動寫，但「免費、開源」「錄音不出電腦」「100% 在你的電腦上轉錄」只放在 Mac、Windows 旁邊；iPhone 寫「免費下載」。
- 不送匿名使用統計。
- 跟電腦一起用：Mac 版用 iCloud 同步，Windows 版用 .shiyin 封包；同一個拾音雲端帳號 iPhone、Mac、Windows 都能登入，方案也都套用。

使用者決定（2026-12-07）：README 加一行連到 iPhone 頁，不寫「不開源」；方案頁中文列 App Store 的價格，英文、日文寫台灣的價格、其他地區以 App Store 顯示的為準，官網訂閱（Paddle）的價格留著；站外（Threads、Discord、LinkedIn）先不發。

### 22.1 iPhone 版的頁面（`/iphone/`、`/en/iphone/`、`/ja/iphone/`）

文字在 `site/src/iphone.mjs`，版面在 `iphone-page.mjs`（§29.10）。

| 區塊 | 內容 |
|---|---|
| 第一屏 | 「iPhone 上的會議紀錄 app」（英文 A meeting-notes app for iPhone、日文 iPhone の議事録アプリ）、同首頁的大標語、一句說明；App Store 的徽章（連到 App Store）；小字「免費下載，需要 iOS 26」（日文的 app 介面語言寫在下載區的需求表） |
| 截圖 | 第一屏桌布上三張（會議清單、會議紀錄、提問），中間左右滑的五張（會議紀錄、提問、逐字稿、心智圖、清單）：模擬器的截圖（跟 App Store 同一份虛構會議，`docs/images/iphone/`、`docs/images/en/iphone/`，2026-12-29 用 6.6.0 拍，iPad 那張也是），縮成 660×1434，圓角、細線、陰影，**不畫 iPhone 的外框**（iPhone 版在 App Store 上架，要照 App Store 的行銷規定，不能自己畫 iPhone；電腦版不在 App Store，首頁的筆電是畫的、沒有標誌），淺色、深色各一套，黑主題用深色的（`-dark`，做法同 §16.5）。分享預覽圖、下載區一樣。iPad 一張（`docs/images/ipad/`、`docs/images/en/ipad/`，1032×1376）、iPhone Duo 打開的內螢幕一張（`docs/images/duo/`、`docs/images/en/duo/`，1426×1002）。中文、英文各一份，日文用英文的 |
| 鎖定畫面 | 「按一下就錄，鎖上螢幕也繼續。」：鎖定畫面上的即時動態（錄了多久、暫停、標記重點、停止），用 HTML 畫的，照 app 的 `LiveActivity` |
| 五個畫面 | 左右滑的一排（§29.4）：每張一句話、一句說明。一上一下交錯：紀錄、提問、清單從上面看，逐字稿、心智圖從下面看（提問的問題和答案在上面，切掉就只剩出處和一塊空白） |
| iPhone Duo | 打開是兩欄（會議清單、紀錄），闔起來停在同一場；圖是打開的內螢幕，整張都看得到（2026-12-29 使用者：「iphone duo?」） |
| iPad | 左右兩欄一起看、接鍵盤的快捷鍵 |
| 還有這些 | 分享進來（語音備忘錄、LINE、郵件的錄音和影片）、資料夾（子資料夾、自動歸類）、iCloud 同步、小工具和捷徑、公司的伺服器、範本 |
| 轉錄在哪裡做（`#privacy`） | 一顆真的可以按的「雲端處理」開關（跟 app 一樣預設關著），下面兩欄：「留在你的 iPhone」（錄音、逐字稿和會議紀錄、即時逐字稿用 iOS 內建的辨識）；「打開雲端處理後送到你登入的伺服器」（錄音，轉完就刪；整理、提問用的逐字稿文字；分享的會議）。說明拾音雲端在臺灣、公司的伺服器由公司管；連到隱私權政策的 iPhone 段 |
| 方案 | 拾音雲端 Free 每月 120 分鐘轉錄、10 次整理；Standard、Pro 在 app 裡訂閱（用 Apple 帳號付款；摘要多一句尖峰時段優先、最優先轉錄）；公司有拾音伺服器就登入公司的；連到方案頁 `#cloud` |
| 下載（`#download`） | 三台裝置（iPhone 在前，§29.8）；需求表：版本（連 App Store）、系統（iOS 26 以上的 iPhone、iPadOS 26 以上的 iPad）、大小（App Store 讀來的）、網路（錄音、即時逐字稿不用，轉錄、整理要）、費用、地區；開始用三步（下載、允許麥克風就能錄、點右上角的頭像在「帳號」登入後選「打開雲端處理」）；電腦上看的人多一個 QR code（手機寬度藏起來） |
| 最近更新 | 不放（2026-12-07）：App Store 的更新說明會寫到打賞，官網不放打賞、贊助的文字（§13）。版本和「App Store 上的更新說明」的連結在下載區的需求表 |
| 常見問題 | 要付費嗎；錄音會上傳嗎；為什麼不在手機上轉錄（準的模型和說話者辨識在手機上慢、耗電，要全部在本機做用 Mac、Windows 版）；沒有網路能用嗎（能錄、看即時逐字稿，連上後接著做）；可以跟 Mac、Windows 一起用嗎（Mac 用 iCloud 同步、Windows 用 .shiyin 封包）；有 iPad、Android 版嗎；App Store 找不到（歐盟、中國大陸還沒上架） |

- App Store 的徽章：Apple 官方的黑色徽章，每種語言用自己的（`site/public/images/app-store-badge.svg` 英文、`-zh.svg` 繁中「App Store 下載」、`-ja.svg` 日文），從 App Store Marketing Tools 下載（`https://toolbox.marketingtools.apple.com/api/v2/badges/download-on-the-app-store/black/<zh-tw|ja-jp|en-us>`）。照 Apple 的規定：用黑色的、不改圖、高度至少 40 px、四周留徽章高度四分之一的空白，**一個版面只放一個**：只有 iPhone 頁的第一屏放；每一頁的下載區、首頁第一屏（用 iPhone 看的時候）是一般的按鈕「在 App Store 下載」。
- QR code：`site/public/images/iphone-qr.svg`，內容是 `https://shiyin.weibuilds.com/download/iphone`（轉到 App Store，之後換目的地不用重產），用 macOS 的 Core Image（CIQRCodeGenerator）產生再轉成 SVG（`site/make-qr.swift`）。
- 結構化資料：`SoftwareApplication`（operatingSystem `iOS 26`、downloadUrl 是 App Store 的網址、免費、截圖是 iPhone 的）、`FAQPage`。sitemap 加這三頁（lastmod 用 App Store 的版本日期）。
- Safari 的智慧型 App 橫幅：首頁和 iPhone 頁加 `<meta name="apple-itunes-app" content="app-id=6841512998">`，用 iPhone 的 Safari 打開時上面出現「打開／取得」。

### 22.2 首頁和全站

- 第一屏：標題、說明照舊以 Mac 為主（§14.3）；按鈕旁邊兩個連結是另外兩個平台。`platform.js` 判斷 iPhone（`iPhone` 在 user agent 裡）、Windows：首頁的按鈕換成那個平台的下載，標題、小字、旁邊的連結跟著換；用 iPhone 看首頁、Windows 頁是「在 App Store 下載」（連 `/download/iphone`）、iPhone 的需求和「看 iPhone 版的介紹」。Windows 頁用 Mac 看不換（§4.12），iPhone 頁都不換。
  - 做法：按鈕、小字寫 `data-alt-<平台>`（換成的字）、`data-alt-<平台>-href`；旁邊的連結每個平台一個 `<span>`，這一頁的那個寫 `data-off="<其他平台>"`（預設顯示），其他的 `hidden data-on="<平台>"`（連結不能用換字的做法，會把裡面的 `<a>` 洗掉）。沒有 JavaScript、判斷不出平台（iPad、Android、Linux）時照這一頁的。
- 下載區三台裝置（§29.8），這一頁的平台在前面：首頁 Mac、Windows、iPhone；Windows 頁 Windows、Mac、iPhone；iPhone 頁 iPhone、Mac、Windows。
- 頁首（2026-12-07 使用者：「也要重新規劃」，選了「平台並排」；接著「手機版的根本沒地方點」「全面修正」）：
  - 導覽：`Mac  Windows  iPhone   企業版  方案  指南`，平台和其他項目中間多空一點；右邊語言選單、登入（§25.3）、「下載」。目前這一頁的那一項字變深（指南的各頁沒有 route，看網址有沒有 `/guides/`）。
  - 「下載」：Windows、iPhone 頁到這一頁的下載區；其他頁到首頁的下載區，用 Windows、iPhone 的訪客到那個平台的下載區（`platform.js` 每一頁都載入）。
  - 860 寬以下（導覽放不下）：導覽藏起來，多一顆 ☰。點了從頁首下面展開一塊整寬的面板：上面三個平台，下面企業版、方案、指南、版本說明，每一列 48 點高。用 `<details>`，沒有 JavaScript 也能開關；`motion.ts` 的 `headMenus`：點外面、按 Esc（焦點回到 ☰）、點了面板裡的連結就收起，跟語言選單一次只開一個。
  - 400 寬以下頁首的間距、下載按鈕縮小；320 寬語言選單只留地球圖示（`aria-label` 照樣念出語言），英文的「Download」才放得下。
- 頁尾的「產品」加「iPhone 版」。
- 全站 RWD：Cookie 政策的 cookie 名稱（`<code>`）可以斷行；指南、教學文章的表格比畫面寬可以左右滑時兩邊出現淡淡的陰影；麵包屑照文字換行，前面幾段不從中間斷；上一頁、下一頁在手機上上下排。
- 首頁的隱私段照舊寫 Mac；下面的說明加一句「iPhone 版的轉錄、整理在伺服器做，見 iPhone 版的說明」。
- 常見問題「有 Windows 版或手機版嗎？」：有 Windows 版、也有 iPhone 版（App Store，iPad 也能用，轉錄和整理在伺服器做），沒有 Android 版。
- `/download/iphone`（三種語言）轉到 App Store（`https://apps.apple.com/app/id6841512998`，Apple 依訪客的地區開對的商店）。之後要分來源統計時，在網址加 App Store Connect 的 `pt`（供應商代碼）和 `ct`（來源），各管道用不同的 `ct`。
- 分享預覽圖全站共用一張，見 §29.14。
- `/llms.txt`：寫 iPhone 版的需求、伺服器轉錄和頁面。
- 雲端網頁的刪除帳號頁（`/account/delete/`）說明不分裝置（iPhone 的「刪除帳號…」開的就是這一頁）。

### 22.3 方案頁的拾音雲端

- 標籤「即將推出」改成「iPhone 版可以用」；說明改成：轉錄和整理在臺灣的伺服器做、用 Google 或 Apple 帳號登入；目前用在 iPhone 版（iPhone 的轉錄、整理靠它），電腦版之後開放，電腦上不用它也能用全部功能。
- 2026-12-14 電腦版開放（R136.12）：標籤改「iPhone、Mac、Windows 都能用」；說明改成 iPhone 的轉錄、整理靠它，Mac、Windows 在「設定 → 帳號」登入就能用（轉錄預設照舊在電腦上，要用雲端時自己選），電腦上不用它也能用全部功能。下面那一行的「在 iPhone 訂閱」加一句：用同一個帳號登入，Mac、Windows 上也套用這個方案（app 的「升級方案…」打開的就是這頁）。常見問題「資料存在哪裡？」的個人版加：登入拾音雲端、選了用它轉錄或整理時，錄音（轉完就刪）、逐字稿的文字送到拾音雲端。
- 2026-12-17 起方案頁整頁照 §25 重新規劃；下面兩條的價格、App Store 的價格照舊。
- 價格（2026-12-16 起官網訂閱為主：Paddle 的網域審核要網站上賣的是經過 Paddle 收款的，主要價格是 App Store 的會被當成別的通路；使用者選「官網價放主位」）：表格、卡片寫官網訂閱（Paddle）的價格（Standard NT$299／月，第一次訂閱首月 NT$199，年繳 NT$2,990；Pro NT$699／月，首月 NT$599，年繳 NT$6,990），下面放「訂閱拾音雲端」按鈕到方案選擇頁（`/account/plans/`，雲端網頁有產生時才放，§20）。不寫「即將推出」：Paddle 還沒開通前，結帳回 `payments_unavailable` 時引導去 iPhone（§20）。
- 下面兩行：先寫官網訂閱（新台幣、含稅；登入後選方案，付款由經銷商 Paddle 處理，付款後馬上套用；隨時在「我的訂閱」取消；第一次付款 7 天內全額退款；條款、隱私權的連結），再寫在 iPhone 訂閱（App Store 的價格：Standard NT$349／月、年繳 NT$3,490，Pro NT$799／月、年繳 NT$7,990，英文、日文註明其他地區以 App Store 為準；Apple 帳號付款、在 iPhone 的「設定 → Apple 帳號 → 訂閱項目」管理，續訂、退款照 Apple；在哪裡訂閱都一樣，同一個帳號 iPhone、Mac、Windows 都套用）。App Store 的數字跟 App Store Connect 一樣，改了兩邊一起改（iPhone 的 design-ios §19.3）。
- 「同時登入的電腦」改成「同時登入的裝置」（iPhone 也算，雲端照這個數）。常見問題「真的免費嗎？」「資料存在哪裡？」加 iPhone 版的一句。

### 22.4 隱私權政策、使用條款、退款政策

App Store 的隱私權政策網址、app 裡的條款連結都指到這三頁，要寫到 iPhone：

- 三頁都不寫打賞、贊助、感謝名單（§13，Paddle 會把有捐款的網站退件）：iPhone 的打賞寫成一般的「App 內購買」。
- 隱私權政策：簡單說加 iPhone 一條；新的一段「iPhone 版」（`#iphone`）：存在 iPhone 的資料、即時逐字稿在手機上（iOS 的辨識）、雲端處理預設關、打開後送到你登入的伺服器、推播的裝置代碼（登入時送到伺服器，送動態和公告）、iCloud 同步和備份存在你自己的 iCloud（我們拿不到）、App 內購買（Apple 處理付款，我們只收到交易的狀態）、自己選擇公開的名字（不寫打賞、感謝名單，§13）、不送匿名使用統計；「匿名使用統計」那段寫明是電腦版。拾音雲端的帳號寫 Google 或 Apple（Apple 的隱藏信箱）、「登入的電腦」改「登入的裝置」、說話者辨識 iPhone 在主機上做、付款分 Paddle 和 Apple、服務提供者加 Apple。
- 使用條款：開頭不寫「開源 app」，授權那段寫 Mac、Windows 版是 AGPL-3.0，iPhone 版從 App Store 下載、照 Apple 的標準授權條款（Licensed Application End User License Agreement）和這份條款；拾音雲端的帳號（Google 或 Apple）、付款（在 iPhone 訂閱時 Apple 是賣方，價格以 App Store 為準）、自動續訂（Apple 的：到期前 24 小時內續訂，要在到期至少 24 小時前關掉自動續訂）、取消（iPhone 的設定）、刪除帳號時 Apple 的訂閱要自己先取消；第三方服務加 Apple。
- 退款政策：開頭分成官網訂閱（Paddle）和 iPhone 的訂閱、其他 App 內購買（Apple）；新的一段：在 iPhone 買的由 Apple 退款（reportaproblem.apple.com），我們沒辦法替你退；7 天全額退款只適用官網訂閱。

### 22.4.1 指南：電腦版的拾音雲端（2026-12-14，R136.12）

「公司和帳號」主題（`/guides/account/…`，中文、英文）第一頁放「拾音雲端」（`/guides/account/cloud/`）：登入（設定 → 帳號 → 拾音雲端，Google 或 Apple）、登入後轉錄放哪裡（預設在這台電腦，可以改用拾音雲端）、整理工具多「拾音雲端」、帳號頁看方案和用量、額度用完或比單場上限長時怎麼辦、升級（目前在 iPhone 訂閱，同一個帳號電腦上也套用；網頁訂閱即將推出）、送出什麼（同隱私權政策的「拾音雲端」）、登出和刪除帳號。主題的說明改成公司的伺服器和拾音雲端都提。

### 22.5 指南：「iPhone 版」主題（`/guides/iphone/…`，中文、英文）

`docs.mjs` 加一篇 `iphone` 和一個主題（放在「參考」前面）：

| 小頁 | 內容 |
|---|---|
| `start` 開始用 | 需求、下載、允許麥克風、登入（右上角的頭像 → 帳號：拾音雲端用 Google 或 Apple，或公司的伺服器）、「要用拾音雲端轉錄、整理嗎？」選「打開雲端處理」、設定第一頁的「雲端處理」開關 |
| `recording` 錄音 | 按一下錄、鎖定螢幕和切到別的 app 都繼續錄、即時動態、錄音畫面的即時逐字稿｜我的筆記｜提問、拍照、小工具和長按圖示的捷徑 |
| `import` 分享進來 | 語音備忘錄的步驟（「⋯」→ 分享 → 拾音）、其他 app 的錄音和影片、「檔案」、.shiyin 封包 |
| `plans` 額度和方案 | Free／Standard／Pro 的額度、在 app 裡「升級方案…」、回復購買、在 iPhone 的設定取消、額度用完時（不寫「支持拾音」的打賞，§13） |
| `sync` iCloud 和電腦 | iCloud 同步（換手機會議跟著回來，錄音要聽才下載）、iCloud 備份；跟 Mac、Windows 互通用 .shiyin 封包 |
| `account` 帳號和隱私 | 什麼留在 iPhone、什麼送出去、雲端處理關掉時、登出、刪除帳號（設定 → 帳號 → 刪除帳號…，Apple 的訂閱要先取消） |

介面名稱照 iPhone 版的 `Localizable.xcstrings`（雲端處理 Cloud Processing、升級方案… Upgrade Plan…、刪除帳號… Delete Account…、iCloud 同步 Sync with iCloud）。日文照指南的做法連到英文。

### 22.6 App Store 的資料

- 建置時讀 App Store 公開的查詢（`https://itunes.apple.com/lookup?id=6841512998&country=tw`）：版本、這一版的日期、大小、最低的 iOS 版本。不讀更新說明（會寫到打賞，§13）。10 秒逾時；讀不到或 `--releases` 離線建置時用 `iphone.mjs` 裡的備用值（上次的版本），建置不失敗。
- App Store 的更新不會觸發建置；官網本來每天早上重建一次（§11），一天內會跟上。

### 22.7 README

下載那一段加一行 iPhone 版（App Store 的連結、轉錄和整理在伺服器做），「還沒有：…iPhone 版」拿掉（中文 `README.md`、英文 `.github/README.md`）。

### 22.8 驗證

- `node site/build.mjs`（連網、讀得到 App Store）和 `--releases` 離線（用備用值）都建得起來；`site/dist/iphone/index.html` 三種語言都有。
- iPhone 頁和首頁、方案頁、法律頁沒有把「開源」「錄音不上傳」用在 iPhone：`grep` iPhone 頁的「開源」「open source」「オープンソース」是空的。
- 本機預覽（`site/serve.mjs`）截圖：首頁、iPhone 頁、方案頁，桌機 1440、手機 390，中英日。
- iPhone 模擬器的 Safari 打開首頁：智慧型 App 橫幅、第一屏的按鈕換成「在 App Store 下載」；`/download/iphone` 轉到 App Store。
- 徽章、QR code 在 CSP 下載得到（只用自己網站的圖），QR code 用手機掃得到 `/download/iphone`。
- 2026-12-07 跑過：iOS 模擬器（iPhone 17、iOS 26）的 Safari 打開首頁，第一屏換成「在 App Store 下載」、中日文徽章、大標題斷行（`<wbr>`，Safari 在 keep-all 時不在「，」後面換行，原本把「。」單獨擠到下一行）；模擬器沒有 App Store，Safari 的 App 橫幅要在真的 iPhone 上看。Lighthouse 12（首頁、iPhone、方案、Windows、企業版、指南、教學文章、隱私權政策、日文 iPhone；手機深色、桌機淺色）：效能、無障礙、最佳做法、SEO 都 95 以上（指南的小頁、法律頁 SEO 69 是 §14.6 的 noindex）。示範的時間點用 `<span>`（沒有 href 的 `<a>` 會被當成壞連結）。

## 23. 定位和主打（W18，2026-12-08 使用者選「官網定位文案＋比較文章」）

官網要講清楚的是下面這幾點，照這個順序。不寫成「只有拾音」（照 §14.2 的規則）。

1. **Mac 和 Windows 都在自己的電腦上錄音、轉錄**，不用機器人進會議、錄音不上傳。Windows 頁的開頭要講這一點。
2. **台灣華語、中英夾雜轉得準**（Breeze ASR 25），也支援粵語、日文、韓文。
3. **可以查證的紀錄**：每一條都附時間點，點一下聽原話；整理時沒把握的人名、專有名詞、負責人列成「待確認」，回答後修正。
4. **公司可以自架伺服器**，資料不出公司（企業版頁的開頭）。
5. **免費、開源**（Mac、Windows），整理可以用自己的 ChatGPT、Claude 訂閱。

- 放在哪：首頁第一屏的第二行說明和功能的順序、Windows 頁的開頭、企業版頁的開頭、README 的第一段。首頁的 H1、`<title>`、description 照 §14.3 不動（搜尋已經照它優化）。
- 文案先給使用者看過再改 `content.mjs`（中英日）。
- 比較文章（§14.2 的 `meeting-notes-apps-compared`）照 2026-12-08 重新查證的資料更新：中文加 mm2t、Notion AI 會議筆記、Microsoft Teams Copilot、Google Meet 的 Gemini 筆記（中文支援的情況），英文加 MacWhisper、Notion；價格、免費額度、處理位置、中文支援、記住人的聲音每一格都附來源和查證日期，規則照 §14.2（公平、寫出別人的優點和拾音不適合的情況、沒用同一批錄音測過就不排準確度名次）。

## 24. 準確度（W19，2026-12-08 使用者選「公開準確度」）

- 一篇指南 `/guides/transcription-accuracy/`（中文、英文）：拾音各轉錄引擎（Breeze ASR 25、Qwen3-ASR、Whisper large-v3-turbo、macOS 內建）在台灣華語會議、中英夾雜、粵語、日文的錯字率（中文用 CER，中英夾雜用混合錯誤率），表格加一句白話（「每 100 個字錯幾個」）。
- 測試資料：寫出來源、授權、總長度、錄音情況（現場、線上、手機）；只用可以公開說明的資料（公開資料集或自己錄的），不用使用者的會議。
- 方法可以重現：用 `scripts/dev/asr-eval.py`，頁面寫出怎麼跑；換模型、改轉錄規則時重跑、更新數字和 `updated`。
- 跟別的產品比：照 §14.2，沒用同一批錄音測過就不比；要比的話另外寫測法，先問使用者。

## 25. 方案、個人頁、結帳頁重新規劃（W20，2026-12-17 使用者：「建議客製化」「登入時應該會有顯示登入狀態 可以點進來個人」「需要規劃良好的UIUX(包含RWD)」「這一頁面啊 空間明明還有大，請好好規劃」「一般使用者未必會需要知道 應該只有企業用戶需要知道」「要讓使用者看完 是會想付錢的」）

### 25.1 怎麼讓人想付費

| 做法 | 放在哪 |
|---|---|
| 對號入座：每個方案一句「適合誰」（Free 偶爾開會、先試試；Standard 每週固定開會；Pro 天天開會、長訪談） | 方案卡最上面 |
| 推薦中間的 Standard：框線、「推薦」標籤；不寫「最多人選」（沒有數據） | 方案卡 |
| 首月價放大、原價劃掉，下面一行「第二個月起 NT$299／月」；年繳寫「付 10 個月用 12 個月」（2,990＝299×10） | 方案卡的價格 |
| 每小時會議多少錢（月繳 299÷15 小時≈NT$20，年繳 2,990÷12÷15≈NT$17；Pro 同算法，四捨五入到元） | 價格下面一行小字 |
| 先講好退路：7 天內全額退款、隨時取消、Paddle 處理付款（拾音看不到卡號） | 方案卡下面一行、結帳頁的摘要、方案頁的保證區 |
| 用完之前提醒：用量到 80% 那一列寫「快用完了」，不是最高的方案時給「升級」 | 個人頁的用量 |
| 免費方案的人在個人頁看到下一個方案的好處和首月價 | 個人頁「我的訂閱」 |

不做：倒數計時、「只剩幾名」、預設勾年繳、隱藏取消按鈕、把取消藏在客服後面。

### 25.2 方案頁（`/pricing/`）

主角是一般使用者：拾音 app 免費、要雲端選一個方案。企業版只在最下面一段（頁首本來就有「企業版」）。版面在 §29.11。

1. 標題「選一個跟你開會頻率合的方案」、一句說明（app 免費，拾音雲端把轉錄和整理交給雲端：不用自己設定 AI、電腦不用跑模型，iPhone、Mac、Windows 同一個帳號）。
2. 「你一個月大概開幾小時的會？」（§26.3）和月繳／年繳切換（預設月繳；年繳旁邊「付 10 個月用 12 個月」）：radio＋CSS（`:has`），不用 JavaScript，按鈕的連結跟著換（兩個 `<a>` 各放一個週期）。
3. 三個方案（寬的時候三欄，760 以下上下排，Standard 排第二）：名字（Standard 帶「推薦」）、適合誰、額度畫成一條聲音（一根是一小時）、價格、按鈕、每小時多少錢、重點（付費的第二項是尖峰時段的轉錄順序：Standard「尖峰時段優先轉錄，排在免費方案前面」、Pro「尖峰時段最優先轉錄，排第一順位」，雲端排隊照方案的優先序 Pro > Standard > Free，2026-12-17 雲端 CR2.6；只寫現在做得到的順序，不寫幾分鐘內開始）。按鈕：Free「免費開始」到登入；付費的月繳「首月 NT$199 開始」、年繳「訂閱年繳」，到 `/checkout/?plan=&interval=`（沒登入先登入，登入完回結帳）。下面一行退路和兌換碼的入口。
4. 一個帳號，每台都一樣：三台裝置擺在一起，下面四件每個方案都有的事。
5. 方案比較（`#compare`）：分組（雲端轉錄〔多一列「尖峰時段的順序」：一般、優先、最優先〕、雲端整理、分享、雲端紀錄〔開關〕、裝置），表頭是方案名和月繳價。
6. 放心試：7 天內全額退款、隨時取消、安全付款（Paddle 是賣方、處理付款和稅金）。
7. 常見問題：額度用完會怎樣、尖峰時段要排很久嗎、可以隨時取消嗎、可以退款嗎、錄音會留在雲端嗎、iPhone 訂閱和官網訂閱的差別（App Store 價格 Standard NT$349／月、年繳 3,490，Pro NT$799／月、年繳 7,990）、會有收據嗎、不訂閱也能整理嗎。
8. 兩個結尾：「還沒有拾音？」（電腦版免費、開源，不登入也能用；下載、看 iPhone 版）和「公司要一起用，資料不能出公司？」（了解企業版）。個人版和企業版的對照表只在企業版頁。

價格、額度寫在 `pricing.mjs`（跟雲端的方案表一樣，改了兩邊一起改）；個人頁的方案向 API 拿，卡片的樣子共用 `plans.css`。

### 25.3 頁首的登入狀態

- 登入過拾音雲端的瀏覽器才查：`cloud.js` 拿到登入的使用者時在 `localStorage`（`shiyinCloud`）記名字，登出、被登出時刪掉；`motion.js` 每一頁看有這個記號才 `GET /web/v1/session` 確認（沒登入過的訪客不會連到 API），確認了顯示頭像（名字第一個字）和名字，點了到「我的訂閱」；查到沒登入就刪掉記號、不顯示。全站的 CSP 加 `connect-src` API（只有產生雲端網頁時）。
- 沒登入（2026-12-17 使用者：「在沒登入時 頁面上沒地方登入」）：同一個位置是文字的「登入」（旁邊的「下載」是主按鈕），到登入頁、登入完到「我的訂閱」；520 以下、861～920（連結都還在頁首）只剩人像圖示；☰ 面板最上面一列「登入」（人像、「拾音雲端的方案、電腦和分享」）。HTML 先放「登入」，motion.js 看到記號才換成頭像（沒登入的訪客不會閃）；查到沒登入、被登出時換回「登入」。雲端的頁面沒有記號時 cloud.js 問一次 `/session`（剛登入完直接轉回結帳頁、從信件點進分享），登入了就換上頭像。登入頁（含 app 的登入）不放。
- 位置：「下載」左邊的文字連結；920 以下只剩頭像；放不下時名字先縮成「…」（頁首其他字不換行，日文被壓一點就會逐字斷成兩行）；420 以下頭像、「登入」都收進 ☰ 面板（日文的「日本語」「ダウンロード」最寬，401 寬會擠到換行）；☰ 面板最上面多一列帳號（名字、「我的訂閱」）。

### 25.4 個人頁（`/account/…`）

- 外框：寬的時候左邊側欄（帳號：頭像、名字、信箱；選單：我的訂閱、方案、已登入的電腦、我的分享、雲端紀錄；最下面登出），右邊內容；目前這一頁旁邊一根金色的聲波。左邊對齊頁首的標誌、右邊對齊「下載」（跟全站同一個 `--side`；2026-12-29 使用者傳來自己帳號的畫面：原本自己訂最寬 1160，寬的螢幕上比頁首往內縮 60）。側欄 172～232（1024 寬的平板，右邊要留得下方案的三欄），名字、信箱不切掉：放不下就換行，信箱先從 `@` 前面換、一段自己還放不下才在「.」「-」前面換（同一個人常有好幾個帳號，要認得出是哪一個）。860 以下側欄變成上面一列帳號＋可以左右滑的分頁。讀到資料之前就照這一頁的寬度留好位置，讀到之後版面不會跳。
- 換頁不重新載入（2026-12-17 使用者：「左邊啊 明明都很固定 不用一直全部重新渲染」）：側欄的五頁、內容裡連到這五頁的連結，cloud.js 攔下點擊，`pushState` 換網址、側欄馬上換選取、右邊等資料時變淡（0.12 秒後才淡，快的不閃），資料到了只換右邊；頁首、側欄、登入者都留著。分頁標題、語言選單和頁尾的語言連結跟著換；焦點移到新標題。上一頁、下一頁照樣用（`popstate`；雲端紀錄的 `#` 記著現在畫的是哪一場，`popstate`、`hashchange` 誰先來誰畫，Chrome 在路徑也變時不送 `hashchange`）。點目前這一頁只重新整理右邊、不多一筆歷史；從別頁回到雲端紀錄，搜尋、資料夾重新開始。登出類的請求換頁也做完。換頁之後上一頁還在等的 API 回來就停住（`api()` 看換頁次數），不會畫到新的一頁；側欄、頁首的 `/session` 不受影響。錯誤只放右邊。按著 ⌘／Ctrl／Shift 點、別的頁（結帳、刪除帳號）照舊整頁載入。我的訂閱的 `?paid=1`、`?notice=` 顯示一次就從網址拿掉。
- 我的訂閱：
  1. 方案總覽，一張矮的卡、兩排（2026-12-29 使用者：「版面有點佔太大 可以不用這麼長」，380 → 202）：上排是方案的名字、狀態（續訂日、取消後到哪天、重算日）和主要按鈕（免費方案「升級方案」、付費的「換方案」、兌換的「訂閱方案」）；兌換的會員寫「兌換的會員，用到 {日期}，之後回到免費方案。」，兌換碼的名稱自己一行（名稱裡常有逗號，包在括號裡接在同一句很難讀）；下排左邊是這一期轉錄了多少分鐘，右邊一條聲波：用掉的是深色，停在金色那一根（不限的整條都是深色）。「快用完了」寫在數字下面。手機上按鈕跟方案的名字同一行，聲波在數字下面；說明比較長的（付款失敗、在 iPhone 訂閱）按鈕放在說明下面。
  2. 「目前的用量」：雲端整理、分享空間、雲端紀錄並排，數字放大、上限小一點、一條細線；到 80% 寫「快用完了」、不是最高的方案給「升級」。下面一行「額度在 {日期} 重算」；這一期結束就回免費方案的（兌換的、拾音給的、已經取消的）不寫，跨月的兌換還有下一期時照寫；扣款失敗時這一期停在付過錢的那一期、日期已經過了，也不寫。
  3. 免費方案：桌布上的一張紙，寫下一個方案（Standard）的好處、首月價（API 說有才寫）、按鈕直接到結帳。
  4. 訂閱和付款（付費的）、通知信、帳號（名字、信箱、下載我的資料、刪除帳號），寬的時候後兩段並排。免費方案沒有通知信那一段（不寄額度提醒，API 不回 `mail`），帳號那一段佔整列。
- 方案：同方案頁的切換和三欄（API 給的價格、額度、這個帳號有沒有首月價），目前的方案標「目前的方案」、按鈕關掉；下面「比較所有方案」到 `/pricing/#compare`。Apple 訂閱的照 §20。

### 25.5 結帳頁（`/checkout/`）

- 兩欄、都不拉寬（2026-12-17 使用者：「付款UIUX不合格 欄位都偏長」）：左邊摘要（桌布上的一張紙）、右邊「付款」，整組最寬 1040、置中；860 以下上下排，摘要在上（重點收起來）。先看買到什麼、多少錢，再填卡號。
- 付款：嵌 Paddle 的表單（Paddle.js `displayMode: 'inline'`、`variant: 'one-page'`、深淺色照打開表單那一刻的主題、不顯示折扣碼欄、信箱用帳號的不給改）；語言跟著網頁（繁中是 `zh-TW`，Paddle 不認得 `zh-Hant`、會整個變英文）。表單下面是退路一行（7 天退款、隨時取消、看不到卡號）和條款連結，靠近付款按鈕。開著的時候瀏覽器換了主題，表單不重開（會清掉填到一半的卡號），框留著打開時的底色，字才看得到；切換月繳、年繳重開時就跟上。
- 月繳／年繳切換不重新載入（使用者：「年繳月繳的切換也是」）：另一個週期的 `/checkout` 進頁就先抓好；切的時候 `replaceState` 換網址（上一頁還是回方案）、換摘要，Paddle 的表單 `Checkout.close()` 再開新的（首月優惠的交易建一次，存的是請求本身，還沒回來就切走再切回來也只建一筆）。Paddle 還沒載入好就切：載入好之後開切過去的那個。
- 摘要：方案、適合誰、月繳／年繳切換（年繳旁邊「省 2 個月」）、重點、金額、「之後每月 NT$299，{日期} 起」。金額先寫原價再寫優惠（使用者：「年繳 你也可以顯示優惠 先寫原價再寫優惠」）：月繳是「小計 NT$299、首月優惠 −NT$100」，年繳是「月繳 12 個月 NT$3,588、年繳優惠 −NT$598」（月繳價從 `/plans` 拿，拿不到就只寫小計）；再來是今天付（Paddle 的 `checkout.loaded`／`checkout.updated` 給的總額，還沒載入時先用 API 的）、其中稅金。
- 付款完成（2026-12-17 使用者：「付完款 沒有動畫之類的嗎？」）：不給 Paddle `successUrl`，`checkout.completed` 時同一頁換成完成的畫面：圖示的那幾根聲波從一條線長出來、中間金色那根最後到，字慢一點浮上來（減少動態效果時直接顯示）、「歡迎加入 {方案}！」、收據寄到哪個信箱。下面的狀態：先「正在開通方案⋯」，每 1.5 秒問一次 `/account`，方案變成買的那個才換成「方案已經開通，現在就能用。」並列出「現在你有」的額度（API 要等 Paddle 的通知，通常幾秒；最多問 20 次，還沒好就說會寄信、稍後到「我的訂閱」看）。再來是開始使用的兩步（同歡迎信：登入、選用拾音雲端轉錄和整理）、「前往我的訂閱」「下載拾音」、7 天退款和隨時取消一行（買完的安心）。「我的訂閱」的 `?paid=1` 訊息留著（舊的連結）。換方案（已經有訂閱）照舊是確認，放在同一個版面。

## 26. 手機看得清楚、常用的事做得到（W21，2026-12-22 使用者：「官網自我迭代 優化UIUX & 功能 ＆ 風格」）

盤點現站（中、英、日，寬 1440 和 390）找到的問題和要加的東西。中、英、日三份一起改；沒有 JavaScript 時內容都要看得到。

### 26.1 手機

- **首屏示範**：手機上是直式的視窗，不左右平移（§10.4）。
- **方案比較表**不能把整頁撐寬：表格在自己的框裡左右滑。
- **「把下載連結傳到電腦」**：手機、平板（寬 700 以下或觸控）在首屏的下載按鈕下面和下載區放一顆；有系統分享面板就開（AirDrop、訊息、郵件），沒有就複製連結並顯示「已複製」；沒有 JavaScript 時是寄給自己的 `mailto:`。連結是首頁的下載區（`/#download`，打開的電腦照自己的平台換），不直接給 DMG（傳到 Windows 會下載到 Mac 版）。Windows 頁同樣有。

### 26.2 版本說明（`/changelog/`）

- 上面一個搜尋框（「找功能，例如：字幕」）：打字就只留下有那個詞的版本、詞標起來，寫出幾個版本符合；找不到時寫「沒有找到，試試別的詞」。
- 寬的時候（1100 以上）左邊一欄按月份的清單，點了捲到那個月最新的那一版。
- 預設只列最新 10 版，下面「顯示更早的版本」；搜尋找的是全部；網址帶 `#v…`（app、公告列連過來的）指到收起來的版本時全部展開。
- 三種語言各一份 Atom：`/changelog/feed.xml`（日文放英文內容，同版本說明頁），頁面 `<link rel="alternate">`，搜尋框旁邊「用 RSS 訂閱」。
- 沒有 JavaScript：沒有搜尋框，全部版本都在。

### 26.3 方案頁的「適合你」

- 月繳／年繳上面一列「你一個月大概開幾小時的會？」：2 小時以內、3～15 小時、16～42 小時、超過 42 小時（radio，預設都沒選）。
- 選了：那個方案鋪一層灰底、標「適合你」（原本「推薦」那個的灰底拿掉），手機單欄時排到最上面。超過 42 小時：三個都不亮，改在下面寫「電腦版在你自己的電腦上轉錄不限時數、免費；雲端最多每月 42 小時」。
- 選 2 小時以內時下面補一句「免費方案一場最長 1 小時」。
- 只用真的額度（2、15、42 小時，跟 `pricing.mjs` 同一份），純 CSS（`:has`），不用 JavaScript。

### 26.4 下載的平台

- 下載區自己平台的那一台標「你正在用」（`platform.js`）。第一屏的按鈕換成那個平台的時候（§22.2）也排到第一；第一屏不換的（用 Mac 的、看 iPhone 頁的）不搬，照這一頁的平台：看別的平台的頁，多半是要找那個平台的。
- Windows ARM（`navigator.userAgentData` 的架構是 arm，Chrome、Edge 給得出來）：下載按鈕直接給 ARM64 安裝檔、旁邊的小連結換成 x64。判斷不出來照原本（x64）。

### 26.5 內容

- 常見問題加三題：Intel 的 Mac 能用嗎（不行，要 Apple Silicon）；沒有 Claude、ChatGPT 訂閱能整理嗎（本機 Ollama／LM Studio、API key、拾音雲端免費額度，或不整理只要逐字稿）；換電腦怎麼搬（`.shiyin` 封包、iCloud 同步）。
- 教學「會議記錄工具比較」在首頁最下面的「更多說明」（有那一篇的語言才放）。

### 26.6 鍵盤

- 每一頁最前面一個「跳到內容」連結，只有 focus 時看得到。

### 26.7 驗證

- `node site/build.mjs`（正式站的 `SHIYIN_CLOUD_PAGES=1 SHIYIN_DEVELOPER_ID=1`）和不帶環境變數各建一次。
- 版本說明搜尋、展開、帶錨點進來；方案頁選時數；傳到電腦按鈕；沒有 JavaScript 的首頁、版本說明。其他照 §29.16。

## 27. 首屏先給看成品（2026-12-22 使用者問「如果你是使用者你滿意嗎？你看到會想用嗎」，看到回答後「你都不滿意了 還給我」）

手機第一屏原本看不到產品，示範從空視窗開始演、約 20 秒後才看到整理好的紀錄，想用的理由要捲很久。之後改版都要守：

- 標題下面一句就說出開完會會得到什麼，和錄音留在你的電腦（iPhone 訪客不寫這半句，那一版在伺服器轉錄）。
- 第一屏就看得到產品，手機（390×844）也看得到示範裡的會議紀錄。
- 示範一打開就有東西在動，十幾秒內看到整理好的紀錄，然後停下來（§29.2）；不是空視窗，也不一直輪播。
- 首頁不重複講：每個功能只出現一次，細節到指南。「第一次打開」「系統需求」在手機上收著。加一段之前先想能拿掉哪一段（手機整頁現在約 13,000 px，其中一條聲音那段佔 2,800）。

## 28. 右邊的小精靈（W22，2026-12-28 使用者：「右邊的小精靈 贈送20天的會員」）

一隻自己畫的小精靈躲在畫面右邊，只露出半張臉。點了它跳出來、嚇一跳、笑，打開對話框送一組兌換碼：可以按「領取」到兌換頁（§20 的 `/redeem/#<碼>`，沒登入先登入），或複製碼。程式：`site/src/sprite.mjs`（哪一個碼、三種語言的字、建置時問雲端）、`sprite.ts`、`sprite.css`；`build.mjs` 接成一支 `sprite.js`。

### 28.1 送什麼

- 碼是 `SHIYIN20`（`sprite.mjs` 的 `GIFT_CODE`），雲端後台「兌換碼」的一組（雲端的 design §21）：Standard 20 天，給新人（沒訂閱過、也沒兌換過），有人數上限。方案、天數、截止的時間照後台的，官網不寫死；不是送會員天數的組，對話框寫後台的標題。有截止時間的寫到幾點幾分，用看的人的時區（同兌換頁）。只給新人的組，後台的標題寫「送新朋友」：兌換頁在登入前就看得到標題，不是新朋友的人不會登入了才知道領不到。換活動：後台建新的一組，改 `GIFT_CODE`。
- **建置時**問雲端 `/web/v1/redeem/check` 這個碼還能不能兌，能兌才有這支 script。沒有這個碼、還沒開始、結束、暫停、兌滿、問三次都沒回答：整個網站都不放，建置照樣成功，原因印在紀錄最後的「小精靈：…」。
- 後台改了（暫停、兌滿、改天數）最慢到隔天早上 9 點的自動重建（§8）才跟上，要馬上換就手動跑「官網」workflow。這中間點「領取」的人，兌換頁會說已經結束、名額滿了。
- 沒有產生雲端的網頁（`SHIYIN_CLOUD_PAGES`）、用 `--releases` 離線建置時不放；要在本機看樣子加 `--gift <檔案>`（跟 API 同樣的格式）。

### 28.2 哪些頁有、什麼時候出現

- 有：首頁、Windows、方案、版本說明、指南（首頁、主題、小頁、教學）。沒有：iPhone 的介紹頁和 iPhone 主題的指南（App Store 3.1.1，iPhone 版不放兌換碼的入口）、企業版、法律頁、404、拾音雲端的網頁。
- 捲過半個畫面才探頭，第一屏留給產品。短的頁面照能捲的一半算，不能捲的一打開就在。
- 固定在右下角：高 720 以下的畫面小精靈小一點。頁首的選單打開時蓋在它上面；窄的畫面上，首屏示範的控制列、「一條聲音」停在畫面上時先躲起來，不蓋到最右邊的字；一排圖右下角的箭頭捲到它那裡時也躲（1460 以下）。
- 不出現的時候：這個瀏覽器在兌換頁領到了，或兌換頁說領過了、已經有方案、不是新朋友（`cloud.ts` 記 `localStorage` 的 `shiyin-code-<碼>`，登出、換頁都還記得；領到之後按瀏覽器的上一頁回來、別的分頁領到了，已經在畫面上的也馬上不見）；過了截止時間（頁面一直開著的，回到分頁或點它的時候不見）；畫面高 500 以下（橫放的手機，放不下對話框）；列印。

### 28.3 樣子和動作

原創的角色：青瓷色的連帽、奶油色的臉，頭上五根聲波跟 app 的圖示一樣、金色那根偏右。整隻是一張 SVG；它自己的顏色兩個主題都一樣，對話框和按鈕跟著主題換。

| 狀態 | 樣子 |
|---|---|
| 探頭 | 斜著露出半張臉，眼睛跟著游標看（手機看左邊的內容）；每隔幾秒眨眼、動一下聲波或多探出來一點，做完就停 |
| 滑過 | 多探出來、站直一點，聲波跳動 |
| 點了 | 跳出來站好，先嚇一跳再笑，揮手、散開幾個小點；左邊打開對話框 |
| 複製 | 按鈕換成「已複製」、小精靈跳一下；不給用剪貼簿的瀏覽器把碼選起來 |
| 關掉 | 按 ✕、Esc、對話框外面或再點一次小精靈：縮回去探頭，不會自己再打開 |

- 寬 600 以下、高 720 以下：小精靈小一點；寬 600 以下對話框改在它上面。
- 鍵盤：小精靈是按鈕，打開時焦點進對話框，關掉回到小精靈；沒打開時對話框裡的按鈕 Tab 不到。
- 減少動態效果時直接換樣子，沒有動畫、不做小動作。

### 28.4 隱私

沒有 cookie，不連 API（沒登入過的訪客不連，§25.3），不記誰看到、誰點了。成效看後台那一組的「兌了多少」「之後付費」。

### 28.5 驗證

- 建置：雲端回能兌、有截止日、送額度、沒有這個碼、還沒開始、結束、兌滿、429、403、連不上，各印對的原因，能兌才放。
- 瀏覽器：中、英、日 × 寬 320～1920（含 1366×625 這種矮的筆電），沒有橫向捲動、對話框都在畫面裡；滑鼠、觸控、鍵盤各開關一次；複製後只跳一次；減少動態效果時沒有動畫。Chrome 和 Safari 的引擎（WebKit）都看。
- 整條：本機的雲端 api＋後台＋帶正式 CSP 的官網，從點小精靈走到領到，回首頁、按上一頁小精靈都不再出現；已經有方案、付過錢的、領過的人也不再出現，兌滿的照樣出現到下次建置。

## 29. 外觀（W23，2026-12-28～29）

使用者看了原本的官網：「綠綠的 感覺ai味道偏重」「可能要大改」；看過第一版：「不好 很不適合」「重新規劃」；看過新的方向：「試試看」；筆電太大：「電腦的畫面過大 無法完整顯示」「下面選擇 會超出版面」；改好之後：「可 包含win ios 全部一起改」「全部做完給我看 包含會員相關 都要完整」；看過整站的預覽：「空間利用 電腦版可以切左右？」；看過左右版：「背景顏色過於相似」「看不出來有背景」「根據瀏覽器色系 會有 黑主題 白主題」。

想法：東西自己說話。第一屏就是正在開會的拾音，往下是同一條聲音換三種看法，再來是一張一張的真畫面。桌布是聲音的波紋，唯一的強調色是圖示中間那根金色的聲波，只用來標「現在說到這裡」「你在這裡」。

顏色（`style.css` 的 `:root`，每一頁都用這一份）：

| 名稱 | 白主題 | 黑主題 | 用在哪 |
|---|---|---|---|
| 背景 `--bg` | #FFFFFF | #000000 | 每一頁 |
| 字 `--text` | #1D1D1F | #F5F5F7 | 標題、內文、主要按鈕的底、選到的 |
| 次要的字 `--text-2`、`--muted` | #48484A、#626267 | #C7C7CC、#A8A8AE | 說明；日期、頁尾 |
| 線 `--line` | #D9D9DE | #37373A | 分隔線、表格 |
| 一整條的底 `--band` | #F1F1F3 | #18181B | 頁尾、公告列、黑主題打開的手機選單 |
| 一塊一塊的底 `--soft` | #E9E9EC | #242427 | 圖框、卡片、輸入框 |
| 按鈕的底 `--hover`、`--press` | #E0E0E4、#D3D3D8 | #333337、#434348 | 次要的按鈕、滑過的時候 |
| 疊在灰底上的面 `--card`、`--menu` | #FFFFFF | #3A3A3E、#242427 | 灰底卡片裡的按鈕和小塊；選單、對話框 |
| 連結的底線 `--link` | #C2C2C8 | #5A5A60 | 文字連結是字色加一條細底線，滑過變深；長得像按鈕的不加底線 |
| 金 `--gold` | #E2AE48 | #E2AE48 | 現在說到這裡、目前這一頁、這個月用到哪（寫成字時用 `--gold-text`） |

- **跟著瀏覽器換**（`prefers-color-scheme`），開著的時候換也馬上跟上，不放切換的按鈕。桌布、截圖、畫出來的 app、一條聲音、會員頁、付款的表單、網址列的顏色（`theme-color`）一起換；小精靈、說話者的意思、金色不變。
- 樣式裡寫 `theme(白, 黑)`，建置時展開（`site/src/theme.mjs`）：白的留在原地，黑的接在同一條規則後面、放進 `@media (prefers-color-scheme: dark)`。`@keyframes` 裡不能用（建置會停下來）。版面自己的變數不要跟顏色同名（`--text`、`--line`、`--fill`…）：蓋掉之後裡面用到那個顏色的整條會失效，畫面上只是少一條線，看不出來。不用 CSS 的 `light-dark()`：舊的瀏覽器不認得，也不能放圖片。**加顏色時先找現成的變數，沒有才寫 `theme()`，兩邊都要給**。畫在 `<canvas>` 上的從變數拿顏色（`home.ts` 的 `dye`）。
- **有底色的東西要一眼看得出來**：#F5F5F7 放在白底上對比只有 1.09，在使用者的螢幕上等於沒有。一塊一塊的底、按鈕跟後面那一層至少 1.16（頁尾這種一整條的 1.13）；灰底上面的小塊用 `--card`，不是再疊一種灰。桌布的天空也算：白天不能太淡，晚上不能全黑。
- 黑主題不是把白的反過來：越上面的東西越亮，陰影看不見的地方改用一條細的亮線；截圖換成深色介面的那一套（§16.5、§22.1）。

說話者四色（藍、桃紅、綠、紫，同 app，深淺色也照 app）只出現在畫出來的會議裡。Google、Apple、App Store 的按鈕和標誌照它們的規定。

字：系統字體（Mac 是蘋方和 SF）。大標題 56～72（手機 34～40）、粗細 600、置中；說明 17～21、灰色；內文 17、行高 1.75。畫出來的 app 視窗裡的會議標題用宋體（日文明朝體），跟 app 一樣。

### 29.1 共用的零件（`look.mjs`、`look.ts`、`look.css`）

| 零件 | 樣子 |
|---|---|
| `mast` | 第一屏：大標語、下面一段灰字（`<h1>` 是它的第一句）、膠囊按鈕（底是字的顏色）、點星（只有首頁、Windows 頁，§12）、另外兩個平台的連結、一行小字 |
| `first` | 包住 `mast` 和產品的畫面：寬 1240 以上左右、以下上下（§29.2）。首頁、Windows、iPhone、企業版四頁共用，桌布同一個高度、同一個位置。左邊那一欄照每種語言固定的高度（`--tall`）置中，前三頁換來換去標題不會跳；企業版的標題行數不同，照自己的高度置中 |
| `laptop` | 畫出來的筆電，照自己的寬度縮放；Mac 有瀏海（錄音島從那裡長出來），Windows 的沒有。在左右的第一屏裡不畫外框 |
| `gallery` | 左右滑的一排圖（§29.4） |
| `half` | 左右各一半，圖切到畫面的邊（§29.5） |
| `keep` | 隱私：一邊字、一邊大圖（§29.6）；`flip` 是圖在左邊，跟上下的段落錯開 |
| `also` | 「還有這些」：三欄字，沒有框、沒有圖示 |
| `questions` | 常見問題，細線隔開的 `<details>`；電腦上標題在左邊（往下捲時停著）、問題在右邊 |
| `install`、`requirements` | 下載區下面的步驟、需求；手機上先收著（`look.ts`） |
| `compareTable` | 對照表（方案頁、企業版），手機上在自己的框裡左右滑、第一欄黏住 |

- 桌布：`gold-1`～`3`、`pearl`，聲音的波紋，全部用程式算出來（`site/make-walls.py`），AVIF 加 JPG 備援。每張兩份：白天的，和黑主題用的 `-night`（同一片波紋，只留稜線上的光）。同一個畫面不放兩張一樣的。第一屏那一張照主題和螢幕的倍率 `<link rel="preload">`，只抓一張。
- 左右的留白全站一個算法（`--side`，內容最寬 1240）：頁首、頁尾、靠左排的段落（第一屏、左右各一半、隱私、常見問題、指南）外框一律整個畫面寬、留白放在 padding，不用 `max-width` 加 `margin: auto`。一直顯示捲軸的電腦（Windows、接滑鼠的 Mac）上兩種算法差半個捲軸，頁首的標誌會跟標題、頁尾對不齊。置中的一欄（方案、版本說明、長文、會員頁）本來就不跟標誌對齊，照原本的寫。`<canvas>` 上的留白用 `innerWidth` 算，才跟 `--side` 一樣。
- 樣式裡的 `svh` 建置時換成 `calc(… * var(--svh))`，不認得 `svh` 的舊瀏覽器用 `vh`：一個不認得的單位會讓整條不算數，標題的字級、第一屏的高度都會不見。
- 斷行：中文照詞斷（`word-break: keep-all`），可以換行的地方寫「|」（`ph()` 換成 `<wbr>`，標點後面自己補）。Safari 這時候只在空格換行，沒經過 `ph()` 的長句子（常見問題、安裝步驟）會斷在詞的中間，所以整頁做好後 `breaks()` 再把標點後面、左括號前面補一次；短的一段裡中英夾雜的空格不斷。標點的**前面**不能補（`big()` 用 `<span class="pu">` 包起來的也算），補了標點會跑到行首；整句沒有地方可以斷、又很長的中文，字串裡要自己寫「|」。會員頁的字是 `cloud.ts` 畫的，同一套規則：`cloudBody` 先把短的一段接起來，`breakable` 在標點後面補 `<wbr>`。日文標點少，照文節斷：Chrome 自己會（`word-break: auto-phrase`），Safari 不會，建置時用 `bunsetsu()` 算出文節補上（會員頁的字放零寬空格 U+200B）。`units()` 讓數字和單位、系統名稱和版號（Windows 11）不分開。`cloud.ts` 不用往回看的正規式、`URLSearchParams.size`：舊的 Safari 會整支停掉或沒反應。`big()` 把大標題的全形標點收窄。範圍大的選擇器只用 `text-wrap-style: pretty`：寫成 `text-wrap` 會蓋掉別處的 `nowrap`。
- 圖框用 `overflow: clip`（前面留 `hidden` 給舊瀏覽器）：`hidden` 的框會被瀏覽器的「在網頁中尋找」捲動，圖就歪了。
- 動的東西只有：首屏的示範、一條聲音、按了才動的（箭頭、開關、影片、選項）。**不做捲到才淡入**，內容打開就都在。減少動態效果時都停在完成的樣子。
- 沒有 JavaScript：畫出來的會議畫面不在網頁裡（§10.7），用 `<noscript>` 把空的框收掉；其他字、截圖、連結都在。
- `demo.css` 會跟著首頁載入，新的 class 不要叫 `.live`、`.bar`、`.star`、`.btn`、`.search`、`.sub`、`.m`。

### 29.2 第一屏：標題和示範

- 寬 1240 以上切左右（2026-12-29 使用者：「空間利用 電腦版可以切左右？」）：左邊大標語一句一行、說明、按鈕，靠左對齊頁首的標誌；右邊是放大的螢幕，桌布一直鋪到畫面的右邊，拾音的視窗整個看得到。一個畫面就有標題、下載、示範和示範下面的按鈕。
- 右邊**不放整台筆電**：外框和四周的留白會把視窗縮到七成，裡面的字看不清楚。桌面的樣子（Mac 的選單列和瀏海、Windows 的工作列）留著，看得出是電腦。
- 視窗的寬（`--win`）是畫面扣掉左邊那一欄，再照畫面的高換算：最少 700、最多 1180。寬不到 1440 時選單列只放前面幾個字，不碰到瀏海和長出來的錄音島（一直顯示捲軸的電腦，1440 的螢幕只有 1425）。
- 矮的筆電（高 770 以下）：視窗可以再縮到 640，字跟著小一點；高 690 以下，還沒演的時候「看它怎麼做出來的」疊在桌布的下緣，第一屏就按得到（高 630 以上；更矮的要捲一點）。
- 1240 以下上下排：標題置中，下面整台筆電，寬度照畫面的高換算（太矮的視窗不再縮）。1100 以下筆電放大到兩邊快貼齊畫面，700 以下換成一塊圓角的手機螢幕。
- 其他三頁的第一屏同一個排法：Windows 是桌面和工作列、iPhone 是三張截圖、企業版是瀏覽器裡的管理後台（縮小一點，表格的英文、日文少一欄）。
- 沒有 JavaScript、或畫面的那一支沒抓到時，企業版沒有東西可以放，排成一欄。
- 開場只演一次、大約 11 秒：一打開會議正在錄（瀏海兩邊長出錄音島），即時逐字稿快轉打出來，講完停下來，紀錄一段一段出現，停在整理好的紀錄。捲走就暫停。
- 下面只有「看它怎麼做出來的」和一句說明，按了才從錄音慢慢演、出現五個段落（§10.3）。

### 29.3 首頁：一條聲音

同一條波形停在畫面中間，捲過三段時換上面的字和下面的紀錄（`home.ts`，畫在 `<canvas>`，0.18 秒一根）：

| 段落 | 上面 | 下面 |
|---|---|---|
| 講過的話，找得回來。 | 正在說的那一句，字照說的速度亮起來 | 決議，點一條就跳到那一句 |
| 誰說的，分得出來。 | 四個人，正在說的亮著；波形換成每個人的顏色 | 四句話 |
| 十八分鐘，整理成五件事。 | 波形縮成整場，上面五塊議題 | 那個議題的重點 |

- 金色的指針是現在說到的地方。每幾秒自己換下一條；點了就停在那一條，右邊有暫停（Tab 一進來先走到它）；Tab 走到別段的按鈕會捲過去。
- 按了暫停再往下捲：還是停著，波形、字直接換成那一段的樣子；點了一條之後自己停下來的，換段時接著放。
- 放不放得下照內容量（語言、寬度、放大倍數都會變）：先少一點留白（`snd-close`），再小一點、不放說明、少一列（`snd-snug`），還是放不下（橫放的手機）或沒有 JavaScript 時不黏住，三段標題照順序排。量的是最高的那一個議題，不是正在放的那一個：不然手機的網址列一收，標題會跟著播到哪裡忽大忽小。
- 整段的高度用 CSS 先留好（`@media (scripting: enabled)`）：重新整理會回到原來的位置，不會跳到後面的段落。
- 減少動態效果時不會自己動。

### 29.4 左右滑的圖

開會時的六張：錄音島、沒有機器人進會議（參與者名單）、即時翻譯的字幕、待確認（真的可以選，下面的期限跟著改）、心智圖（真的截圖）、提問。每張下面一句話加一句說明、「了解更多」到指南。電腦上右下角兩顆箭頭，一次滑到下一張（連按幾下就走幾張；到底時按鈕變淡、焦點還在上面）；手機直接滑。

### 29.5 左右各一半

中英夾雜（三句真的難轉的話，英文詞標出來，下面是詞彙表）、整理工具（五個可以選的，寫清楚要不要另外付錢）。圖切到畫面的邊；手機上字在上、圖在下。

### 29.6 隱私

寬 1101 以上左右兩邊：一邊是標題、「留在你的電腦」「整理、提問的時候才送出去」、隱私細節的連結，一邊是大圖，切到畫面的邊；圖在左還是在右，跟上下的段落錯開。平板、手機是標題、圖、字從上到下。圖是螢幕的右上角（Windows 是右下角）：Wi-Fi 關著、拾音還在轉錄；視窗下緣的字淡掉，不切在一行的中間。最下面排滿的是三句小字：什麼時候錄音才會送出去（登入公司的伺服器、選用拾音雲端轉錄、把會議存到雲端或 iCloud、分享會議；Windows 沒有 iCloud）、企業版、iPhone 版。

### 29.7 影片

桌布上一句話、一顆播放（§15）。

### 29.8 下載

三台並排：Mac、Windows 是畫出來的筆電，螢幕裡是真的截圖；iPhone 只有截圖，不加外框（§22.1）。名稱、需求一行、按鈕、一兩個小連結。這一頁的平台在第一個，訪客自己的平台標「你正在用」（§26.4）。下面左右兩欄是第一次打開和系統需求，最後是點星（§12）。

### 29.9 Windows 頁（`windows.mjs`）

首屏（§29.2；Windows 的桌面、工作列、真的截圖，窄的時候是沒有瀏海的筆電）→ 轉錄要多久（三條聲音，長度就是時間：40 分鐘的會議、有顯示卡、只用 CPU；下面三欄寫哪一種電腦）→ 視窗關了還在錄（工作列右下角的選單，照 `Program.cs` 的 `TrayMenu`）→ 左右滑的四張（沒有字幕、錄音島）→ 整理工具 → 中英夾雜 → 隱私 → 還有這些 → 下載、安裝、SmartScreen（§16.3）→ 常見問題。心智圖只放圖的內容，不露出 Mac 的視窗。圖跟首頁用同一份，字寫 Windows 自己的（§31）。

### 29.10 iPhone 頁（`iphone-page.mjs`）

首屏（§29.2）桌布上三張截圖 → 鎖定畫面的即時動態 → 左右滑的五個畫面 → iPhone Duo（圖在左邊，打開的內螢幕整張）→ iPad → 雲端處理（開關真的可以按，下面那一句跟著換；兩欄寫留在 iPhone 的、打開以後才送出去的）→ 三個方案的額度和 App Store 的價格 → 還有這些 → 下載（電腦上多一個 QR code）→ 常見問題。不放兌換碼、小精靈、「開源」（§22、§28.2）。

### 29.11 方案頁（`pricing.mjs`，會員頁的「方案」共用 `plans.css`）

三欄不加框，選到的（或推薦的）那一欄鋪一層灰底。額度畫成一條聲音，一根是一小時，三個方案一比就知道差多少。中間一段三台裝置擺在一起。其他照 §25.2。

### 29.12 企業版（`enterprise-page.mjs`）

首屏（§29.2）桌布上一個瀏覽器視窗，裡面是管理後台的首頁，下面切掉 → 一場錄音的經過（收到、轉錄、送回、刪掉）→ 分享 → 遮蔽（按「員工看到的／模型收到的」換）→ 左右滑的後台六張 → 員工的帳號頁 → 終端機的一個指令 → 授權 → 三步導入 → 對照表 → 常見問題 → 寫信洽詢。

### 29.13 版本說明、指南、長文、404

- 版本說明：左邊版本號和日期，右邊改了什麼；版本之間一條線。上面搜尋、月份、RSS。
- 指南：首頁是一張攤開的目錄（每個主題一列）；小頁左邊目錄、中間內容、右邊「這一頁」，不加框、不用圖示。
- 長文（法律頁、教學）：一欄，標題靠左，上面一份段落清單。
- 404：一條沒有聲音的波形，只有現在這一格亮著。拾音雲端空的清單、整頁的錯誤也用這條線。

### 29.14 分享預覽圖

全站共用一張（`og.png`、`og-en.png`、`og-ja.png`，`site/og.html` 截的，1200×630）：桌布上標題「Mac、Windows 和 iPhone 的會議紀錄 app」（英文 A meeting-notes app for Mac, Windows and iPhone、日文 Mac・Windows・iPhone の議事録アプリ）和三個平台的截圖。首頁的標題、說明照樣以 Mac 為主（搜尋只看那些），預覽圖是貼到 Threads、LINE 時給人看的，每個平台都要看得到。換圖時 `content.mjs` 的網址把 `?v=` 加一：Threads、Facebook 依圖片網址快取，同一個網址不會重抓。

### 29.15 拾音雲端的網頁（`cloud.ts`、`cloud.css`）

功能照 §20、§25，樣子：

- 一段一條細線、標題、內容，不用框。個人頁的標題 40、段落之間 44，比介紹頁緊。主要的按鈕是字的顏色（白主題黑的、黑主題白的），一頁只有一顆；其他是灰的。輸入框灰底，焦點時底變成頁面的顏色、加一圈字色的框，打錯是紅框。
- 會停掉、刪掉東西的（停止分享、取消訂閱、刪除帳號）是紅字，滑過時加一圈紅框、不填底（2026-12-29 使用者：「紅匡就好」）；字不移動，框往外長，跟旁邊的按鈕留 10～14。觸控的螢幕沒有這個狀態。按鈕的顏色改過之後，滑過、按下、鍵盤選到三種都要量字和底的對比。
- 停止分享、取消訂閱、登出一台電腦先問一次，用自己畫的視窗（`cloud.ts` 的 `ask`），不用瀏覽器內建的 `confirm()`（2026-12-29 使用者：「為何是這種彈窗？」：內建的樣子不能改、會寫網址、不跟著網頁的樣子）。一張放在畫面中間、後面變暗：一句問句、一段會怎麼樣、兩顆按鈕。按鈕寫要做的那件事（「停止分享」），不寫「確定」；取消訂閱的另一顆寫「保留訂閱」（寫「取消」看不出是取消哪一個）。打開時停在不做的那顆，Esc、按外面都是不做。按下去在視窗裡轉圈、做完才關；沒成功的原因寫在視窗裡，可以再按一次。之後要先問一次的動作都用這一個；沒有 `<dialog>` 的舊瀏覽器才用內建的。視窗剛打開的 0.5 秒不收滑鼠、手指的點：連按兩下的第二下會剛好落在紅色的按鈕上（沒問就取消了），或落在外面（一閃就關）。登入過期時先把視窗關掉再去登入頁：按上一頁回來，瀏覽器會把整頁原樣拿回來。
- 取消、繼續訂閱：雲端只是轉告付款公司，要等它的通知才會變（通常幾秒），所以成功後照按的結果畫（`accountPage(changed)`），不要照馬上問到的舊狀態，不然會以為沒成功、再按一次；到期日、下面的按鈕要跟著說明一起換。做成了、但這一頁接著讀不到資料時，先寫結果（「已經取消…」）再寫讀不到。畫好回到最上面，說明才看得到。
- 沒填就送出：那一格紅框、左右晃一下，不跳瀏覽器的提示泡泡（表單都寫 `novalidate`）。
- 使用者自己取的名字（會議的標題、電腦的名字）照一般的規則換行，不照詞：很長的時候標點才不會跑到行首。
- 置中的一頁：登入、回到拾音、復原帳號、退訂、分享的密碼。
- 清單（電腦、分享、雲端紀錄）：一列一列，細線隔開；沒有東西時一條沒有聲音的線、一句話、要怎麼做。
- 用量是一條聲波（§25.4），兌換碼是桌布上的一張票（§20），付款完成、領到了是同一個動畫（§25.5）。
- 一場會議（分享的網頁版、雲端紀錄打開的那一場）當成一篇文章排：標題、日期和長度、錄音、會議紀錄、逐字稿。錄音的播放器自己畫（Safari 內建的是半透明的灰條，停在頁首下面時會透出後面的字）：播放、現在的時間、一條可以拖的線（方向鍵一次 5 秒）、總長、速度；往下讀時停在頁首下面。播到哪一句，那一句的時間變深、旁邊一條金色。**按播放之前不下載錄音**，還沒下載時長度用會議的長度。手機上待辦的表格一列變成一段：事項自己一行，負責人、期限、時間點接在下面，沒填的不寫。
- 刪除帳號：之前要知道的事一條一條列出來，要打勾才能按。
- 每一種帳號、每一種狀態（沒登入、讀取中、空的、有資料、快用完、用完、取消了、扣款失敗、在 iPhone 訂閱、兌換來的、連不上、太忙）都要看過。
- 雲端回 429（打開得太頻繁、伺服器正在忙）：每一頁都說「拾音雲端忙碌中，請過一分鐘再試。」（`T.common.busy`，跟連不上一樣是共用的，`cloud.ts` 的 `common`；內容不是 JSON 的 429 也算）。這一頁有更準的說法時用自己的：登入和兌換試太多次、連結或密碼錯太多次（`too_many`）；「搜尋太頻繁了」只有在搜尋時才說。

### 29.16 驗證

- 三種語言、寬 320～1920 每一頁：沒有橫向捲動、字沒有斷在詞中間（手機上的常見問題、指南、版本說明、法律頁這種長的內文照一般的換行，每行才會滿）、標點不在行首、圖沒有歪、按鈕按得到。第一屏另外看矮的（1366×650、1280×720）和很大的（2560×1300）。
- Chrome 和 WebKit；白、黑兩個主題每一頁、每一種狀態都看，開著的時候換過去、換回來各一次。字和底、每一塊底和後面那一層的對比用程式量，不用眼睛猜；滑過、選到的那一個、選到的裡面的小字也要量。Windows 的高對比模式看一眼：底色會被拿掉，按鈕、輸入框、切換要有框線。
- 左右的第一屏在有捲軸、沒捲軸時標誌、標題、頁尾都在同一條直線上；首頁、Windows、iPhone 換來換去標題不動。
- 減少動態效果、沒有 JavaScript、只用鍵盤，各走一次首頁、Windows、方案、版本說明。
- 會員頁接假的 API 走每一種狀態，再走一次整條：登入 → 兌換 → 方案 → 結帳 → 完成 → 取消、清單、分享的密碼、播放器。
- 站內連結和錨點全部打得開；沒有用到的樣式、圖、文字刪掉。
- 每一頁下載量、最大的東西多久出現、版面有沒有跳：首頁第一次打開約 460 KB 以內，CLS 0.05 以下。

## 30. 新外觀的搜尋和 AI（W24，2026-12-29 使用者：「官網大改版 一樣做seo geo優化」）

上線後的正式站 33 頁都查過：回 200、canonical 和 hreflang 正確、一個 H1、圖都有 alt 和尺寸、`/stage/` 照舊擋著（§10.7）。Google 上次抓首頁是 2026-12-27，還沒看過新外觀。要改的是下面這些。

### 30.1 指南：內容要多過目錄

- 每一頁的 `<main>` 裡有兩份一樣的目錄（電腦的側欄、手機的下拉），一共約 150 個連結；中文教學文章的正文只有 1,300～2,400 字，目錄的字佔了一半。
- `<main>` 只包文章；目錄、「這一頁」在外面。目錄只輸出一份，手機的下拉打開前由 `docs-search.ts` 從側欄複製；沒有 JavaScript 時下拉裡是一個連到指南首頁的連結。
- 搜尋的索引從每一頁搬到 `/docs-index-<語言>.js`（`window.DOCS_INDEX = …`，網址帶雜湊）：一頁少約 60 KB，換頁不用重抓。
- 文章寫出作者：「weiwei，拾音的開發者」，連到作者的網站。比較文章是自己寫自己的產品，要讓讀的人知道。

### 30.2 標題和說明

- 英文的說明 160 字以內、標題 65 字以內，搜尋結果才不會截掉一半；版本說明、指南首頁的標題和說明寫出是哪個產品、有什麼。
- 「錄音不會上傳」「絕不離開電腦」這種說滿的句子，在說明和 `llms.txt` 改成「錄音留在你的電腦」，並寫出什麼時候會送出去（使用者自己選了拾音雲端、公司的伺服器、iCloud、分享）。
- 首頁、Windows 頁常見問題的第一題是「拾音是什麼？」：一段話講完是什麼、在哪些平台、錄音在哪裡轉、用什麼模型、誰做的。單獨拿出來也看得懂，AI 引用時不用自己拼。

### 30.3 結構化資料

- 方案、企業版：加 `FAQPage`（照頁面上的常見問題）；方案頁加 `Service`（拾音雲端）和三個 `Offer`，價格從 `pricing.mjs` 的同一份來。
- 方案、企業版、版本說明、指南首頁加 `BreadcrumbList`。
- 不放評分、不放 `Product`（Google 會當成賣實體商品，要運費和退貨）。

### 30.4 不給搜尋引擎的頁面

- `/ja/changelog/`（內容是英文）、`/ja/guides/`（只有一篇日文，其他都連到英文）改成 `noindex, follow`、不放 sitemap，其他語言的 hreflang 不列它們。sitemap 33 → 31 頁。日文的內容補上後，從 `pages.mjs` 的 `HELD` 拿掉就會回來。
- 指南的主題和小頁、法律頁照 §14.6，Google 開始收錄之前不放。

### 30.5 信箱

Cloudflare 會把網頁上的信箱換成「[email protected]」，要跑它的 script 才變回來，搜尋引擎和 AI 讀到的是壞的聯絡方式。`layout` 用 `<!--email_off-->` 關掉。信箱本來就公開在 GitHub。

### 30.6 內容

- 比較文章（W18b）：2026-12-29 重新查證，中文加 Notion、Teams、Google Meet 的「幫我做筆記」，英文更新 Anarlog、Minutes、Meetily 的平台和價格，加 MacWhisper。每一格只寫官方頁面看得到的；官方沒寫的寫「沒寫」（例如雅婷的價格要登入才看得到）。官方自己兩頁說法不同的（Meetily 的說話者辨識）照寫不同。「要用手機錄就選別人」已經不對：拾音有 iPhone 版。
- 中英夾雜：錯誤率表加 Whisper large-v3（同一份模型頁）。
- 離線轉錄、ChatGPT／Claude：補 Windows、拾音雲端、什麼時候錄音會送出去。
- `llms.txt`：補拾音雲端的方案（從 `pricing.mjs` 來）、什麼時候錄音會送出去。

### 30.7 驗證

- 建一份跟正式站一樣的，比對改前改後：每一頁一個 H1、canonical 是自己、結構化資料解析得過、站內連結和錨點都在、`<main>` 裡沒有側欄。
- 指南在 1456、820、390 寬跟改之前比：版面不變；手機的下拉打得開、搜尋找得到；關掉 JavaScript 下拉裡有連結。
- 上線後：正式站的信箱是原文、`/docs-index-*.js` 抓得到；在 Search Console 重新要求收錄首頁和改過的文章。

## 31. 首頁和 Windows 頁不能是同一頁（W25，2026-12-31）

使用者：「麻煩你自己把可能的全部盤點後 修正」（Google 為什麼不收）。上線後的 31 頁兩兩比過（正文每 12 個字一段）：首頁和 Windows 頁中文重複 47%、英文 54%、日文 49%，其他頁都在 18% 以下。Windows 頁有五段直接用首頁的字。

- Windows 頁的「開會時」「整理工具」「中英夾雜」「隱私」「還有這些」改寫成 Windows 自己的內容（`windows.mjs` 的 `own`）；圖照舊共用。「還有這些」換成只有 Windows 才要知道的九件事，照指南的「Windows 版不同的地方」。
- 首頁不動。下載區、常見問題裡共用的下載卡片是同一份資料，照舊。
- 驗證：兩頁的重複降到三成左右以下（中文 26%、英文 30%、日文 27%，剩下的是下載卡片和共用的常見問題）；三種語言、寬 1456／820／390 沒有橫向捲動、版面跟改之前一樣；連結都打得開；每一句對過指南。

### 31.1 盤點過、不是原因的

Google 的檢索統計（90 天）：官網 200 佔 86%、沒有 403，主機狀態正常；404 都看過的那幾筆是 `app-ads.txt`（廣告爬蟲）。人工判決處罰、安全性問題、移除網址、安全瀏覽都沒有。`*.pages.dev` 和 staging 都回 `X-Robots-Tag: noindex`。31 頁都是一個 H1、canonical 是自己、hreflang 正確。Homebrew、GitHub 的連結帶 `nofollow`；沒帶的有 PromptQuorum 和 skillsllm。
