// 隱私權政策、使用條款（docs/website.md §4.12）：照 app 和網站實際的做法寫，app 改了資料的流向要跟著改。
// 根據：匿名使用統計 design §30（Services/UsageStats.swift、workers/usage）；送給整理工具的內容 design §19、§39、§83.5
// （LLMProvider.sendsScreenImages）；更新 Services/Updater.swift；模型 Services/ModelStore.swift；回報問題 Services/ProblemReport.swift；
// 公司的伺服器 design §36、§99；網站 site/public/_headers（沒有 cookie、沒有第三方 script）。
// 段落的 body 是 HTML；{{contact}} 換成信箱的 mailto 連結。使用條款是草稿，法律用語由使用者確認。

// 內容改了就改這個日期（頁面的「最後更新」、sitemap）
export const legalUpdated = '2026-11-30';

const ul = (items) => `<ul>${items.map((x) => `<li>${x}</li>`).join('')}</ul>`;
const p = (...ps) => ps.map((x) => `<p>${x}</p>`).join('\n');

export const legal = {
  zh: {
    nav: { privacy: '隱私權政策', terms: '使用條款' },
    ui: { updated: '最後更新：', toc: '這一頁的內容' },
    privacy: {
      title: '隱私權政策｜拾音 Shiyin',
      description: '拾音怎麼處理你的資料：錄音、逐字稿、會議紀錄都留在你的電腦，整理時只有你選的整理工具會收到內容；匿名使用統計不含會議內容，可以關掉。',
      h1: '隱私權政策',
      lead: '拾音是個人開發的開源 app。這一頁說明 app 和這個網站會處理哪些資料、送到哪裡，以及你可以怎麼控制。',
      sections: [
        { id: 'summary', h2: '簡單說', body: ul([
          '錄音、逐字稿、會議紀錄、聲紋都存在你的電腦上，我們拿不到。',
          '轉錄、說話者辨識、即時逐字稿都在你的電腦上做，錄音不會上傳。',
          '你選了整理工具（例如 Claude、ChatGPT）時，整理和提問需要的內容會直接從你的電腦送到那一家；選「不整理」就什麼都不送。',
          'app 每天送一份匿名的使用統計，不含任何會議內容，可以關掉。',
          '沒有廣告，不賣、不出租任何資料。',
        ]) },
        { id: 'local', h2: '存在你電腦上的資料', body: p(
          '錄音、即時逐字稿和正式逐字稿、會議紀錄、你的筆記、參考文件、會議中的截圖、聲紋、詞彙表和設定，都存在拾音的資料夾：Mac 是「~/Library/Application Support/Shiyin」，Windows 是「%LOCALAPPDATA%\\Shiyin」。API key 存在 Mac 的鑰匙圈或 Windows 的認證管理員，不會寫進檔案。',
          '這些資料不會送到我們這裡，我們也沒有辦法讀取。刪除的會議先移到垃圾桶，清空垃圾桶才從電腦刪掉；不再使用拾音時，刪掉上面的資料夾就會全部刪除。',
          '轉錄、說話者辨識、即時逐字稿和即時翻譯（Mac）都在你的電腦上執行。用到 macOS 內建的辨識或翻譯時，macOS 可能要先向 Apple 下載語言資料。',
        ) },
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
          '為了知道有多少人在用、哪些功能常用、哪裡容易失敗，拾音每天把前幾天的匯總送到我們的統計伺服器（usage.weibuilds.com，架在 Cloudflare Workers 上），一天一份。內容只有：',
        ) + ul([
          '一組隨機產生的安裝 ID（跟你的身分、帳號、電腦序號都無關）和日期',
          '平台（Mac 或 Windows）、拾音的版本、系統版本、晶片或處理器的型號、介面語言',
          '當天的次數和時間：錄音和匯入了幾場、幾秒，轉錄了幾秒、用了哪一種轉錄引擎和會議語言，整理用了哪一類工具，問了幾題、回答了幾題待確認，分享了幾次，各種工作失敗的次數和種類',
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
        { id: 'company', h2: '公司的伺服器', body: p(
          '你登入公司架設的拾音伺服器後：登入在公司的登入頁進行；轉錄、整理可以交給公司的伺服器做，這時錄音和整理用的內容會送到公司的伺服器；公司的詞彙表會下載到你的電腦；透過伺服器分享的會議存在公司的伺服器，直到你停止分享或分享到期。',
          '這些資料由你的公司管理，保存和使用的方式照公司的規定，我們收不到。沒有登入公司的伺服器時，以上都不會發生。',
        ) },
        { id: 'sharing', h2: '寄出、匯出和讓 AI 工具讀取', body: ul([
          '用 email 寄出：拾音在你的電腦上做好附件、打開你自己的郵件 app，由你寄出；我們看不到，也不經手。',
          '匯出的檔案存在你選的地方。',
          '把拾音加到 Claude Code、Codex 或 Claude Desktop 之後，這些工具可以在你的電腦上讀取你的會議（只能讀，不能改）；它們讀到的內容怎麼處理，照那一家的條款。',
        ]) },
        { id: 'website', h2: '這個網站', body: p(
          'shiyin.weibuilds.com 是放在 Cloudflare Pages 上的靜態網站：不用 cookie，也沒有廣告、追蹤或第三方的統計程式。Cloudflare 為了傳送網頁和防止攻擊，會處理連線的資料（例如 IP 位址）；我們只看得到 Cloudflare 提供的整體流量數字。',
          '網站記住的設定（例如你關掉了最上面的公告）只存在你的瀏覽器。下載連結指向 GitHub。寄到 {{contact}} 的信只用來回覆你。',
        ) },
        { id: 'children', h2: '兒童', body: p(
          '拾音不是為 13 歲以下的兒童設計的，我們也不會刻意收集兒童的資料。',
        ) },
        { id: 'choices', h2: '你可以做的事', body: ul([
          '關掉匿名使用統計（見上面）。',
          '整理工具選「不整理」，就不會有內容送出去。',
          '隨時刪除會議，或刪掉整個拾音的資料夾。',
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
      description: '使用拾音 app 和這個網站的條款：以 AGPL-3.0 授權、不提供保證、錄音前要遵守法律和取得同意、AI 整理的內容要自己確認。',
      h1: '使用條款',
      lead: '拾音是個人開發的開源 app。使用 app 或這個網站，就表示你同意下面的條款；有看不懂的地方，歡迎寫信問。',
      sections: [
        { id: 'license', h2: '授權', body: p(
          '拾音的程式以 GNU Affero 通用公共授權條款第 3 版（AGPL-3.0）發布，原始碼在 <a href="https://github.com/juinwei7/Shiyin">GitHub</a>。你可以免費使用、修改和散布；散布修改過的版本，或讓別人透過網路使用修改過的版本時，要用同樣的授權提供原始碼。完整的權利和義務以<a href="https://github.com/juinwei7/Shiyin/blob/main/LICENSE">授權全文</a>為準。',
          '5.5.0（含）以前的版本以 MIT 授權發布，那些版本照舊適用 MIT。拾音用到的開源軟體和模型，各自依它們的授權（「關於拾音」裡有清單）。',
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
        ) },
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
  },

  en: {
    nav: { privacy: 'Privacy Policy', terms: 'Terms of Use' },
    ui: { updated: 'Last updated: ', toc: 'On this page' },
    privacy: {
      title: 'Privacy Policy | Shiyin',
      description: 'How Shiyin handles your data: recordings, transcripts and notes stay on your computer, only the summarizer you choose receives content, and the anonymous usage statistics contain no meeting content and can be turned off.',
      h1: 'Privacy Policy',
      lead: 'Shiyin is an open-source app made by an individual developer. This page explains what data the app and this website handle, where it goes, and how you stay in control.',
      sections: [
        { id: 'summary', h2: 'In short', body: ul([
          'Recordings, transcripts, meeting notes and voiceprints are stored on your computer. We can’t access them.',
          'Transcription, speaker identification and the live transcript run on your computer. Recordings are never uploaded.',
          'When you pick a summarizer (such as Claude or ChatGPT), the content needed for notes and questions goes straight from your computer to that provider. Choose Don’t summarize and nothing is sent.',
          'The app sends anonymous daily usage statistics with no meeting content. You can turn them off.',
          'No ads. We never sell or rent any data.',
        ]) },
        { id: 'local', h2: 'Data stored on your computer', body: p(
          'Recordings, live and final transcripts, meeting notes, your notes, reference documents, screenshots from meetings, voiceprints, the glossary and your settings are stored in Shiyin’s data folder: “~/Library/Application Support/Shiyin” on a Mac and “%LOCALAPPDATA%\\Shiyin” on Windows. API keys are kept in the macOS Keychain or Windows Credential Manager, never in a file.',
          'None of this is sent to us, and we have no way to read it. Deleted meetings go to the Trash first and are removed from your computer when you empty it. If you stop using Shiyin, deleting the folder above removes everything.',
          'Transcription, speaker identification, the live transcript and live translation (Mac) run on your computer. When macOS’s built-in recognition or translation is used, macOS may first download language data from Apple.',
        ) },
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
          'To learn how many people use Shiyin, which features are popular and where things fail, the app sends a daily summary of recent days to our statistics server (usage.weibuilds.com, running on Cloudflare Workers), one summary per day. It contains only:',
        ) + ul([
          'A randomly generated install ID (unrelated to your identity, accounts or device serial number) and the date',
          'The platform (Mac or Windows), Shiyin version, OS version, chip or processor model and interface language',
          'That day’s counts and durations: meetings recorded and imported and their seconds, seconds transcribed, which kind of transcription engine and meeting language, which kind of summarizer, questions asked, items answered in To confirm, shares, and how many jobs failed and how',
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
        { id: 'company', h2: 'Your company’s server', body: p(
          'Once you sign in to a Shiyin server run by your company, you sign in on your company’s login page; transcription and summarizing can be handed to the company server, in which case the recording and the content needed for notes are sent there; the company glossary is downloaded to your computer; and meetings you share through the server are stored on it until you stop sharing or the share expires.',
          'Your company manages this data under its own policies; we don’t receive it. None of this happens unless you sign in to a company server.',
        ) },
        { id: 'sharing', h2: 'Sending, exporting and AI tools', body: ul([
          'Send by Email: Shiyin prepares the attachments on your computer and opens your own mail app, and you send it. We never see or handle it.',
          'Exported files are saved where you choose.',
          'If you add Shiyin to Claude Code, Codex or Claude Desktop, those tools can read your meetings on your computer (read only, no changes). What they read is handled under that provider’s terms.',
        ]) },
        { id: 'website', h2: 'This website', body: p(
          'shiyin.weibuilds.com is a static site hosted on Cloudflare Pages. It uses no cookies and has no ads, tracking or third-party analytics scripts. Cloudflare processes connection data (such as IP addresses) to serve pages and block attacks; we only see the overall traffic numbers Cloudflare provides.',
          'Anything the site remembers (for example, that you closed the announcement at the top) stays in your browser. Download links point to GitHub. Email sent to {{contact}} is used only to reply to you.',
        ) },
        { id: 'children', h2: 'Children', body: p(
          'Shiyin isn’t designed for children under 13, and we don’t knowingly collect data from children.',
        ) },
        { id: 'choices', h2: 'Your choices', body: ul([
          'Turn off anonymous usage statistics (see above).',
          'Choose Don’t summarize so no content is sent anywhere.',
          'Delete meetings at any time, or delete Shiyin’s whole data folder.',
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
      description: 'The terms for using the Shiyin app and this website: licensed under the AGPL-3.0, no warranty, follow the law and get consent before recording, and check AI-written content yourself.',
      h1: 'Terms of Use',
      lead: 'Shiyin is an open-source app made by an individual developer. By using the app or this website, you agree to the terms below. If anything is unclear, feel free to email.',
      sections: [
        { id: 'license', h2: 'License', body: p(
          'Shiyin is released under the GNU Affero General Public License version 3 (AGPL-3.0), and the source code is on <a href="https://github.com/juinwei7/Shiyin">GitHub</a>. You may use, modify and share it for free; if you distribute a modified version, or let people use one over a network, you must provide its source under the same license. The <a href="https://github.com/juinwei7/Shiyin/blob/main/LICENSE">full license text</a> sets out your rights and obligations.',
          'Versions up to and including 5.5.0 were released under the MIT License and remain under it. The open-source software and models Shiyin uses are under their own licenses (listed in About Shiyin).',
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
        ) },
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
  },

  ja: {
    nav: { privacy: 'プライバシーポリシー', terms: '利用規約' },
    ui: { updated: '最終更新：', toc: 'このページの内容' },
    privacy: {
      title: 'プライバシーポリシー｜拾音 Shiyin',
      description: '拾音のデータの扱い：録音、文字起こし、議事録はあなたのコンピューターに残り、内容を受け取るのはあなたが選んだ要約ツールだけです。匿名の利用統計に会議の内容は含まれず、オフにできます。',
      h1: 'プライバシーポリシー',
      lead: '拾音は個人が開発しているオープンソースのアプリです。このページでは、アプリとこのウェブサイトが扱うデータ、その送り先、あなたが管理できることを説明します。',
      sections: [
        { id: 'summary', h2: 'まとめ', body: ul([
          '録音、文字起こし、議事録、声の特徴はあなたのコンピューターに保存され、私たちはアクセスできません。',
          '文字起こし、話者の識別、リアルタイムの文字起こしはあなたのコンピューターで行い、録音はアップロードしません。',
          '要約ツール（Claude、ChatGPT など）を選ぶと、議事録の作成や質問に必要な内容があなたのコンピューターからその提供元へ直接送られます。Don’t summarize を選べば何も送りません。',
          'アプリは毎日、会議の内容を含まない匿名の利用統計を送ります。オフにできます。',
          '広告はなく、データを販売・貸与することもありません。',
        ]) },
        { id: 'local', h2: 'あなたのコンピューターに保存されるデータ', body: p(
          '録音、リアルタイムと最終の文字起こし、議事録、メモ、参考資料、会議中のスクリーンショット、声の特徴、用語集、設定は拾音のデータフォルダーに保存されます。Mac は「~/Library/Application Support/Shiyin」、Windows は「%LOCALAPPDATA%\\Shiyin」です。API キーは Mac のキーチェーンまたは Windows の資格情報マネージャーに保存し、ファイルには書き込みません。',
          'これらのデータが私たちに送られることはなく、私たちが読むこともできません。削除した会議はまず Trash に移り、空にするとコンピューターから削除されます。拾音を使わなくなったら、上のフォルダーを削除すればすべて消えます。',
          '文字起こし、話者の識別、リアルタイムの文字起こし、リアルタイム翻訳（Mac）はあなたのコンピューターで実行します。macOS の内蔵の認識や翻訳を使うとき、macOS が Apple から言語データをダウンロードすることがあります。',
        ) },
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
          '何人が使っているか、どの機能がよく使われるか、どこで失敗しやすいかを知るため、拾音は毎日、直近数日分の集計を私たちの統計サーバー（usage.weibuilds.com、Cloudflare Workers 上）に送ります。1 日 1 件で、内容は次のとおりです。',
        ) + ul([
          'ランダムに作ったインストール ID（あなたの身元、アカウント、コンピューターのシリアル番号とは無関係）と日付',
          'プラットフォーム（Mac または Windows）、拾音のバージョン、OS のバージョン、チップまたはプロセッサーの型番、インターフェースの言語',
          'その日の回数と時間：録音・インポートした会議の数と秒数、文字起こしした秒数、使った文字起こしエンジンの種類と会議の言語、要約ツールの種類、質問の数、To confirm に答えた数、共有の回数、各種の処理が失敗した回数と種類',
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
        { id: 'company', h2: '会社のサーバー', body: p(
          '会社が設置した拾音サーバーにログインすると、ログインは会社のログインページで行います。文字起こしと要約を会社のサーバーに任せることができ、その場合は録音と要約に使う内容が会社のサーバーに送られます。会社の用語集はあなたのコンピューターにダウンロードされます。サーバー経由で共有した会議は、共有を停止するか期限が切れるまで会社のサーバーに保存されます。',
          'これらのデータはあなたの会社が管理し、保存や利用の方法は会社の規定に従います。私たちには届きません。会社のサーバーにログインしていなければ、どれも起こりません。',
        ) },
        { id: 'sharing', h2: '送信、書き出し、AI ツールからの読み取り', body: ul([
          'Send by email：拾音はあなたのコンピューターで添付ファイルを作り、あなた自身のメールアプリを開きます。送信するのはあなたで、私たちが見たり扱ったりすることはありません。',
          '書き出したファイルは、あなたが選んだ場所に保存されます。',
          '拾音を Claude Code、Codex、Claude Desktop に追加すると、それらのツールはあなたのコンピューター上の会議を読み取れます（読み取りのみで、変更はできません）。読み取った内容の扱いは、その提供元の規約に従います。',
        ]) },
        { id: 'website', h2: 'このウェブサイト', body: p(
          'shiyin.weibuilds.com は Cloudflare Pages でホストしている静的なサイトです。Cookie を使わず、広告、トラッキング、第三者の解析スクリプトもありません。Cloudflare はページの配信と攻撃の防止のために接続データ（IP アドレスなど）を処理します。私たちが見られるのは、Cloudflare が提供する全体のトラフィックの数字だけです。',
          'サイトが覚える設定（たとえば上部のお知らせを閉じたこと）は、あなたのブラウザーにだけ保存されます。ダウンロードのリンクは GitHub を指しています。{{contact}} に届いたメールは返信のためだけに使います。',
        ) },
        { id: 'children', h2: '子ども', body: p(
          '拾音は 13 歳未満の子ども向けに作られておらず、子どものデータを意図して収集することはありません。',
        ) },
        { id: 'choices', h2: 'あなたができること', body: ul([
          '匿名の利用統計をオフにする（上記を参照）。',
          '要約ツールで Don’t summarize を選び、内容をどこにも送らない。',
          'いつでも会議を削除する、または拾音のデータフォルダーごと削除する。',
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
      description: '拾音アプリとこのウェブサイトの利用規約：AGPL-3.0 で公開、保証なし、録音の前に法律を守り同意を得ること、AI が作った内容は自分で確認すること。',
      h1: '利用規約',
      lead: '拾音は個人が開発しているオープンソースのアプリです。アプリまたはこのウェブサイトを使うと、以下の規約に同意したものとみなされます。わからない点があれば、お気軽にメールでお問い合わせください。',
      sections: [
        { id: 'license', h2: 'ライセンス', body: p(
          '拾音は GNU Affero 一般公衆利用許諾書 第 3 版（AGPL-3.0）で公開しており、ソースコードは <a href="https://github.com/juinwei7/Shiyin">GitHub</a> にあります。無料で使用、改変、再配布できます。改変したバージョンを配布する場合、またはネットワーク経由で他の人に使わせる場合は、同じライセンスでソースコードを提供する必要があります。権利と義務の詳細は<a href="https://github.com/juinwei7/Shiyin/blob/main/LICENSE">ライセンスの全文</a>に従います。',
          '5.5.0 以前のバージョンは MIT ライセンスで公開しており、それらのバージョンには引き続き MIT が適用されます。拾音が使っているオープンソースのソフトウェアとモデルは、それぞれのライセンスに従います（アプリの About にあります）。',
        ) },
        { id: 'warranty', h2: '無保証', body: p(
          '拾音は現状のまま提供し、商品性、特定目的への適合性、権利の非侵害を含め、明示・黙示を問わずいかなる保証もしません（AGPL-3.0 第 15 条・第 16 条を参照）。',
          '権限、デバイス、システムの問題で録音できないことがあり、文字起こしや議事録に誤りが含まれることもあります。大事な会議では別の手段も用意し、拾音のデータフォルダーを定期的にバックアップしてください。',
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
        ) },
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
  },
};

/** 頁面主體：h1、一句開頭、最後更新、段落的小目錄，和每一段（h2 有錨點）。外面的頁首頁尾由 pages.mjs 的 layout 包 */
export function legalBody(lang, kind, { contact, escape }) {
  const L = legal[lang];
  const doc = L[kind];
  const mail = `<a href="mailto:${escape(contact)}">${escape(contact)}</a>`;
  const fill = (html) => html.replaceAll('{{contact}}', mail);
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
