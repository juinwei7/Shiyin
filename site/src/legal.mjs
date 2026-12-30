// 隱私權政策、使用條款（docs/website.md §4.12）：照 app 和網站實際的做法寫，app 改了資料的流向要跟著改。
// 根據：匿名使用統計 design §30（Services/UsageStats.swift、workers/usage）；送給整理工具的內容 design §19、§39、§83.5
// （LLMProvider.sendsScreenImages）；更新 Services/Updater.swift；模型 Services/ModelStore.swift；回報問題 Services/ProblemReport.swift；
// 公司的伺服器 design §36、§99；網站 site/public/_headers（沒有 cookie、沒有第三方 script）。
// 拾音雲端（付費服務，雲端的 design §10、§12、§13）：錄音、結果最多留 2 天，整理的內容不存，IP 留 90 天，log 14 天，刪帳號 60 天內可以下載資料或復原（2026-12-02 從 30 天改）；
// 退款政策（2026-12-01 使用者選的：第一次付款 7 天內全額退款）。
// iPhone 版（docs/website.md §22.4）：正式轉錄、整理在伺服器、雲端處理預設關、推播代碼、iCloud、App Store 的訂閱和其他 App 內購買（Apple 收款、退款），iPhone 版不送匿名統計。
// Android 版（docs/design-android.md §17.5）：做法同 iPhone 版；沒有推播、沒有備份到雲端、沒有 app 內購買；文字辨識用 Google 的 ML Kit（內容不送出，ML Kit 送使用統計）。
// 官網不寫打賞、贊助、捐款、感謝名單（docs/website.md §13：Paddle 會把有捐款的網站退件），iPhone 的打賞寫成一般的 App 內購買。
// 段落的 body 是 HTML；{{contact}} 換成信箱的 mailto 連結，{{pricing}}、{{refund}}、{{privacy}}、{{terms}} 換成那個語言的網址。使用條款是草稿，法律用語由使用者確認。

// 內容改了就改這個日期（頁面的「最後更新」、sitemap）
// 雲端紀錄的那一段要伺服器開放才放（docs/website.md §21；2026-12-01 使用者看過中文）
const RECORDS = process.env.SHIYIN_CLOUD_RECORDS === '1';

export const legalUpdated = '2026-12-30';

const ul = (items) => `<ul>${items.map((x) => `<li>${x}</li>`).join('')}</ul>`;
const p = (...ps) => ps.map((x) => `<p>${x}</p>`).join('\n');

export const legal = {
  zh: {
    nav: { privacy: '隱私權政策', terms: '使用條款', refund: '退款政策', cookies: 'Cookie 政策' },
    ui: { updated: '最後更新：', toc: '這一頁的內容' },
    privacy: {
      title: '隱私權政策｜拾音 Shiyin',
      description: '拾音怎麼處理你的資料：電腦版的錄音、逐字稿、會議紀錄都留在你的電腦，整理時只有你選的整理工具會收到內容；iPhone 版打開雲端處理後，錄音才送到你登入的伺服器轉錄，轉完就刪；匿名使用統計不含會議內容，可以關掉。',
      h1: '隱私權政策',
      lead: '拾音是個人開發的會議紀錄 app，有 Mac、Windows、iPhone 和 Android 版。這一頁說明 app 和這個網站會處理哪些資料、送到哪裡，以及你可以怎麼控制。',
      sections: [
        { id: 'summary', h2: '簡單說', body: ul([
          '電腦版（Mac、Windows）的錄音、逐字稿、會議紀錄、聲紋都存在你的電腦上，我們拿不到。',
          '電腦版的轉錄、說話者辨識、即時逐字稿都在你的電腦上做，錄音不會上傳。',
          '手機版（iPhone、Android）的錄音、逐字稿、會議紀錄存在你的手機；正式轉錄和整理在伺服器做，只有你登入、打開「雲端處理」後，錄音和逐字稿才會送到你登入的伺服器（拾音雲端或公司的伺服器），錄音轉完就刪。',
          '你選了整理工具（例如 Claude、ChatGPT）時，整理和提問需要的內容會直接從你的電腦送到那一家；選「不整理」就什麼都不送。',
          '電腦版的 app 每天送一份匿名的使用統計，不含任何會議內容，可以關掉；手機版不送。',
          '沒有廣告，不賣、不出租任何資料。',
          '用拾音雲端時，雲端轉錄的錄音、雲端整理的內容會送到我們在臺灣的伺服器處理，處理完就刪；付款由 Paddle 或 Apple 處理，我們看不到卡號。',
        ]) },
        { id: 'local', h2: '存在你電腦上的資料', body: p(
          '錄音、即時逐字稿和正式逐字稿、會議紀錄、你的筆記、參考文件、會議中的截圖、聲紋、詞彙表和設定，都存在拾音的資料夾：Mac 是「~/Library/Application Support/Shiyin」，Windows 是「%LOCALAPPDATA%\\Shiyin」。API key 存在 Mac 的鑰匙圈或 Windows 的認證管理員，不會寫進檔案。',
          '這些資料不會送到我們這裡，我們也沒有辦法讀取。刪除的會議先移到垃圾桶，清空垃圾桶才從電腦刪掉；不再使用拾音時，刪掉上面的資料夾就會全部刪除。',
          '轉錄、說話者辨識、即時逐字稿和即時翻譯（Mac）都在你的電腦上執行。用到 macOS 內建的辨識或翻譯時，macOS 可能要先向 Apple 下載語言資料。',
        ) },
        { id: 'iphone', h2: 'iPhone 版', body: p(
          'iPhone 版的錄音、即時逐字稿和正式逐字稿、會議紀錄、你的筆記和拍的照片、詞彙表和設定，都存在 iPhone 上拾音自己的空間。錄音中的即時逐字稿用 iPhone 內建的語音辨識，在 iPhone 上做（iOS 可能要先向 Apple 下載語言資料）。',
          'iPhone 版不在手機上做正式轉錄：正式轉錄、說話者辨識、整理和提問交給你登入的伺服器，也就是拾音雲端（見下面的「拾音雲端」）或你公司的拾音伺服器（見「公司的伺服器」）。「雲端處理」預設關著，登入後拾音會先問你；只有打開時，錄音、整理和提問用的內容、你分享的會議才會送到那台伺服器。關著時這些都留在 iPhone，只是不會轉錄、整理。',
        ) + ul([
          '<strong>推播通知</strong>：登入時，拾音把這支 iPhone 的推播代碼（Apple 推播通知服務給的）跟帳號一起送到你登入的伺服器，用來送動態和公告的通知。',
          '<strong>iCloud</strong>：打開 iCloud 同步時，會議存在你自己的 iCloud（Apple 的 CloudKit 私人資料庫）；iCloud 備份照 iPhone 的設定。這些都在你的 Apple 帳號裡，我們拿不到。',
          '<strong>App 內購買</strong>：在 app 裡訂閱拾音雲端或購買其他 App 內購買項目時，付款由 Apple 處理，照 Apple 的隱私權政策。我們只收到交易的資料（商品、狀態、到期日、交易編號），看不到你的付款資料。',
          '<strong>公開的名字</strong>：只有你在 app 裡選擇公開名字時，那個名字才會在 app 裡顯示給其他人看；不公開就不會出現，之後也可以拿掉。',
          '<strong>匿名使用統計</strong>：iPhone 版不送。',
          '<strong>刪除</strong>：刪掉拾音 app，iPhone 上的資料就一起刪掉；同步到 iCloud 的會議在 iPhone 的「設定 → Apple 帳號 → iCloud」管理。拾音雲端的帳號在 app 的「設定 → 帳號 → 刪除帳號…」刪除。',
        ]) },
        { id: 'android', h2: 'Android 版', body: p(
          'Android 版的錄音、即時逐字稿和正式逐字稿、會議紀錄、你的筆記和拍的照片、詞彙表和設定，都存在手機上拾音自己的空間，不會備份到 Google 帳號。錄音中的即時逐字稿用手機的裝置端語音辨識，聲音不離開手機（系統可能要先下載語言資料）；手機沒有這個功能時只錄音。',
          'Android 版不在手機上做正式轉錄：正式轉錄、說話者辨識、整理和提問交給你登入的伺服器，也就是拾音雲端（見下面的「拾音雲端」）或你公司的拾音伺服器（見「公司的伺服器」）。「雲端處理」預設關著，登入後拾音會先問你；只有打開時，錄音、整理和提問用的內容、你分享的會議才會送到那台伺服器。關著時這些都留在手機，只是不會轉錄、整理。',
        ) + ul([
          '<strong>登入的裝置</strong>：登入時，拾音把手機的型號和這支手機的代號送到你登入的伺服器，用來列出「已登入的裝置」和計算登入的台數。代號經過雜湊，每一台伺服器都不一樣，對不回你的手機。',
          '<strong>圖片裡的文字</strong>：參考文件和會議中拍的照片，用 Google 的 ML Kit 在手機上辨識文字，圖片和文字不會送給 Google。ML Kit 會把它自己的使用統計（裝置和 app 的資訊、效能）送給 Google，照 Google 的隱私權政策。',
          '<strong>分享給指定的人</strong>：你填的電子郵件會送到你登入的伺服器，用來寄邀請、確認誰可以看。',
          '<strong>匿名使用統計</strong>：Android 版不送。',
          '<strong>刪除</strong>：刪掉拾音 app，手機上的資料就一起刪掉。拾音雲端的帳號在 app 的「設定 → 帳號 → 刪除帳號…」刪除。',
        ]) },
        { id: 'summarizer', h2: '送給你選的整理工具', body: p(
          '整理會議紀錄、依你的回答修正、校正逐字稿、猜說話者的名字、問會議時，拾音會把需要的內容直接從你的電腦送到你選的整理工具：你自己安裝並登入的 Claude Code、Codex、Antigravity，或你自己的 Anthropic、OpenAI、Gemini、OpenAI 相容 API。內容不會經過我們。',
          '可能送出去的內容：',
        ) + ul([
          '逐字稿的文字和說話者的名字、會議標題和日期',
          '你的筆記、標記的重點、詞彙表',
          '你加入的參考文件裡讀出來的文字',
          '會議中的畫面（截圖、照片）上辨識出的文字；用 Claude Code、Codex、Anthropic、OpenAI、Gemini 整理時，也會附上畫面的圖片本身（OpenAI 相容 API 要你另外打開才會附）',
        ]) + p(
          '錄音檔和聲紋不會送出去。那一家怎麼處理收到的內容，照它自己的隱私條款和你的帳號設定；用 API 時的費用由你自己的帳號支付。',
          '設定成「不整理」就不會送出任何內容。OpenAI 相容 API 指向這台電腦（localhost）上的模型時，內容不會離開你的電腦。',
        ) },
        { id: 'usage', h2: '匿名使用統計', body: p(
          '為了知道有多少人在用、哪些功能常用、哪裡容易失敗，電腦版的拾音（Mac、Windows）每天把前幾天的匯總送到我們的統計伺服器（usage.weibuilds.com，架在 Cloudflare Workers 上），一天一份。內容只有：',
        ) + ul([
          '一組隨機產生的安裝 ID（跟你的身分、帳號、電腦序號都無關）和日期',
          '平台（Mac 或 Windows）、拾音的版本、系統版本、晶片或處理器的型號、介面語言',
          '當天的次數和時間：錄音和匯入了幾場、幾秒，轉錄了幾秒、用了哪一種轉錄引擎和會議語言，整理用了哪一類工具，問了幾題、回答了幾題待確認，分享了幾次，會議頁的「用拾音雲端整理」和轉得慢時的「用拾音雲端轉錄」出現、按下、改用、取消、失敗或按「不用」的次數，在這台電腦轉錄時用了哪一種顯示卡（只有 Windows，分 NVIDIA、AMD、Intel、沒有），各種工作失敗的次數和種類',
          '當天最後的設定，只有種類：整理工具（例如還沒設定、Claude Code、拾音雲端）和它準備好了沒，有沒有登入拾音雲端或公司的伺服器（不含帳號、信箱、網址）',
        ]) + p(
          '不會送：會議標題、逐字稿、會議紀錄、筆記、人名、聲紋、任何檔案、API key，以及公司伺服器的網址、公司名稱或帳號。',
          '我們的資料庫不存 IP 位址；Cloudflare 為了傳送請求和防止濫用，會處理連線的資料。統計目前沒有設定保留期限；因為裡面沒有認得出你的資料，我們也沒辦法替某一個人查詢或刪除。',
          '想關掉：到「設定 → 一般 → 匿名使用統計」按「詳細…」，關掉「分享匿名使用統計」，還沒送出的資料會一起清掉。同一個視窗的「重設匿名 ID」會換一組新的 ID。',
        ) },
        { id: 'updates', h2: '檢查更新', body: p(
          '拾音大約每天一次到 GitHub 讀取最新版本的說明檔，有新版時問你要不要更新，更新檔也從 GitHub 下載。GitHub 會看到這次連線（例如 IP 位址），不會收到你的會議資料。',
        ) },
        { id: 'downloads', h2: '下載模型', body: p(
          '轉錄和說話者辨識的模型在第一次用到時從 Hugging Face 下載；Windows 版的顯示卡加速元件從 GitHub 下載。這些下載只會讓提供下載的服務看到連線，不含你的資料。',
        ) },
        { id: 'report', h2: '回報問題', body: p(
          '按「回報問題」時，拾音用瀏覽器打開 GitHub 的新問題頁面，先填好環境資訊：拾音和系統的版本、晶片和記憶體、介面語言、轉錄和整理的設定、最近失敗的工作種類，不含會議內容、檔名、API key 和網址。送出前你看得到、可以修改；送出後是公開的。拾音不會自己送出任何回報。',
        ) },
        { id: 'cloud', h2: '拾音雲端', body: p(
          '只有你登入拾音雲端、用它的功能時，下面的資料才會送到我們這裡。沒有登入時，拾音照上面說的都在你的電腦上做；Windows 版轉錄很慢時，會向拾音雲端讀免費方案的額度和支援的語言（公開的資料），看能不能推薦你用，不含你的會議資料。',
        ) + ul([
          '<strong>帳號</strong>：Google 或 Apple 帳號的信箱和名字（用來登入和聯絡你；用 Apple 登入、選了隱藏信箱時，是 Apple 轉寄用的信箱），以及登入的裝置（名稱、平台、最近使用的時間）。我們拿不到你的 Google、Apple 密碼。',
          '<strong>雲端轉錄</strong>：你選用雲端轉錄時，那一場的錄音會上傳到我們在臺灣的主機，交給 GPUtw（臺灣的 GPU 服務，在臺灣的機房處理，不保存音訊和結果）辨識文字。說話者辨識：Mac 版在你的電腦上做，Windows 版和手機版在我們的主機上做。錄音在工作結束時刪除，轉錄結果在你的 app 取回後刪除，都最多保留 2 天。你的詞彙表會跟著那一場送出，工作結束時刪除。',
          '<strong>雲端整理</strong>：你選用雲端整理時，整理需要的內容（同上面「送給你選的整理工具」列的）會經過我們的伺服器，送到我們選用的 AI 服務。我們不保存送出和收到的內容，只記用了多少（次數、token 數、費用）。',
          '<strong>分享</strong>：你用拾音雲端分享的會議以加密的方式存在我們的主機，直到你停止分享、分享到期或刪除帳號。分享時填的收件人信箱，用來讓對方登入後看得到。',
          ...(RECORDS ? ['<strong>雲端紀錄</strong>：只有你在拾音打開「把會議存到雲端」時，會議的逐字稿、會議紀錄和錄音才會以加密的方式存在我們的主機，讓你在其他裝置和網頁上看得到。你可以隨時在拾音刪除雲端上的紀錄；方案沒有雲端紀錄的空間後保留 60 天再刪除；刪除帳號後也保留 60 天（期間內復原帳號就回來），之後刪除。存在你電腦上的會議不受影響。'] : []),
          '<strong>付款</strong>：付款由 Paddle（Paddle.com，我們的經銷商）處理，你的付款資料照 Paddle 的隱私權政策處理。我們只收到訂閱的狀態、方案、金額、國家和 Paddle 的客戶編號，看不到卡號。在 iPhone 的 app 裡訂閱或購買時，付款由 Apple 處理，照 Apple 的隱私權政策；我們只收到交易的資料（商品、狀態、到期日、交易編號）。',
          '<strong>用量和紀錄</strong>：每個月用了多少分鐘、幾次整理，用來算額度和費用。為了安全和防止濫用，我們記登入和註冊時的 IP 位址，保留 90 天；伺服器的紀錄只記路由、狀態和時間，不記內容，保留 14 天。',
          '<strong>網頁</strong>：登入拾音雲端的網頁（我的訂閱、分享、結帳）時，會用登入和安全必要的 cookie（見 <a href="{{cookies}}">Cookie 政策</a>）；沒有廣告和追蹤。',
          '<strong>通知信</strong>：我們會寄信到你登入用的信箱：訂閱開通時的歡迎信，以及雲端轉錄、雲端整理、雲端紀錄的額度快用完和用完時的提醒。額度提醒可以在「我的訂閱」或信裡的連結關掉。信由 Resend 寄出，我們不追蹤你有沒有打開信、點了哪個連結，也不寄廣告信。',
          '<strong>服務提供者</strong>：Google（登入）、Apple（登入、iPhone 的 App 內購買、推播通知）、Cloudflare（網路和防護）、GPUtw（雲端轉錄）、AI 服務（雲端整理）、Paddle（付款）、Resend（寄送通知信）。它們只為了提供這些功能處理你的資料。',
          '<strong>下載和刪除</strong>：「我的訂閱」可以下載你在拾音雲端的資料，也可以刪除帳號。刪除後 60 天內，用同一個 Google 或 Apple 帳號登入可以下載你的資料或復原帳號；60 天後刪除登入資料、裝置和分享，信箱和名字也清掉，只留不含個人資料的用量數字（用來對帳）。',
        ]) },
        { id: 'company', h2: '公司的伺服器', body: p(
          '你登入公司架設的拾音伺服器後：登入在公司的登入頁進行；轉錄、整理可以交給公司的伺服器做，這時錄音和整理用的內容會送到公司的伺服器；公司的詞彙表會下載到你的電腦；透過伺服器分享的會議存在公司的伺服器，直到你停止分享或分享到期。',
          '這些資料由你的公司管理，保存和使用的方式照公司的規定，我們收不到。沒有登入公司的伺服器時，以上都不會發生。',
        ) },
        { id: 'sharing', h2: '寄出、匯出和讓 AI 工具讀取', body: ul([
          '用 email 寄出：拾音在你的電腦上做好附件、打開你自己的郵件 app，由你寄出；我們看不到，也不經手。',
          '匯出的檔案存在你選的地方。',
          '把拾音加到 Claude Code、Codex、Claude Desktop、Cursor、GitHub Copilot 這類 AI 工具之後，這些工具可以在你的電腦上讀取你的會議（預設只能讀；你在設定裡允許的話也可以修改、把會議移到垃圾桶）；它們讀到的內容怎麼處理，照那一家的條款。',
        ]) },
        { id: 'website', h2: '這個網站', body: p(
          'shiyin.weibuilds.com 是放在 Cloudflare Pages 上的靜態網站：不用 cookie，也沒有廣告、追蹤或第三方的統計程式。Cloudflare 為了傳送網頁和防止攻擊，會處理連線的資料（例如 IP 位址）；我們只看得到 Cloudflare 提供的整體流量數字。',
          '網站記住的設定（例如你關掉了最上面的公告）只存在你的瀏覽器。下載連結指向 GitHub。寄到 {{contact}} 的信只用來回覆你。',
          '方案頁、條款這些頁面一樣不用 cookie；登入拾音雲端的網頁才會用（見「拾音雲端」）。',
        ) },
        { id: 'children', h2: '兒童', body: p(
          '拾音不是為 13 歲以下的兒童設計的，我們也不會刻意收集兒童的資料。',
        ) },
        { id: 'choices', h2: '你可以做的事', body: ul([
          '關掉匿名使用統計（見上面）。',
          '整理工具選「不整理」，就不會有內容送出去。',
          '隨時刪除會議，或刪掉整個拾音的資料夾。',
          '不用拾音雲端，或在「我的訂閱」下載你的資料、刪除帳號。',
          '有任何疑問，寫信到 {{contact}}。',
        ]) },
        { id: 'changes', h2: '這份政策的變更', body: p(
          '我們修改這份政策時，會更新上面的「最後更新」日期；重要的改變也會寫在版本說明裡。',
        ) },
        { id: 'contact', h2: '聯絡我們', body: p(
          '對隱私有任何問題，寫信到 {{contact}}。',
        ) },
      ],
    },
    terms: {
      title: '使用條款｜拾音 Shiyin',
      description: '使用拾音 app、拾音雲端和這個網站的條款：電腦版以 AGPL-3.0 授權、iPhone 版照 App Store 的授權條款、不提供保證、錄音前要遵守法律和取得同意、AI 整理的內容要自己確認；拾音雲端的付款、續訂、取消和退款。',
      h1: '使用條款',
      lead: '拾音是 CHUN WEI CHANG 個人開發的會議紀錄 app（Mac、Windows、iPhone），拾音雲端也由他提供。使用 app、拾音雲端或這個網站，就表示你同意下面的條款；有看不懂的地方，歡迎寫信問。',
      sections: [
        { id: 'license', h2: '授權', body: p(
          '拾音 Mac 版、Windows 版的程式以 GNU Affero 通用公共授權條款第 3 版（AGPL-3.0）發布，原始碼在 <a href="https://github.com/juinwei7/Shiyin">GitHub</a>。你可以免費使用、修改和散布；散布修改過的版本，或讓別人透過網路使用修改過的版本時，要用同樣的授權提供原始碼。完整的權利和義務以<a href="https://github.com/juinwei7/Shiyin/blob/main/LICENSE">授權全文</a>為準。',
          '5.5.0（含）以前的版本以 MIT 授權發布，那些版本照舊適用 MIT。拾音用到的開源軟體和模型，各自依它們的授權（「關於拾音」裡有清單）。',
          'iPhone 版從 App Store 下載，照 Apple 的標準授權條款（<a href="https://www.apple.com/legal/internet-services/itunes/dev/stdeula/">Licensed Application End User License Agreement</a>）和這份條款使用。',
        ) },
        { id: 'warranty', h2: '不提供保證', body: p(
          '拾音照現狀提供，不提供任何明示或默示的保證，包括適合販賣、適合特定用途或不侵權的保證（詳見 AGPL-3.0 第 15、16 條）。',
          '錄音可能因為權限、裝置或系統的問題沒有錄到，轉錄和整理也可能出錯。重要的會議請另外準備備援，並定期備份拾音的資料夾。',
        ) },
        { id: 'recording', h2: '錄音和法律', body: p(
          '很多地方的法律規定錄音前要告知與會者，或取得他們的同意。用拾音錄音前，請確認你遵守你和與會者所在地的法律、公司的規定和會議平台的規則，必要時先告訴大家正在錄音。',
          '不要用拾音偷錄、侵害別人的隱私或做違法的事。錄音、逐字稿和會議紀錄怎麼使用，由你自己負責。',
        ) },
        { id: 'ai', h2: 'AI 整理的內容', body: p(
          '逐字稿、會議紀錄、待辦和問會議的回答都是自動產生的，可能聽錯、漏掉或寫錯。拾音會把沒把握的地方列成待確認，每一條紀錄也附上時間點，方便回去聽原話；重要的決定、數字、日期和人名，請自己確認。',
        ) },
        { id: 'thirdparty', h2: '第三方服務', body: p(
          '你選的整理工具（例如 Claude、ChatGPT、Gemini 和各家的 API）、提供模型下載的 Hugging Face、放程式和更新檔的 GitHub，以及作業系統提供的服務，都照它們自己的條款和隱私政策。使用 API 的費用由你自己的帳號支付。我們不對這些服務的內容、可用性或費用負責。',
          '拾音雲端用到的服務（Google 和 Apple 的登入、App Store、Cloudflare、GPUtw、AI 服務、Paddle）也照它們自己的條款。',
        ) },
        { id: 'cloud', h2: '拾音雲端', body: ul([
          '<strong>提供者</strong>：拾音雲端由 CHUN WEI CHANG（個人，臺灣）提供。',
          '<strong>帳號</strong>：用 Google 或 Apple 帳號登入。帳號只能自己使用，不要借給別人或多人共用；請保管好登入的裝置，不用的裝置在「我的訂閱 → 已登入的電腦」登出。',
          '<strong>方案和額度</strong>：各方案的價格和額度寫在<a href="{{pricing}}">方案頁</a>。額度每個計費期重新計算，沒用完的不累積到下一期。一場錄音超過方案的上限，或這一期的額度用完時，雲端轉錄和整理會暫停，到下一期或升級後再用；拾音在你電腦上的功能不受影響。',
          '<strong>付款</strong>：在官網訂閱時，付款由我們的經銷商 Paddle.com 處理。Paddle 是這筆交易的賣方（Merchant of Record），負責收款、開立收據、代收稅金。價格以新台幣計價、含稅。我們看不到你的卡號。',
          '<strong>自動續訂</strong>：訂閱會在每一期（每月或每年）結束時自動續訂並扣款，直到你取消。第一次訂閱的首月優惠價只適用於第一期，第二期起照原價。',
          '<strong>取消</strong>：官網的訂閱隨時可以在「我的訂閱」取消。取消後照用到這一期結束，不會再扣款，之後回到 Free。',
          '<strong>換方案</strong>：升級立即生效，這一期剩下的天數按比例補差額；降級在這一期結束時生效。',
          '<strong>在 iPhone 訂閱</strong>：在 iPhone 的 app 裡訂閱時，是透過 App Store 向 Apple 付款，由 Apple 收款、開立收據和處理稅金，價格以 App Store 顯示的為準（依地區）。訂閱由 Apple 在到期前 24 小時內自動續訂；要停止續訂，請在到期至少 24 小時前到 iPhone 的「設定 → Apple 帳號 → 訂閱項目」取消，換方案也在那裡，照 Apple 的規則。',
          '<strong>其他 App 內購買</strong>：iPhone 版其他的 App 內購買項目是單次付款，由 Apple 收款，不會自動續訂。',
          '<strong>退款</strong>：見<a href="{{refund}}">退款政策</a>。',
          '<strong>價格調整</strong>：調整價格前至少 30 天在網站上公告並寫信通知。已經付款的這一期不受影響，新價格從下一期開始；不同意可以在新價格生效前取消。',
          '<strong>合理使用</strong>：不要用拾音雲端處理你沒有權利處理的錄音或違法的內容，也不要用程式大量呼叫、轉售或繞過額度。發現濫用（例如大量註冊帳號拿免費額度）時，我們可以暫停或停用相關的帳號。',
          '<strong>服務的可用性</strong>：拾音雲端由個人維運，主機在臺灣。我們會盡力維持服務，但可能因為維護、網路或第三方服務（Google、Apple、Cloudflare、GPUtw、AI 服務、Paddle）的問題暫時無法使用，不保證不中斷。雲端轉錄和整理的結果，請照「AI 整理的內容」那段自己確認。',
          '<strong>停止服務</strong>：如果我們要結束拾音雲端，會至少 30 天前公告並寫信通知；已經預付、還沒用到的期間按比例退款。',
          '<strong>刪除帳號</strong>：在「我的訂閱 → 刪除帳號」刪除，會先取消訂閱；60 天內用同一個 Google 或 Apple 帳號登入可以下載資料或復原，之後就刪除（細節見<a href="{{privacy}}#cloud">隱私權政策</a>）。在 iPhone 用 Apple 訂閱的，要先在 iPhone 的設定取消 Apple 的訂閱，不然帳號刪了 Apple 還是會繼續扣款。',
        ]) },
        { id: 'enterprise', h2: '企業版', body: p(
          '公司自己架設的拾音伺服器，使用範圍、資料保存和支援方式由公司和我們另外約定。員工透過公司的伺服器使用拾音時，也要遵守公司的規定。',
        ) },
        { id: 'liability', h2: '責任限制', body: p(
          '在法律允許的範圍內，我們不對使用或無法使用拾音造成的任何損害負責，包括資料遺失、沒錄到的會議、轉錄或整理的錯誤，以及因此產生的營業損失。',
        ) },
        { id: 'changes', h2: '條款的變更', body: p(
          '我們可能修改這份條款，修改時會更新上面的「最後更新」日期。修改後繼續使用，就表示你同意新的條款。',
        ) },
        { id: 'law', h2: '準據法', body: p(
          '這份條款以中華民國（臺灣）法律為準據法。',
        ) },
        { id: 'contact', h2: '聯絡我們', body: p(
          '對條款有任何問題，寫信到 {{contact}}。',
        ) },
      ],
    },
    refund: {
      title: '退款政策｜拾音 Shiyin',
      description: '拾音雲端的退款政策：官網訂閱第一次付款後 7 天內寫信就全額退款；續訂、升級補的差額不退，隨時可以取消、用到這一期結束。在 iPhone 用 Apple 付款的，向 Apple 申請退款。',
      h1: '退款政策',
      lead: '拾音 app 本身免費。這份政策只適用於拾音雲端的付費方案（Standard、Pro），由 CHUN WEI CHANG 提供：在官網訂閱的付款由 Paddle.com 處理；在 iPhone 的 app 裡訂閱或購買的，付款由 Apple 處理（見「在 iPhone 用 Apple 付款的」）。',
      sections: [
        { id: 'first', h2: '第一次付款 7 天內全額退款', body: p(
          '在官網第一次訂閱拾音雲端（月繳或年繳都算）付款後 7 天內，寫信到 {{contact}}，附上你登入用的 Google 信箱或 Paddle 收據上的訂單編號，我們會全額退款。退款後訂閱立即取消，帳號回到 Free。',
        ) },
        { id: 'apple', h2: '在 iPhone 用 Apple 付款的', body: p(
          '在 iPhone 的 app 裡訂閱拾音雲端或購買其他項目，是透過 App Store 向 Apple 付款，退款也由 Apple 處理：到 <a href="https://reportaproblem.apple.com/">reportaproblem.apple.com</a> 申請。我們沒辦法替你退 App Store 的款項，上面的 7 天全額退款也不適用；有問題可以寫信給我們，我們會協助。',
          '要停止續訂，到 iPhone 的「設定 → Apple 帳號 → 訂閱項目」取消，用到這一期結束。',
        ) },
        { id: 'other', h2: '其他款項', body: p(
          '續訂的款項、升級補的差額，以及不是第一次訂閱的付款都不退款。你可以隨時在「我的訂閱」取消，用到這一期結束，之後不會再扣款。',
        ) },
        { id: 'how', h2: '退款怎麼進行', body: p(
          '官網訂閱的款項由 Paddle 退回你付款時用的方式（例如信用卡），實際入帳時間依銀行或發卡機構，通常是 5～10 個工作天。你也可以透過 Paddle 收據上的連結直接聯絡 Paddle。',
        ) },
        { id: 'problems', h2: '服務出問題', body: p(
          '因為我們的問題（例如雲端轉錄長時間無法使用）讓你沒辦法使用付費的功能，請寫信給我們，我們會個別處理，包括退款。',
        ) },
        { id: 'law', h2: '法律的權利', body: p(
          '如果你所在地的法律（例如消費者保護的規定）給你更多的權利，照法律的規定。',
        ) },
        { id: 'contact', h2: '聯絡我們', body: p(
          '退款或付款的問題，寫信到 {{contact}}。相關的條款見<a href="{{terms}}#cloud">使用條款</a>。',
        ) },
      ],
    },
    cookies: {
      title: 'Cookie 政策｜拾音 Shiyin',
      description: '拾音的網站和拾音雲端的網頁用了哪些 cookie：只有登入和安全必要的，沒有廣告、追蹤或分析的 cookie。',
      h1: 'Cookie 政策',
      lead: '拾音的網站本身不用 cookie。只有登入拾音雲端的網頁（我的訂閱、分享、結帳）時，才會用下面這些讓登入和安全能運作的 cookie；沒有廣告、追蹤或分析的 cookie。',
      sections: [
        { id: 'none', h2: '不用 cookie 的頁面', body: p(
          '首頁、功能、指南、方案、版本說明和這幾份政策都不用 cookie，也沒有第三方的統計、廣告程式。',
        ) },
        { id: 'necessary', h2: '拾音雲端用的 cookie（都是必要的）', body: ul([
          '<code>__Host-shiyin</code>：記住你已經登入拾音雲端的網頁，7 天。',
          '<code>__Host-shiyin-ext</code>、<code>.AspNetCore.Correlation.…</code>、<code>.AspNetCore.OpenIdConnect.Nonce.…</code>：用 Google 或 Apple 登入的那幾分鐘，確認登入是你在這個瀏覽器發起的（防止別人偽造登入），登入完就刪，最多 15 分鐘。',
          '<code>shiyin-restore</code>：刪除帳號後 60 天內再登入時，「要復原帳號嗎？」那一頁用來確認是同一個瀏覽器，15 分鐘。',
          '<code>shiyin-unlock-…</code>：打開要密碼的分享後，記住這個瀏覽器已經輸入過密碼，12 小時；分享的人改了密碼就失效。',
        ]) + p('這些 cookie 由 shiyin-api.weibuilds.com 設定，只透過 HTTPS 傳送、網頁的程式讀不到，不拿來追蹤你。') },
        { id: 'thirdparty', h2: '第三方', body: p(
          '結帳頁會打開 Paddle 的付款視窗，Paddle 可能用它自己的 cookie 處理付款和防止詐騙，見 <a href="https://www.paddle.com/legal/privacy" rel="noopener">Paddle 的隱私權政策</a>。網站經過 Cloudflare 傳送，Cloudflare 為了擋掉攻擊，可能設定安全用的 cookie。',
        ) },
        { id: 'consent', h2: '為什麼沒有「同意 cookie」的視窗', body: p(
          '上面都是讓登入、付款和安全能運作所必需的 cookie，不需要先取得同意。之後如果加了分析或廣告用的 cookie，我們會先改這份政策，並在網站上請你同意後才使用。',
        ) },
        { id: 'control', h2: '你可以怎麼做', body: p(
          '你可以在瀏覽器的設定裡刪除或擋掉 cookie。擋掉的話，拾音雲端的網頁會沒辦法登入；其他頁面不受影響。',
        ) },
        { id: 'contact', h2: '聯絡我們', body: p(
          '有問題寫信到 {{contact}}。我們怎麼處理你的資料，見<a href="{{privacy}}">隱私權政策</a>。',
        ) },
      ],
    },
  },

  en: {
    nav: { privacy: 'Privacy Policy', terms: 'Terms of Use', refund: 'Refund Policy', cookies: 'Cookie Policy' },
    ui: { updated: 'Last updated: ', toc: 'On this page' },
    privacy: {
      title: 'Privacy Policy | Shiyin',
      description: 'How Shiyin handles your data: on Mac and Windows, recordings, transcripts and notes stay on your computer and only the summarizer you choose receives content; on iPhone, recordings go to the server you sign in to for transcription only once you turn on Cloud Processing, and are deleted afterwards. The anonymous usage statistics contain no meeting content and can be turned off.',
      h1: 'Privacy Policy',
      lead: 'Shiyin is a meeting-notes app for Mac, Windows, iPhone and Android, made by an individual developer. This page explains what data the app and this website handle, where it goes, and how you stay in control.',
      sections: [
        { id: 'summary', h2: 'In short', body: ul([
          'On Mac and Windows, recordings, transcripts, meeting notes and voiceprints are stored on your computer. We can’t access them.',
          'On Mac and Windows, transcription, speaker identification and the live transcript run on your computer. Recordings are never uploaded.',
          'On iPhone and Android, recordings, transcripts and notes are stored on the phone. Final transcription and notes run on a server: only after you sign in and turn on Cloud Processing are recordings and transcripts sent to the server you sign in to (Shiyin Cloud or your company’s server), and recordings are deleted once transcribed.',
          'When you pick a summarizer (such as Claude or ChatGPT), the content needed for notes and questions goes straight from your computer to that provider. Choose Don’t summarize and nothing is sent.',
          'The Mac and Windows apps send anonymous daily usage statistics with no meeting content. You can turn them off. The iPhone and Android apps don’t send any.',
          'No ads. We never sell or rent any data.',
          'If you use Shiyin Cloud, recordings you send for cloud transcription and content for cloud notes are processed on our servers in Taiwan and deleted afterwards. Payments are handled by Paddle or Apple, and we never see your card number.',
        ]) },
        { id: 'local', h2: 'Data stored on your computer', body: p(
          'Recordings, live and final transcripts, meeting notes, your notes, reference documents, screenshots from meetings, voiceprints, the glossary and your settings are stored in Shiyin’s data folder: “~/Library/Application Support/Shiyin” on a Mac and “%LOCALAPPDATA%\\Shiyin” on Windows. API keys are kept in the macOS Keychain or Windows Credential Manager, never in a file.',
          'None of this is sent to us, and we have no way to read it. Deleted meetings go to the Trash first and are removed from your computer when you empty it. If you stop using Shiyin, deleting the folder above removes everything.',
          'Transcription, speaker identification, the live transcript and live translation (Mac) run on your computer. When macOS’s built-in recognition or translation is used, macOS may first download language data from Apple.',
        ) },
        { id: 'iphone', h2: 'Shiyin for iPhone', body: p(
          'On iPhone, recordings, the live and final transcripts, meeting notes, your own notes and photos, the glossary and settings are stored in Shiyin’s own space on the iPhone. The live transcript while recording uses the iPhone’s built-in speech recognition on the device (iOS may first download language data from Apple).',
          'The iPhone app doesn’t do the final transcription on the phone: final transcription, speaker identification, notes and questions are handled by the server you sign in to, either Shiyin Cloud (see “Shiyin Cloud” below) or your company’s Shiyin server (see “Your company’s server”). Cloud Processing is off until you choose, and Shiyin asks after you sign in. Only while it’s on are recordings, the content for notes and questions, and meetings you share sent to that server. While it’s off, all of this stays on your iPhone; it just isn’t transcribed or summarized.',
        ) + ul([
          '<strong>Push notifications</strong>: when you sign in, Shiyin sends this iPhone’s push token (issued by the Apple Push Notification service) with your account to the server you sign in to, which uses it to send activity and announcement notifications.',
          '<strong>iCloud</strong>: with iCloud sync on, meetings are stored in your own iCloud (Apple’s CloudKit private database); iCloud Backup follows your iPhone’s settings. These stay in your Apple Account, and we can’t access them.',
          '<strong>In-app purchases</strong>: when you subscribe to Shiyin Cloud or buy another in-app purchase, Apple handles the payment under its own privacy policy. We only receive transaction data (product, status, expiry date and transaction ID), never your payment details.',
          '<strong>Public name</strong>: only if you choose to make a name public in the app is it shown to others in the app; otherwise nothing appears, and you can remove it later.',
          '<strong>Anonymous usage statistics</strong>: the iPhone app doesn’t send any.',
          '<strong>Deletion</strong>: deleting the Shiyin app deletes its data on the iPhone; meetings synced to iCloud are managed in Settings → Apple Account → iCloud on your iPhone. Delete your Shiyin Cloud account in the app under Settings → Account → Delete Account….',
        ]) },
        { id: 'android', h2: 'Shiyin for Android', body: p(
          'On Android, recordings, the live and final transcripts, meeting notes, your own notes and photos, the glossary and settings are stored in Shiyin’s own space on the phone and aren’t backed up to your Google Account. The live transcript while recording uses the phone’s on-device speech recognition, so audio doesn’t leave the phone (the system may first download language data). On phones without it, Shiyin only records.',
          'The Android app doesn’t do the final transcription on the phone: final transcription, speaker identification, notes and questions are handled by the server you sign in to, either Shiyin Cloud (see “Shiyin Cloud” below) or your company’s Shiyin server (see “Your company’s server”). Cloud Processing is off until you choose, and Shiyin asks after you sign in. Only while it’s on are recordings, the content for notes and questions, and meetings you share sent to that server. While it’s off, all of this stays on your phone; it just isn’t transcribed or summarized.',
        ) + ul([
          '<strong>Signed-in devices</strong>: when you sign in, Shiyin sends the phone’s model and an identifier for this phone to the server you sign in to, which uses them to list your signed-in devices and count them. The identifier is hashed and different for each server, and can’t be traced back to your phone.',
          '<strong>Text in images</strong>: Google’s ML Kit recognizes text in reference documents and meeting photos on the phone; the images and text aren’t sent to Google. ML Kit sends its own usage statistics (device and app information, performance) to Google under Google’s privacy policy.',
          '<strong>Sharing with specific people</strong>: the email addresses you enter are sent to the server you sign in to, which uses them to send invitations and check who can open the meeting.',
          '<strong>Anonymous usage statistics</strong>: the Android app doesn’t send any.',
          '<strong>Deletion</strong>: deleting the Shiyin app deletes its data on the phone. Delete your Shiyin Cloud account in the app under Settings → Account → Delete Account….',
        ]) },
        { id: 'summarizer', h2: 'What goes to the summarizer you choose', body: p(
          'When it writes meeting notes, revises them from your answers, corrects the transcript, guesses speaker names or answers a question, Shiyin sends the content it needs directly from your computer to the summarizer you chose: Claude Code, Codex or Antigravity installed and signed in by you, or your own Anthropic, OpenAI, Gemini or OpenAI-compatible API. Nothing passes through us.',
          'What may be sent:',
        ) + ul([
          'The transcript text and speaker names, plus the meeting title and date',
          'Your notes, bookmarks and glossary',
          'Text read from reference documents you add',
          'Text recognized in screens from the meeting (screenshots and photos); with Claude Code, Codex, Anthropic, OpenAI or Gemini, the screen images themselves are attached too (for an OpenAI-compatible API, only if you turn that on)',
        ]) + p(
          'Audio files and voiceprints are never sent. How the provider handles what it receives is governed by its own privacy policy and your account settings, and API usage is billed to your own account.',
          'With Don’t summarize, nothing is sent. If an OpenAI-compatible API points to a model on this computer (localhost), the content never leaves your computer.',
        ) },
        { id: 'usage', h2: 'Anonymous usage statistics', body: p(
          'To learn how many people use Shiyin, which features are popular and where things fail, the Mac and Windows apps send a daily summary of recent days to our statistics server (usage.weibuilds.com, running on Cloudflare Workers), one summary per day. It contains only:',
        ) + ul([
          'A randomly generated install ID (unrelated to your identity, accounts or device serial number) and the date',
          'The platform (Mac or Windows), Shiyin version, OS version, chip or processor model and interface language',
          'That day’s counts and durations: meetings recorded and imported and their seconds, seconds transcribed, which kind of transcription engine and meeting language, which kind of summarizer, questions asked, items answered in To confirm, shares, how often “Write Notes with Shiyin Cloud” and, when transcription is slow, “Transcribe with Shiyin Cloud” were shown, pressed, switched to, cancelled, declined or failed, which kind of graphics card transcribed on this computer (Windows only: NVIDIA, AMD, Intel or none), and how many jobs failed and how',
          'That day’s last settings, as kinds only: the summarizer (for example not set up, Claude Code or Shiyin Cloud) and whether it is ready, and whether you are signed in to Shiyin Cloud or a company server (no account, email or address)',
        ]) + p(
          'It never includes meeting titles, transcripts, notes, names, voiceprints, files or API keys, nor your company server’s address, company name or account.',
          'Our database doesn’t store IP addresses; Cloudflare processes connection data to deliver requests and prevent abuse. There’s currently no fixed retention period, and since the data can’t identify you, we can’t look up or delete any one person’s data.',
          'To turn it off, go to Settings → General → Anonymous Usage Statistics, click Details… and turn off Share anonymous usage statistics; any unsent data is cleared too. Reset Anonymous ID in the same window switches to a new ID.',
        ) },
        { id: 'updates', h2: 'Update checks', body: p(
          'About once a day, Shiyin reads the latest-version file on GitHub and asks whether you want to update when a new version is out; updates are downloaded from GitHub too. GitHub sees the connection (such as your IP address) but receives none of your meeting data.',
        ) },
        { id: 'downloads', h2: 'Model downloads', body: p(
          'Transcription and speaker-identification models are downloaded from Hugging Face the first time they’re needed, and the Windows version’s GPU acceleration components come from GitHub. These downloads only let the download host see the connection; none of your data is included.',
        ) },
        { id: 'report', h2: 'Reporting a problem', body: p(
          'Report a Problem opens a new GitHub issue in your browser with environment details filled in: Shiyin and OS versions, chip and memory, interface language, transcription and summarizer settings, and the kinds of recent failed jobs. No meeting content, file names, API keys or addresses are included. You can see and edit it before submitting, and it’s public once submitted. Shiyin never sends a report on its own.',
        ) },
        { id: 'cloud', h2: 'Shiyin Cloud', body: p(
          'We receive the data below only when you sign in to Shiyin Cloud and use its features. Without signing in, Shiyin works entirely on your computer as described above; when transcription is slow, the Windows app reads the Free plan’s limits and supported languages from Shiyin Cloud (public information) to see whether it can suggest the cloud. None of your meeting data is included.',
        ) + ul([
          '<strong>Account</strong>: the email address and name of your Google or Apple account (to sign you in and contact you; if you sign in with Apple and hide your email, it’s the relay address from Apple), and your signed-in devices (name, platform, last used). We never get your Google or Apple password.',
          '<strong>Cloud transcription</strong>: when you choose cloud transcription, that meeting’s recording is uploaded to our server in Taiwan and sent to GPUtw (a Taiwanese GPU service that processes it in data centers in Taiwan and doesn’t store audio or results) to recognize the text. Speaker identification runs on your computer in the Mac app and on our server in the Windows, iPhone and Android apps. The recording is deleted when the job ends and the transcript once your app has fetched it, each kept for at most 2 days. Your glossary is sent with the job and deleted when it ends.',
          '<strong>Cloud notes</strong>: when you choose cloud notes, the content needed (the same as listed under “What goes to the summarizer you choose”) passes through our server to the AI service we use. We don’t store what is sent or returned, only how much was used (counts, tokens and cost).',
          '<strong>Sharing</strong>: meetings you share through Shiyin Cloud are stored encrypted on our server until you stop sharing, the share expires or you delete your account. Recipients’ email addresses are used so they can view the meeting after signing in.',
          ...(RECORDS ? ['<strong>Cloud records</strong>: only when you turn on “Store meetings in the cloud” in Shiyin are a meeting’s transcript, notes and recording stored encrypted on our server, so you can see them on your other devices and on the web. You can delete the records in the cloud from Shiyin at any time; once your plan no longer includes cloud records storage they are kept for 60 days and then deleted; after you delete your account they are also kept for 60 days (restoring the account brings them back) and then deleted. Meetings stored on your computer are not affected.'] : []),
          '<strong>Payments</strong>: payments are handled by Paddle (Paddle.com, our reseller), which processes your payment details under its own privacy policy. We only receive the subscription status, plan, amount, country and Paddle customer ID, never your card number. When you subscribe or buy in the iPhone app, Apple handles the payment under its own privacy policy, and we only receive transaction data (product, status, expiry date and transaction ID).',
          '<strong>Usage and logs</strong>: minutes and notes used each month, to apply your quota and costs. For security and to prevent abuse, we record the IP address used to sign up and sign in and keep it for 90 days. Server logs record only routes, status and timing, never content, and are kept for 14 days.',
          '<strong>Web pages</strong>: the Shiyin Cloud pages (My subscription, sharing, checkout) use cookies needed for sign-in and security (see the <a href="{{cookies}}">Cookie Policy</a>). There are no ads or trackers.',
          '<strong>Notification emails</strong>: we email the address you sign in with: a welcome email when a subscription starts, and reminders when your cloud transcription, cloud notes or cloud records allowance is nearly or fully used. You can turn off usage reminders on My subscription or with the link in the email. Emails are sent through Resend; we don\'t track whether you open them or which links you click, and we don\'t send marketing emails.',
          '<strong>Service providers</strong>: Google (sign-in), Apple (sign-in, in-app purchases on iPhone, push notifications), Cloudflare (network and protection), GPUtw (cloud transcription), an AI service (cloud notes), Paddle (payments) and Resend (notification emails). They process your data only to provide these features.',
          '<strong>Download and deletion</strong>: on My subscription you can download your Shiyin Cloud data or delete your account. Within 60 days of deletion, signing in with the same Google or Apple account lets you download your data or restore the account; after 60 days, sign-in data, devices and shares are deleted and your email and name are erased, leaving only usage numbers with no personal data (for accounting).',
        ]) },
        { id: 'company', h2: 'Your company’s server', body: p(
          'Once you sign in to a Shiyin server run by your company, you sign in on your company’s login page; transcription and summarizing can be handed to the company server, in which case the recording and the content needed for notes are sent there; the company glossary is downloaded to your computer; and meetings you share through the server are stored on it until you stop sharing or the share expires.',
          'Your company manages this data under its own policies; we don’t receive it. None of this happens unless you sign in to a company server.',
        ) },
        { id: 'sharing', h2: 'Sending, exporting and AI tools', body: ul([
          'Send by Email: Shiyin prepares the attachments on your computer and opens your own mail app, and you send it. We never see or handle it.',
          'Exported files are saved where you choose.',
          'If you add Shiyin to AI tools like Claude Code, Codex, Claude Desktop, Cursor or GitHub Copilot, those tools can read your meetings on your computer (read only by default; if you allow it in Settings, they can also edit meetings or move them to the Trash). What they read is handled under that provider’s terms.',
        ]) },
        { id: 'website', h2: 'This website', body: p(
          'shiyin.weibuilds.com is a static site hosted on Cloudflare Pages. It uses no cookies and has no ads, tracking or third-party analytics scripts. Cloudflare processes connection data (such as IP addresses) to serve pages and block attacks; we only see the overall traffic numbers Cloudflare provides.',
          'Anything the site remembers (for example, that you closed the announcement at the top) stays in your browser. Download links point to GitHub. Email sent to {{contact}} is used only to reply to you.',
          'Pages like pricing and these policies use no cookies; only the Shiyin Cloud pages do once you sign in (see “Shiyin Cloud”).',
        ) },
        { id: 'children', h2: 'Children', body: p(
          'Shiyin isn’t designed for children under 13, and we don’t knowingly collect data from children.',
        ) },
        { id: 'choices', h2: 'Your choices', body: ul([
          'Turn off anonymous usage statistics (see above).',
          'Choose Don’t summarize so no content is sent anywhere.',
          'Delete meetings at any time, or delete Shiyin’s whole data folder.',
          'Don’t use Shiyin Cloud, or download your data and delete your account on My subscription.',
          'Questions? Email {{contact}}.',
        ]) },
        { id: 'changes', h2: 'Changes to this policy', body: p(
          'When we change this policy, we update the “Last updated” date above, and important changes are also noted in the release notes.',
        ) },
        { id: 'contact', h2: 'Contact', body: p(
          'For any privacy question, email {{contact}}.',
        ) },
      ],
    },
    terms: {
      title: 'Terms of Use | Shiyin',
      description: 'The terms for using the Shiyin app, Shiyin Cloud and this website: the desktop apps are licensed under the AGPL-3.0 and the iPhone app under the App Store’s license terms, no warranty, follow the law and get consent before recording, check AI-written content yourself, and how Shiyin Cloud payments, renewals, cancellations and refunds work.',
      h1: 'Terms of Use',
      lead: 'Shiyin is a meeting-notes app for Mac, Windows and iPhone made by CHUN WEI CHANG, an individual developer, who also provides Shiyin Cloud. By using the app, Shiyin Cloud or this website, you agree to the terms below. If anything is unclear, feel free to email.',
      sections: [
        { id: 'license', h2: 'License', body: p(
          'Shiyin for Mac and Windows is released under the GNU Affero General Public License version 3 (AGPL-3.0), and the source code is on <a href="https://github.com/juinwei7/Shiyin">GitHub</a>. You may use, modify and share it for free; if you distribute a modified version, or let people use one over a network, you must provide its source under the same license. The <a href="https://github.com/juinwei7/Shiyin/blob/main/LICENSE">full license text</a> sets out your rights and obligations.',
          'Versions up to and including 5.5.0 were released under the MIT License and remain under it. The open-source software and models Shiyin uses are under their own licenses (listed in About Shiyin).',
          'Shiyin for iPhone is downloaded from the App Store and used under Apple’s standard <a href="https://www.apple.com/legal/internet-services/itunes/dev/stdeula/">Licensed Application End User License Agreement</a> and these terms.',
        ) },
        { id: 'warranty', h2: 'No warranty', body: p(
          'Shiyin is provided as is, without warranty of any kind, express or implied, including warranties of merchantability, fitness for a particular purpose or non-infringement (see sections 15 and 16 of the AGPL-3.0).',
          'A recording can fail because of permissions, devices or the system, and transcripts and notes can contain mistakes. For important meetings, have a backup plan, and back up Shiyin’s data folder regularly.',
        ) },
        { id: 'recording', h2: 'Recording and the law', body: p(
          'In many places, the law requires you to tell participants, or get their consent, before recording. Before recording with Shiyin, make sure you follow the laws where you and the participants are, your company’s policies and the meeting platform’s rules, and let everyone know you’re recording when needed.',
          'Don’t use Shiyin to record people secretly, invade anyone’s privacy or break the law. You’re responsible for how you use recordings, transcripts and meeting notes.',
        ) },
        { id: 'ai', h2: 'AI-written content', body: p(
          'Transcripts, meeting notes, action items and answers to your questions are generated automatically and can mishear, miss or misstate things. Shiyin lists what it isn’t sure about in To confirm and gives every note a timestamp so you can hear what was said; check important decisions, numbers, dates and names yourself.',
        ) },
        { id: 'thirdparty', h2: 'Third-party services', body: p(
          'The summarizer you choose (such as Claude, ChatGPT, Gemini or a provider’s API), Hugging Face for model downloads, GitHub for the app and updates, and services provided by your operating system are governed by their own terms and privacy policies. API usage is billed to your own account. We’re not responsible for these services’ content, availability or fees.',
          'The services Shiyin Cloud relies on (Google and Apple sign-in, the App Store, Cloudflare, GPUtw, AI services and Paddle) are also governed by their own terms.',
        ) },
        { id: 'cloud', h2: 'Shiyin Cloud', body: ul([
          '<strong>Provider</strong>: Shiyin Cloud is provided by CHUN WEI CHANG, an individual based in Taiwan.',
          '<strong>Account</strong>: you sign in with a Google or Apple account. Your account is for you only; don’t lend or share it. Keep your signed-in devices safe, and sign out of ones you no longer use under My subscription → Signed-in computers.',
          '<strong>Plans and quotas</strong>: prices and quotas for each plan are on the <a href="{{pricing}}">pricing page</a>. Quotas reset every billing period, and unused amounts don’t carry over. If a recording is longer than your plan allows or you’ve used up this period’s quota, cloud transcription and notes pause until the next period or until you upgrade; Shiyin’s features on your computer aren’t affected.',
          '<strong>Payment</strong>: for subscriptions on the website, our order process is conducted by our online reseller Paddle.com. Paddle.com is the Merchant of Record for all our orders, and handles payment, receipts and taxes. Prices are in New Taiwan dollars and include tax. We never see your card number.',
          '<strong>Automatic renewal</strong>: subscriptions renew and are charged automatically at the end of each period (monthly or yearly) until you cancel. The first-month price for a first subscription applies to the first period only; later periods are charged the regular price.',
          '<strong>Cancellation</strong>: you can cancel a website subscription at any time on My subscription. You keep your plan until the end of the current period and won’t be charged again; after that, you’re on Free.',
          '<strong>Changing plans</strong>: upgrades take effect immediately, with the rest of the current period charged pro rata; downgrades take effect at the end of the current period.',
          '<strong>Subscribing on iPhone</strong>: when you subscribe in the iPhone app, you pay Apple through the App Store; Apple handles payment, receipts and taxes, and the price is the one shown in the App Store for your region. Apple renews the subscription automatically within the 24 hours before the current period ends; to stop it, cancel at least 24 hours before the end of the period in Settings → Apple Account → Subscriptions on your iPhone, where you can also change plans under Apple’s rules.',
          '<strong>Other in-app purchases</strong>: other in-app purchases on iPhone are one-time payments to Apple and don’t renew.',
          '<strong>Refunds</strong>: see the <a href="{{refund}}">Refund Policy</a>.',
          '<strong>Price changes</strong>: we’ll announce any price change on this website and by email at least 30 days in advance. The period you’ve already paid for isn’t affected; the new price applies from the next period, and you can cancel before it takes effect.',
          '<strong>Fair use</strong>: don’t use Shiyin Cloud for recordings you have no right to process or for illegal content, and don’t call it in bulk with scripts, resell it or get around the quotas. If we find abuse (for example, many accounts created to collect free quota), we may suspend or disable the accounts involved.',
          '<strong>Availability</strong>: Shiyin Cloud is run by an individual, on servers in Taiwan. We do our best to keep it running, but it may be unavailable at times because of maintenance, the network or third-party services (Google, Apple, Cloudflare, GPUtw, AI services, Paddle), and we don’t guarantee uninterrupted service. Check cloud transcripts and notes as described under “AI-written content”.',
          '<strong>Ending the service</strong>: if we decide to end Shiyin Cloud, we’ll announce it and email you at least 30 days in advance, and refund any prepaid, unused time pro rata.',
          '<strong>Deleting your account</strong>: delete it under My subscription → Delete account, which cancels your subscription first. Within 60 days, signing in with the same Google or Apple account lets you download your data or restore it; after that it’s deleted (see the <a href="{{privacy}}#cloud">Privacy Policy</a>). If you subscribed on iPhone, cancel the Apple subscription in your iPhone’s Settings first; otherwise Apple keeps charging you after the account is deleted.',
        ]) },
        { id: 'enterprise', h2: 'Enterprise use', body: p(
          'For a Shiyin server run by a company, the scope of use, data retention and support are agreed separately between the company and us. Employees using Shiyin through their company’s server must also follow their company’s policies.',
        ) },
        { id: 'liability', h2: 'Limitation of liability', body: p(
          'To the extent permitted by law, we’re not liable for any damage arising from using or being unable to use Shiyin, including lost data, meetings that weren’t recorded, transcription or summarizing errors, and any resulting business losses.',
        ) },
        { id: 'changes', h2: 'Changes to these terms', body: p(
          'We may change these terms and will update the “Last updated” date above when we do. Continuing to use Shiyin after a change means you accept the new terms.',
        ) },
        { id: 'law', h2: 'Governing law', body: p(
          'These terms are governed by the laws of the Republic of China (Taiwan).',
        ) },
        { id: 'contact', h2: 'Contact', body: p(
          'For any question about these terms, email {{contact}}.',
        ) },
      ],
    },
    refund: {
      title: 'Refund Policy | Shiyin',
      description: 'The refund policy for Shiyin Cloud: a full refund within 7 days of your first payment on the website; payments made through Apple on iPhone are refunded by Apple. Renewals and upgrade charges aren’t refunded, and you can cancel any time and keep your plan until the end of the period.',
      h1: 'Refund Policy',
      lead: 'The Shiyin app itself is free. This policy covers only the paid Shiyin Cloud plans (Standard and Pro), provided by CHUN WEI CHANG, with website payments handled by Paddle.com and payments in the iPhone app handled by Apple (see “Paid through Apple on iPhone”).',
      sections: [
        { id: 'first', h2: 'Full refund within 7 days of your first payment', body: p(
          'Within 7 days of paying for your first Shiyin Cloud subscription on the website (monthly or yearly), email {{contact}} with the Google email address you sign in with or the order number on your Paddle receipt, and we’ll refund you in full. Your subscription is canceled right away and your account returns to Free.',
        ) },
        { id: 'apple', h2: 'Paid through Apple on iPhone', body: p(
          'Subscriptions and other purchases in the iPhone app are paid to Apple through the App Store, and Apple handles refunds: request one at <a href="https://reportaproblem.apple.com/">reportaproblem.apple.com</a>. We can’t refund App Store payments ourselves, and the 7-day full refund above doesn’t apply; if something’s wrong, email us and we’ll help.',
          'To stop renewing, cancel in Settings → Apple Account → Subscriptions on your iPhone; you keep your plan until the end of the period.',
        ) },
        { id: 'other', h2: 'Other payments', body: p(
          'Renewal payments, upgrade charges and payments for any subscription other than your first aren’t refunded. You can cancel at any time on My subscription and keep your plan until the end of the current period, and you won’t be charged again.',
        ) },
        { id: 'how', h2: 'How refunds are made', body: p(
          'For website subscriptions, Paddle returns the money to the payment method you used (such as your credit card). How long it takes to appear depends on your bank or card issuer, usually 5–10 business days. You can also contact Paddle directly through the link on your Paddle receipt.',
        ) },
        { id: 'problems', h2: 'If something goes wrong on our side', body: p(
          'If a problem on our side (for example, cloud transcription being unavailable for a long time) keeps you from using the paid features, email us and we’ll sort it out case by case, including a refund.',
        ) },
        { id: 'law', h2: 'Your legal rights', body: p(
          'If the law where you live (such as consumer protection law) gives you more rights, the law applies.',
        ) },
        { id: 'contact', h2: 'Contact', body: p(
          'For refund or payment questions, email {{contact}}. See also the <a href="{{terms}}#cloud">Terms of Use</a>.',
        ) },
      ],
    },
    cookies: {
      title: 'Cookie Policy | Shiyin',
      description: 'The cookies used by the Shiyin website and the Shiyin Cloud pages: only those needed for sign-in and security, with no advertising, tracking or analytics cookies.',
      h1: 'Cookie Policy',
      lead: 'The Shiyin website itself uses no cookies. Only when you sign in to the Shiyin Cloud pages (My subscription, sharing, checkout) do we use the cookies below, which sign-in and security need to work. There are no advertising, tracking or analytics cookies.',
      sections: [
        { id: 'none', h2: 'Pages without cookies', body: p(
          'The home page, features, guides, pricing, release notes and these policies use no cookies and have no third-party analytics or advertising scripts.',
        ) },
        { id: 'necessary', h2: 'Cookies used by Shiyin Cloud (all strictly necessary)', body: ul([
          '<code>__Host-shiyin</code>: keeps you signed in to the Shiyin Cloud pages, for 7 days.',
          '<code>__Host-shiyin-ext</code>, <code>.AspNetCore.Correlation.…</code>, <code>.AspNetCore.OpenIdConnect.Nonce.…</code>: during the few minutes of signing in with Google or Apple, they confirm the sign-in was started by you in this browser (preventing forged sign-ins), and are deleted afterwards — 15 minutes at most.',
          '<code>shiyin-restore</code>: when you sign in again within 60 days of deleting your account, the “Restore your account?” page uses it to confirm it’s the same browser, for 15 minutes.',
          '<code>shiyin-unlock-…</code>: after you open a password-protected share, it remembers that this browser entered the password, for 12 hours; it stops working if the sharer changes the password.',
        ]) + p('These cookies are set by shiyin-api.weibuilds.com, sent only over HTTPS, can’t be read by page scripts, and aren’t used to track you.') },
        { id: 'thirdparty', h2: 'Third parties', body: p(
          'The checkout page opens Paddle’s payment window, and Paddle may use its own cookies to process payments and prevent fraud; see <a href="https://www.paddle.com/legal/privacy" rel="noopener">Paddle’s Privacy Policy</a>. The site is delivered through Cloudflare, which may set security cookies to block attacks.',
        ) },
        { id: 'consent', h2: 'Why there’s no cookie consent banner', body: p(
          'All of the above are strictly necessary for sign-in, payment and security, so they don’t require prior consent. If we ever add analytics or advertising cookies, we’ll update this policy first and ask for your consent on the site before using them.',
        ) },
        { id: 'control', h2: 'Your choices', body: p(
          'You can delete or block cookies in your browser settings. If you block them, you won’t be able to sign in to the Shiyin Cloud pages; other pages aren’t affected.',
        ) },
        { id: 'contact', h2: 'Contact us', body: p(
          'Questions? Email {{contact}}. For how we handle your data, see the <a href="{{privacy}}">Privacy Policy</a>.',
        ) },
      ],
    },
  },

  ja: {
    nav: { privacy: 'プライバシーポリシー', terms: '利用規約', refund: '返金ポリシー', cookies: 'Cookie ポリシー' },
    ui: { updated: '最終更新：', toc: 'このページの内容' },
    privacy: {
      title: 'プライバシーポリシー｜拾音 Shiyin',
      description: '拾音のデータの扱い：Mac 版・Windows 版の録音、文字起こし、議事録はあなたのコンピューターに残り、内容を受け取るのはあなたが選んだ要約ツールだけです。iPhone 版はクラウド処理をオンにしたときだけ、録音をサインインしたサーバーで文字起こしし、終わると削除します。匿名の利用統計に会議の内容は含まれず、オフにできます。',
      h1: 'プライバシーポリシー',
      lead: '拾音は個人が開発している議事録アプリで、Mac、Windows、iPhone、Android 版があります。このページでは、アプリとこのウェブサイトが扱うデータ、その送り先、あなたが管理できることを説明します。',
      sections: [
        { id: 'summary', h2: 'まとめ', body: ul([
          'Mac 版・Windows 版の録音、文字起こし、議事録、声の特徴はあなたのコンピューターに保存され、私たちはアクセスできません。',
          'Mac 版・Windows 版の文字起こし、話者の識別、リアルタイムの文字起こしはあなたのコンピューターで行い、録音はアップロードしません。',
          'スマートフォン版（iPhone、Android）の録音、文字起こし、議事録はスマートフォンに保存されます。正式な文字起こしと議事録はサーバーで行い、サインインして「クラウド処理」をオンにしたときだけ、録音と文字起こしをサインイン先のサーバー（拾音クラウドか会社のサーバー）に送ります。録音は文字起こしが終わると削除します。',
          '要約ツール（Claude、ChatGPT など）を選ぶと、議事録の作成や質問に必要な内容があなたのコンピューターからその提供元へ直接送られます。Don’t summarize を選べば何も送りません。',
          'Mac 版・Windows 版のアプリは毎日、会議の内容を含まない匿名の利用統計を送ります。オフにできます。iPhone 版と Android 版は送りません。',
          '広告はなく、データを販売・貸与することもありません。',
          '拾音クラウドを使うと、クラウド文字起こしの録音とクラウド要約の内容は台湾にある私たちのサーバーで処理し、処理後に削除します。お支払いは Paddle か Apple が処理し、私たちがカード番号を見ることはありません。',
        ]) },
        { id: 'local', h2: 'あなたのコンピューターに保存されるデータ', body: p(
          '録音、リアルタイムと最終の文字起こし、議事録、メモ、参考資料、会議中のスクリーンショット、声の特徴、用語集、設定は拾音のデータフォルダに保存されます。Mac は「~/Library/Application Support/Shiyin」、Windows は「%LOCALAPPDATA%\\Shiyin」です。API キーは Mac のキーチェーンまたは Windows の資格情報マネージャーに保存し、ファイルには書き込みません。',
          'これらのデータが私たちに送られることはなく、私たちが読むこともできません。削除した会議はまず Trash に移り、空にするとコンピューターから削除されます。拾音を使わなくなったら、上のフォルダを削除すればすべて消えます。',
          '文字起こし、話者の識別、リアルタイムの文字起こし、リアルタイム翻訳（Mac）はあなたのコンピューターで実行します。macOS の内蔵の認識や翻訳を使うとき、macOS が Apple から言語データをダウンロードすることがあります。',
        ) },
        { id: 'iphone', h2: 'iPhone 版', body: p(
          'iPhone 版の録音、リアルタイムと正式な文字起こし、議事録、自分のメモと写真、用語集、設定は、iPhone の中の拾音専用の領域に保存されます。録音中のリアルタイム文字起こしは iPhone 内蔵の音声認識を使い、iPhone の中で行います（iOS が Apple から言語データをダウンロードすることがあります）。',
          'iPhone 版はスマートフォンの中で正式な文字起こしをしません。正式な文字起こし、話者の識別、議事録、質問は、サインインしたサーバー、つまり拾音クラウド（下の「拾音クラウド」）か会社の拾音サーバー（「会社のサーバー」）が行います。「クラウド処理」は最初はオフで、サインインした後に確認します。オンのときだけ、録音、議事録と質問に使う内容、共有した会議がそのサーバーに送られます。オフのあいだはすべて iPhone に残り、文字起こしと議事録が作られないだけです。',
        ) + ul([
          '<strong>プッシュ通知</strong>：サインインすると、この iPhone のプッシュ通知用のトークン（Apple のプッシュ通知サービスが発行）をアカウントと一緒にサインイン先のサーバーに送り、お知らせとアクティビティの通知に使います。',
          '<strong>iCloud</strong>：iCloud 同期をオンにすると、会議はあなた自身の iCloud（Apple の CloudKit のプライベートデータベース）に保存されます。iCloud バックアップは iPhone の設定に従います。どちらもあなたの Apple アカウントの中にあり、私たちはアクセスできません。',
          '<strong>App 内課金</strong>：アプリ内で拾音クラウドを購読したり、ほかの App 内課金を購入したりすると、支払いは Apple が Apple のプライバシーポリシーに従って処理します。私たちが受け取るのは取引の情報（商品、状態、有効期限、取引 ID）だけで、支払い情報は見られません。',
          '<strong>公開する名前</strong>：アプリで名前を公開すると選んだときだけ、その名前がアプリ内でほかの人に表示されます。選ばなければ表示されず、後から外すこともできます。',
          '<strong>匿名の利用統計</strong>：iPhone 版は送りません。',
          '<strong>削除</strong>：拾音アプリを削除すると、iPhone の中のデータも削除されます。iCloud に同期した会議は iPhone の「設定 → Apple アカウント → iCloud」で管理します。拾音クラウドのアカウントは、アプリの Settings → Account → Delete Account… で削除します。',
        ]) },
        { id: 'android', h2: 'Android 版', body: p(
          'Android 版の録音、リアルタイムと正式な文字起こし、議事録、自分のメモと写真、用語集、設定は、スマートフォンの中の拾音専用の領域に保存され、Google アカウントにはバックアップされません。録音中のリアルタイム文字起こしはスマートフォンのオンデバイス音声認識を使い、音声が端末の外に出ることはありません（システムが言語データをダウンロードすることがあります）。この機能がない端末では録音だけを行います。',
          'Android 版はスマートフォンの中で正式な文字起こしをしません。正式な文字起こし、話者の識別、議事録、質問は、サインインしたサーバー、つまり拾音クラウド（下の「拾音クラウド」）か会社の拾音サーバー（「会社のサーバー」）が行います。「クラウド処理」は最初はオフで、サインインした後に確認します。オンのときだけ、録音、議事録と質問に使う内容、共有した会議がそのサーバーに送られます。オフのあいだはすべてスマートフォンに残り、文字起こしと議事録が作られないだけです。',
        ) + ul([
          '<strong>サインインした端末</strong>：サインインすると、スマートフォンの機種名とこの端末の識別番号をサインイン先のサーバーに送り、サインイン中の端末の一覧と台数の確認に使います。識別番号はハッシュ化し、サーバーごとに異なるため、端末をたどることはできません。',
          '<strong>画像の中の文字</strong>：参考資料と会議中に撮った写真の文字は、Google の ML Kit が端末の中で認識します。画像と文字が Google に送られることはありません。ML Kit は自身の利用統計（端末とアプリの情報、性能）を Google に送り、Google のプライバシーポリシーに従って扱われます。',
          '<strong>特定の人との共有</strong>：入力したメールアドレスはサインイン先のサーバーに送られ、招待の送信と閲覧できる人の確認に使います。',
          '<strong>匿名の利用統計</strong>：Android 版は送りません。',
          '<strong>削除</strong>：拾音アプリを削除すると、スマートフォンの中のデータも削除されます。拾音クラウドのアカウントは、アプリの Settings → Account → Delete Account… で削除します。',
        ]) },
        { id: 'summarizer', h2: '選んだ要約ツールに送るもの', body: p(
          '議事録の作成、回答にもとづく修正、文字起こしの校正、話者名の推測、会議への質問のとき、拾音は必要な内容をあなたのコンピューターから選んだ要約ツールへ直接送ります。あなた自身がインストールしてログインした Claude Code、Codex、Antigravity、またはあなた自身の Anthropic、OpenAI、Gemini、OpenAI 互換 API です。私たちを経由することはありません。',
          '送られる可能性がある内容：',
        ) + ul([
          '文字起こしのテキストと話者名、会議のタイトルと日付',
          'メモ、Bookmark、用語集',
          '追加した参考資料から読み取ったテキスト',
          '会議中の画面（スクリーンショット、写真）から認識したテキスト。Claude Code、Codex、Anthropic、OpenAI、Gemini で要約するときは画面の画像そのものも添付します（OpenAI 互換 API はオンにした場合のみ）',
        ]) + p(
          '音声ファイルと声の特徴は送りません。受け取った内容の扱いは、その提供元のプライバシーポリシーとあなたのアカウント設定に従います。API の料金はあなた自身のアカウントに請求されます。',
          'Don’t summarize にすると何も送りません。OpenAI 互換 API がこのコンピューター（localhost）のモデルを指している場合、内容はコンピューターの外に出ません。',
        ) },
        { id: 'usage', h2: '匿名の利用統計', body: p(
          '何人が使っているか、どの機能がよく使われるか、どこで失敗しやすいかを知るため、Mac 版・Windows 版の拾音は毎日、直近数日分の集計を私たちの統計サーバー（usage.weibuilds.com、Cloudflare Workers 上）に送ります。1 日 1 件で、内容は次のとおりです。',
        ) + ul([
          'ランダムに作ったインストール ID（あなたの身元、アカウント、コンピューターのシリアル番号とは無関係）と日付',
          'プラットフォーム（Mac または Windows）、拾音のバージョン、OS のバージョン、チップまたはプロセッサーの型番、インターフェースの言語',
          'その日の回数と時間：録音・インポートした会議の数と秒数、文字起こしした秒数、使った文字起こしエンジンの種類と会議の言語、要約ツールの種類、質問の数、To confirm に答えた数、共有の回数、会議ページの「拾音クラウドで議事録を作成」と、文字起こしに時間がかかるときの「拾音クラウドで文字起こし」が表示・押された回数と、切り替え・キャンセル・失敗・「使わない」の回数、このコンピューターで文字起こしに使ったグラフィックスの種類（Windows のみ。NVIDIA、AMD、Intel、なし）、各種の処理が失敗した回数と種類',
          'その日の最後の設定（種類だけ）：要約ツール（未設定、Claude Code、拾音クラウドなど）と使える状態かどうか、拾音クラウドや会社のサーバーにログインしているか（アカウント、メールアドレス、アドレスは含みません）',
        ]) + p(
          '会議のタイトル、文字起こし、議事録、メモ、人名、声の特徴、ファイル、API キー、会社のサーバーのアドレス・会社名・アカウントは送りません。',
          '私たちのデータベースは IP アドレスを保存しません。Cloudflare はリクエストの配信と不正利用の防止のために接続データを処理します。統計の保存期間は今のところ決めていません。あなたを特定できるデータを含まないため、特定の人のデータを検索・削除することもできません。',
          'オフにするには、Settings → General → Anonymous Usage Statistics の Details… を開き、Share anonymous usage statistics をオフにします。まだ送っていないデータも消えます。同じウィンドウの Reset Anonymous ID で新しい ID に切り替えられます。',
        ) },
        { id: 'updates', h2: 'アップデートの確認', body: p(
          '拾音はおよそ 1 日 1 回、GitHub にある最新バージョンの情報ファイルを読み、新しいバージョンがあれば更新するかどうか確認します。アップデートも GitHub からダウンロードします。GitHub には接続（IP アドレスなど）が見えますが、会議のデータは届きません。',
        ) },
        { id: 'downloads', h2: 'モデルのダウンロード', body: p(
          '文字起こしと話者識別のモデルは、初めて使うときに Hugging Face からダウンロードします。Windows 版の GPU アクセラレーションのコンポーネントは GitHub からダウンロードします。ダウンロード元に接続が見えるだけで、あなたのデータは含まれません。',
        ) },
        { id: 'report', h2: '問題の報告', body: p(
          'Report a Problem を押すと、ブラウザーで GitHub の新しい Issue のページを開き、環境情報をあらかじめ入力します。拾音と OS のバージョン、チップとメモリ、インターフェースの言語、文字起こしと要約の設定、最近失敗した処理の種類で、会議の内容、ファイル名、API キー、アドレスは含みません。送信前に確認・編集でき、送信すると公開されます。拾音が自動で報告を送ることはありません。',
        ) },
        { id: 'cloud', h2: '拾音クラウド', body: p(
          '以下のデータが私たちに届くのは、拾音クラウドにログインしてその機能を使うときだけです。ログインしていなければ、拾音は上記のとおりすべてあなたのコンピューターで動きます。文字起こしに時間がかかるとき、Windows 版はクラウドをおすすめできるか確かめるため、無料プランの上限と対応言語（公開情報）を拾音クラウドから読み取りますが、会議のデータは含みません。',
        ) + ul([
          '<strong>アカウント</strong>：Google または Apple のアカウントのメールアドレスと名前（ログインと連絡のため。Apple でログインしてメールを非公開にした場合は、Apple の転送用アドレス）、ログインしている端末（名前、プラットフォーム、最近使った日時）。Google や Apple のパスワードを私たちが受け取ることはありません。',
          '<strong>クラウド文字起こし</strong>：クラウド文字起こしを選ぶと、その会議の録音を台湾にある私たちのサーバーにアップロードし、GPUtw（台湾の GPU サービス。台湾のデータセンターで処理し、音声と結果を保存しません）でテキストを認識します。話者の識別は、Mac 版はあなたのコンピューターで、Windows 版、iPhone 版、Android 版は私たちのサーバーで行います。録音は処理の終了時に、文字起こしの結果はアプリが取得した後に削除し、いずれも最長 2 日間しか保存しません。用語集は処理と一緒に送り、終了時に削除します。',
          '<strong>クラウド要約</strong>：クラウド要約を選ぶと、必要な内容（上の「選んだ要約ツールに送るもの」と同じ）が私たちのサーバーを経由して、私たちが利用する AI サービスに送られます。送受信した内容は保存せず、使用量（回数、トークン数、費用）だけを記録します。',
          '<strong>共有</strong>：拾音クラウドで共有した会議は、共有を停止するか、期限が切れるか、アカウントを削除するまで、暗号化して私たちのサーバーに保存します。共有時に入力した受信者のメールアドレスは、相手がログイン後に閲覧できるようにするために使います。',
          ...(RECORDS ? ['<strong>クラウド記録</strong>：拾音で「会議をクラウドに保存」をオンにした場合にのみ、会議の文字起こし、議事録、録音を暗号化して私たちのサーバーに保存し、ほかの端末やウェブで見られるようにします。クラウド上の記録は拾音からいつでも削除できます。プランにクラウド記録の容量がなくなった場合は 60 日間保存したあと削除します。アカウントを削除した場合も 60 日間保存し（その間にアカウントを復元すれば元に戻ります）、その後削除します。パソコンに保存されている会議は影響を受けません。'] : []),
          '<strong>お支払い</strong>：お支払いは Paddle（Paddle.com、私たちの販売代理店）が処理し、支払い情報は Paddle のプライバシーポリシーに従って扱われます。私たちが受け取るのはサブスクリプションの状態、プラン、金額、国、Paddle の顧客 ID だけで、カード番号は見られません。iPhone のアプリ内で購読や購入をした場合、支払いは Apple が Apple のプライバシーポリシーに従って処理し、私たちが受け取るのは取引の情報（商品、状態、有効期限、取引 ID）だけです。',
          '<strong>使用量と記録</strong>：毎月の文字起こしの分数と要約の回数を、利用枠と費用の計算に使います。安全と不正利用の防止のため、登録時とログイン時の IP アドレスを記録し、90 日間保存します。サーバーのログはルート、ステータス、時間だけを記録し、内容は記録せず、14 日間保存します。',
          '<strong>ウェブページ</strong>：拾音クラウドのページ（マイ・サブスクリプション、共有、お支払い）にログインすると、ログインとセキュリティに必要な Cookie を使います（<a href="{{cookies}}">Cookie ポリシー</a>を参照）。広告やトラッキングはありません。',
          '<strong>お知らせメール</strong>：ログインに使ったメールアドレスに、サブスクリプション開始時のご案内メールと、クラウド文字起こし・クラウド要約・クラウド記録の使用量が上限に近づいたとき、上限に達したときのお知らせをお送りします。使用量のお知らせは、マイ・サブスクリプションまたはメール内のリンクから停止できます。メールは Resend を通じて送信し、開封やリンクのクリックは追跡せず、広告メールも送りません。',
          '<strong>サービス提供者</strong>：Google（ログイン）、Apple（ログイン、iPhone の App 内課金、プッシュ通知）、Cloudflare（ネットワークと保護）、GPUtw（クラウド文字起こし）、AI サービス（クラウド要約）、Paddle（お支払い）、Resend（お知らせメールの送信）。これらの機能を提供するためだけにデータを処理します。',
          '<strong>ダウンロードと削除</strong>：マイ・サブスクリプションで拾音クラウドのデータをダウンロードしたり、アカウントを削除したりできます。削除から 60 日以内に同じ Google または Apple のアカウントでログインすると、データのダウンロードやアカウントの復元ができます。60 日を過ぎると、ログイン情報、端末、共有を削除し、メールアドレスと名前も消去します。個人データを含まない使用量の数字だけを（会計のため）残します。',
        ]) },
        { id: 'company', h2: '会社のサーバー', body: p(
          '会社が設置した拾音サーバーにログインすると、ログインは会社のログインページで行います。文字起こしと要約を会社のサーバーに任せることができ、その場合は録音と要約に使う内容が会社のサーバーに送られます。会社の用語集はあなたのコンピューターにダウンロードされます。サーバー経由で共有した会議は、共有を停止するか期限が切れるまで会社のサーバーに保存されます。',
          'これらのデータはあなたの会社が管理し、保存や利用の方法は会社の規定に従います。私たちには届きません。会社のサーバーにログインしていなければ、どれも起こりません。',
        ) },
        { id: 'sharing', h2: '送信、書き出し、AI ツールからの読み取り', body: ul([
          'Send by email：拾音はあなたのコンピューターで添付ファイルを作り、あなた自身のメールアプリを開きます。送信するのはあなたで、私たちが見たり扱ったりすることはありません。',
          '書き出したファイルは、あなたが選んだ場所に保存されます。',
          '拾音を Claude Code、Codex、Claude Desktop、Cursor、GitHub Copilot などの AI ツールに追加すると、それらのツールはあなたのコンピューター上の会議を読み取れます（既定では読み取りのみ。設定で許可すると、会議の修正やゴミ箱への移動もできます）。読み取った内容の扱いは、その提供元の規約に従います。',
        ]) },
        { id: 'website', h2: 'このウェブサイト', body: p(
          'shiyin.weibuilds.com は Cloudflare Pages でホストしている静的なサイトです。Cookie を使わず、広告、トラッキング、第三者の解析スクリプトもありません。Cloudflare はページの配信と攻撃の防止のために接続データ（IP アドレスなど）を処理します。私たちが見られるのは、Cloudflare が提供する全体のトラフィックの数字だけです。',
          'サイトが覚える設定（たとえば上部のお知らせを閉じたこと）は、あなたのブラウザーにだけ保存されます。ダウンロードのリンクは GitHub を指しています。{{contact}} に届いたメールは返信のためだけに使います。',
          '料金や規約などのページは Cookie を使いません。使うのは拾音クラウドのページにログインしたときだけです（「拾音クラウド」を参照）。',
        ) },
        { id: 'children', h2: '子ども', body: p(
          '拾音は 13 歳未満の子ども向けに作られておらず、子どものデータを意図して収集することはありません。',
        ) },
        { id: 'choices', h2: 'あなたができること', body: ul([
          '匿名の利用統計をオフにする（上記を参照）。',
          '要約ツールで Don’t summarize を選び、内容をどこにも送らない。',
          'いつでも会議を削除する、または拾音のデータフォルダごと削除する。',
          '拾音クラウドを使わない、またはマイ・サブスクリプションでデータをダウンロードし、アカウントを削除する。',
          'ご不明な点は {{contact}} までメールでどうぞ。',
        ]) },
        { id: 'changes', h2: 'このポリシーの変更', body: p(
          'このポリシーを変更したときは、上の「最終更新」の日付を更新します。重要な変更はリリースノートにも記載します。',
        ) },
        { id: 'contact', h2: 'お問い合わせ', body: p(
          'プライバシーに関するご質問は {{contact}} までメールでご連絡ください。',
        ) },
      ],
    },
    terms: {
      title: '利用規約｜拾音 Shiyin',
      description: '拾音アプリ、拾音クラウド、このウェブサイトの利用規約：パソコン版は AGPL-3.0、iPhone 版は App Store の使用許諾、保証なし、録音の前に法律を守り同意を得ること、AI が作った内容は自分で確認すること、拾音クラウドの支払い・更新・解約・返金。',
      h1: '利用規約',
      lead: '拾音は CHUN WEI CHANG が個人で開発している議事録アプリ（Mac、Windows、iPhone）で、拾音クラウドも同人が提供しています。アプリ、拾音クラウド、またはこのウェブサイトを使うと、以下の規約に同意したものとみなされます。わからない点があれば、お気軽にメールでお問い合わせください。',
      sections: [
        { id: 'license', h2: 'ライセンス', body: p(
          '拾音の Mac 版・Windows 版は GNU Affero 一般公衆利用許諾書 第 3 版（AGPL-3.0）で公開しており、ソースコードは <a href="https://github.com/juinwei7/Shiyin">GitHub</a> にあります。無料で使用、改変、再配布できます。改変したバージョンを配布する場合、またはネットワーク経由で他の人に使わせる場合は、同じライセンスでソースコードを提供する必要があります。権利と義務の詳細は<a href="https://github.com/juinwei7/Shiyin/blob/main/LICENSE">ライセンスの全文</a>に従います。',
          '5.5.0 以前のバージョンは MIT ライセンスで公開しており、それらのバージョンには引き続き MIT が適用されます。拾音が使っているオープンソースのソフトウェアとモデルは、それぞれのライセンスに従います（アプリの About にあります）。',
          'iPhone 版は App Store からダウンロードし、Apple の標準使用許諾契約（<a href="https://www.apple.com/legal/internet-services/itunes/dev/stdeula/">Licensed Application End User License Agreement</a>）とこの規約に従って使用します。',
        ) },
        { id: 'warranty', h2: '無保証', body: p(
          '拾音は現状のまま提供し、商品性、特定目的への適合性、権利の非侵害を含め、明示・黙示を問わずいかなる保証もしません（AGPL-3.0 第 15 条・第 16 条を参照）。',
          '権限、デバイス、システムの問題で録音できないことがあり、文字起こしや議事録に誤りが含まれることもあります。大事な会議では別の手段も用意し、拾音のデータフォルダを定期的にバックアップしてください。',
        ) },
        { id: 'recording', h2: '録音と法律', body: p(
          '多くの地域では、録音の前に参加者に知らせるか、同意を得ることが法律で求められています。拾音で録音する前に、あなたと参加者がいる地域の法律、会社の規定、会議プラットフォームのルールを守っているか確認し、必要に応じて録音していることを全員に伝えてください。',
          '拾音を隠し録り、他人のプライバシーの侵害、違法な目的に使わないでください。録音、文字起こし、議事録の使い方についてはあなた自身が責任を負います。',
        ) },
        { id: 'ai', h2: 'AI が作る内容', body: p(
          '文字起こし、議事録、アクションアイテム、質問への回答は自動で作られ、聞き間違い、抜け、誤りを含むことがあります。拾音は自信のない箇所を To confirm にまとめ、すべての項目にタイムスタンプを付けて元の発言を聞き直せるようにしていますが、重要な決定、数字、日付、人名はご自身で確認してください。',
        ) },
        { id: 'thirdparty', h2: '第三者のサービス', body: p(
          '選んだ要約ツール（Claude、ChatGPT、Gemini、各社の API など）、モデルを配布する Hugging Face、アプリとアップデートを置いている GitHub、OS が提供するサービスには、それぞれの規約とプライバシーポリシーが適用されます。API の料金はあなた自身のアカウントに請求されます。これらのサービスの内容、可用性、料金について私たちは責任を負いません。',
          '拾音クラウドが利用するサービス（Google と Apple のログイン、App Store、Cloudflare、GPUtw、AI サービス、Paddle）にも、それぞれの規約が適用されます。',
        ) },
        { id: 'cloud', h2: '拾音クラウド', body: ul([
          '<strong>提供者</strong>：拾音クラウドは CHUN WEI CHANG（個人、台湾）が提供しています。',
          '<strong>アカウント</strong>：Google または Apple のアカウントでログインします。アカウントはご本人だけが使い、他人に貸したり複数人で共有したりしないでください。ログインした端末は大切に管理し、使わなくなったものはマイ・サブスクリプション → ログイン中のパソコンでログアウトしてください。',
          '<strong>プランと利用枠</strong>：各プランの料金と利用枠は<a href="{{pricing}}">料金のページ</a>にあります。利用枠は請求期間ごとにリセットされ、使い残しは繰り越されません。録音がプランの上限より長い場合や、その期間の利用枠を使い切った場合は、次の期間またはアップグレードまでクラウド文字起こしと要約が止まります。あなたのコンピューター上の拾音の機能には影響しません。',
          '<strong>お支払い</strong>：ウェブでのご契約の場合、ご注文の手続きは、私たちのオンライン販売代理店 Paddle.com が行います。Paddle.com がすべてのご注文の販売者（Merchant of Record）として、決済、領収書、税金を扱います。価格は新台湾ドルで、税込みです。私たちがカード番号を見ることはありません。',
          '<strong>自動更新</strong>：サブスクリプションは解約するまで、各期間（毎月または毎年）の終わりに自動で更新・請求されます。初回のご契約の初月価格は最初の期間だけに適用され、2 期目からは通常価格です。',
          '<strong>解約</strong>：ウェブでのご契約は、マイ・サブスクリプションからいつでも解約できます。解約後もその期間の終わりまで使え、それ以降は請求されず、Free に戻ります。',
          '<strong>プランの変更</strong>：アップグレードはすぐに反映され、その期間の残りの日数分を日割りで請求します。ダウングレードはその期間の終わりに反映されます。',
          '<strong>iPhone でのご契約</strong>：iPhone のアプリ内で購読した場合は、App Store を通じて Apple に支払い、決済、領収書、税金は Apple が扱います。価格は App Store に表示される地域ごとの価格です。サブスクリプションは期間終了前の 24 時間以内に Apple が自動で更新します。止めるには、期間終了の 24 時間以上前に iPhone の「設定 → Apple アカウント → サブスクリプション」で解約してください。プランの変更もそこで、Apple の規則に従って行います。',
          '<strong>そのほかの App 内課金</strong>：iPhone 版のそのほかの App 内課金は 1 回限りの支払いで、Apple が代金を受け取り、自動更新はありません。',
          '<strong>返金</strong>：<a href="{{refund}}">返金ポリシー</a>をご覧ください。',
          '<strong>価格の変更</strong>：価格を変更するときは、少なくとも 30 日前にこのウェブサイトとメールでお知らせします。支払い済みの期間には影響せず、新しい価格は次の期間から適用されます。同意しない場合は、新しい価格が適用される前に解約できます。',
          '<strong>適正な利用</strong>：処理する権利のない録音や違法な内容に拾音クラウドを使わないでください。また、プログラムでの大量の呼び出し、転売、利用枠の回避もしないでください。不正利用（たとえば無料枠を得るための大量のアカウント登録）を見つけた場合、関係するアカウントを一時停止または停止することがあります。',
          '<strong>サービスの可用性</strong>：拾音クラウドは個人が運営し、サーバーは台湾にあります。サービスの維持に努めますが、メンテナンス、ネットワーク、第三者のサービス（Google、Apple、Cloudflare、GPUtw、AI サービス、Paddle）の問題で一時的に使えないことがあり、中断しないことは保証しません。クラウドの文字起こしと要約の結果は、「AI が作る内容」のとおりご自身で確認してください。',
          '<strong>サービスの終了</strong>：拾音クラウドを終了する場合は、少なくとも 30 日前にお知らせし、メールでもご連絡します。前払いでまだ使っていない期間の分は日割りで返金します。',
          '<strong>アカウントの削除</strong>：マイ・サブスクリプション → アカウントの削除で削除でき、先にサブスクリプションを解約します。60 日以内に同じ Google または Apple のアカウントでログインすると、データのダウンロードや復元ができ、それを過ぎると削除します（<a href="{{privacy}}#cloud">プライバシーポリシー</a>を参照）。iPhone で Apple を通じて購読している場合は、先に iPhone の設定で Apple のサブスクリプションを解約してください。解約しないと、アカウントを削除しても Apple からの請求は続きます。',
        ]) },
        { id: 'enterprise', h2: '企業での利用', body: p(
          '会社が設置する拾音サーバーについては、利用範囲、データの保存、サポートを会社と私たちの間で別途取り決めます。会社のサーバー経由で拾音を使う社員は、会社の規定にも従ってください。',
        ) },
        { id: 'liability', h2: '責任の制限', body: p(
          '法律で認められる範囲で、拾音の使用または使用できなかったことによるいかなる損害（データの消失、録音されなかった会議、文字起こしや要約の誤り、それによる営業上の損失を含む）についても、私たちは責任を負いません。',
        ) },
        { id: 'changes', h2: '規約の変更', body: p(
          'この規約は変更することがあり、変更したときは上の「最終更新」の日付を更新します。変更後も使い続けた場合、新しい規約に同意したものとみなされます。',
        ) },
        { id: 'law', h2: '準拠法', body: p(
          'この規約は中華民国（台湾）の法律に準拠します。',
        ) },
        { id: 'contact', h2: 'お問い合わせ', body: p(
          '規約に関するご質問は {{contact}} までメールでご連絡ください。',
        ) },
      ],
    },
    refund: {
      title: '返金ポリシー｜拾音 Shiyin',
      description: '拾音クラウドの返金ポリシー：ウェブでの初回のお支払いから 7 日以内なら全額返金。iPhone で Apple を通じて支払った分は Apple が返金を扱います。更新やアップグレードの差額は返金しません。いつでも解約でき、その期間の終わりまで使えます。',
      h1: '返金ポリシー',
      lead: '拾音アプリ自体は無料です。このポリシーは、CHUN WEI CHANG が提供する拾音クラウドの有料プラン（Standard、Pro）だけに適用され、ウェブでのお支払いは Paddle.com が、iPhone のアプリ内でのお支払いは Apple が処理します（「iPhone で Apple を通じて支払った場合」を参照）。',
      sections: [
        { id: 'first', h2: '初回のお支払いから 7 日以内は全額返金', body: p(
          '拾音クラウドをウェブで初めてご契約（月払い・年払いとも）してお支払いから 7 日以内に、ログインに使っている Google のメールアドレスまたは Paddle の領収書の注文番号を添えて {{contact}} までメールでご連絡いただければ、全額を返金します。返金後はサブスクリプションをすぐに解約し、アカウントは Free に戻ります。',
        ) },
        { id: 'apple', h2: 'iPhone で Apple を通じて支払った場合', body: p(
          'iPhone のアプリ内での購読や購入は App Store を通じて Apple に支払われ、返金も Apple が扱います。<a href="https://reportaproblem.apple.com/">reportaproblem.apple.com</a> から申請してください。App Store での支払いを私たちが返金することはできず、上記の 7 日以内の全額返金も適用されません。お困りのときはメールでご連絡ください。お手伝いします。',
          '更新を止めるには、iPhone の「設定 → Apple アカウント → サブスクリプション」で解約してください。その期間の終わりまで使えます。',
        ) },
        { id: 'other', h2: 'その他のお支払い', body: p(
          '更新のお支払い、アップグレードの差額、初回以外のご契約のお支払いは返金しません。マイ・サブスクリプションからいつでも解約でき、その期間の終わりまで使え、それ以降は請求されません。',
        ) },
        { id: 'how', h2: '返金の方法', body: p(
          'ウェブでのご契約は、Paddle がお支払いに使った方法（クレジットカードなど）に返金します。反映までの期間は銀行やカード会社によって異なり、通常 5～10 営業日です。Paddle の領収書にあるリンクから Paddle に直接問い合わせることもできます。',
        ) },
        { id: 'problems', h2: '私たちの側で問題が起きたとき', body: p(
          '私たちの側の問題（たとえばクラウド文字起こしが長時間使えない）で有料の機能を使えなかった場合は、メールでご連絡ください。返金を含め、個別に対応します。',
        ) },
        { id: 'law', h2: '法律上の権利', body: p(
          'お住まいの地域の法律（消費者保護の規定など）でより多くの権利が認められている場合は、法律に従います。',
        ) },
        { id: 'contact', h2: 'お問い合わせ', body: p(
          '返金やお支払いに関するご質問は {{contact}} までメールでご連絡ください。<a href="{{terms}}#cloud">利用規約</a>もあわせてご覧ください。',
        ) },
      ],
    },
    cookies: {
      title: 'Cookie ポリシー｜拾音 Shiyin',
      description: '拾音のウェブサイトと拾音クラウドのページで使う Cookie：ログインとセキュリティに必要なものだけで、広告、トラッキング、解析用の Cookie はありません。',
      h1: 'Cookie ポリシー',
      lead: '拾音のウェブサイト自体は Cookie を使いません。拾音クラウドのページ（マイ・サブスクリプション、共有、お支払い）にログインしたときだけ、ログインとセキュリティに必要な次の Cookie を使います。広告、トラッキング、解析用の Cookie はありません。',
      sections: [
        { id: 'none', h2: 'Cookie を使わないページ', body: p(
          'トップページ、機能、ガイド、料金、リリースノート、これらのポリシーは Cookie を使わず、第三者の解析や広告のスクリプトもありません。',
        ) },
        { id: 'necessary', h2: '拾音クラウドで使う Cookie（すべて必須）', body: ul([
          '<code>__Host-shiyin</code>：拾音クラウドのページにログインしている状態を 7 日間保持します。',
          '<code>__Host-shiyin-ext</code>、<code>.AspNetCore.Correlation.…</code>、<code>.AspNetCore.OpenIdConnect.Nonce.…</code>：Google または Apple でログインする数分間、このブラウザーで本人が始めたログインであることを確認し（なりすましの防止）、ログイン後に削除します。最長 15 分です。',
          '<code>shiyin-restore</code>：アカウントの削除から 60 日以内に再ログインしたとき、「アカウントを復元しますか？」のページで同じブラウザーであることを確認します。15 分間です。',
          '<code>shiyin-unlock-…</code>：パスワード付きの共有を開いたあと、このブラウザーでパスワードを入力済みであることを 12 時間覚えておきます。共有した人がパスワードを変えると無効になります。',
        ]) + p('これらの Cookie は shiyin-api.weibuilds.com が設定し、HTTPS でのみ送信され、ページのスクリプトからは読めず、追跡には使いません。') },
        { id: 'thirdparty', h2: '第三者', body: p(
          'お支払いのページでは Paddle の決済画面を開きます。Paddle は決済の処理や不正防止のために独自の Cookie を使うことがあります。<a href="https://www.paddle.com/legal/privacy" rel="noopener">Paddle のプライバシーポリシー</a>をご覧ください。サイトは Cloudflare を経由して配信され、Cloudflare が攻撃を防ぐためにセキュリティ用の Cookie を設定することがあります。',
        ) },
        { id: 'consent', h2: 'Cookie の同意画面がない理由', body: p(
          '上記はいずれもログイン、お支払い、セキュリティに必要な Cookie のため、事前の同意は必要ありません。今後、解析や広告用の Cookie を追加する場合は、先にこのポリシーを更新し、サイト上で同意をいただいてから使います。',
        ) },
        { id: 'control', h2: 'できること', body: p(
          'ブラウザーの設定で Cookie を削除またはブロックできます。ブロックすると拾音クラウドのページにはログインできなくなりますが、ほかのページには影響しません。',
        ) },
        { id: 'contact', h2: 'お問い合わせ', body: p(
          'ご質問は {{contact}} までメールでお寄せください。データの取り扱いについては<a href="{{privacy}}">プライバシーポリシー</a>をご覧ください。',
        ) },
      ],
    },
  },
};

/** 頁面主體：h1、一句開頭、最後更新、段落的小目錄，和每一段（h2 有錨點）。外面的頁首頁尾由 pages.mjs 的 layout 包 */
export function legalBody(lang, kind, { contact, escape, links = {} }) {
  const L = legal[lang];
  const doc = L[kind];
  const mail = `<a href="mailto:${escape(contact)}">${escape(contact)}</a>`;
  const fill = (html) => Object.entries(links).reduce((out, [key, href]) => out.replaceAll(`{{${key}}}`, escape(href)), html.replaceAll('{{contact}}', mail));
  return `<article class="guide legal">
<h1>${doc.h1}</h1>
<p class="lead">${doc.lead}</p>
<p class="meta">${L.ui.updated}<time datetime="${legalUpdated}">${legalUpdated}</time></p>
<nav class="legal-toc" aria-label="${L.ui.toc}">
<ul>${doc.sections.map((s) => `<li><a href="#${s.id}">${s.h2}</a></li>`).join('')}</ul>
</nav>
${doc.sections.map((s) => `<section id="${s.id}">
<h2>${s.h2}</h2>
${fill(s.body)}
</section>`).join('\n')}
</article>`;
}
