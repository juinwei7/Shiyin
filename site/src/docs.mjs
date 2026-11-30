// 指南做成的說明文件（docs/website.md §19）：功能、參考頁的內容（中文、英文），和側欄、頁面主體的產生。
// 內容照 5.5.0 已經發布的功能寫；介面名稱照 app 的用詞（Resources/Localizable.xcstrings），app 改了這裡要跟著改。
// 頁面的版面（麵包屑、側欄、上一頁／下一頁）在 pages.mjs 的 docPage、guidePage、guidesIndexPage。
import { content } from './content.mjs';
import { GUIDES } from './guides.mjs';

// 側欄的組：功能、參考頁照 slugs 的順序；教學文章那組是 guides.mjs 原本的六篇
export const DOC_GROUPS = [
  { id: 'start', slugs: ['getting-started'] },
  { id: 'features', slugs: ['recording', 'transcription', 'notes', 'ask', 'organize', 'share-export', 'account'] },
  { id: 'reference', slugs: ['privacy', 'shortcuts', 'windows', 'troubleshooting'] },
  { id: 'articles' },
];

// 功能、參考頁有中文、英文；日文先連到英文那一頁（§19）
export const DOC_LANGS = ['zh', 'en'];

export const DOCS_UI = {
  zh: {
    groups: { start: '開始使用', features: '功能', reference: '參考', articles: '教學文章' },
    title: '指南｜拾音 Shiyin',
    description: '拾音每個功能的說明：錄音、轉錄、說話者、會議紀錄、提問、資料夾、分享和匯出、公司的伺服器、隱私、快捷鍵，以及用 Mac 做會議記錄的教學。',
    h1: '指南',
    lead: '拾音每個功能怎麼用、細節在哪裡設定，以及用 Mac 做會議記錄的教學文章。',
    menu: '指南的頁面',
    onThisPage: '這一頁',
    previous: '上一頁',
    next: '下一頁',
    updated: (d) => `最後更新：${d}`,
    anchor: '連到這一段',
    windows: 'Windows',
    english: 'English',
  },
  en: {
    groups: { start: 'Getting started', features: 'Features', reference: 'Reference', articles: 'Articles' },
    title: 'Guides | Shiyin',
    description: 'How every Shiyin feature works: recording, transcription, speakers, meeting notes, Ask, folders, sharing and export, company servers, privacy and shortcuts, plus articles on taking meeting notes on a Mac.',
    h1: 'Guides',
    lead: 'How each Shiyin feature works and where to find its settings, plus articles on taking meeting notes on a Mac.',
    menu: 'Guide pages',
    onThisPage: 'On this page',
    previous: 'Previous',
    next: 'Next',
    updated: (d) => `Last updated: ${d}`,
    anchor: 'Link to this section',
    windows: 'Windows',
    english: 'English',
  },
  ja: {
    groups: { start: 'はじめに', features: '機能', reference: 'リファレンス', articles: '記事' },
    title: 'ガイド｜拾音 Shiyin',
    description: '拾音の各機能の説明（英語）と、Mac で議事録をとる方法の記事。',
    h1: 'ガイド',
    lead: '機能ごとの説明は今のところ英語のみです。Mac で議事録や文字起こしをとる方法の記事は日本語で読めます。',
    menu: 'ガイドのページ',
    onThisPage: 'このページ',
    previous: '前へ',
    next: '次へ',
    updated: (d) => `最終更新：${d}`,
    anchor: 'このセクションへのリンク',
    windows: 'Windows',
    english: 'English',
  },
};

// Windows 不同的地方：每頁的段落裡用這個標出來
const win = (lang, html) => `<p class="win-note"><span>Windows</span>${html}</p>`;
const table = (head, rows) => `<div class="table"><table>
<thead><tr>${head.map((h) => `<th>${h}</th>`).join('')}</tr></thead>
<tbody>
${rows.map((r) => `<tr>${r.map((c) => `<td>${c}</td>`).join('')}</tr>`).join('\n')}
</tbody>
</table></div>`;
const ul = (items) => `<ul>${items.map((i) => `<li>${i}</li>`).join('')}</ul>`;
const ol = (items) => `<ol>${items.map((i) => `<li>${i}</li>`).join('')}</ol>`;

// 頁面：slug、更新日期，每種語言的 title（<title>）、description、h1、lead、sections（id、h2、body，可以加 shot：首頁用的那幾張截圖）
export const DOCS = [
  {
    slug: 'getting-started',
    updated: '2026-11-30',
    zh: {
      title: '開始使用：下載、安裝、第一次打開｜拾音指南',
      description: '拾音的系統需求、用 DMG 安裝、第一次打開被擋時怎麼辦、引導的每一步，以及怎麼選整理會議紀錄的 AI。',
      h1: '開始使用',
      lead: '下載、安裝、第一次打開要做的事，大約五分鐘。',
      sections: [
        { id: 'requirements', h2: '系統需求', body: table(['項目', '需求'], [
          ['晶片', 'Apple Silicon（M1 以上）'],
          ['系統', 'macOS 26 以上'],
          ['記憶體', '8 GB 以上。轉錄加說話者辨識時最高約 2.9 GB，4 小時的會議也一樣'],
          ['磁碟空間', '轉錄模型約 1.7 GB（第一次使用時下載）；日文、韓文會議另外 574 MB，改用 Qwen3-ASR 或開廣東話會議另外約 2.5 GB；錄音轉錄完壓縮成 m4a，每小時約 10～30 MB'],
          ['網路', '第一次下載模型、整理會議紀錄、提問時需要；錄音、轉錄、說話者辨識都不需要'],
        ]) + `<p>Windows 版的需求寫在 <a href="../windows/">Windows 版</a>那一頁。</p>` },
        { id: 'install', h2: '安裝', body: ol([
          '從官網下載 <code>Shiyin-&lt;版本&gt;.dmg</code>，打開後把「拾音」拖到旁邊的「應用程式」。',
          '拾音沒有經過 Apple 公證，第一次打開會被擋下來：先按「完成」（不要按「丟到垃圾桶」）。',
          '到「系統設定 → 隱私權與安全性」，往下捲到「安全性」，按「強制打開」，再按一次「強制打開」並輸入密碼或用 Touch ID。只要做一次。',
        ]) + '<p>DMG 裡的「安裝說明.pdf」有每一步的截圖。之後有新版時，拾音會在 app 裡問你要不要更新，同意後自動下載、驗證、重新打開。</p>' },
        { id: 'welcome', h2: '第一次打開的引導', body: `<p>第一次打開會出現四步的引導，每一步都可以略過，之後在設定裡補做。</p>` + ol([
          '<strong>歡迎</strong>：允許麥克風和通知。錄線上會議對方的聲音要「錄製系統音訊」的權限，第一次選「麥克風＋電腦聲音」錄音時 macOS 會問，按允許就好。',
          '<strong>帳號</strong>：公司有架拾音的伺服器的話，輸入公司給的網址登入；沒有就選「只用這台電腦」，所有功能都在這台 Mac 上。之後可以在「設定 → 帳號」改。',
          '<strong>整理工具</strong>：選要用哪個 AI 整理會議紀錄（見下一段）。',
          '<strong>準備好了</strong>：轉錄模型（約 1.7 GB）在背景下載，下載好之前先用 macOS 內建辨識轉錄。按「開始使用」會打開使用說明。',
        ]) + '<p>想再看一次引導：設定 → 一般 →「重新顯示首次使用引導」。</p>' },
        { id: 'summarizer', h2: '選整理工具', body: `<p>會議紀錄由你選的 AI 整理。送出去的只有文字（逐字稿、筆記、詞彙表），錄音檔不會送出。</p>` + table(['整理工具', '費用', '要準備的'], [
          ['Claude Code', '用你的 Claude 訂閱', '安裝並登入 Claude Code（只有 Claude 桌面版的話，引導會給安裝指令）'],
          ['Codex', '用你的 ChatGPT 訂閱', '安裝並登入 Codex；只裝了 ChatGPT（Codex）桌面版也可以，拾音會用它附的 codex'],
          ['Antigravity', '用你的 Google 帳號（每週有用量額度）', '安裝並登入 agy CLI'],
          ['Anthropic、OpenAI、Gemini API', '依用量計費，一小時的會議通常不到台幣 10 元', 'API key'],
          ['OpenAI 相容 API', '看服務；本機的 Ollama、LM Studio 免費', 'Groq、OpenRouter 填網址和 key；Ollama、LM Studio 不用 key，整理也在這台 Mac 上'],
          ['公司', '公司提供', '登入公司的伺服器（見<a href="../account/">帳號和公司的伺服器</a>）'],
          ['不整理', '免費', '只要逐字稿'],
        ]) + '<p>都在「設定 → 整理工具」：可以測試整理工具、填 API key、換模型（覺得太慢可以填比較快的模型，例如 sonnet），也可以關掉「轉錄完自動整理」。</p>' },
        { id: 'first-meeting', h2: '錄第一場會議', body: ol([
          '按工具列的「錄音」（⌘R）。線上會議把錄音來源選「麥克風＋電腦聲音（線上會議）」。',
          '左邊看即時逐字稿，右邊「我的筆記」記重點，重要的地方按「標記重點」（⌘B）。',
          '按「停止並轉錄」。先出現草稿，正式轉錄、分好說話者後自動換成正式版。',
          '點「說話者 1」改成人名，下次拾音就認得這個聲音。',
        ]) + '<p>每一步的細節：<a href="../recording/">錄音</a>、<a href="../transcription/">轉錄和說話者</a>、<a href="../notes/">會議紀錄</a>。</p>' },
      ],
    },
    en: {
      title: 'Getting started: download, install and first launch | Shiyin Guides',
      description: 'Shiyin’s system requirements, installing from the DMG, what to do when macOS blocks the first launch, the welcome guide, and choosing the AI that writes your notes.',
      h1: 'Getting started',
      lead: 'Download, install and set up Shiyin. It takes about five minutes.',
      sections: [
        { id: 'requirements', h2: 'Requirements', body: table(['Item', 'Requirement'], [
          ['Chip', 'Apple Silicon (M1 or later)'],
          ['System', 'macOS 26 or later'],
          ['Memory', '8 GB or more. Transcription with speaker identification peaks at about 2.9 GB, even for a 4-hour meeting'],
          ['Disk space', 'About 1.7 GB for the transcription model (downloaded the first time); 574 MB more for Japanese and Korean meetings, about 2.5 GB more for Qwen3-ASR or Cantonese meetings. Recordings are compressed to m4a after transcription, about 10–30 MB an hour'],
          ['Internet', 'Needed to download the models the first time, write notes and ask questions. Recording, transcription and speaker identification work offline'],
        ]) + `<p>Requirements for the Windows version are on the <a href="../windows/">Windows</a> page.</p>` },
        { id: 'install', h2: 'Install', body: ol([
          'Download <code>Shiyin-&lt;version&gt;.dmg</code> from the website, open it and drag Shiyin to Applications.',
          'Shiyin isn’t notarized by Apple, so macOS blocks it the first time you open it. Click Done (not Move to Trash).',
          'Open System Settings → Privacy &amp; Security, scroll down to Security and click Open Anyway, then Open Anyway again and enter your password or use Touch ID. You only do this once.',
        ]) + '<p>“Install Guide.pdf” in the DMG has screenshots of each step. When a new version comes out, Shiyin asks whether to update, then downloads it, checks it and reopens.</p>' },
        { id: 'welcome', h2: 'The welcome guide', body: `<p>The first time you open Shiyin, a four-step guide appears. You can skip any step and finish it later in Settings.</p>` + ol([
          '<strong>Welcome</strong>: allow the microphone and notifications. Recording the other side of an online meeting needs the System Audio Recording permission; macOS asks the first time you record with “Microphone + computer audio”.',
          '<strong>Account</strong>: if your company runs a Shiyin server, enter the address they gave you and sign in. Otherwise choose Use This Computer Only and everything stays on your Mac. You can change this later in Settings → Account.',
          '<strong>Summarizer</strong>: choose the AI that writes your meeting notes (see below).',
          '<strong>Ready</strong>: the transcription model (about 1.7 GB) downloads in the background; until it’s ready, Shiyin transcribes with macOS’s built-in recognition. Get Started opens the in-app guide.',
        ]) + '<p>To see the guide again: Settings → General → Show Welcome Guide Again.</p>' },
        { id: 'summarizer', h2: 'Choosing a summarizer', body: `<p>Meeting notes are written by the AI you choose. Only text is sent (the transcript, your notes and the glossary), never the recording.</p>` + table(['Summarizer', 'Cost', 'What you need'], [
          ['Claude Code', 'Your Claude subscription', 'Claude Code installed and signed in (if you only have the Claude desktop app, the guide gives you the install command)'],
          ['Codex', 'Your ChatGPT subscription', 'Codex installed and signed in; the ChatGPT (Codex) desktop app alone works too, as Shiyin uses the codex that comes with it'],
          ['Antigravity', 'Your Google account (weekly usage limits)', 'The agy CLI installed and signed in'],
          ['Anthropic, OpenAI or Gemini API', 'Pay as you go, usually about US$0.30 or less for an hour-long meeting', 'An API key'],
          ['OpenAI-compatible API', 'Depends on the service; Ollama and LM Studio on your Mac are free', 'Groq or OpenRouter: an address and key. Ollama or LM Studio: no key, and summarizing stays on your Mac'],
          ['Company', 'Provided by your company', 'Signed in to your company’s server (see <a href="../account/">Accounts and company servers</a>)'],
          ['Don’t summarize', 'Free', 'Just the transcript'],
        ]) + '<p>It’s all in Settings → Summarizer: test the summarizer, enter API keys, change the model (pick a faster one, such as sonnet, if summaries feel slow), or turn off summarizing automatically after transcription.</p>' },
        { id: 'first-meeting', h2: 'Your first meeting', body: ol([
          'Click Record in the toolbar (⌘R). For online meetings, set the source to “Microphone + computer audio (online meetings)”.',
          'Read the live transcript on the left, jot things down in My notes on the right, and click Bookmark (⌘B) at important moments.',
          'Click Stop &amp; Transcribe. Draft notes appear first, then the final version once the full transcription and speakers are done.',
          'Click “Speaker 1” and type a name. Next time, Shiyin recognizes the voice.',
        ]) + '<p>More on each step: <a href="../recording/">Recording</a>, <a href="../transcription/">Transcription and speakers</a>, <a href="../notes/">Meeting notes</a>.</p>' },
      ],
    },
  },

  {
    slug: 'recording',
    updated: '2026-11-30',
    zh: {
      title: '錄音：即時逐字稿、錄音島、翻譯和字幕｜拾音指南',
      description: '用拾音錄現場和線上會議：錄音來源、線上會議的提醒、即時逐字稿和筆記、標記重點、截圖、即時翻譯和浮動字幕、只暫停麥克風、錄音島、定時停止。',
      h1: '錄音',
      lead: '錄現場或線上會議，邊錄邊看逐字稿、做筆記；不用派機器人加入會議。',
      sections: [
        { id: 'start', h2: '開始錄音和錄音來源', shot: 'recording', body: `<p>按工具列的「錄音」（⌘R）開始。點按鈕旁的箭頭可以選錄音來源和麥克風：</p>` + ul([
          '<strong>只錄麥克風</strong>：現場會議、錄自己的聲音。',
          '<strong>麥克風＋電腦聲音（線上會議）</strong>：Zoom、Google Meet、Teams 對方的聲音也錄進來。第一次用時 macOS 會問「錄製系統音訊」的權限。',
          '<strong>只錄電腦聲音</strong>：錄網路研討會、影片。',
        ]) + '<p>錄音畫面的音量條旁寫著正在用哪一支麥克風，點一下可以換。藍牙耳機連著時，系統可能自動改用耳機的麥克風，現場會議記得換回這台 Mac 的麥克風。</p>' },
        { id: 'meeting-reminder', h2: '線上會議的提醒', body: ul([
          'Zoom、Teams、Google Meet 這類 app 開始用麥克風時，拾音提醒你要不要開始錄音；只提醒，不會自動錄。不想被某個 app 提醒，在提醒上按「不要再提醒這個 app」。',
          '會議好像結束時，倒數 60 秒後自動停止錄音，按「繼續錄」就照常錄下去。',
          '錄音中 15 分鐘沒人說話時提醒你，30 分鐘自動停止。',
        ]) + '<p>都在「設定 → 錄音」。</p>' },
        { id: 'live', h2: '即時逐字稿和我的筆記', body: ul([
          '畫面左邊是即時逐字稿，講完幾秒內就出現。開始錄音後約 10 秒會判斷是中文、英文、日文還是韓文，跟會議語言不同又有把握時自動切換，錄音畫面可以改回來。',
          '右邊「我的筆記」每換一行會自動記下當時的錄音時間；錄完在逐字稿分頁頂部的「我的筆記」還能改。整理時會優先納入這些內容。',
          '重要的地方按「標記重點」（⌘B）；人在別的 app 時按 ⌃⌥⌘B，有音效和選單列圖示的回饋。',
          '需要中斷時按「暫停」（⇧⌘P），暫停的時間不會錄進去。',
        ]) },
        { id: 'screenshots', h2: '截圖：會議中的畫面', body: `<p>按「截圖」（⇧⌘S，在其他 app 裡按 ⌃⌥⌘S）截下游標所在的螢幕，例如正在分享的簡報；也可以把圖片拖進或貼到錄音畫面。每張畫面對到錄音的時間點，夾在逐字稿裡，畫面上的字搜尋得到。</p><p>整理會議紀錄時會參考畫面上的內容（能看圖的整理工具連圖片一起看），紀錄裡註明用到哪個時間的畫面；匯出的會議紀錄、逐字稿和整場會議封包也帶著畫面。</p>` },
        { id: 'translation', h2: '即時翻譯和浮動字幕', body: ul([
          '英文、日文、韓文會議時，用即時逐字稿上方的「翻譯」選單翻成中文，可以選「翻譯在上」「原文在上」或「只看翻譯」，還沒說完的那一句也會先翻。',
          '用 macOS 內建的翻譯，在這台 Mac 上翻，不送出去、不存起來。第一次錄外語會議時拾音會問你要不要翻；錄音按鈕旁箭頭的選單、「設定 → 轉錄」的「翻譯」也可以開關。',
          '按錄音畫面的「字幕」（⌃⌥⌘T）打開浮動的字幕視窗，顯示最新幾句（或翻譯）。全螢幕開 Zoom、Meet 時也看得到，可以拖、拉大小，滑過時可以調字的大小；分享畫面時別人看不到。',
          '會後在會議頁也能把外語逐字稿翻成中文，匯出逐字稿時可以附上翻譯（字幕檔是雙語字幕）。',
        ]) + win('zh', 'Windows 版沒有即時翻譯和字幕視窗。') },
        { id: 'mic-pause', h2: '只暫停麥克風', body: `<p>錄「麥克風＋電腦聲音」時，用喇叭開會、或在會議軟體按了靜音，按麥克風圖示、⇧⌘M 或在其他 app 裡按 ⌃⌥⌘M，只暫停拾音的麥克風，電腦聲音照錄。暫停中選單列是斜線的麥克風，逐字稿會標出暫停的時段。</p><p>用喇叭開會時，麥克風會錄到喇叭放出的對方聲音；「設定 → 轉錄」的「轉錄前消除喇叭的回音」會在正式轉錄前先扣掉這段回音。</p>` + win('zh', '快捷鍵是 Ctrl+Alt+Shift+M。') },
        { id: 'island', h2: '錄音島', body: `<p>錄音中螢幕上方正中間會出現錄音島（有瀏海的 Mac 接在瀏海兩側），顯示錄了多久、音量和收音提醒。滑鼠移上去可以暫停、標記重點、截圖、停止並轉錄，也看得到最新一句逐字稿，不用切回拾音。全螢幕開會、換桌面都看得到，分享畫面時對方看不到。</p><p>不想要的話到「設定 → 錄音」關掉「在螢幕上方顯示錄音島」。「設定 → 一般」的「分享畫面時藏起拾音的視窗」打開後，分享整個螢幕、截圖、螢幕錄影都拍不到拾音的視窗。</p>` },
        { id: 'warnings', h2: '收音提醒和不中斷', body: ul([
          '麥克風沒收到聲音、聲音太小、背景太吵、錄不到電腦聲音時，錄音畫面會提醒你並說明怎麼修；人在別的 app 時也會送通知、選單列圖示變成警示。',
          '關掉主視窗錄音照常進行，選單列的拾音圖示可以暫停、停止；在其他 app 裡按 ⌃⌥⌘R 也能開始或停止錄音。',
          '錄音中接上或拔掉耳機、換了輸出裝置，會自動接上繼續錄。',
          '磁碟空間不夠時提醒；寫不進磁碟時自動停止，已經錄到的部分照常轉錄。app 當掉或電腦突然關機，下次打開會自動復原錄音。',
        ]) + win('zh', '關掉視窗後拾音留在系統匣（工作列右邊的「^」裡）。電腦聲音錄的是 Windows 預設的輸出裝置。') },
        { id: 'timer', h2: '定時停止', body: `<p>錄一場不會一直守著的分享、講座時，按錄音畫面計時旁邊的「定時停止」，選 30 分鐘～3 小時後或「指定時間…」（例如 16:00）。時間到之前倒數 30 秒，按「繼續錄」就照常錄；沒按就停止並轉錄，暫停的時間也照算。選單列的拾音圖示、「檔案」選單也可以設定或取消。</p>` },
        { id: 'speakers-hint', h2: '人多的會議', body: `<p>人多、吵雜時，錄音中可以在會議標題下方右邊的選單選「大約幾個人」，說話者會分得比較準。錄完才發現分得不對，也可以重新辨識，見<a href="../transcription/#speakers-fix">分錯說話者時</a>。</p>` },
      ],
    },
    en: {
      title: 'Recording: live transcript, recording island, translation and captions | Shiyin Guides',
      description: 'Recording in-person and online meetings with Shiyin: audio sources, meeting reminders, the live transcript and notes, bookmarks, screenshots, live translation and floating captions, pausing the microphone, the recording island and the stop timer.',
      h1: 'Recording',
      lead: 'Record in-person or online meetings and follow the transcript as you go, with no bot joining the call.',
      sections: [
        { id: 'start', h2: 'Start recording and choose a source', shot: 'recording', body: `<p>Click Record in the toolbar (⌘R). The arrow next to the button picks the audio source and microphone:</p>` + ul([
          '<strong>Microphone only</strong>: in-person meetings, or your own voice.',
          '<strong>Microphone + computer audio (online meetings)</strong>: the other side of Zoom, Google Meet or Teams is recorded too. macOS asks for the System Audio Recording permission the first time.',
          '<strong>Computer audio only</strong>: webinars and videos.',
        ]) + '<p>The recording screen shows which microphone is in use next to the level meter; click it to switch. When Bluetooth headphones are connected, macOS may switch to their microphone, so switch back to your Mac’s microphone for in-person meetings.</p>' },
        { id: 'meeting-reminder', h2: 'Meeting reminders', body: ul([
          'When an app like Zoom, Teams or Google Meet starts using the microphone, Shiyin asks whether to record. It only asks; it never records on its own. To stop reminders from one app, click “Don’t Ask for This App” on the reminder.',
          'When the meeting seems to have ended, Shiyin counts down 60 seconds and stops; click Keep Recording to carry on.',
          'After 15 minutes without anyone speaking, Shiyin reminds you; after 30 minutes it stops.',
        ]) + '<p>These are in Settings → Recording.</p>' },
        { id: 'live', h2: 'Live transcript and My notes', body: ul([
          'The live transcript on the left appears a few seconds after people speak. About 10 seconds in, Shiyin works out whether the meeting is in English, Chinese, Japanese or Korean; if it differs from the meeting language and Shiyin is confident, it switches, and you can switch back on the recording screen.',
          'Each new line in My notes on the right is stamped with the recording time. You can still edit them after the meeting at the top of the Transcript tab. Your notes are given priority when the meeting notes are written.',
          'Click Bookmark (⌘B) at important moments, or press ⌃⌥⌘B from any other app; a sound and the menu bar icon confirm it.',
          'Click Pause (⇧⌘P) for a break; paused time isn’t recorded.',
        ]) },
        { id: 'screenshots', h2: 'Screenshots of the meeting', body: `<p>Click Screenshot (⇧⌘S, or ⌃⌥⌘S from other apps) to capture the screen under the pointer, such as shared slides; you can also drop or paste images into the recording screen. Each image is pinned to its moment in the transcript, and the text in it is searchable.</p><p>The notes take what’s on screen into account (summarizers that can read images get the images too) and say which moment they used. Exported notes, transcripts and whole-meeting bundles include the images.</p>` },
        { id: 'translation', h2: 'Live translation and floating captions', body: ul([
          'In English, Japanese or Korean meetings, use the Translate menu above the live transcript to translate into Chinese: Translation first, Original first or Translation only. Even the sentence still being spoken is translated.',
          'Translation uses macOS’s built-in translation on your Mac; nothing is sent or saved. Shiyin asks the first time you record a meeting in another language; you can also turn it on or off from the menu next to the Record button or in Settings → Transcription.',
          'Click Captions (⌃⌥⌘T) on the recording screen for a floating window with the latest lines (or their translation). It stays visible over a full-screen Zoom or Meet; drag it, resize it, and hover to change the text size. People can’t see it when you share your screen.',
          'After the meeting you can translate the transcript on the meeting page and include the translation when you export it (subtitle files become bilingual).',
        ]) + win('en', 'The Windows version doesn’t have live translation or the captions window.') },
        { id: 'mic-pause', h2: 'Pause just the microphone', body: `<p>When you record “Microphone + computer audio” on speakers, or mute yourself in the meeting app, click the microphone icon, press ⇧⌘M, or press ⌃⌥⌘M from any app to pause only Shiyin’s microphone. Computer audio keeps recording. While it’s paused the menu bar shows a crossed-out microphone, and the transcript marks the paused stretch.</p><p>On speakers, the microphone also picks up the other side coming out of them. “Remove speaker echo before transcribing” in Settings → Transcription subtracts that echo before the final transcription.</p>` + win('en', 'The shortcut is Ctrl+Alt+Shift+M.') },
        { id: 'island', h2: 'The recording island', body: `<p>While you record, the recording island sits at the top center of the screen (on either side of the notch on Macs that have one), showing the recording time, the level and any audio warnings. Hover over it to pause, bookmark, take a screenshot or stop and transcribe, and to see the latest line of the transcript, without switching back to Shiyin. It’s visible over full-screen meetings and on every desktop, and people can’t see it when you share your screen.</p><p>To hide it, turn off “Show the recording island at the top of the screen” in Settings → Recording. With “Hide Shiyin’s windows when sharing the screen” in Settings → General, Shiyin’s windows don’t show up in screen sharing, screenshots or screen recordings.</p>` },
        { id: 'warnings', h2: 'Audio warnings and keeping the recording going', body: ul([
          'If the microphone isn’t picking up sound, the sound is too quiet, the room is too noisy or computer audio can’t be recorded, the recording screen tells you how to fix it. If you’re in another app, you get a notification and the menu bar icon turns into a warning.',
          'Closing the main window doesn’t stop the recording; pause or stop from Shiyin’s menu bar icon. ⌃⌥⌘R starts or stops recording from any app.',
          'Plugging in or unplugging headphones, or changing the output device, doesn’t interrupt the recording.',
          'Shiyin warns you when disk space runs low. If it can’t write to disk, it stops and transcribes what it has. If the app crashes or the Mac shuts down suddenly, the recording is recovered the next time you open Shiyin.',
        ]) + win('en', 'Closing the window leaves Shiyin in the system tray (under “^” on the taskbar). Computer audio is recorded from Windows’s default output device.') },
        { id: 'timer', h2: 'Stop timer', body: `<p>For a talk or webinar you won’t sit through, click Stop Timer next to the recording time and choose 30 minutes to 3 hours, or a time of day (say 16:00). Thirty seconds before it stops, Shiyin counts down; click Keep Recording to carry on, or let it stop and transcribe. Paused time counts too. You can also set or cancel it from the menu bar icon and the File menu.</p>` },
        { id: 'speakers-hint', h2: 'Meetings with many people', body: `<p>In a crowded or noisy room, choose “Roughly how many people” from the menu on the right below the meeting title while you record, and speakers are told apart better. If the speakers still come out wrong, see <a href="../transcription/#speakers-fix">Fixing speakers</a>.</p>` },
      ],
    },
  },

  {
    slug: 'transcription',
    updated: '2026-11-30',
    zh: {
      title: '轉錄和說話者：轉錄引擎、會議語言、聲紋、詞彙表｜拾音指南',
      description: '拾音停止錄音後在 Mac 上正式轉錄：Breeze ASR 25、Whisper、Qwen3-ASR 和 macOS 內建辨識怎麼選，會議語言，說話者和聲紋，詞彙表，校正和編輯逐字稿，匯入錄音檔。',
      h1: '轉錄和說話者',
      lead: '停止錄音後，拾音在這台電腦上重新轉錄一次、分出說話者，比即時逐字稿準。',
      sections: [
        { id: 'final', h2: '正式轉錄', shot: 'transcript', body: ul([
          '按「停止並轉錄」後開始。等待的時候先用即時逐字稿整理一份草稿，正式版好了自動換掉。',
          '長錄音分段轉錄，4 小時的會議也不會吃掉太多記憶體。',
          '好幾場排隊時一場一場轉；在排隊的會議上按右鍵（或「⋯」、會議頁）選「先轉錄這場」排到下一個，可以一次選好幾場，正在轉的那場不會中斷。',
          '轉錄模型還沒下載好時，先用 macOS 內建辨識轉錄，下載好之後可以一鍵重新轉錄。',
        ]) },
        { id: 'engines', h2: '轉錄引擎', body: `<p>在「設定 → 轉錄」的「正式轉錄」選。日文、韓文、廣東話會議會自動用適合的引擎。</p>` + table(['引擎', '用在', '特色'], [
          ['Breeze ASR 25（預設）', '中文、英文', '聯發科的台灣模型，針對台灣中文夾英文；會參考詞彙表。約 1.7 GB'],
          ['Qwen3-ASR 1.7B', '中文、英文（可選）；廣東話一律用它', '多人會議的漏字和同音字比較少，會參考詞彙表，輸出轉成台灣繁體；廣東話照粵語口語寫。約 2.5 GB'],
          ['Whisper large-v3-turbo', '日文、韓文', '第一次轉錄日文、韓文會議時下載，約 574 MB'],
          ['macOS 內建', '中文、英文（可選）', '不用下載模型、速度快很多，但不參考詞彙表，英文專有名詞比較容易錯'],
        ]) + win('zh', '沒有 macOS 內建辨識，改用「快速辨識」（SenseVoice）。有 NVIDIA、AMD 顯示卡時自動用顯示卡轉錄，見 <a href="../windows/#gpu">Windows 版</a>。') },
        { id: 'language', h2: '會議語言', body: ul([
          '每場會議可以是中文、英文、日文、廣東話或韓文（實驗性），轉錄、會議紀錄、匯出的標題都跟著這個語言。',
          '在會議標題下方右邊的選單（寫著「一般會議・中文」這類）換；預設語言在「設定 → 轉錄」。',
          '開始錄音後約 10 秒會自動判斷中文、英文、日文、韓文。廣東話會判成中文，兩者不會自動切換，廣東話會議要自己選。',
          '廣東話的逐字稿照粵語口語寫（係、唔、咗），會議紀錄寫成繁體中文的書面語。',
        ]) },
        { id: 'speakers', h2: '說話者和聲紋', body: ul([
          '逐字稿每一段標上說話者，每個人一個顏色。點「說話者 1」改成人名，整場和會議紀錄都跟著改。',
          '取名時「用這段聲音認得他」預設是勾的：拾音記住這個人的聲音，之後的會議自動帶入名字（標「自動」，認錯了點一下就能改）。這位說話者其實混了別人、或收音很差時取消勾選，名字照改、但不記這段聲音。',
          '到「設定 → 說話者 → 我的聲音」錄一段自己的聲音（照著畫面唸約 20 秒），第一場會議就認得你。錄音只用來算聲音特徵，算完就刪掉。',
          'AI 會從對話內容猜說話者的名字（例如「謝謝小陳的報告」），列成建議，你按「套用」才改。',
          '聲紋（一組數字，不是錄音）只存在這台電腦，「設定 → 說話者」可以查看、刪除、關閉。人物頁的「會議」裡，拿來認他的那幾場後面有聲音圖示，可以選「不要用這場的聲音認他」。',
          '「設定 → 轉錄」的「說話者辨識的模型」可以選 Nemotron-3（實驗性，英文會議分得比較準，最多分 8 人）。',
        ]) + win('zh', '聲紋跟 Mac 版不通用；沒有 Nemotron-3。') },
        { id: 'speakers-fix', h2: '分錯說話者時', body: ul([
          '同一個人被分成兩位：點說話者的名字選「合併到…」。',
          '某幾句分錯人：在逐字稿按右鍵選「這句是誰說的」或「這段連續的話是誰說的」。',
          '分出來的人太少（人多、吵雜、手機放在桌上遠距收音）：「更多 → 重新處理 → 重新辨識說話者…」，告訴拾音大約幾個人。只重新分辨誰在說話，逐字稿的文字不變，改過的名字會保留。拾音覺得可能把不同的人當成同一位時，逐字稿上方會提醒你。',
          '改錯了：點說話者的名字或按右鍵選「復原」，或「更多 → 復原說話者的調整」。',
        ]) },
        { id: 'glossary', h2: '詞彙表', body: `<p>人名、產品名、系統名的正確寫法加進詞彙表，轉錄和整理都會參考，對專有名詞的正確率影響很大。詞彙表在主視窗側欄的「詞彙」：</p>` + ul([
          '上面的框打字就能找；沒有的詞按 Return 加入，可以一次貼上好幾個（已經有的會跳過）。',
          '點一下選、⌘ 或 ⇧ 點選好幾個，一起加到群組或刪除；雙擊直接改。',
          '詞可以分群組（一個詞可以在好幾組），清單可以只看某一組、照最近加入或字母排序。',
          '右上角的「⋯」可以匯出成一行一個詞的文字檔、從 .txt 或 .csv 匯入（一律合併，原本的詞不會被刪）。',
          '轉錄的提示有長度上限，詞多的時候先放跟這場會議有關的詞：這場、同一個資料夾、最近幾場出現過的；碰到某個群組的詞，同組的其他詞也一起往前。',
          '拾音會從參加者、說話者名字、校正過的字、會議標題建議要加的詞。登入公司的伺服器時，公司的詞彙表也會一起用。',
        ]) },
        { id: 'edit', h2: '校正和編輯逐字稿', body: ul([
          '轉錄完，整理工具依詞彙表和上下文找出可能聽錯的字（同音字、專有名詞），標在逐字稿裡，你按「接受」才改，可以還原。',
          '「用詞修正…」把某個寫錯的詞在逐字稿和會議紀錄裡一起改掉。',
          '逐字稿的一句可以刪掉；切換成「精簡」，用整理工具去掉嗯、呃、重複和說到一半改口的地方。',
          '琥珀色的段落辨識信心比較低，值得回頭聽。⌘F 搜尋逐字稿，⌘G、⇧⌘G 跳到下一個、上一個。',
        ]) },
        { id: 'edit-meeting', h2: '編輯會議：裁剪、分割、合併', body: `<p>「更多 → 編輯會議…」可以裁掉開頭、結尾的閒聊，刪掉中間離題的一段，把忘了停的錄音從某一句分成兩場（逐字稿上按右鍵選「從這裡分成兩場…」也可以），或把分開錄的兩場合併。錄音、逐字稿、標記重點一起改，30 天內可以從「更多」還原成編輯前的樣子。</p>` },
        { id: 'import', h2: '匯入錄音檔', body: ul([
          '音訊和影片（m4a、mp3、wav、aac、flac、caf、aiff、mp4、mov）匯入後就會轉錄；也可以匯入逐字稿（srt、vtt、txt）、Markdown 筆記和整場會議封包（.shiyin）。',
          '拖進視窗、按「匯入」（⌘O）、拖到 Dock 上的拾音圖示，或在 Finder 用「打開方式」。錄音檔拖到側欄的資料夾上，就匯入到那個資料夾。',
          '匯入時可以先選「大約幾個人」。一次匯入好幾場時一場一場轉錄。',
        ]) },
      ],
    },
    en: {
      title: 'Transcription and speakers: engines, meeting languages, voiceprints and the glossary | Shiyin Guides',
      description: 'How Shiyin transcribes on your Mac after you stop: choosing between Breeze ASR 25, Whisper, Qwen3-ASR and macOS’s built-in recognition, meeting languages, speakers and voiceprints, the glossary, fixing and editing transcripts, and importing recordings.',
      h1: 'Transcription and speakers',
      lead: 'After you stop, Shiyin transcribes the recording again on your computer and tells the speakers apart. It’s more accurate than the live transcript.',
      sections: [
        { id: 'final', h2: 'The final transcription', shot: 'transcript', body: ul([
          'It starts when you click Stop &amp; Transcribe. Meanwhile, draft notes are written from the live transcript and replaced when the final version is ready.',
          'Long recordings are transcribed in segments, so even a 4-hour meeting doesn’t use much memory.',
          'Queued meetings are transcribed one at a time. Right-click a queued meeting (or use “⋯” or the meeting page) and choose Transcribe Next to move it up; you can pick several, and the one in progress isn’t interrupted.',
          'If the transcription model hasn’t finished downloading, macOS’s built-in recognition is used first, and you can transcribe again with one click once the model is ready.',
        ]) },
        { id: 'engines', h2: 'Transcription engines', body: `<p>Choose in Settings → Transcription → Transcription. Japanese, Korean and Cantonese meetings use the right engine automatically.</p>` + table(['Engine', 'Used for', 'Notes'], [
          ['Breeze ASR 25 (default)', 'Chinese, English', 'A Taiwanese model from MediaTek Research, tuned for Mandarin mixed with English; uses the glossary. About 1.7 GB'],
          ['Qwen3-ASR 1.7B', 'Chinese, English (optional); always for Cantonese', 'Fewer missed and misheard words in meetings with many people; uses the glossary and outputs Taiwanese Traditional Chinese. Cantonese keeps the spoken words. About 2.5 GB'],
          ['Whisper large-v3-turbo', 'Japanese, Korean', 'Downloaded the first time you transcribe a Japanese or Korean meeting, about 574 MB'],
          ['macOS built-in', 'Chinese, English (optional)', 'No download and much faster, but it ignores the glossary and gets English names wrong more often'],
        ]) + win('en', 'Instead of macOS’s built-in recognition there is Quick recognition (SenseVoice). With an NVIDIA or AMD graphics card, transcription runs on the GPU automatically; see <a href="../windows/#gpu">Windows</a>.') },
        { id: 'language', h2: 'Meeting language', body: ul([
          'Each meeting can be in Chinese, English, Japanese, Cantonese or Korean (experimental). The transcript, the notes and export headings follow it.',
          'Change it in the menu on the right below the meeting title (it reads something like “General meeting · English”); set the default in Settings → Transcription.',
          'About 10 seconds into a recording, Shiyin detects Chinese, English, Japanese or Korean. Cantonese is detected as Chinese and never switched automatically, so choose it yourself.',
          'Cantonese transcripts keep the spoken words (係, 唔, 咗); the notes are written in standard written Chinese.',
        ]) },
        { id: 'speakers', h2: 'Speakers and voiceprints', body: ul([
          'Each line of the transcript is labeled with a speaker in their own color. Click “Speaker 1” and type a name; the whole meeting and the notes follow.',
          '“Use this voice to recognize them” is checked by default when you name someone: Shiyin remembers the voice and fills in the name in later meetings (marked Auto; click to correct it). Uncheck it if that speaker is really a mix of people or the audio is poor; the name still changes, but the voice isn’t learned.',
          'Record a sample of your own voice in Settings → Speakers → My voice (read the text on screen for about 20 seconds) and you’re recognized from your first meeting. The sample is only used to compute your voice features, then deleted.',
          'The summarizer suggests names from the conversation (“thanks for the update, Jamie”); nothing changes until you click Apply.',
          'Voiceprints (a set of numbers, not recordings) stay on your computer; view, delete or turn them off in Settings → Speakers. On a person’s page, the meetings used to recognize them have a voice icon, and you can choose Don’t Use This Meeting’s Voice.',
          '“Speaker recognition model” in Settings → Transcription offers Nemotron-3 (experimental; better for English meetings, up to 8 people).',
        ]) + win('en', 'Voiceprints aren’t shared with the Mac version, and Nemotron-3 isn’t available.') },
        { id: 'speakers-fix', h2: 'Fixing speakers', body: ul([
          'One person split into two speakers: click a speaker’s name and choose Merge Into….',
          'A few lines assigned to the wrong person: right-click in the transcript and choose Who Said This Line? (or the option for a run of consecutive lines).',
          'Too few speakers (a crowded or noisy room, or a phone on the table): More → Reprocess → Identify Speakers Again…, and tell Shiyin roughly how many people there were. Only who-said-what is redone; the text and the names you set stay. Shiyin also warns you above the transcript when it may have merged different people.',
          'Changed your mind: click the speaker’s name or right-click and choose Undo, or use More → Undo Speaker Changes.',
        ]) },
        { id: 'glossary', h2: 'Glossary', body: `<p>Add the correct spelling of people, products and systems to the glossary. Transcription and notes both use it, and it makes a big difference for names and jargon. It’s Glossary in the main window’s sidebar:</p>` + ul([
          'Type in the box at the top to find a term; press Return to add a new one. Paste several at once and the ones you already have are skipped.',
          'Click to select, ⌘-click or ⇧-click to select several and add them to a group or delete them; double-click to edit.',
          'Terms can be grouped (a term can be in several groups); show one group, and sort by recently added or alphabetically.',
          '“⋯” at the top right exports a text file with one term per line, or imports .txt and .csv files (always merged; nothing is deleted).',
          'Transcription prompts have a length limit, so with a long glossary the terms related to the meeting go first: ones already heard in this meeting, the same folder or recent meetings. When a meeting hits a term in a group, the rest of the group moves up too.',
          'Shiyin suggests terms from attendees, speaker names, corrected words and meeting titles. When you’re signed in to your company’s server, the company glossary is used too.',
        ]) },
        { id: 'edit', h2: 'Correcting and editing the transcript', body: ul([
          'After transcription, the summarizer looks for words that were probably misheard (sound-alikes, names) using the glossary and context, and marks them; nothing changes until you click Accept, and you can revert.',
          'Fix Wording… replaces a wrong word everywhere in the transcript and the notes.',
          'Delete a line from the transcript, or switch to Clean to have your summarizer remove ums, repeats and false starts.',
          'Amber lines were recognized with low confidence and are worth a listen. ⌘F searches the transcript; ⌘G and ⇧⌘G jump to the next and previous match.',
        ]) },
        { id: 'edit-meeting', h2: 'Edit Meeting: trim, split and merge', body: `<p>More → Edit Meeting… trims small talk at the start or end, cuts an off-topic section from the middle, splits a recording you forgot to stop into two meetings (or right-click a line in the transcript and choose Split Meeting Here…), and merges two meetings into one. The recording, transcript and bookmarks change together, and you can restore the original from More within 30 days.</p>` },
        { id: 'import', h2: 'Importing recordings', body: ul([
          'Audio and video files (m4a, mp3, wav, aac, flac, caf, aiff, mp4, mov) are transcribed when you import them. You can also import transcripts (srt, vtt, txt), Markdown notes and whole-meeting bundles (.shiyin).',
          'Drag files into the window, click Import (⌘O), drop them on Shiyin in the Dock, or use Open With in Finder. Drop a recording on a folder in the sidebar to import it into that folder.',
          'You can choose “Roughly how many people” when importing. Several files are transcribed one at a time.',
        ]) },
      ],
    },
  },

  {
    slug: 'notes',
    updated: '2026-11-30',
    zh: {
      title: '會議紀錄：草稿、待確認、範本、心智圖、參考文件｜拾音指南',
      description: '拾音怎麼整理會議紀錄：草稿和正式版、摘要決議待辦、時間點、待確認的題目、範本、心智圖和人物、編輯和版本、參考文件、加到提醒事項。',
      h1: '會議紀錄',
      lead: '轉錄完自動整理成摘要、決議、待辦和未決問題，每一條都能點回錄音聽原話。',
      sections: [
        { id: 'draft', h2: '草稿和正式版', body: `<p>停止錄音後，拾音先用即時逐字稿整理一份草稿（標「草稿」），讓你馬上看得到摘要、決議和待辦；正式轉錄、分好說話者後自動換成正式版。</p>` },
        { id: 'contents', h2: '紀錄裡有什麼', shot: 'summary', body: ul([
          '「紀錄」分頁由上而下是摘要、決議、待辦（負責人、期限）、未決問題和依議題分段的討論。',
          '每一條後面都有時間點，點一下就從錄音那裡開始播放，覺得不對可以馬上聽原話。',
          '播放條上方每個議題一段色塊，看得出每個議題從哪裡講到哪裡；滑過出現議題的卡片，點了從那裡開始聽。',
          '上方切換「人物」，看每個人說了多久、提了什麼、負責哪些待辦。',
        ]) },
        { id: 'mindmap', h2: '心智圖', shot: 'mindmap', body: `<p>「紀錄」分頁上方切換「條列｜心智圖」：會議標題在中間，議題、決議、待辦、未決問題往兩邊展開，點時間點就從那裡播放。可以放大縮小、匯出成 PNG、PDF、SVG，或直接複製成圖片。心智圖直接從紀錄畫出來，不會再呼叫整理工具。</p>` },
        { id: 'confirm', h2: '待確認', body: ul([
          '整理時沒把握的人名、專有名詞、負責人和期限會列成待確認的題目，不會亂猜。',
          '紀錄裡有疑問的那一條旁邊有「？」，點了就能當場回答；紀錄上方右邊的「待確認 N」點開可以一次看完。',
          '能用是或否回答的直接按「是」「不是」（按「是」不用等整理工具）；其他的在「你的回答」欄位寫，按「送出」，會議紀錄就依你的答案修正。看不懂或不重要的按「略過」，或「全部略過」。',
          '想讓整理工具再找一次：「更多 → 重新處理」裡的「再找不確定的地方」，問過的不會重複問。',
        ]) },
        { id: 'templates', h2: '範本', body: `<p>內建一般會議、一對一、訪談、課堂／演講、腦力激盪五種。在會議標題下方右邊的選單換範本，再從「更多 → 重新處理」選「重新整理會議紀錄」。「設定 → 範本」可以複製一份內建的來改，或自己新增段落和指示；預設範本也在這裡選。</p>` },
        { id: 'versions', h2: '編輯和版本', body: ul([
          '紀錄的每一條雙擊就能改，按右鍵可以刪掉那一條；也可以按鉛筆圖示直接編輯整份。',
          '每次修改都留版本。改錯了按鉛筆旁的「復原上一版」；旁邊可以看以前的每一版（用的範本、時間），按「改用這一版」換回來。換範本重新整理之前的紀錄也都留著。',
        ]) },
        { id: 'documents', h2: '參考文件', body: ul([
          '會議中一起討論的文件（簡報、規格書、報價單、白板照片）可以加進會議：會議標題下迴紋針圖示的選單選「加入文件…」，或把 PDF、Word、PowerPoint、圖片拖進視窗。',
          '整理、提問時，文件讀出來的文字會一起送給整理工具，幫忙寫對數字和名稱。紀錄還是以會議中講的為準，用到文件的地方註明出處，會議說的跟文件不一樣時列成待確認。',
          '掃描的 PDF 和照片用 macOS 的文字辨識讀出文字。一場會議的文件合計最多 4 萬字。Keynote、Pages 請先匯出成 PDF；純文字、Markdown 要從「加入文件…」選（拖進來的 txt 會當成逐字稿、md 會當成筆記）。',
          '已經整理好的會議加了文件，按「重新整理會議紀錄」。',
        ]) + win('zh', '掃描的 PDF 和照片用 Windows 的文字辨識，要有會議語言的辨識（設定 → 時間與語言 → 語言與地區）。') },
        { id: 'reminders', h2: '待辦加到提醒事項', body: `<p>在紀錄的「待辦」右邊按「加到提醒事項」，會加進 macOS「提醒事項」的「拾音」列表；期限是日期的會設成到期日，點提醒裡的連結就回到這場會議的那個時間點。加過的不會重複加，在提醒事項裡完成的，紀錄裡那一條會打勾。</p>` + win('zh', 'Windows 版沒有這個功能。') },
        { id: 'summarizer', h2: '整理工具和送出去的內容', body: `<p>整理工具在「設定 → 整理工具」選（各種選項見<a href="../getting-started/#summarizer">開始使用</a>）。整理時送出去的是逐字稿文字、你的筆記、參考文件讀出來的文字、詞彙表和會議的基本資料，錄音檔不會送出。選「不整理」就只有逐字稿、完全離線。細節見<a href="../privacy/">隱私和資料</a>。</p>` },
      ],
    },
    en: {
      title: 'Meeting notes: drafts, To confirm, templates, mind maps and documents | Shiyin Guides',
      description: 'How Shiyin writes meeting notes: draft and final versions, summary, decisions and action items with timestamps, To confirm questions, templates, mind maps and People, editing and versions, reference documents, and Apple Reminders.',
      h1: 'Meeting notes',
      lead: 'After transcription, Shiyin writes a summary, decisions, action items and open questions, and every item links back to the moment it came from.',
      sections: [
        { id: 'draft', h2: 'Draft and final notes', body: `<p>As soon as you stop, Shiyin writes draft notes from the live transcript (marked Draft), so the summary, decisions and action items are there right away. They’re replaced automatically once the final transcription and speakers are done.</p>` },
        { id: 'contents', h2: 'What’s in the notes', shot: 'summary', body: ul([
          'From top to bottom, the Notes tab has a summary, decisions, action items (owner, due date), open questions and the discussion by topic.',
          'Every item has a timestamp. Click it to play the recording from that point, so you can check what was actually said.',
          'Above the playback bar, each topic is a colored band showing where it starts and ends; hover for a card about the topic, click to listen from there.',
          'Switch to People to see how long each person spoke, what they raised and which action items they own.',
        ]) },
        { id: 'mindmap', h2: 'Mind map', shot: 'mindmap', body: `<p>Switch the Notes tab from List to Mind map: the meeting title sits in the middle with topics, decisions, action items and open questions branching out, and the timestamps still play the recording. Zoom in and out, export it as PNG, PDF or SVG, or copy it as an image. The mind map is drawn from the notes without calling the summarizer again.</p>` },
        { id: 'confirm', h2: 'To confirm', body: ul([
          'Names, terms, owners and due dates the summarizer isn’t sure about become To confirm questions instead of guesses.',
          'Items with a question have a “?” next to them; click it to answer on the spot, or open “To confirm N” at the top right of the notes to go through them all.',
          'Yes-or-no questions have Yes and No buttons (Yes doesn’t wait for the summarizer). For the rest, type in Your answer and click Submit, and the notes are revised. Skip questions you can’t answer, or Skip all.',
          'To have the summarizer look again: More → Reprocess → Find More to Confirm. It won’t ask the same thing twice.',
        ]) },
        { id: 'templates', h2: 'Templates', body: `<p>There are five built-in templates: General meeting, One-on-one, Interview, Lecture / talk and Brainstorm. Switch templates from the menu on the right below the meeting title, then choose Summarize Again from More → Reprocess. In Settings → Templates you can duplicate a built-in template and change it, or add your own sections and instructions, and choose the default template.</p>` },
        { id: 'versions', h2: 'Editing and versions', body: ul([
          'Double-click any item to edit it, or right-click to delete it. The pencil icon edits the whole thing.',
          'Every change is kept as a version. Click Restore previous version next to the pencil to undo, or browse every earlier version (with its template and time) and click Use This Version. Notes from before a template switch are kept too.',
        ]) },
        { id: 'documents', h2: 'Reference documents', body: ul([
          'Add the documents you discussed (slides, specs, quotes, whiteboard photos) to the meeting: choose Add Documents… from the paperclip menu below the meeting title, or drag PDF, Word, PowerPoint or image files into the window.',
          'Their text goes to the summarizer along with the transcript, so numbers and names come out right. The notes still follow what was said in the meeting, cite the document where they use it, and list conflicts between the two under To confirm.',
          'Scanned PDFs and photos are read with macOS’s text recognition. Documents can add up to 40,000 characters per meeting. Export Keynote and Pages files to PDF first. Add plain text and Markdown through Add Documents… (dragged in, a txt becomes a transcript and an md becomes notes).',
          'Added a document after the notes were written? Click Summarize Again.',
        ]) + win('en', 'Scanned PDFs and photos are read with Windows text recognition, which needs the meeting language installed (Settings → Time &amp; language → Language &amp; region).') },
        { id: 'reminders', h2: 'Action items in Reminders', body: `<p>Click Add to Reminders next to Action items to add them to a “Shiyin” list in Apple Reminders. Due dates carry over, and each reminder links back to its moment in the meeting. Items aren’t added twice, and completing one in Reminders checks it off in the notes.</p>` + win('en', 'Not available on Windows.') },
        { id: 'summarizer', h2: 'Summarizers and what’s sent', body: `<p>Choose a summarizer in Settings → Summarizer (the options are listed in <a href="../getting-started/#summarizer">Getting started</a>). The summarizer receives the transcript text, your notes, text from reference documents, the glossary and basic meeting details, never the recording. Choose Don’t summarize and you get just the transcript, fully offline. See <a href="../privacy/">Privacy and data</a>.</p>` },
      ],
    },
  },

  {
    slug: 'ask',
    updated: '2026-11-30',
    zh: {
      title: '提問：問一場會議或所有會議｜拾音指南',
      description: '在拾音裡用一句話問會議：問一場會議、問所有會議或某個資料夾，回答分成結論、重點和來源，點來源就從錄音那裡播放；也可以在 Claude Code、Codex 裡問。',
      h1: '提問',
      lead: '想找某件事，直接問會議。回答先給結論，每一點都附出處，點了就聽得到原話。',
      sections: [
        { id: 'one', h2: '問一場會議', body: `<p>在會議的「提問」分頁（⌘3）輸入問題，例如「預算最後決定多少？」「誰負責寄信的部分？」。回答只根據這場會議的會議紀錄、逐字稿和參考文件：先給結論，再條列重點，每一點後面的編號點了就從錄音那裡播放，逐字稿會標出正在播的那一段。</p>` },
        { id: 'all', h2: '問所有會議', body: ul([
          '工具列的「提問」可以一次問所有會議、目前的資料夾或最近 30 天。',
          '回答分成結論、重點、來源三段，來源寫是哪一場會議、哪個時間，點了就打開那場會議跳過去。',
          '問「上週決定了什麼」「昨天的會議」會照今天的日期找。',
          '問所有會議時，只把找到的相關片段送給整理工具，不會整批送出。',
        ]) },
        { id: 'tips', h2: '問得好的小技巧', body: ul([
          '問具體的事：「上線日期最後定哪天？」比「這場會議在幹嘛？」好。',
          '想要整理好的東西也可以直接要：「把這週所有會議的待辦依負責人列出來」。',
          '答不出來時，回答會說會議裡沒提到，不會亂編。',
        ]) },
        { id: 'ai-tools', h2: '在 Claude Code、Codex 裡問', body: `<p>打開「讓 AI 工具讀取會議」之後，可以在 Claude Code、Codex、Claude Desktop 裡直接問你的會議，回答附上會議和時間點的連結。設定方法見<a href="../share-export/#mcp">分享和匯出</a>。</p>` },
      ],
    },
    en: {
      title: 'Ask: question one meeting or all of them | Shiyin Guides',
      description: 'Ask Shiyin about your meetings in plain words: one meeting, all meetings or a folder. Answers come as a conclusion, key points and sources, and a source plays the recording from that moment. You can also ask from Claude Code or Codex.',
      h1: 'Ask',
      lead: 'Looking for something? Ask your meetings. Answers start with the conclusion, and every point has a source you can click to hear what was said.',
      sections: [
        { id: 'one', h2: 'Ask one meeting', body: `<p>Type a question in the meeting’s Ask tab (⌘3), such as “What budget did we settle on?” or “Who’s sending the email?”. The answer uses only this meeting’s notes, transcript and reference documents. It starts with the conclusion and lists the key points; click the number after a point to play the recording from there, and the transcript highlights what’s playing.</p>` },
        { id: 'all', h2: 'Ask all meetings', body: ul([
          'Ask in the toolbar asks all your meetings at once, the current folder, or the last 30 days.',
          'Answers come in three parts, a conclusion, key points and sources. Each source names the meeting and the moment; click it to open the meeting there.',
          'Questions like “What did we decide last week?” or “yesterday’s meeting” are answered using today’s date.',
          'Only the relevant excerpts are sent to the summarizer, not your whole library.',
        ]) },
        { id: 'tips', h2: 'Tips for good questions', body: ul([
          'Ask about something specific: “What launch date did we settle on?” works better than “What was this meeting about?”.',
          'You can ask for something already organized: “List this week’s action items by owner.”',
          'If the meetings don’t say, the answer tells you so instead of making something up.',
        ]) },
        { id: 'ai-tools', h2: 'Ask from Claude Code or Codex', body: `<p>Turn on “Let AI tools read meetings” and you can ask about your meetings in Claude Code, Codex or Claude Desktop; answers link to the meeting and the moment. See <a href="../share-export/#mcp">Sharing and export</a> to set it up.</p>` },
      ],
    },
  },

  {
    slug: 'organize',
    updated: '2026-11-30',
    zh: {
      title: '整理會議：資料夾、自動歸類、人物、搜尋、垃圾桶｜拾音指南',
      description: '會議多了怎麼整理：拾音的側欄、資料夾和自動加入的條件、排序分組篩選、全文搜尋、人物頁、垃圾桶，以及右鍵、「⋯」和鍵盤的操作。',
      h1: '整理會議',
      lead: '會議多了，用資料夾整理、讓拾音自動歸類；找東西用搜尋或人物。',
      sections: [
        { id: 'sidebar', h2: '側欄', shot: 'organize', body: ul([
          '側欄最上面切換「會議」和「人物」，下面是資料夾、「其他會議」（不在資料夾裡的）、「詞彙」，最下面是垃圾桶。',
          '點「資料夾」「其他會議」這些標題就收起或展開，展開了哪些會記住。',
          '登入公司的伺服器、有人分享會議給你時，多一段「與我分享」（見<a href="../share-export/#share">分享</a>）。',
        ]) },
        { id: 'folders', h2: '資料夾', body: ul([
          '建立：資料夾那一段標題右邊的「+」，或在會議上按右鍵選「移到資料夾 → 新資料夾…」。',
          '移進去：把會議拖進資料夾，或按右鍵選「移到資料夾」；⌘ 或 ⇧ 點選可以一次選好幾場一起搬。錄音檔直接拖到資料夾上，就匯入到那個資料夾。',
          '資料夾點一下在原地展開最近 5 場；點「顯示全部」，下面的列表就只看這個資料夾，這時新錄的和匯入的會議都會放進去。',
          '資料夾可以拖曳排序；按右鍵可以重新命名或刪除（會議會保留）。',
        ]) },
        { id: 'rules', h2: '自動加入的條件', body: `<p>資料夾按右鍵選「自動加入的條件…」，例如標題有「週會」、某幾個人都參加、用了某個範本，新的會議整理完就自動放進去。沒設條件時，拾音發現某場會議跟資料夾裡的很像（同一群人參加、標題有共同的詞），會問你要不要放進去。</p>` },
        { id: 'view', h2: '排序、分組、篩選', body: `<p>列表上方那一行右邊的「顯示方式」（選單列的「顯示方式」也有）可以照日期、標題、長度排序，依月份或資料夾分組，只看有待確認、有你的待辦、某個人參加或某個範本的會議。</p>` },
        { id: 'search', h2: '搜尋', body: `<p>側欄上方的「搜尋所有會議」同時搜標題、逐字稿、會議紀錄、你的筆記和會議中的畫面上的字，點結果就跳到那一段。逐字稿裡用 ⌘F 搜尋這一場。</p>` },
        { id: 'people', h2: '人物', body: ul([
          '側欄上方切到「人物」，看拾音認識的每個人：一起開過哪些會議、每場說了多久、負責哪些待辦（點了打開那場會議、從那裡播放）。',
          '人物頁可以重新命名、把被記成兩個名字的同一個人合併，或移除這個人（會刪掉他的聲音特徵，已經帶入的名字會留著）。',
        ]) },
        { id: 'trash', h2: '垃圾桶', body: `<p>刪除的會議先放進側欄最下面的「垃圾桶」，30 天內都可以還原，30 天後永久刪除。可以多選一起刪除或還原，也可以一次清空垃圾桶。正在播放的會議移到垃圾桶時會停止播放。</p>` },
        { id: 'three-ways', h2: '每樣東西都能直接改', body: ul([
          '側欄的會議、資料夾、人物按右鍵，或滑鼠移上去時右邊的「⋯」，是同一份選單。',
          '選到時按 Return 重新命名、按 Delete 刪除，↑↓ 換選取。',
          '會議頁上方的說話者點名字就能重新命名；會議紀錄的每一條雙擊就能改。',
        ]) + win('zh', '重新命名是 Enter 或 F2；多選用 Ctrl、Shift。') },
      ],
    },
    en: {
      title: 'Organizing meetings: folders, rules, People, search and Trash | Shiyin Guides',
      description: 'Keeping lots of meetings organized in Shiyin: the sidebar, folders and auto-add rules, sorting, grouping and filters, full-text search, People, the Trash, and right-click, “⋯” and keyboard actions.',
      h1: 'Organizing meetings',
      lead: 'Keep meetings in folders, let Shiyin file them for you, and find things with search or People.',
      sections: [
        { id: 'sidebar', h2: 'The sidebar', shot: 'organize', body: ul([
          'The top of the sidebar switches between Meetings and People. Below are your folders, Other Meetings (those not in a folder), Glossary, and the Trash at the bottom.',
          'Click a heading such as Folders or Other Meetings to collapse or expand it; Shiyin remembers which are open.',
          'When you’re signed in to your company’s server and someone shares a meeting with you, Shared with Me appears (see <a href="../share-export/#share">Sharing</a>).',
        ]) },
        { id: 'folders', h2: 'Folders', body: ul([
          'Create one with “+” next to the Folders heading, or right-click a meeting and choose Move to Folder → New Folder….',
          'Drag meetings into a folder, or right-click and choose Move to Folder. ⌘-click or ⇧-click to move several at once. Drop a recording on a folder to import it there.',
          'Click a folder to open it in place with its 5 latest meetings; click Show All and the list below shows only that folder, and new recordings and imports go into it.',
          'Drag folders to reorder them; right-click to rename or delete one (the meetings are kept).',
        ]) },
        { id: 'rules', h2: 'Auto-add rules', body: `<p>Right-click a folder and choose Auto-Add Rules…: the title contains “weekly”, certain people all attend, or a certain template is used. New meetings that match go in once their notes are ready. Without a rule, when a meeting looks like the ones in a folder (the same people, or a word their titles share), Shiyin asks whether to put it there.</p>` },
        { id: 'view', h2: 'Sorting, grouping and filters', body: `<p>View, on the right of the row above the list (also in the menu bar), sorts by date, title or length, groups by month or folder, and shows only meetings that need confirming, have your action items, include a certain person or use a certain template.</p>` },
        { id: 'search', h2: 'Search', body: `<p>“Search all meetings” at the top of the sidebar searches titles, transcripts, notes, your own notes and the text in meeting screenshots; click a result to jump to it. ⌘F searches within a transcript.</p>` },
        { id: 'people', h2: 'People', body: ul([
          'Switch to People at the top of the sidebar to see everyone Shiyin knows: your meetings together, how long they spoke in each, and the action items they own (click one to open the meeting at that moment).',
          'On a person’s page you can rename them, merge two names that are really the same person, or remove them (their voiceprint is deleted; names already filled in stay).',
        ]) },
        { id: 'trash', h2: 'Trash', body: `<p>Deleted meetings go to the Trash at the bottom of the sidebar and can be restored for 30 days, after which they’re deleted for good. Select several to delete or restore them together, or empty the Trash at once. Moving the meeting that’s playing to the Trash stops playback.</p>` },
        { id: 'three-ways', h2: 'Change anything in place', body: ul([
          'Right-click a meeting, folder or person in the sidebar, or use the “⋯” that appears when you hover; both show the same menu.',
          'With one selected, press Return to rename it or Delete to delete it, and ↑↓ to move the selection.',
          'Click a speaker’s name at the top of a meeting to rename them; double-click any item in the notes to edit it.',
        ]) + win('en', 'Rename with Enter or F2; select several with Ctrl or Shift.') },
      ],
    },
  },

  {
    slug: 'share-export',
    updated: '2026-11-30',
    zh: {
      title: '分享和匯出：Markdown、PDF、Word、字幕、分享給同事、MCP｜拾音指南',
      description: '把拾音的會議帶出去：會議紀錄、心智圖、逐字稿、錄音的匯出格式，整場會議封包，透過公司的伺服器分享，用 email 寄出，以及讓 Claude Code、Codex 讀取會議（MCP）。',
      h1: '分享和匯出',
      lead: '存成檔案、複製貼上、傳給同事，或讓 AI 工具直接讀你的會議。',
      sections: [
        { id: 'export', h2: '匯出', body: `<p>按右上角的「匯出」（⌘E）：</p>` + table(['項目', '格式'], [
          ['會議紀錄', 'Markdown、PDF、Word；也可以複製成保留格式的文字（貼到 Word、Notion、郵件）、Markdown、純文字'],
          ['心智圖', 'PNG、PDF、SVG；也可以直接複製成圖片'],
          ['逐字稿', 'txt、Markdown、srt、vtt、Word（可選要不要時間點和說話者；外語會議可以附上翻譯）'],
          ['錄音', 'm4a、wav'],
          ['整場會議', '.shiyin 封包'],
        ]) + '<p>「匯出」旁邊的箭頭可以直接複製會議紀錄或心智圖的圖片。匯出時也可以用 AirDrop、Mail、訊息分享。匯出錄音、整場會議時看得到完成的百分比，可以中途取消。</p>' },
        { id: 'bundle', h2: '整場會議（.shiyin）', body: `<p>.shiyin 封包帶著錄音、逐字稿、說話者、會議紀錄、筆記、重點、參考文件和會議中的畫面，對方有拾音的話雙擊就能匯入成自己的一份。聲紋不會放進封包。Mac 和 Windows 版可以互相匯入。</p>` },
        { id: 'share', h2: '透過公司的伺服器分享', body: `<p>登入公司的伺服器、公司開了分享功能時，會議標題旁的「分享」可以：</p>` + ul([
          '<strong>傳給同事</strong>：輸入同事的信箱，對方的拾音側欄會出現「與我分享」，點「匯入」就是他自己的一份；有設定寄信時對方也會收到通知信。',
          '<strong>建立連結</strong>：選誰打得開（預設是公司裡登入的人），對方用瀏覽器看網頁版，或在拾音「匯入」旁的箭頭選「從連結匯入…」貼上網址。',
          '選要帶的內容（錄音、你的筆記、參考文件）和有效期限；之後可以加人、移除人、改期限、「更新內容」（改過會議後重新上傳，名單和連結不變），或「停止分享…」。',
          '分享的會議存在公司的伺服器，直到你停止分享或到期。',
        ]) },
        { id: 'email', h2: '用 email 寄出', body: `<p>沒有公司的伺服器、或要寄給公司以外的人時，在分享視窗選「用 email 寄出…」，勾要附的檔案（會議紀錄 PDF、Word，或整場會議 .shiyin），按「寫 email…」。拾音做好附件，打開你的郵件 app 的新郵件，收件人自己填、自己按寄出，不經過任何伺服器。附件超過 20 MB 時會先提醒你。</p>` },
        { id: 'mcp', h2: '讓 AI 工具讀取會議（MCP）', body: ul([
          '「設定 → AI 工具」打開「讓 AI 工具讀取會議」，再按「加到 Claude Code」「加到 Codex」或「加到 Claude Desktop」。其他支援 MCP 的工具用「複製」自己貼上設定。拾音不用開著。',
          '加好之後在 AI 工具裡直接問，例如「列出我這週的會議」「上週所有會議的待辦有哪些」「找出提到預算的會議，整理成一段給主管」；也可以跟其他工具一起用（把待辦開成工單、寫週報）。',
          '回答裡的會議連結點了會打開拾音、跳到那個時間點。',
          '只能讀、不能改；垃圾桶裡、正在錄的會議讀不到。讀到的內容會交給那個 AI 工具處理，跟整理會議紀錄一樣會離開這台電腦；關掉開關就讀不到了。公司的伺服器可以關掉這個功能。',
        ]) },
      ],
    },
    en: {
      title: 'Sharing and export: Markdown, PDF, Word, subtitles, coworkers and MCP | Shiyin Guides',
      description: 'Taking meetings out of Shiyin: export formats for notes, mind maps, transcripts and recordings, whole-meeting bundles, sharing through your company server, sending by email, and letting Claude Code or Codex read your meetings (MCP).',
      h1: 'Sharing and export',
      lead: 'Save files, copy and paste, send meetings to coworkers, or let AI tools read your meetings directly.',
      sections: [
        { id: 'export', h2: 'Export', body: `<p>Click Export at the top right (⌘E):</p>` + table(['Item', 'Formats'], [
          ['Meeting notes', 'Markdown, PDF, Word; or copy as formatted text (for Word, Notion or email), Markdown or plain text'],
          ['Mind map', 'PNG, PDF, SVG; or copy as an image'],
          ['Transcript', 'txt, Markdown, srt, vtt, Word (with or without timestamps and speakers; meetings in other languages can include the translation)'],
          ['Recording', 'm4a, wav'],
          ['Whole meeting', '.shiyin bundle'],
        ]) + '<p>The arrow next to Export copies the notes or the mind map image directly. You can also share with AirDrop, Mail or Messages when exporting. Exporting a recording or a whole meeting shows its progress and can be canceled.</p>' },
        { id: 'bundle', h2: 'Whole meeting (.shiyin)', body: `<p>A .shiyin bundle carries the recording, transcript, speakers, notes, your own notes, bookmarks, reference documents and meeting screenshots. Anyone with Shiyin can double-click it to import their own copy. Voiceprints aren’t included. Bundles work between the Mac and Windows versions.</p>` },
        { id: 'share', h2: 'Sharing through your company server', body: `<p>When you’re signed in to your company’s server and it has sharing turned on, Share next to the meeting title lets you:</p>` + ul([
          '<strong>Send to colleagues</strong>: enter their email addresses. The meeting appears under Shared with Me in their sidebar, and Import gives them their own copy. If the server sends email, they get a notification too.',
          '<strong>Create Link</strong>: choose who can open it (by default, people signed in at your company). They can view it in a browser, or paste the address into Import from Link… (under the arrow next to Import) in Shiyin.',
          'Choose what to include (the recording, your notes, reference documents) and when it expires. Later you can add or remove people, change the expiry, Update (upload again after editing the meeting; the list and link stay the same) or Stop Sharing….',
          'Shared meetings are stored on your company’s server until you stop sharing or they expire.',
        ]) },
        { id: 'email', h2: 'Send by email', body: `<p>Without a company server, or for people outside your company, choose Send by Email… in the share window, pick the attachments (notes as PDF or Word, or the whole meeting as .shiyin) and click Write Email…. Shiyin prepares the attachments and opens a new message in your mail app; you add the recipients and send it yourself, without going through any server. Shiyin warns you when the attachments add up to more than 20 MB.</p>` },
        { id: 'mcp', h2: 'Let AI tools read your meetings (MCP)', body: ul([
          'Turn on “Let AI tools read meetings” in Settings → AI Tools, then click Add to Claude Code, Add to Codex or Add to Claude Desktop. For other tools that support MCP, use Copy and paste the setup yourself. Shiyin doesn’t need to be open.',
          'Then ask in the AI tool: “List my meetings this week”, “What were the action items from last week’s meetings?”, “Find the meetings that mention the budget and summarize them for my manager”. It works alongside the tool’s other abilities, like filing action items as tickets or drafting a weekly report.',
          'Meeting links in the answers open Shiyin at that moment.',
          'AI tools can only read, not change anything, and can’t see meetings in the Trash or still being recorded. What they read is handled by that AI tool and leaves your computer, just like summarizing; turn the switch off and they can’t read anything. Your company’s server can turn this feature off.',
        ]) },
      ],
    },
  },

  {
    slug: 'account',
    updated: '2026-11-30',
    zh: {
      title: '帳號和公司的伺服器：登入、伺服器轉錄、公司詞彙表｜拾音指南',
      description: '登入公司架的拾音伺服器之後：在哪裡登入、轉錄和整理交給伺服器、公司的詞彙表、分享會議，以及公司看得到什麼、看不到什麼。',
      h1: '帳號和公司的伺服器',
      lead: '公司可以架自己的拾音伺服器：員工登入後，轉錄、整理交給公司的伺服器，資料不出公司。不登入也能用所有本機的功能。',
      sections: [
        { id: 'sign-in', h2: '登入', body: ul([
          '到「設定 → 帳號」，選「公司的伺服器」，輸入公司給你的網址，按「登入」。瀏覽器會打開公司的登入頁（公司的 Google 帳號或帳號密碼），登入後回到拾音。',
          '也可以直接點公司給的邀請連結；第一次打開拾音的引導也有這一步。',
          '同時只能登入一個帳號。登出後拾音跟原本完全一樣。',
        ]) },
        { id: 'transcribe', h2: '用公司的伺服器轉錄、整理', body: ul([
          '「設定 → 帳號」的「用企業伺服器轉錄」打開時，正式轉錄送到公司的伺服器（有 NVIDIA 顯示卡的機器），筆電不用自己跑模型。排隊時會寫第幾位。',
          '連不上伺服器時會等，也可以在會議頁改成在這台電腦轉錄；連不上 10 分鐘會自動改在這台電腦轉錄並通知你。',
          '「用企業伺服器整理會議紀錄」打開、或整理工具選「公司」時，用公司在後台設定的模型整理，每個人不用自己準備 Claude、Codex 或 API key。',
        ]) },
        { id: 'company', h2: '公司提供的其他東西', body: ul([
          '<strong>公司的詞彙表</strong>：產品名、客戶名由公司統一維護，跟你自己的詞彙表一起用在轉錄和整理。',
          '<strong>分享會議</strong>：公司開了分享功能時，可以把會議傳給同事或建立連結，見<a href="../share-export/#share">分享</a>。',
          '公司的伺服器可以關掉「讓 AI 工具讀取會議」。',
        ]) },
        { id: 'privacy', h2: '公司看得到什麼', body: ul([
          '錄音送到公司自己的伺服器轉錄，不經過其他雲端服務，轉完就刪。',
          '選公司整理時，逐字稿送到公司的伺服器，由公司選的模型整理（公司機房裡的模型，或公司接的 AI 服務）。',
          '說話者在這台 Mac 辨識，聲紋不會上傳。登入的資料存在鑰匙圈。',
          '公司的後台只看得到用量的數字（幾分鐘、幾次），看不到會議內容。你分享的會議存在公司的伺服器，直到你停止分享或到期。',
        ]) + win('zh', '說話者交給伺服器辨識，聲紋傳回來只存在這台電腦；登入的資料存在認證管理員。') },
        { id: 'for-companies', h2: '想在公司導入', body: `<p>伺服器裝在公司自己的主機（Docker），有管理後台（員工、邀請、用量、稽核紀錄）。說明在<a href="/enterprise/">企業版</a>那一頁，想導入可以寫信到 <a href="mailto:${'shiyin@weibuilds.com'}">shiyin@weibuilds.com</a>。</p>` },
      ],
    },
    en: {
      title: 'Accounts and company servers: sign-in, server transcription and the company glossary | Shiyin Guides',
      description: 'What happens when you sign in to your company’s Shiyin server: where to sign in, transcription and notes on the server, the company glossary, sharing meetings, and what your company can and can’t see.',
      h1: 'Accounts and company servers',
      lead: 'Companies can run their own Shiyin server. Once you sign in, transcription and notes run on your company’s server and your data stays inside the company. Without signing in, every local feature still works.',
      sections: [
        { id: 'sign-in', h2: 'Signing in', body: ul([
          'Open Settings → Account, choose Company server, enter the address your company gave you and click Sign In. Your browser opens your company’s sign-in page (your company Google account or a username and password), then brings you back to Shiyin.',
          'You can also click the invitation link from your company; the welcome guide has this step too.',
          'You can be signed in to one account at a time. Sign out and Shiyin works exactly as before.',
        ]) },
        { id: 'transcribe', h2: 'Transcribing and summarizing on the server', body: ul([
          'With “Transcribe with the enterprise server” on in Settings → Account, the final transcription runs on your company’s server (a machine with an NVIDIA graphics card), so your laptop doesn’t run the model. While you wait in line, Shiyin shows your position.',
          'If the server can’t be reached, Shiyin waits, and you can switch to transcribing on this computer from the meeting page. After 10 minutes without a connection, it switches automatically and lets you know.',
          'With “Summarize with the enterprise server” on, or the summarizer set to Company, notes are written by the model your company set up, so nobody needs their own Claude, Codex or API key.',
        ]) },
        { id: 'company', h2: 'What else your company provides', body: ul([
          '<strong>Company glossary</strong>: product and customer names maintained by the company, used with your own glossary for transcription and notes.',
          '<strong>Sharing</strong>: when your company turns on sharing, you can send meetings to coworkers or create links; see <a href="../share-export/#share">Sharing</a>.',
          'Your company’s server can turn off “Let AI tools read meetings”.',
        ]) },
        { id: 'privacy', h2: 'What your company can see', body: ul([
          'Recordings go to your company’s own server for transcription, not through any other cloud service, and are deleted afterwards.',
          'When the company summarizes, the transcript goes to your company’s server and the model it chose (one running in its own data center, or an AI service it connects to).',
          'Speakers are identified on your Mac, and voiceprints aren’t uploaded. Your sign-in is stored in the keychain.',
          'The company’s admin console only sees usage numbers (minutes, counts), never meeting content. Meetings you share are stored on the company’s server until you stop sharing or they expire.',
        ]) + win('en', 'Speakers are identified by the server and the voiceprints are sent back and kept only on your PC; your sign-in is stored in Credential Manager.') },
        { id: 'for-companies', h2: 'Bringing Shiyin to your company', body: `<p>The server runs on your company’s own machine (Docker) and comes with an admin console (people, invitations, usage, audit log). See <a href="/en/enterprise/">Shiyin for companies</a>, or email <a href="mailto:shiyin@weibuilds.com">shiyin@weibuilds.com</a>.</p>` },
      ],
    },
  },

  {
    slug: 'privacy',
    updated: '2026-11-30',
    zh: {
      title: '隱私和資料：存在哪裡、送出去什麼｜拾音指南',
      description: '拾音的資料存在哪裡、哪些在本機完成、整理和提問時送出去什麼、聲紋和 API key 怎麼保存、匿名使用統計，以及怎麼完全離線。',
      h1: '隱私和資料',
      lead: '錄音、轉錄、說話者辨識都在你的電腦上完成；只有你選的整理工具會收到文字。',
      sections: [
        { id: 'where', h2: '資料存在哪裡', body: `<p>錄音、逐字稿、資料庫和模型都在 <code>~/Library/Application Support/Shiyin</code>（只有你的帳號讀得到，不會被 iCloud 同步）。</p>` + win('zh', '資料在 <code>%LOCALAPPDATA%\\Shiyin</code>（只有這個 Windows 使用者讀得到）；解除安裝不會刪掉錄音和資料庫。') },
        { id: 'flow', h2: '什麼留在電腦、什麼送出去', body: table(['項目', '去向'], [
          ['錄音、即時逐字稿、正式轉錄、說話者辨識', '完全在本機，不連網'],
          ['即時翻譯', 'macOS 內建的翻譯，在這台 Mac 上'],
          ['整理、回答待確認、提問、猜說話者', '逐字稿文字、你的筆記、參考文件讀出來的文字（原始檔不送）、詞彙表、會議基本資料送到你選的整理工具（Anthropic、OpenAI、Google，或 OpenAI 相容 API 填的網址）。問所有會議時只送找到的相關片段。錄音檔不會送出'],
          ['讓 AI 工具讀取會議（打開了才有）', '你在 AI 工具裡問到的會議內容交給那個工具處理；只能讀、不能改'],
          ['聲紋', '說話者的聲音特徵（一組數字，不是錄音）只存在本機，不上傳、不放進 .shiyin 封包；設定 → 說話者可以刪除或關閉'],
          ['公司的伺服器（登入了才有）', '見<a href="../account/#privacy">帳號和公司的伺服器</a>'],
          ['API key', '存在 macOS 鑰匙圈，不寫進檔案或 log'],
        ]) },
        { id: 'usage', h2: '匿名使用統計', body: `<p>每天送一份給拾音的開發者：版本、系統、錄音和轉錄的分鐘數、用了哪些功能、失敗的次數和種類，加上一個隨機的匿名 ID。不含會議標題、逐字稿、會議紀錄、人名、聲紋、伺服器網址、公司名稱或任何檔案。「設定 → 一般」可以關掉。</p>` },
        { id: 'report', h2: '回報問題', body: `<p>「輔助說明 → 回報問題…」只在你按「在 GitHub 回報」時用瀏覽器打開 GitHub，內容你看過、自己送出：版本、環境、錯誤的種類，不含會議內容、檔名、API key、伺服器網址或帳號。</p>` },
        { id: 'offline', h2: '完全離線', body: ul([
          '整理工具選「不整理」，並關掉匿名使用統計：完全不連網（第一次下載模型之後）。',
          '整理工具選 OpenAI 相容 API、填本機的 Ollama 或 LM Studio：整理也在這台電腦上，內容不會離開電腦。',
        ]) },
      ],
    },
    en: {
      title: 'Privacy and data: where it’s stored and what’s sent | Shiyin Guides',
      description: 'Where Shiyin keeps your data, what happens on your computer, what is sent when writing notes or answering questions, how voiceprints and API keys are stored, anonymous usage statistics, and how to go fully offline.',
      h1: 'Privacy and data',
      lead: 'Recording, transcription and speaker identification all happen on your computer. Only the summarizer you choose receives any text.',
      sections: [
        { id: 'where', h2: 'Where your data is', body: `<p>Recordings, transcripts, the database and models are in <code>~/Library/Application Support/Shiyin</code> (readable only by your account and never synced to iCloud).</p>` + win('en', 'Data is in <code>%LOCALAPPDATA%\\Shiyin</code> (readable only by your Windows user); uninstalling doesn’t delete recordings or the database.') },
        { id: 'flow', h2: 'What stays and what’s sent', body: table(['Item', 'Where it goes'], [
          ['Recording, live transcript, final transcription, speaker identification', 'Entirely on your computer, offline'],
          ['Live translation', 'macOS’s built-in translation, on your Mac'],
          ['Notes, To confirm answers, Ask, speaker name suggestions', 'Transcript text, your notes, text from reference documents (not the files), the glossary and basic meeting details go to the summarizer you chose (Anthropic, OpenAI, Google, or the address of an OpenAI-compatible API). Asking all meetings sends only the relevant excerpts. The recording is never sent'],
          ['Let AI tools read meetings (only if turned on)', 'The meeting content you ask about is handled by that AI tool; read-only'],
          ['Voiceprints', 'Voice features (a set of numbers, not recordings) stay on your computer, aren’t uploaded and aren’t included in .shiyin bundles; delete or turn them off in Settings → Speakers'],
          ['Company server (only when signed in)', 'See <a href="../account/#privacy">Accounts and company servers</a>'],
          ['API keys', 'Stored in the macOS keychain, never in files or logs'],
        ]) },
        { id: 'usage', h2: 'Anonymous usage statistics', body: `<p>Once a day Shiyin sends its developer the version, system, minutes recorded and transcribed, which features were used, and how many things failed and how, with a random anonymous ID. No meeting titles, transcripts, notes, names, voiceprints, server addresses, company names or files. Turn it off in Settings → General.</p>` },
        { id: 'report', h2: 'Reporting a problem', body: `<p>Help → Report a Problem… opens GitHub in your browser only when you click Report on GitHub, and you see and send the content yourself: the version, environment and the kind of error, with no meeting content, file names, API keys, server addresses or accounts.</p>` },
        { id: 'offline', h2: 'Fully offline', body: ul([
          'Set the summarizer to Don’t summarize and turn off usage statistics: nothing goes online (after the first model download).',
          'Use an OpenAI-compatible API pointed at Ollama or LM Studio on your computer: notes are written locally too, and nothing leaves your computer.',
        ]) },
      ],
    },
  },

  {
    slug: 'shortcuts',
    updated: '2026-11-30',
    zh: {
      title: '快捷鍵｜拾音指南',
      description: '拾音的鍵盤快捷鍵：錄音、暫停、標記重點、截圖、只暫停麥克風、字幕，在其他 app 裡也能按的全域快捷鍵，以及播放、搜尋和切換分頁。',
      h1: '快捷鍵',
      lead: '錄音中的快捷鍵大多在其他 app 裡也能按，不用切回拾音。',
      sections: [
        { id: 'recording', h2: '錄音', body: table(['按鍵', '做什麼'], [
          ['⌘R', '開始或停止錄音'],
          ['⌃⌥⌘R', '在其他 app 裡也能開始或停止錄音（可以在「設定 → 錄音」關掉）'],
          ['⇧⌘P', '暫停或繼續錄音'],
          ['⌘B／⌃⌥⌘B', '標記重點（⌃⌥⌘B 在其他 app 裡也能按）'],
          ['⇧⌘S／⌃⌥⌘S', '截圖（⌃⌥⌘S 在其他 app 裡也能按）'],
          ['⇧⌘M／⌃⌥⌘M', '暫停或繼續錄麥克風（⌃⌥⌘M 在其他 app 裡也能按）'],
          ['⌃⌥⌘T', '打開或收起字幕視窗'],
        ]) },
        { id: 'general', h2: '會議和一般', body: table(['按鍵', '做什麼'], [
          ['⌘O', '匯入'],
          ['⇧⌘O', '從連結匯入'],
          ['⌘E', '匯出'],
          ['空白鍵', '播放或暫停'],
          ['⌘1～⌘3', '切換紀錄、逐字稿、提問'],
          ['⌘+／⌘−', '放大、縮小會議內容的文字（⌘0 回到標準大小）'],
          ['⌘F', '搜尋逐字稿（在「逐字稿」）'],
          ['⌘G／⇧⌘G', '搜尋逐字稿時跳到下一個、上一個（也可以按 Return、⇧Return）'],
          ['Return／Delete', '選到的會議、資料夾、人物重新命名、刪除'],
          ['⌘,', '設定'],
          ['⌘?', '使用說明'],
        ]) },
        { id: 'windows', h2: 'Windows', body: `<p>⌘ 換成 Ctrl；在其他程式裡也能按的是 Ctrl+Alt+Shift 加上同一個字母（R 錄音、B 標記重點、S 截圖、M 麥克風）。重新命名是 Enter 或 F2。Windows 版沒有字幕視窗。</p>` },
      ],
    },
    en: {
      title: 'Keyboard shortcuts | Shiyin Guides',
      description: 'Shiyin’s keyboard shortcuts: record, pause, bookmark, screenshot, pause the microphone and captions, global shortcuts that work from any app, plus playback, search and switching tabs.',
      h1: 'Keyboard shortcuts',
      lead: 'Most recording shortcuts also work from other apps, so you don’t need to switch back to Shiyin.',
      sections: [
        { id: 'recording', h2: 'Recording', body: table(['Keys', 'Action'], [
          ['⌘R', 'Start or stop recording'],
          ['⌃⌥⌘R', 'Start or stop recording from any app (can be turned off in Settings → Recording)'],
          ['⇧⌘P', 'Pause or resume recording'],
          ['⌘B / ⌃⌥⌘B', 'Bookmark (⌃⌥⌘B works from any app)'],
          ['⇧⌘S / ⌃⌥⌘S', 'Screenshot (⌃⌥⌘S works from any app)'],
          ['⇧⌘M / ⌃⌥⌘M', 'Pause or resume the microphone (⌃⌥⌘M works from any app)'],
          ['⌃⌥⌘T', 'Show or hide the captions window'],
        ]) },
        { id: 'general', h2: 'Meetings and general', body: table(['Keys', 'Action'], [
          ['⌘O', 'Import'],
          ['⇧⌘O', 'Import from a link'],
          ['⌘E', 'Export'],
          ['Space', 'Play or pause'],
          ['⌘1–⌘3', 'Switch between Notes, Transcript and Ask'],
          ['⌘+ / ⌘−', 'Make meeting text larger or smaller (⌘0 for the default size)'],
          ['⌘F', 'Search the transcript (in Transcript)'],
          ['⌘G / ⇧⌘G', 'Next and previous match when searching (or Return and ⇧Return)'],
          ['Return / Delete', 'Rename or delete the selected meeting, folder or person'],
          ['⌘,', 'Settings'],
          ['⌘?', 'In-app guide'],
        ]) },
        { id: 'windows', h2: 'Windows', body: `<p>Use Ctrl instead of ⌘. The shortcuts that work from other apps are Ctrl+Alt+Shift plus the same letter (R to record, B to bookmark, S for a screenshot, M for the microphone). Rename with Enter or F2. The Windows version has no captions window.</p>` },
      ],
    },
  },

  {
    slug: 'windows',
    updated: '2026-11-30',
    zh: {
      title: 'Windows 版：安裝、顯示卡加速、跟 Mac 不同的地方｜拾音指南',
      description: '拾音 Windows 版的系統需求、安裝（SmartScreen、智慧型應用程式控制）、NVIDIA 和 AMD 顯示卡加速，以及跟 Mac 版不同的地方。',
      h1: 'Windows 版',
      lead: 'Windows 11 上有同樣功能的拾音（x64 和 ARM）。這一頁是跟 Mac 版不同的地方。',
      sections: [
        { id: 'requirements', h2: '系統需求', body: table(['項目', '需求'], [
          ['系統', 'Windows 11（x64 或 ARM64）。N 版要先裝「媒體功能套件」'],
          ['記憶體', '8 GB 以上'],
          ['磁碟空間', '第一次使用時下載：快速辨識約 240 MB、說話者辨識約 45 MB、轉錄模型約 1.7 GB；日文、韓文會議另外 574 MB；Qwen3-ASR 或廣東話會議另外約 2.5 GB'],
          ['顯示卡', '不是必要的，有的話轉錄快很多（見下面）'],
        ]) },
        { id: 'install', h2: '安裝', body: ol([
          '下載 <code>Shiyin-&lt;版本&gt;-win-x64-Setup.exe</code>（ARM 的電腦，例如 Snapdragon，用 <code>win-arm64</code> 那個）並執行。不用系統管理員權限，裝在 <code>%LOCALAPPDATA%\\ShiyinApp</code>。',
          '安裝檔沒有程式碼簽章：出現「Windows 已保護您的電腦」時按「其他資訊」→「仍要執行」。',
          '開著「智慧型應用程式控制」時會被直接擋下，要先到「Windows 安全性 → 應用程式與瀏覽器控制」關掉它。',
        ]) + '<p>之後有新版時，拾音會在 app 裡問你要不要更新。</p>' },
        { id: 'gpu', h2: '顯示卡加速', body: ul([
          '<strong>NVIDIA</strong>：x64 的電腦有 NVIDIA 顯示卡時，拾音自動下載顯示卡加速（約 685 MB），正式轉錄改用顯示卡：40 分鐘的會議用 RTX 3060 約 8 分鐘，只用 CPU 約 30 分鐘。顯示記憶體建議 4 GB 以上、驅動要 527 版以後。',
          '<strong>AMD</strong>（含 Radeon 內顯）：自動下載 Vulkan 版的加速（約 20 MB），一樣用顯示卡轉錄。',
          '<strong>Intel</strong>：也下載這一份；第一次正式轉錄時先用一段錄音比對顯示卡和 CPU，結果一樣、顯示卡又比較快才改用顯示卡。',
          '只用 CPU 時比較慢，筆電可能比會議本身還久。等不及的話，「設定 → 轉錄 → 正式轉錄」改成「快速辨識」（快很多但比較不準）。ARM 的電腦只用 CPU。',
        ]) },
        { id: 'differences', h2: '跟 Mac 版不同的地方', body: ul([
          '<strong>快捷鍵</strong>：⌘ 換成 Ctrl；在其他程式裡用 Ctrl+Alt+Shift+R 開始或停止錄音、+B 標記重點、+S 截圖、+M 暫停麥克風。',
          '<strong>系統匣</strong>取代選單列：關掉主視窗時拾音留在系統匣，錄音和轉錄不會中斷；Windows 11 預設把新圖示收在工作列的「^」裡。',
          '<strong>電腦聲音</strong>：錄的是 Windows 預設輸出裝置播放的所有聲音，換預設輸出裝置、拔耳機時接著錄新的裝置。錄音中在拾音裡播放錄音，聲音也會錄進去。',
          '<strong>辨識</strong>：即時逐字稿和「快速辨識」（取代 macOS 內建辨識）是 SenseVoice；說話者辨識是 sherpa-onnx，聲紋跟 Mac 版不通用。沒有 Nemotron-3。',
          '<strong>沒有的功能</strong>：即時翻譯和字幕視窗、待辦加到提醒事項。',
          '<strong>文字辨識</strong>：參考文件的 PDF 直接讀文字；掃描的 PDF 和照片用 Windows 的文字辨識，要有會議語言的辨識（設定 → 時間與語言 → 語言與地區）。',
          '<strong>資料</strong>：在 <code>%LOCALAPPDATA%\\Shiyin</code>，設定是裡面的 <code>settings.json</code>；API key 存在 Windows 的「認證管理員」。解除安裝不會刪掉錄音和資料庫。',
          '<strong>.shiyin 封包</strong>兩邊可以互相匯入。',
        ]) },
      ],
    },
    en: {
      title: 'Shiyin for Windows: install, GPU acceleration and differences from the Mac | Shiyin Guides',
      description: 'Requirements for Shiyin for Windows, installing it (SmartScreen and Smart App Control), NVIDIA and AMD GPU acceleration, and what’s different from the Mac version.',
      h1: 'Shiyin for Windows',
      lead: 'Shiyin runs on Windows 11 (x64 and ARM) with the same features. This page covers what’s different from the Mac.',
      sections: [
        { id: 'requirements', h2: 'Requirements', body: table(['Item', 'Requirement'], [
          ['System', 'Windows 11 (x64 or ARM64). N editions need the Media Feature Pack first'],
          ['Memory', '8 GB or more'],
          ['Disk space', 'Downloaded the first time: Quick recognition about 240 MB, speaker identification about 45 MB, the transcription model about 1.7 GB; 574 MB more for Japanese and Korean meetings; about 2.5 GB more for Qwen3-ASR or Cantonese meetings'],
          ['Graphics card', 'Not required, but it makes transcription much faster (see below)'],
        ]) },
        { id: 'install', h2: 'Install', body: ol([
          'Download and run <code>Shiyin-&lt;version&gt;-win-x64-Setup.exe</code> (on ARM PCs, such as Snapdragon, use the <code>win-arm64</code> one). It doesn’t need administrator rights and installs to <code>%LOCALAPPDATA%\\ShiyinApp</code>.',
          'The installer isn’t code-signed: when “Windows protected your PC” appears, click More info → Run anyway.',
          'With Smart App Control on, Windows blocks it outright; turn it off first in Windows Security → App &amp; browser control.',
        ]) + '<p>When a new version comes out, Shiyin asks whether to update.</p>' },
        { id: 'gpu', h2: 'GPU acceleration', body: ul([
          '<strong>NVIDIA</strong>: on x64 PCs with an NVIDIA graphics card, Shiyin downloads GPU acceleration automatically (about 685 MB) and transcribes on the GPU. A 40-minute meeting took about 8 minutes on an RTX 3060, versus about 30 minutes on the CPU alone. 4 GB or more of video memory and driver 527 or later are recommended.',
          '<strong>AMD</strong> (including Radeon integrated graphics): Shiyin downloads the Vulkan acceleration (about 20 MB) and transcribes on the GPU as well.',
          '<strong>Intel</strong>: the same download; the first transcription compares the GPU with the CPU on a short clip, and the GPU is used only if the results match and it’s faster.',
          'CPU-only transcription is slower and can take longer than the meeting on a laptop. If you can’t wait, set Settings → Transcription → Transcription to Quick recognition (much faster, less accurate). ARM PCs use the CPU only.',
        ]) },
        { id: 'differences', h2: 'Differences from the Mac version', body: ul([
          '<strong>Shortcuts</strong>: Ctrl instead of ⌘. From other apps, Ctrl+Alt+Shift+R starts or stops recording, +B bookmarks, +S takes a screenshot and +M pauses the microphone.',
          '<strong>System tray</strong> instead of the menu bar: closing the main window leaves Shiyin in the tray, and recording and transcription keep going. Windows 11 hides new icons under “^” on the taskbar.',
          '<strong>Computer audio</strong>: everything played on Windows’s default output device is recorded; switching the default device or unplugging headphones moves to the new device. Playing a recording in Shiyin while recording gets recorded too.',
          '<strong>Recognition</strong>: the live transcript and Quick recognition (in place of macOS’s built-in recognition) use SenseVoice; speaker identification uses sherpa-onnx, and voiceprints aren’t shared with the Mac version. Nemotron-3 isn’t available.',
          '<strong>Not available</strong>: live translation and the captions window, and adding action items to Reminders.',
          '<strong>Text recognition</strong>: text in PDF documents is read directly; scanned PDFs and photos use Windows text recognition, which needs the meeting language installed (Settings → Time &amp; language → Language &amp; region).',
          '<strong>Data</strong>: in <code>%LOCALAPPDATA%\\Shiyin</code>, with settings in <code>settings.json</code>; API keys are stored in Windows Credential Manager. Uninstalling doesn’t delete recordings or the database.',
          '<strong>.shiyin bundles</strong> can be imported on either platform.',
        ]) },
      ],
    },
  },

  {
    slug: 'troubleshooting',
    updated: '2026-11-30',
    zh: {
      title: '常見問題和疑難排解｜拾音指南',
      description: '拾音常見的狀況怎麼處理：第一次打開被擋、錄不到電腦聲音或自己的聲音、整理失敗、說話者分錯、專有名詞錯、轉錄太慢、兩場錄在一起，以及怎麼回報問題。',
      h1: '常見問題和疑難排解',
      lead: '遇到狀況先看這裡。沒解決的話，「輔助說明 → 回報問題…」告訴我們。',
      sections: [
        { id: 'blocked', h2: '第一次打開被擋下來', body: `<p>拾音沒有經過 Apple 公證。先按「完成」（不要按「丟到垃圾桶」），到「系統設定 → 隱私權與安全性」，往下捲到「安全性」按「強制打開」，再按一次「強制打開」並輸入密碼。只要做一次，見<a href="../getting-started/#install">安裝</a>。</p>` },
        { id: 'computer-audio', h2: '錄不到對方的聲音', body: ul([
          '錄音來源要選「麥克風＋電腦聲音（線上會議）」。',
          '錄不到電腦聲音時，錄音畫面會說明原因（例如沒有「錄製系統音訊」的權限）和怎麼修，照著打開權限就好。',
        ]) + win('zh', '拾音錄的是預設的輸出裝置。Teams 的喇叭指定了別的裝置、或藍牙耳機通話時聲音改送到「免持」裝置時會錄不到，把會議的喇叭設成跟 Windows 預設的輸出同一個。') },
        { id: 'own-voice', h2: '用 Safari 開 Google Meet，錄不到自己的聲音', body: `<p>Safari 會用 macOS 的回音消除佔住麥克風，這段時間其他 app 從同一支麥克風幾乎收不到聲音，這是 macOS 的限制；對方的聲音不受影響。改用 Chrome 開會，或讓會議和拾音用不同的麥克風（例如會議用耳機、拾音用內建麥克風）。</p>` },
        { id: 'bluetooth', h2: '現場會議收音很小', body: `<p>藍牙耳機連著時，系統可能自動改用耳機的麥克風。看錄音畫面音量條旁寫的是哪一支麥克風，點一下換成這台 Mac 的麥克風。</p>` },
        { id: 'summarize-failed', h2: '會議紀錄整理失敗', body: ul([
          '整理工具還沒登入（Claude Code、Codex、agy）時，失敗的提示上有登入的按鈕；登入後按「重新整理會議紀錄」。',
          'API key 錯了或額度用完，到「設定 → 整理工具」重新填 key、按「測試整理工具」。',
          '覺得太慢，在「設定 → 整理工具」的「模型」填比較快的模型。',
        ]) },
        { id: 'speakers', h2: '說話者分太少或分錯', body: `<p>「更多 → 重新處理 → 重新辨識說話者…」告訴拾音大約幾個人；某幾句分錯就按右鍵選「這句是誰說的」，同一個人被分成兩位就「合併到…」。見<a href="../transcription/#speakers-fix">分錯說話者時</a>。</p>` },
        { id: 'terms', h2: '人名、產品名一直轉錯', body: `<p>把正確的寫法加進側欄的「詞彙」，下一場就會參考；已經錯的用「用詞修正…」在逐字稿和紀錄裡一起改。用 macOS 內建辨識時不參考詞彙表，改回 Breeze ASR 25 或 Qwen3-ASR。見<a href="../transcription/#glossary">詞彙表</a>。</p>` },
        { id: 'slow', h2: '轉錄很慢', body: ul([
          '第一次要先下載模型（約 1.7 GB），下載好之前用 macOS 內建辨識。',
          '急著要的話，「設定 → 轉錄 → 正式轉錄」改成 macOS 內建（快很多，但不參考詞彙表）。',
          '好幾場排隊時，在想先看的那場按右鍵選「先轉錄這場」。',
        ]) + win('zh', '只用 CPU 時比較慢，有 NVIDIA、AMD 顯示卡會自動加速；或改成「快速辨識」。見 <a href="../windows/#gpu">Windows 版</a>。') },
        { id: 'two-meetings', h2: '忘了停，兩場錄在一起', body: `<p>在逐字稿裡第二場開始的那一句按右鍵，選「從這裡分成兩場…」。錄音、逐字稿、標記重點會從那裡切開，各自重新整理會議紀錄；30 天內可以從「更多」還原。線上會議結束時拾音也會倒數 60 秒後自動停止。</p>` },
        { id: 'report', h2: '回報問題', body: `<p>「輔助說明 → 回報問題…」會附上版本和環境（不含會議內容），按「在 GitHub 回報」用瀏覽器送出。也可以直接到 GitHub 的 Issues 留言。</p>` },
      ],
    },
    en: {
      title: 'FAQ and troubleshooting | Shiyin Guides',
      description: 'Fixes for common Shiyin issues: macOS blocking the first launch, missing computer audio or your own voice, failed notes, wrong speakers, misheard names, slow transcription, two meetings in one recording, and how to report a problem.',
      h1: 'FAQ and troubleshooting',
      lead: 'Start here when something goes wrong. If it’s still not solved, tell us with Help → Report a Problem….',
      sections: [
        { id: 'blocked', h2: 'macOS blocks the first launch', body: `<p>Shiyin isn’t notarized by Apple. Click Done (not Move to Trash), open System Settings → Privacy &amp; Security, scroll down to Security and click Open Anyway, then Open Anyway again and enter your password. You only do this once; see <a href="../getting-started/#install">Install</a>.</p>` },
        { id: 'computer-audio', h2: 'The other side isn’t recorded', body: ul([
          'Set the source to “Microphone + computer audio (online meetings)”.',
          'If computer audio can’t be recorded, the recording screen explains why (for example, the System Audio Recording permission is missing) and how to fix it.',
        ]) + win('en', 'Shiyin records the default output device. If Teams sends its audio to a different speaker, or Bluetooth headphones switch to the hands-free device during a call, set the meeting’s speaker to the same device as Windows’s default output.') },
        { id: 'own-voice', h2: 'My voice is missing with Google Meet in Safari', body: `<p>Safari holds the microphone for macOS echo cancellation, and while it does, other apps get almost nothing from the same microphone. This is a macOS limitation; the other participants are still recorded. Join in Chrome instead, or use different microphones for the meeting and Shiyin (for example a headset for the meeting and the built-in microphone for Shiyin).</p>` },
        { id: 'bluetooth', h2: 'In-person meetings sound very quiet', body: `<p>When Bluetooth headphones are connected, macOS may switch to their microphone. Check which microphone is shown next to the level meter on the recording screen and click it to switch to your Mac’s microphone.</p>` },
        { id: 'summarize-failed', h2: 'The notes couldn’t be written', body: ul([
          'If the summarizer isn’t signed in (Claude Code, Codex, agy), the error has a sign-in button; sign in, then click Summarize Again.',
          'If the API key is wrong or out of credit, enter it again in Settings → Summarizer and click Test.',
          'If it’s slow, enter a faster model under Model in Settings → Summarizer.',
        ]) },
        { id: 'speakers', h2: 'Too few or wrong speakers', body: `<p>Use More → Reprocess → Identify Speakers Again… and tell Shiyin roughly how many people there were. For a few wrong lines, right-click and choose Who Said This Line?; for one person split in two, use Merge Into…. See <a href="../transcription/#speakers-fix">Fixing speakers</a>.</p>` },
        { id: 'terms', h2: 'Names keep coming out wrong', body: `<p>Add the correct spelling to Glossary in the sidebar and the next meeting uses it; fix existing mistakes in the transcript and notes at once with Fix Wording…. macOS’s built-in recognition ignores the glossary, so switch back to Breeze ASR 25 or Qwen3-ASR. See <a href="../transcription/#glossary">Glossary</a>.</p>` },
        { id: 'slow', h2: 'Transcription is slow', body: ul([
          'The first time, the model (about 1.7 GB) has to download; until then macOS’s built-in recognition is used.',
          'In a hurry? Set Settings → Transcription → Transcription to macOS built-in (much faster, but it ignores the glossary).',
          'With several meetings in line, right-click the one you want first and choose Transcribe Next.',
        ]) + win('en', 'CPU-only transcription is slower; NVIDIA and AMD graphics cards are used automatically, or switch to Quick recognition. See <a href="../windows/#gpu">Windows</a>.') },
        { id: 'two-meetings', h2: 'I forgot to stop and two meetings ended up in one', body: `<p>Right-click the line in the transcript where the second meeting starts and choose Split Meeting Here…. The recording, transcript and bookmarks are split there, and each meeting gets its own notes; you can undo it from More within 30 days. Shiyin also stops recording 60 seconds after an online meeting ends.</p>` },
        { id: 'report', h2: 'Reporting a problem', body: `<p>Help → Report a Problem… includes the version and environment (no meeting content); click Report on GitHub to send it from your browser. You can also open an issue on GitHub directly.</p>` },
      ],
    },
  },
];

export const docBySlug = (slug) => DOCS.find((d) => d.slug === slug);

// 功能、參考頁的網址；日文還沒有，回傳英文那一頁
export function docPath(lang, slug) {
  const l = DOC_LANGS.includes(lang) ? lang : 'en';
  return `${content[l].prefix}/guides/${slug}/`;
}

// 教學文章的網址（guides.mjs 的六篇）
const articlePath = (lang, slug) => `${content[lang].prefix}/guides/${slug}/`;

// 側欄的項目：{ group, items: [{ key, href, label, english }] }；key 是 slug，目前這一頁照 key 比
export function sidebarGroups(lang) {
  const ui = DOCS_UI[lang];
  return DOC_GROUPS.map((g) => {
    if (g.id === 'articles') {
      return { id: g.id, label: ui.groups.articles, items: GUIDES.filter((x) => x[lang]).map((x) => ({ key: x.slug, href: articlePath(lang, x.slug), label: x[lang].h1 })) };
    }
    return {
      id: g.id, label: ui.groups[g.id],
      items: g.slugs.map((slug) => {
        const doc = docBySlug(slug);
        const l = DOC_LANGS.includes(lang) ? lang : 'en';
        return { key: slug, href: docPath(lang, slug), label: doc[l].h1, english: l !== lang };
      }),
    };
  }).filter((g) => g.items.length);
}

// 所有頁面照側欄的順序排（上一頁、下一頁用）
export const sidebarOrder = (lang) => sidebarGroups(lang).flatMap((g) => g.items.map((i) => ({ ...i, group: g.label })));

// 側欄的 HTML：電腦上一直在左邊（docs-side），手機上收成內容上面的下拉（docs-menu）
export function docsSidebar(lang, current) {
  const ui = DOCS_UI[lang];
  const list = sidebarGroups(lang).map((g) => `<div class="docs-group">
<p class="docs-group-label">${g.label}</p>
<ul>${g.items.map((i) => `<li><a href="${i.href}"${i.key === current ? ' aria-current="page"' : ''}${i.english ? ' hreflang="en" lang="en"' : ''}>${i.label}${i.english ? `<span class="docs-tag">${ui.english}</span>` : ''}</a></li>`).join('')}</ul>
</div>`).join('\n');
  const currentLabel = sidebarOrder(lang).find((i) => i.key === current)?.label ?? ui.h1;
  return `<nav class="docs-side" aria-label="${ui.menu}">
${list}
</nav>
<details class="docs-menu">
<summary><span class="docs-menu-label">${ui.menu}</span><span class="docs-menu-current">${currentLabel}</span></summary>
<nav aria-label="${ui.menu}">
${list}
</nav>
</details>`;
}

// 上一頁、下一頁
export function docsPager(lang, current) {
  const ui = DOCS_UI[lang];
  const order = sidebarOrder(lang);
  const i = order.findIndex((x) => x.key === current);
  if (i < 0) return '';
  const prev = order[i - 1];
  const next = order[i + 1];
  const link = (x, cls, label) => (x ? `<a class="${cls}" href="${x.href}"${x.english ? ' hreflang="en"' : ''}><span>${label}</span>${x.label}</a>` : '<span></span>');
  return `<nav class="docs-pager" aria-label="${ui.previous} / ${ui.next}">
${link(prev, 'prev', ui.previous)}
${link(next, 'next', ui.next)}
</nav>`;
}

// 這一頁的小標題（右邊的「這一頁」）
export function docsToc(lang, headings) {
  if (headings.length < 2) return '';
  const ui = DOCS_UI[lang];
  return `<nav class="docs-toc" aria-label="${ui.onThisPage}">
<p>${ui.onThisPage}</p>
<ul>${headings.map((h) => `<li><a href="#${h.id}">${h.text}</a></li>`).join('')}</ul>
</nav>`;
}

// 小標題加上錨點：<h2 id="…">標題<a class="anchor" href="#…">#</a></h2>
export const anchorHeading = (lang, id, text) => `<h2 id="${id}">${text}<a class="anchor" href="#${id}" aria-label="${DOCS_UI[lang].anchor}">#</a></h2>`;

// 教學文章的 h2 本來沒有 id：照順序補上 s1、s2…（原本有 id 的照舊），同時回傳目錄用的標題
export function anchorArticle(lang, html) {
  const headings = [];
  let n = 0;
  const out = html.replace(/<h2(\s[^>]*)?>([\s\S]*?)<\/h2>/g, (m, attrs = '', inner) => {
    n += 1;
    const existing = attrs.match(/\sid="([^"]+)"/);
    const id = existing ? existing[1] : `s${n}`;
    const text = inner.replace(/<[^>]+>/g, '').trim();
    headings.push({ id, text });
    return anchorHeading(lang, id, inner.trim());
  });
  return { html: out, headings };
}
