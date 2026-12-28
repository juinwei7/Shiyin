// 指南做成的說明文件（docs/website.md §19）：主題和小頁的內容（中文、英文），和面板、搜尋索引、上一頁下一頁的產生。
// 內容照 5.5.0 已經發布的功能寫；介面名稱照 app 的用詞（Resources/Localizable.xcstrings），app 改了這裡要跟著改。
// 頁面的版面在 pages.mjs 的 guidesIndexPage、topicPage、docPage、guidePage；搜尋在 docs-search.ts。
import { content, NOTARIZED } from './content.mjs';
import { GUIDES } from './guides.mjs';

// 功能、參考頁有中文、英文；日文先連到英文那一頁（§19）
export const DOC_LANGS = ['zh', 'en'];

// 雲端紀錄（R144）要伺服器開放才看得到：SHIYIN_CLOUD_RECORDS=1 才產生標了 unreleased 的段落和小頁（docs/website.md §21）
const RECORDS = process.env.SHIYIN_CLOUD_RECORDS === '1';

export const DOCS_UI = {
  zh: {
    articles: '教學文章',
    pageTitle: (...parts) => `${parts.join('｜')}｜拾音指南`,
    search: '搜尋指南',
    results: '搜尋結果',
    noResults: '找不到符合的頁面',
    crumbs: '你在這裡',
    more: (n) => `全部 ${n} 頁`,
    title: '指南｜拾音 Shiyin',
    description: '拾音每個功能的說明：錄音、轉錄、說話者、會議紀錄、提問、資料夾、分享和匯出、公司的伺服器、隱私、快捷鍵，以及用 Mac 做會議記錄的教學。',
    h1: '指南',
    lead: '拾音每個功能怎麼用、細節在哪裡設定，照主題分好；另外有用 Mac 做會議記錄的教學文章。',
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
    articles: 'Articles',
    pageTitle: (...parts) => `${parts.join(' – ')} | Shiyin Guides`,
    search: 'Search the guides',
    results: 'Search results',
    noResults: 'No matching pages',
    crumbs: 'You are here',
    more: (n) => `All ${n} pages`,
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
    articles: '記事',
    pageTitle: (...parts) => `${parts.join('｜')}｜拾音ガイド`,
    search: 'ガイドを検索',
    results: '検索結果',
    noResults: '一致するページがありません',
    crumbs: '現在の場所',
    more: (n) => `全 ${n} ページ`,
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

// 段落的材料：舊的一頁一個 slug、更新日期，每種語言的 sections（id、h2、body，可以加 shot：首頁用的那幾張截圖）。
// 實際的頁面在下面的 TOPICS：每個小頁用 from 指定拿哪幾段；段落裡「../舊的頁/#段落」的連結產生時換成新的網址
export const DOCS = [
  {
    slug: 'getting-started',
    updated: '2026-12-29',
    zh: {
      sections: [
        { id: 'requirements', h2: '系統需求', body: table(['項目', '需求'], [
          ['晶片', 'Apple Silicon（M1 以上）'],
          ['系統', 'macOS 26 以上'],
          ['記憶體', '8 GB 以上。轉錄加說話者辨識時最高約 2.9 GB，4 小時的會議也一樣'],
          ['磁碟空間', '轉錄模型約 1.7 GB（第一次使用時下載）；日文、韓文會議另外 574 MB，改用 Qwen3-ASR 或開廣東話會議另外約 2.5 GB；錄音轉錄完壓縮成 m4a，每小時約 10～30 MB'],
          ['網路', '第一次下載模型、整理會議紀錄、提問時需要；錄音、轉錄、說話者辨識都不需要'],
        ]) + `<p>Windows 版的需求寫在 <a href="../windows/">Windows 版</a>那一頁。</p>` },
        { id: 'install', h2: '安裝', body: ol(NOTARIZED ? [
          '從官網下載 <code>Shiyin-&lt;版本&gt;.dmg</code>，打開後把「拾音」拖到旁邊的「應用程式」。',
          '第一次打開時 macOS 會問「這是從網路下載的 app，確定要打開嗎？」，按「打開」就好。拾音經過 Apple 公證，不會被擋。',
        ] : [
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
        { id: 'summarizer', h2: '選整理工具', body: `<p>會議紀錄由你選的 AI 整理。送出去的是文字（逐字稿、筆記、詞彙表），錄音中有截圖時截圖也會一起送；錄音檔不會送出。</p>` + table(['整理工具', '費用', '要準備的'], [
          ['Claude Code', '用你的 Claude 訂閱', '安裝並登入 Claude Code（只有 Claude 桌面版的話，引導會給安裝指令）'],
          ['Codex', '用你的 ChatGPT 訂閱', '安裝並登入 Codex；只裝了 ChatGPT（Codex）桌面版也可以，拾音會用它附的 codex'],
          ['Antigravity', '用你的 Google 帳號（每週有用量額度）', '安裝並登入 agy CLI'],
          ['Anthropic、OpenAI、Gemini API', '依用量計費，一小時的會議通常不到台幣 10 元', 'API key'],
          ['OpenAI 相容 API', '看服務；本機的 Ollama、LM Studio 免費', 'Groq、OpenRouter 填網址和 key；Ollama、LM Studio 不用 key，整理也在這台 Mac 上'],
          ['拾音雲端', '免費註冊，每個月有整理的次數', '用 Google 或 Apple 帳號登入，不用 API key（見<a href="../account/#cloud">拾音雲端</a>）'],
          ['公司', '公司提供', '登入公司的伺服器（見<a href="../account/">帳號和公司的伺服器</a>）'],
          ['不整理', '免費', '只要逐字稿。之後想整理，在會議頁按「用拾音雲端整理」或「設定整理工具」'],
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
      sections: [
        { id: 'requirements', h2: 'Requirements', body: table(['Item', 'Requirement'], [
          ['Chip', 'Apple Silicon (M1 or later)'],
          ['System', 'macOS 26 or later'],
          ['Memory', '8 GB or more. Transcription with speaker identification peaks at about 2.9 GB, even for a 4-hour meeting'],
          ['Disk space', 'About 1.7 GB for the transcription model (downloaded the first time); 574 MB more for Japanese and Korean meetings, about 2.5 GB more for Qwen3-ASR or Cantonese meetings. Recordings are compressed to m4a after transcription, about 10–30 MB an hour'],
          ['Internet', 'Needed to download the models the first time, write notes and ask questions. Recording, transcription and speaker identification work offline'],
        ]) + `<p>Requirements for the Windows version are on the <a href="../windows/">Windows</a> page.</p>` },
        { id: 'install', h2: 'Install', body: ol(NOTARIZED ? [
          'Download <code>Shiyin-&lt;version&gt;.dmg</code> from the website, open it and drag Shiyin to Applications.',
          'The first time you open it, macOS asks whether to open an app downloaded from the internet: click Open. Shiyin is notarized by Apple, so it isn’t blocked.',
        ] : [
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
        { id: 'summarizer', h2: 'Choosing a summarizer', body: `<p>Meeting notes are written by the AI you choose. What’s sent is text (the transcript, your notes and the glossary), plus any screenshots you took during the meeting; the recording is never sent.</p>` + table(['Summarizer', 'Cost', 'What you need'], [
          ['Claude Code', 'Your Claude subscription', 'Claude Code installed and signed in (if you only have the Claude desktop app, the guide gives you the install command)'],
          ['Codex', 'Your ChatGPT subscription', 'Codex installed and signed in; the ChatGPT (Codex) desktop app alone works too, as Shiyin uses the codex that comes with it'],
          ['Antigravity', 'Your Google account (weekly usage limits)', 'The agy CLI installed and signed in'],
          ['Anthropic, OpenAI or Gemini API', 'Pay as you go, usually about US$0.30 or less for an hour-long meeting', 'An API key'],
          ['OpenAI-compatible API', 'Depends on the service; Ollama and LM Studio on your Mac are free', 'Groq or OpenRouter: an address and key. Ollama or LM Studio: no key, and summarizing stays on your Mac'],
          ['Shiyin Cloud', 'Free to sign up, with a monthly allowance of notes', 'Sign in with Google or Apple, no API key needed (see <a href="../account/#cloud">Shiyin Cloud</a>)'],
          ['Company', 'Provided by your company', 'Signed in to your company’s server (see <a href="../account/">Accounts and company servers</a>)'],
          ['Don’t summarize', 'Free', 'Just the transcript. To get notes later, click Write Notes with Shiyin Cloud or Set Up Summarizer on the meeting page'],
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
          '重要的地方按「標記重點」（⌘B）；人在別的 app 時按 ⌃⌥⌘B，選單列圖示會換成星號一下。',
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
          'Click Bookmark (⌘B) at important moments, or press ⌃⌥⌘B from any other app; the menu bar icon briefly turns into a star to confirm it.',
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
          '拖進視窗、按側欄下面的「匯入」選「匯入錄音或檔案…」（⌘O）、拖到 Dock 上的拾音圖示，或在 Finder 用「打開方式」。錄音檔拖到側欄的資料夾上，就匯入到那個資料夾。',
          '<strong>從網址匯入</strong>（⇧⌘O）：影片、音檔在網路上的話（例如課程、講座、公司內部的影片），按「匯入」選「從網址匯入…」貼上網址，或把瀏覽器的網址拖進視窗。拾音先顯示標題、長度，按「匯入」後只下載聲音再轉錄。只用在你有權使用的內容（自己的、公司內部的、取得授權的）；第一次用會先說明、要你同意。',
          '匯入時可以先選「大約幾個人」。一次匯入好幾場時一場一場轉錄。',
        ]) },
      ],
    },
    en: {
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
          'Drag files into the window, click Import at the bottom of the sidebar and choose Import Recordings or Files… (⌘O), drop them on Shiyin in the Dock, or use Open With in Finder. Drop a recording on a folder in the sidebar to import it into that folder.',
          '<strong>Import from URL</strong> (⇧⌘O): for video or audio online (a course, a talk, an internal company video), click Import, choose Import from URL… and paste the link, or drag the link from your browser into the window. Shiyin shows the title and length first; after you click Import it downloads only the audio and transcribes it. Only use content you have the right to use (your own, internal to your company, or licensed). The first time, Shiyin explains this and asks you to agree.',
          'You can choose “Roughly how many people” when importing. Several files are transcribed one at a time.',
        ]) },
      ],
    },
  },

  {
    slug: 'notes',
    updated: '2026-12-29',
    zh: {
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
        { id: 'summarizer', h2: '整理工具和送出去的內容', body: `<p>整理工具在「設定 → 整理工具」選（各種選項見<a href="../getting-started/#summarizer">開始使用</a>）。整理時送出去的是逐字稿文字、你的筆記、參考文件讀出來的文字、詞彙表、會議的基本資料，和會議中的截圖（Claude Code、Codex 和三家 API 連圖片一起送；OpenAI 相容 API 要在設定裡打開，不然只送畫面上的字），錄音檔不會送出。選「不整理」就只有逐字稿，會議內容都留在電腦上。細節見<a href="../privacy/">隱私和資料</a>。</p>` },
      ],
    },
    en: {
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
        { id: 'summarizer', h2: 'Summarizers and what’s sent', body: `<p>Choose a summarizer in Settings → Summarizer (the options are listed in <a href="../getting-started/#summarizer">Getting started</a>). The summarizer receives the transcript text, your notes, text from reference documents, the glossary, basic meeting details and the meeting’s screenshots (Claude Code, Codex and the three APIs get the images themselves; an OpenAI-compatible API gets them only if you turn that on in Settings, otherwise just the text on screen), never the recording. Choose Don’t summarize and you get just the transcript, and nothing from the meeting leaves your computer. See <a href="../privacy/">Privacy and data</a>.</p>` },
      ],
    },
  },

  {
    slug: 'ask',
    updated: '2026-11-30',
    zh: {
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
        { id: 'ai-tools', h2: '在 Claude Code、Codex 裡問', body: `<p>打開「讓 AI 工具讀取會議」之後，可以在 Claude Code、Codex、Claude Desktop、Cursor（Grok Build）、GitHub Copilot 這類 AI 工具裡直接問你的會議，回答附上會議和時間點的連結。設定方法見<a href="../share-export/#mcp">分享和匯出</a>。</p>` },
      ],
    },
    en: {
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
        { id: 'ai-tools', h2: 'Ask from Claude Code or Codex', body: `<p>Turn on “Let AI tools read meetings” and you can ask about your meetings in AI tools like Claude Code, Codex, Claude Desktop, Cursor (Grok Build) and GitHub Copilot; answers link to the meeting and the moment. See <a href="../share-export/#mcp">Sharing and export</a> to set it up.</p>` },
      ],
    },
  },

  {
    slug: 'organize',
    updated: '2026-12-01',
    zh: {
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
          '展開的會議還在處理時，標題下面多一行狀態：錄音中（前面有紅點）、排隊中、轉錄中（寫到百分之幾）、整理中，失敗了也會寫出來；做完就只剩標題。',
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
          'While a meeting in an open folder is still being worked on, a status line appears under its title: Recording (with a red dot), Queued, Transcribing (with the percentage) or Summarizing, and failures are shown too. Once it’s done, only the title is left.',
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
      sections: [
        { id: 'export', h2: '匯出', body: `<p>按右上角的「匯出」（⌘E）：</p>` + table(['項目', '格式'], [
          ['會議紀錄', 'Markdown、PDF、Word；也可以複製成保留格式的文字（貼到 Word、Notion、郵件）、Markdown、純文字'],
          ['心智圖', 'PNG、PDF、SVG；也可以直接複製成圖片'],
          ['逐字稿', 'txt、Markdown、srt、vtt、Word（可選要不要時間點和說話者；外語會議可以附上翻譯）'],
          ['錄音', 'm4a、wav'],
          ['整場會議', '.shiyin 封包'],
        ]) + '<p>「匯出」旁邊的箭頭可以直接複製會議紀錄或心智圖的圖片。匯出時也可以用 AirDrop、Mail、訊息分享。匯出錄音、整場會議時看得到完成的百分比，可以中途取消。</p>' },
        { id: 'bundle', h2: '整場會議（.shiyin）', body: `<p>.shiyin 封包帶著錄音、逐字稿、說話者、會議紀錄、筆記、重點、參考文件和會議中的畫面，對方有拾音的話雙擊就能匯入成自己的一份。聲紋不會放進封包。Mac、Windows 和 iPhone 版可以互相匯入。</p>` },
        { id: 'share', h2: '透過公司的伺服器分享', body: `<p>登入公司的伺服器、公司開了分享功能時，會議標題旁的「分享」可以：</p>` + ul([
          '<strong>傳給同事</strong>：輸入同事的信箱，對方的拾音側欄會出現「與我分享」，點「匯入」就是他自己的一份；有設定寄信時對方也會收到通知信。',
          '<strong>建立連結</strong>：選誰打得開（預設是公司裡登入的人），對方用瀏覽器看網頁版，或在拾音的「匯入」選「從網址匯入…」貼上網址。',
          '選要帶的內容（錄音、你的筆記、參考文件）和有效期限；之後可以加人、移除人、改期限、「更新內容」（改過會議後重新上傳，名單和連結不變），或「停止分享…」。',
          '分享的會議存在公司的伺服器，直到你停止分享或到期。',
        ]) },
        { id: 'email', h2: '用 email 寄出', body: `<p>沒有公司的伺服器、或要寄給公司以外的人時，在分享視窗選「用 email 寄出…」，勾要附的檔案（會議紀錄 PDF、Word，或整場會議 .shiyin），按「寫 email…」。拾音做好附件，打開你的郵件 app 的新郵件，收件人自己填、自己按寄出，不經過任何伺服器。附件超過 20 MB 時會先提醒你。</p>` },
        { id: 'mcp', h2: '讓 AI 工具讀取會議（MCP）', body: ul([
          '「設定 → AI 工具」打開「讓 AI 工具讀取會議」，在「加到 AI 工具」找到你用的工具按「加入」：Claude Code、Codex、Claude Desktop、Cursor（Grok Build）、GitHub Copilot、LM Studio、Antigravity（只列出電腦上有的）。不用了按那一列的「⋯」選「從…移除」。清單裡沒有的工具用「其他工具」的「複製」，自己貼到那個工具的設定裡。拾音不用開著。',
          '加好之後在 AI 工具裡直接問，例如「列出我這週的會議」「上週所有會議的待辦有哪些」「找出提到預算的會議，整理成一段給主管」；也可以跟其他工具一起用（把待辦開成工單、寫週報）。',
          '回答裡的會議連結點了會打開拾音、跳到那個時間點。',
          '預設只能讀；在「AI 工具可以做的事」選「可以修改」，AI 工具也能幫你改會議紀錄（例如回答待確認）、標題、說話者的名字、取代聽錯的字，選「可以修改和刪除」還能把會議移到垃圾桶（30 天內可以還原）。垃圾桶裡、正在錄的會議讀不到。讀到的內容會交給那個 AI 工具處理，跟整理會議紀錄一樣會離開這台電腦；關掉開關就讀不到了。公司的伺服器可以關掉這個功能。',
        ]) },
      ],
    },
    en: {
      sections: [
        { id: 'export', h2: 'Export', body: `<p>Click Export at the top right (⌘E):</p>` + table(['Item', 'Formats'], [
          ['Meeting notes', 'Markdown, PDF, Word; or copy as formatted text (for Word, Notion or email), Markdown or plain text'],
          ['Mind map', 'PNG, PDF, SVG; or copy as an image'],
          ['Transcript', 'txt, Markdown, srt, vtt, Word (with or without timestamps and speakers; meetings in other languages can include the translation)'],
          ['Recording', 'm4a, wav'],
          ['Whole meeting', '.shiyin bundle'],
        ]) + '<p>The arrow next to Export copies the notes or the mind map image directly. You can also share with AirDrop, Mail or Messages when exporting. Exporting a recording or a whole meeting shows its progress and can be canceled.</p>' },
        { id: 'bundle', h2: 'Whole meeting (.shiyin)', body: `<p>A .shiyin bundle carries the recording, transcript, speakers, notes, your own notes, bookmarks, reference documents and meeting screenshots. Anyone with Shiyin can double-click it to import their own copy. Voiceprints aren’t included. Bundles work between the Mac, Windows and iPhone versions.</p>` },
        { id: 'share', h2: 'Sharing through your company server', body: `<p>When you’re signed in to your company’s server and it has sharing turned on, Share next to the meeting title lets you:</p>` + ul([
          '<strong>Send to colleagues</strong>: enter their email addresses. The meeting appears under Shared with Me in their sidebar, and Import gives them their own copy. If the server sends email, they get a notification too.',
          '<strong>Create Link</strong>: choose who can open it (by default, people signed in at your company). They can view it in a browser, or paste the address into Import from URL… (under Import) in Shiyin.',
          'Choose what to include (the recording, your notes, reference documents) and when it expires. Later you can add or remove people, change the expiry, Update (upload again after editing the meeting; the list and link stay the same) or Stop Sharing….',
          'Shared meetings are stored on your company’s server until you stop sharing or they expire.',
        ]) },
        { id: 'email', h2: 'Send by email', body: `<p>Without a company server, or for people outside your company, choose Send by Email… in the share window, pick the attachments (notes as PDF or Word, or the whole meeting as .shiyin) and click Write Email…. Shiyin prepares the attachments and opens a new message in your mail app; you add the recipients and send it yourself, without going through any server. Shiyin warns you when the attachments add up to more than 20 MB.</p>` },
        { id: 'mcp', h2: 'Let AI tools read your meetings (MCP)', body: ul([
          'Turn on “Let AI tools read meetings” in Settings → AI Tools, then under “Add to AI tools” click Add next to the tool you use: Claude Code, Codex, Claude Desktop, Cursor (Grok Build), GitHub Copilot, LM Studio or Antigravity (only tools on your computer are listed). To take it out later, click ⋯ on that row and choose Remove from…. For a tool that isn’t listed, use Copy under “Other tools” and paste the settings into that tool yourself. Shiyin doesn’t need to be open.',
          'Then ask in the AI tool: “List my meetings this week”, “What were the action items from last week’s meetings?”, “Find the meetings that mention the budget and summarize them for my manager”. It works alongside the tool’s other abilities, like filing action items as tickets or drafting a weekly report.',
          'Meeting links in the answers open Shiyin at that moment.',
          'By default AI tools can only read. Choose “Can edit” under “What AI tools can do” and they can also edit notes (for example, answer review questions), titles and speaker names, and replace misheard words; “Can edit and delete” also lets them move meetings to the Trash (restorable for 30 days). They can’t see meetings in the Trash or still being recorded. What they read is handled by that AI tool and leaves your computer, just like summarizing; turn the switch off and they can’t read anything. Your company’s server can turn this feature off.',
        ]) },
      ],
    },
  },

  {
    slug: 'account',
    updated: '2026-12-29',
    zh: {
      sections: [
        { id: 'cloud', h2: '拾音雲端', body: ul([
          '到「設定 → 帳號」，在「拾音雲端」按「登入」，用 Google 或 Apple 帳號登入，瀏覽器登入完回到拾音。第一次打開拾音的引導也有這一步。',
          '登入後先選轉錄放哪裡：預設照舊在這台電腦，也可以改用拾音雲端（電腦不用自己跑模型）；之後在「設定 → 帳號」隨時可以改。',
          '整理工具多一個「拾音雲端」，選了就不用自己準備 Claude、Codex 或 API key。',
          '「設定 → 帳號」看得到方案、這個月用了多少（雲端轉錄的分鐘、整理的次數）和哪天重算。',
          '額度用完或錄音比方案的單場上限長時，會議頁會說明，可以改在這台電腦轉錄、改用其他整理工具，或升級方案；本機的功能都不受影響。',
          '升級：在官網的<a href="/pricing/#cloud">方案頁</a>或 iPhone 的拾音裡訂閱，用同一個帳號登入，Mac、Windows、iPhone 都套用。各方案的額度也在方案頁。',
          '送出什麼：只有選了用拾音雲端轉錄、整理時，錄音（轉完就刪）和逐字稿的文字才送到我們在臺灣的伺服器，詳見<a href="/privacy/#cloud">隱私權政策</a>。',
          '登出後拾音跟原本完全一樣。要刪除帳號，按「設定 → 帳號」的「管理帳號…」，在打開的網頁刪除。',
        ]) },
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
        { id: 'policy', h2: '公司的規定：資料保留和浮水印', body: `<p>公司可以在伺服器的後台訂幾條規定，登入後拾音自動照做。規定列在「設定 → 帳號」的「公司規定」；登出公司的伺服器後就不再套用。</p>` + ul([
          '<strong>錄音保留</strong>：公司規定錄音留幾天時，超過的會議只刪掉錄音檔，逐字稿、會議紀錄和筆記都留著，會議頁不再有播放器。',
          '<strong>會議保留</strong>：超過天數的會議移到垃圾桶。',
          '拾音打開時檢查一次，之後每 6 小時一次；正在錄音、還在轉錄的會議不動。',
          '錄音 3 天內會被刪的會議，會議頁上面有一行提示，旁邊的「匯出錄音…」可以先把錄音存下來。',
          '<strong>匯出浮水印</strong>：公司打開時，匯出的 PDF、Word（會議紀錄、逐字稿）會加上浮水印：PDF 是每一頁頁尾的一行字，公司要的話再加淡淡的斜字；Word 是每一頁的頁首和頁尾。內容照公司的範本，有公司名稱、你的名字和信箱、匯出的時間。匯出視窗選到 PDF、Word 時會先告訴你。',
          '公司有放標誌時，「設定 → 帳號」的伺服器那一列顯示公司的標誌和名稱。',
        ]) },
        { id: 'records', unreleased: true, h2: '雲端紀錄：在其他電腦和手機上看自己的會議', body: `<p>公司的伺服器開了「雲端紀錄」時，「設定 → 帳號」多一段「雲端紀錄」。打開「把會議存到雲端」後，你的會議（含錄音）加密存在公司的伺服器；在另一台電腦登入同一個帳號、也打開雲端紀錄，會議就會出現在那一台。預設是關的。</p>` + ul([
          '<strong>第一次打開</strong>會問這台電腦現有的會議要「全部存上去」還是「只存之後的」。之後個別的會議可以在「⋯」或右鍵選「存到雲端」「不再同步這場…」。',
          '<strong>存什麼</strong>：會議的資訊、逐字稿、說話者的名字、會議紀錄、我的筆記、重點標記、參考文件和畫面、所在的資料夾，還有壓縮過的錄音（一小時約 14 MB，麥克風＋電腦聲音的約 29 MB）。聲紋、認識的人、設定、範本、詞彙表、API key 不會存上去。',
          '<strong>每台都能改</strong>：新增、改標題、改逐字稿和紀錄、換資料夾、移到垃圾桶，其他電腦幾分鐘內跟著變（打開拾音時、之後每 5 分鐘、改了之後約 30 秒）。錄音中、還在轉錄或整理的會議做完才上傳；只改文字時不重傳錄音。',
          '<strong>兩台同時改到同一場</strong>：會議頁上面會提示「這場在另一台裝置也改過」，選「用另一台的」「保留這台的」或「兩份都留」；選之前兩邊都不動。',
          '<strong>手機、平板</strong>：用瀏覽器打開公司伺服器的網頁版，用同一個帳號登入，可以看會議紀錄和逐字稿、搜尋、播錄音。網頁版只能看，要改請在電腦上的拾音改。',
          '<strong>關掉或登出</strong>：不再同步，這台電腦和雲端上的會議都留著。要清掉雲端上的，按「刪除雲端上的紀錄…」，這台電腦的會議不會刪。',
          '<strong>公司看得到什麼</strong>：管理者只看得到你存了幾場、佔多少空間、最後同步的時間，看不到標題和內容。公司有資料保留的規定時，雲端上的紀錄也照著保留。',
        ]) },
        { id: 'privacy', h2: '公司看得到什麼', body: ul([
          '錄音送到公司自己的伺服器轉錄，轉完就刪。公司的伺服器自己轉錄時，錄音不經過其他雲端服務。',
          '公司把轉錄交給外部的服務時（OpenAI、Google Gemini，或公司自架的轉錄服務），「設定 → 帳號」的隱私說明會寫出來：錄音先送到公司的伺服器，再由伺服器切成小段送到哪個服務、哪個模型，轉完就刪。沒有這一句，就是在公司的伺服器上轉錄。',
          '選公司整理時，逐字稿送到公司的伺服器，由公司選的模型整理（公司機房裡的模型，或公司接的 AI 服務）。',
          '說話者在這台 Mac 辨識，聲紋不會上傳。登入的資料存在鑰匙圈。',
          '公司的後台只看得到用量的數字（幾分鐘、幾次），看不到會議內容。你分享的會議存在公司的伺服器，直到你停止分享或到期。',
        ]) + win('zh', '說話者交給伺服器辨識，聲紋傳回來只存在這台電腦；登入的資料存在認證管理員。') },
        { id: 'for-companies', h2: '想在公司導入', body: `<p>伺服器裝在公司自己的主機（Docker），有管理後台（員工、邀請、用量、稽核紀錄）。說明在<a href="/enterprise/">企業版</a>那一頁，想導入可以寫信到 <a href="mailto:${'shiyin@weibuilds.com'}">shiyin@weibuilds.com</a>。</p>` },
      ],
    },
    en: {
      sections: [
        { id: 'cloud', h2: 'Shiyin Cloud', body: ul([
          'Open Settings → Account and click Sign In next to Shiyin Cloud, then sign in with your Google or Apple account in the browser and you’re back in Shiyin. The welcome guide has this step too.',
          'After signing in, choose where transcription happens: on this computer as before (the default), or on Shiyin Cloud so your computer doesn’t run the model. You can change it any time in Settings → Account.',
          'Shiyin Cloud also appears as a summarizer, so you don’t need Claude, Codex or an API key of your own.',
          'Settings → Account shows your plan, how much you’ve used this month (cloud transcription minutes and notes) and when it resets.',
          'When the allowance runs out or a recording is longer than your plan allows, the meeting page explains it: transcribe on this computer instead, pick another summarizer, or upgrade. Everything local keeps working.',
          'Upgrading: subscribe on the <a href="/en/pricing/#cloud">Pricing</a> page or in Shiyin on iPhone, and sign in with the same account; the plan applies on Mac, Windows and iPhone. Each plan’s allowance is on the Pricing page too.',
          'What is sent: only when you choose Shiyin Cloud for transcription or notes do the recording (deleted once transcribed) and the transcript text go to our servers in Taiwan. See the <a href="/en/privacy/#cloud">Privacy Policy</a>.',
          'Sign out and Shiyin works exactly as before. To delete your account, click Manage Account… in Settings → Account and delete it on the page that opens.',
        ]) },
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
        { id: 'policy', h2: 'Company policies: retention and watermarks', body: `<p>Your company can set a few policies in the server’s admin console, and Shiyin follows them once you sign in. They’re listed under Company policies in Settings → Account, and stop applying when you sign out of the company server.</p>` + ul([
          '<strong>Recording retention</strong>: when the company keeps recordings for a set number of days, older meetings lose only their audio file. The transcript, notes and your own notes stay, and the meeting page no longer has a player.',
          '<strong>Meeting retention</strong>: meetings older than the limit are moved to the trash.',
          'Shiyin checks when it opens and every 6 hours after that. Meetings that are being recorded or transcribed are left alone.',
          'When a recording will be deleted within 3 days, the meeting page shows a notice at the top, with Export Recording… next to it so you can save the audio first.',
          '<strong>Export watermark</strong>: when the company turns this on, PDF and Word exports (notes and transcripts) carry a watermark: a line in the footer of every PDF page, plus faint diagonal text if the company wants it, and a line in the header and footer of every Word page. The text follows the company’s template, with the company name, your name and email, and the export time. The export window tells you when you pick PDF or Word.',
          'If the company has set a logo, the server row in Settings → Account shows the company’s logo and name.',
        ]) },
        { id: 'records', unreleased: true, h2: 'Cloud records: your meetings on other computers and your phone', body: `<p>When your company’s server has Cloud records turned on, Settings → Account gains a Cloud records section. Turn on “Store meetings in the cloud” and your meetings (with audio) are stored encrypted on the company server; sign in with the same account on another computer, turn Cloud records on there too, and the meetings appear on that computer. It’s off by default.</p>` + ul([
          '<strong>The first time</strong> you turn it on, Shiyin asks whether to Store All the meetings already on this computer or Only New Meetings. Later, use “⋯” or the context menu on a meeting to choose Store in the Cloud or Stop Syncing This Meeting….',
          '<strong>What’s stored</strong>: meeting details, the transcript, speaker names, notes, My notes, bookmarks, reference documents and screenshots, the folder it’s in, and compressed audio (about 14 MB per hour, about 29 MB for microphone + computer audio). Voiceprints, people Shiyin knows, settings, templates, the glossary and API keys are not stored.',
          '<strong>Edit on any computer</strong>: add meetings, rename them, edit the transcript and notes, move them between folders or to the trash, and your other computers follow within minutes (when Shiyin opens, every 5 minutes after that, and about 30 seconds after a change). Meetings that are still being recorded, transcribed or summarized are uploaded when they’re done; text-only changes don’t upload the audio again.',
          '<strong>The same meeting changed on two computers</strong>: the meeting page shows “This meeting was also changed on another device.” Choose Use the Other Device’s, keep this computer’s, or Keep Both; nothing changes on either side until you choose.',
          '<strong>Phone or tablet</strong>: open the company server’s web version in a browser and sign in with the same account to read notes and transcripts, search, and play recordings. The web version is read-only; make changes in Shiyin on a computer.',
          '<strong>Turning it off or signing out</strong>: syncing stops, and the meetings stay both on this computer and in the cloud. To clear the cloud copy, click Delete Cloud Records…; the meetings on this computer aren’t deleted.',
          '<strong>What your company can see</strong>: admins see only how many meetings you’ve stored, how much space they use and when you last synced, never titles or content. If the company has a retention policy, it applies to cloud records too.',
        ]) },
        { id: 'privacy', h2: 'What your company can see', body: ul([
          'Recordings go to your company’s own server for transcription and are deleted afterwards. When the server transcribes them itself, they don’t pass through any other cloud service.',
          'If your company hands transcription to an outside service (OpenAI, Google Gemini, or a transcription service it hosts itself), the privacy note in Settings → Account says so: recordings go to the company server, which sends them in short pieces to the named service and model, and are deleted afterwards. Without that sentence, the server does the transcription itself.',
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
    updated: '2026-12-29',
    zh: {
      sections: [
        { id: 'where', h2: '資料存在哪裡', body: `<p>錄音、逐字稿、資料庫和模型都在 <code>~/Library/Application Support/Shiyin</code>（只有你的帳號讀得到，不會被 iCloud 同步）。</p>` + win('zh', '資料在 <code>%LOCALAPPDATA%\\Shiyin</code>（只有這個 Windows 使用者讀得到）；解除安裝不會刪掉錄音和資料庫。') },
        { id: 'flow', h2: '什麼留在電腦、什麼送出去', body: table(['項目', '去向'], [
          ['錄音、即時逐字稿、正式轉錄、說話者辨識', '完全在本機，不連網'],
          ['即時翻譯', 'macOS 內建的翻譯，在這台 Mac 上'],
          ['整理、回答待確認、提問、猜說話者', '逐字稿文字、你的筆記、參考文件讀出來的文字（原始檔不送）、詞彙表、會議基本資料和會議中的截圖送到你選的整理工具（Anthropic、OpenAI、Google，或 OpenAI 相容 API 填的網址）。問所有會議時只送找到的相關片段。錄音檔不會送出'],
          ['讓 AI 工具讀取會議（打開了才有）', '你在 AI 工具裡問到的會議內容交給那個工具處理；預設只能讀，你允許了才能修改、刪除'],
          ['聲紋', '說話者的聲音特徵（一組數字，不是錄音）只存在本機，不上傳、不放進 .shiyin 封包；設定 → 說話者可以刪除或關閉'],
          ['公司的伺服器（登入了才有）', '見<a href="../account/#privacy">帳號和公司的伺服器</a>'],
          ['API key', '存在 macOS 鑰匙圈，不寫進檔案或 log'],
        ]) },
        { id: 'usage', h2: '匿名使用統計', body: `<p>每天送一份給拾音的開發者：版本、系統、錄音和轉錄的分鐘數、用了哪些功能、整理工具和帳號的設定（只有種類）、失敗的次數和種類，加上一個隨機的匿名 ID。不含會議標題、逐字稿、會議紀錄、人名、聲紋、伺服器網址、公司名稱或任何檔案。「設定 → 一般」可以關掉。</p>` },
        { id: 'report', h2: '回報問題', body: `<p>「輔助說明 → 回報問題…」只在你按「在 GitHub 回報」時用瀏覽器打開 GitHub，內容你看過、自己送出：版本、環境、錯誤的種類，不含會議內容、檔名、API key、伺服器網址或帳號。</p>` },
        { id: 'offline', h2: '完全離線', body: ul([
          '整理工具選「不整理」，並關掉匿名使用統計：除了每天到 GitHub 看一次有沒有新版，其他都不連網（第一次要先下載模型）。',
          '整理工具選 OpenAI 相容 API、填本機的 Ollama 或 LM Studio：整理也在這台電腦上，內容不會離開電腦。',
        ]) },
      ],
    },
    en: {
      sections: [
        { id: 'where', h2: 'Where your data is', body: `<p>Recordings, transcripts, the database and models are in <code>~/Library/Application Support/Shiyin</code> (readable only by your account and never synced to iCloud).</p>` + win('en', 'Data is in <code>%LOCALAPPDATA%\\Shiyin</code> (readable only by your Windows user); uninstalling doesn’t delete recordings or the database.') },
        { id: 'flow', h2: 'What stays and what’s sent', body: table(['Item', 'Where it goes'], [
          ['Recording, live transcript, final transcription, speaker identification', 'Entirely on your computer, offline'],
          ['Live translation', 'macOS’s built-in translation, on your Mac'],
          ['Notes, To confirm answers, Ask, speaker name suggestions', 'Transcript text, your notes, text from reference documents (not the files), the glossary, basic meeting details and the meeting’s screenshots go to the summarizer you chose (Anthropic, OpenAI, Google, or the address of an OpenAI-compatible API). Asking all meetings sends only the relevant excerpts. The recording is never sent'],
          ['Let AI tools read meetings (only if turned on)', 'The meeting content you ask about is handled by that AI tool; read-only unless you allow editing and deleting'],
          ['Voiceprints', 'Voice features (a set of numbers, not recordings) stay on your computer, aren’t uploaded and aren’t included in .shiyin bundles; delete or turn them off in Settings → Speakers'],
          ['Company server (only when signed in)', 'See <a href="../account/#privacy">Accounts and company servers</a>'],
          ['API keys', 'Stored in the macOS keychain, never in files or logs'],
        ]) },
        { id: 'usage', h2: 'Anonymous usage statistics', body: `<p>Once a day Shiyin sends its developer the version, system, minutes recorded and transcribed, which features were used, the summarizer and account settings (kinds only), and how many things failed and how, with a random anonymous ID. No meeting titles, transcripts, notes, names, voiceprints, server addresses, company names or files. Turn it off in Settings → General.</p>` },
        { id: 'report', h2: 'Reporting a problem', body: `<p>Help → Report a Problem… opens GitHub in your browser only when you click Report on GitHub, and you see and send the content yourself: the version, environment and the kind of error, with no meeting content, file names, API keys, server addresses or accounts.</p>` },
        { id: 'offline', h2: 'Fully offline', body: ul([
          'Set the summarizer to Don’t summarize and turn off usage statistics: apart from a daily check for new versions on GitHub, nothing goes online (after the first model download).',
          'Use an OpenAI-compatible API pointed at Ollama or LM Studio on your computer: notes are written locally too, and nothing leaves your computer.',
        ]) },
      ],
    },
  },

  {
    slug: 'shortcuts',
    updated: '2026-11-30',
    zh: {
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
          ['⇧⌘O', '從網址匯入'],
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
          ['⇧⌘O', 'Import from URL'],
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
    updated: '2026-12-29',
    zh: {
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
          '只用 CPU 時比較慢，筆電可能比會議本身還久。還要轉 15 分鐘以上時，會議頁會問要不要改用<a href="../account/#cloud">拾音雲端</a>轉錄，通常幾分鐘就好（方案收得下這場會議才會問；沒確認之前照樣在這台電腦轉）。也可以把「設定 → 轉錄 → 正式轉錄」改成「快速辨識」（快很多但比較不準）。ARM 的電腦只用 CPU。',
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
          'CPU-only transcription is slower and can take longer than the meeting on a laptop. When more than 15 minutes are left, the meeting page offers to transcribe with <a href="../account/#cloud">Shiyin Cloud</a> instead, which usually takes a few minutes (only when your plan can take the meeting; your computer keeps transcribing until you confirm). You can also set Settings → Transcription → Transcription to Quick recognition (much faster, less accurate). ARM PCs use the CPU only.',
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
    // iPhone 版（docs/website.md §22.5）：介面名稱照 iPhone 版的 Localizable.xcstrings
    slug: 'iphone',
    updated: '2026-12-07',
    zh: {
      sections: [
        { id: 'requirements', h2: '需求', body: table(['項目', '需求'], [
          ['裝置', 'iPhone，iOS 26 以上（沒有 iPad 版）'],
          ['網路', '錄音、即時逐字稿不用；正式轉錄、整理要連到伺服器'],
          ['帳號', '拾音雲端（Google 或 Apple 帳號），或公司的拾音伺服器'],
          ['費用', '免費下載；拾音雲端的免費方案每月 120 分鐘轉錄、10 次整理'],
        ]) },
        { id: 'install', h2: '下載和第一次打開', body: ol([
          '在 App Store 搜尋「拾音」，或從<a href="/iphone/">官網的 iPhone 頁</a>下載。',
          '第一次打開時允許麥克風（錄音）和語音辨識（錄音中的即時逐字稿，在 iPhone 上做）。',
          '按會議清單下面的錄音鍵就能開始錄。還沒登入也能錄，登入後會自動接著轉錄。',
        ]) },
        { id: 'sign-in', h2: '登入', body: '<p>到「設定 → 帳號」：</p>' + ul([
          '<strong>拾音雲端</strong>：按「登入」，用 Google 或 Apple 帳號登入。',
          '<strong>公司的伺服器</strong>：公司架了拾音伺服器時，填公司給的網址登入，或打開公司給的加入連結（例如掃 QR code）。轉錄、整理照公司的設定。',
        ]) + '<p>同時只能登入一個。</p>' },
        { id: 'cloud-processing', h2: '雲端處理', body: '<p>登入後，拾音會先問「要用拾音雲端轉錄、整理嗎？」（公司的伺服器會寫公司的名字）：</p>' + ul([
          '<strong>打開雲端處理</strong>：錄完的會議自動上傳轉錄、分出說話者、整理成會議紀錄，也可以提問、分享。',
          '<strong>先不要</strong>：錄音、即時逐字稿照常，但什麼都不送，會議停在「雲端處理關著」。之後在會議頁按「打開雲端處理」，或到設定首頁打開「雲端處理」，就馬上接著做。',
        ]) + '<p>「雲端處理」的開關在設定首頁，隨時可以關。關掉時錄音、逐字稿和問題都不會送到伺服器；iCloud 同步另外設定。</p>' },
        { id: 'record', h2: '錄音', body: '<p>按錄音鍵開始。錄音中可以鎖定螢幕、切到別的 app，拾音照樣錄；鎖定畫面和動態島的即時動態看得到錄了多久。</p>' },
        { id: 'during', h2: '錄音中', body: '<p>錄音畫面中間可以切換：</p>' + ul([
          '<strong>即時逐字稿</strong>：邊講邊出字，用 iPhone 內建的辨識，在手機上做。',
          '<strong>我的筆記</strong>：每一行自動記下錄音的時間，整理時一起參考。',
          '<strong>提問</strong>：問到目前為止說了什麼，點回答的出處跳回那一句（要打開雲端處理）。',
        ]) + '<p>錄音畫面也可以標記重點、拍下投影片或白板，照片會放進這場會議。</p>' },
        { id: 'shortcuts', h2: '小工具和捷徑', body: ul([
          '<strong>小工具</strong>：主畫面的「一鍵錄音」「待辦事項」，鎖定畫面的錄音鍵。',
          '<strong>控制中心、動作按鈕</strong>：加入「開始錄音」，一按就錄，不用打開 app。',
          '<strong>長按 app 圖示</strong>：「開始錄音」「傳送意見反應」。',
          '<strong>Siri 和捷徑</strong>：說「用拾音錄音」，或在捷徑 app 裡用「開始錄音」「停止錄音」「標記重點」。',
        ]) },
        { id: 'share-in', h2: '從語音備忘錄和其他 app 分享進來', body: ol([
          '在語音備忘錄點一則錄音，按「⋯」→「分享」。',
          '選「拾音」（第一排沒有時，往右滑到「更多」）。',
          '拾音打開匯入的畫面，確認日期、標題後匯入，接著就會轉錄。',
        ]) + '<p>LINE、郵件裡的錄音和影片也一樣，用「分享」給拾音。會議日期用錄音原本的時間，語音備忘錄的錄音名稱會帶進標題。很長的錄音，語音備忘錄要先處理一會兒才會打開拾音。</p>' },
        { id: 'files', h2: '從檔案、照片匯入', body: ul([
          '<strong>檔案</strong>：會議清單的「＋」→ 從「檔案」選錄音、影片，或 srt、vtt、txt 逐字稿。',
          '<strong>照片</strong>：從「照片」選影片。',
          '<strong>.shiyin 封包</strong>：別台拾音（Mac、Windows、iPhone）匯出的整場會議，錄音、逐字稿、說話者和會議紀錄一起帶進來。',
        ]) },
        { id: 'plans', h2: '拾音雲端的額度', body: table(['', 'Free', 'Standard', 'Pro'], [
          ['雲端轉錄', '每月 120 分鐘', '每月 15 小時', '每月 42 小時'],
          ['一場最長', '1 小時', '2 小時', '4 小時'],
          ['雲端整理', '每月 10 次（小模型）', '每月 200 次（大模型）', '不限次數（大模型）'],
          ['同時登入的裝置', '2 台', '5 台', '10 台'],
        ]) + '<p>價格見<a href="/pricing/#cloud">方案頁</a>；其他地區以 App Store 顯示的為準。</p>' },
        { id: 'subscribe', h2: '訂閱、回復購買、取消', body: ul([
          '<strong>升級</strong>：「設定 → 帳號 → 升級方案…」，選 Standard 或 Pro、月繳或年繳，用 Apple 帳號付款。第一次訂閱的月繳有首月優惠。',
          '<strong>回復購買</strong>：換手機、重裝 app 後，在同一頁按「回復購買」。',
          '<strong>取消</strong>：iPhone 的「設定 → Apple 帳號 → 訂閱」，或升級方案那一頁的「管理訂閱」。用到這一期結束，之後回到 Free。',
          '<strong>額度用完</strong>：一場錄音超過方案的上限，或這一期的額度用完時，雲端轉錄和整理會暫停，錄音照樣留在 iPhone；下一期重算額度，或升級後接著做。',
        ]) },
        { id: 'icloud', h2: 'iCloud 同步', body: '<p>「設定 → iCloud」打開「用 iCloud 同步這支 iPhone 的會議」，會議（含錄音）存在你自己的 iCloud。換手機、重裝 app 後登入同一個 Apple 帳號，會議就會回來。</p>' + ul([
          '錄音要聽的時候才下載，打開那場會議時自動下載。',
          '兩支裝置都改了同一場時，以最後改的為準。',
          '打開同步時，iCloud 備份就不另外備份拾音的會議（同步已經有一份）。',
          'iCloud 同步在你的 Apple 帳號裡，不算雲端處理，我們拿不到。',
        ]) },
        { id: 'computers', h2: '跟 Mac、Windows 互通', body: '<p>iPhone 和電腦上的拾音之間，用 .shiyin 封包搬會議：在 iPhone 的會議頁匯出整場會議（.shiyin），用 AirDrop、郵件或「檔案」傳到電腦，在電腦的拾音匯入（Mac 也可以直接拖進視窗）。錄音、逐字稿、說話者的名字、會議紀錄和筆記都會帶過去；從電腦匯出、在 iPhone 匯入也可以。</p>' },
        { id: 'privacy', h2: '什麼會送出去', body: '<p>iPhone 上的錄音、逐字稿、會議紀錄存在拾音自己的空間。打開「雲端處理」後，送到你登入的伺服器的有：</p>' + ul([
          '錄音：上傳轉錄，轉完就從伺服器刪掉。',
          '整理、提問、校正逐字稿時，送逐字稿的文字、你的筆記和詞彙表。',
          '你分享出去的會議。',
        ]) + '<p>關掉「雲端處理」時這些都不送。iPhone 版不送匿名使用統計。細節見<a href="/privacy/#iphone">隱私權政策</a>。</p>' },
        { id: 'sign-out', h2: '登出', body: '<p>「設定 → 帳號」的「登出」。登出後 iPhone 上的會議都還在，還沒轉錄的會議等你再登入。</p>' },
        { id: 'delete', h2: '刪除帳號', body: '<p>登入拾音雲端時，「設定 → 帳號 → 刪除帳號…」打開刪除帳號的網頁。在 iPhone 用 Apple 訂閱的，先到 iPhone 的「設定 → Apple 帳號 → 訂閱」取消，不然帳號刪了 Apple 還是會繼續扣款。刪除後 60 天內用同一個帳號登入，可以下載資料或復原。</p><p>刪掉拾音 app 會刪除 iPhone 上的會議；打開 iCloud 同步的話，iCloud 裡的那一份在 iPhone 的「設定 → Apple 帳號 → iCloud」管理。</p>' },
      ],
    },
    en: {
      sections: [
        { id: 'requirements', h2: 'Requirements', body: table(['Item', 'Requirement'], [
          ['Device', 'iPhone with iOS 26 or later (there’s no iPad version)'],
          ['Network', 'Not needed to record or for the live transcript; final transcription and notes need to reach a server'],
          ['Account', 'Shiyin Cloud (a Google or Apple account), or your company’s Shiyin server'],
          ['Price', 'Free download. Shiyin Cloud’s free plan includes 120 minutes of transcription and 10 notes a month'],
        ]) },
        { id: 'install', h2: 'Download and first launch', body: ol([
          'Search for “Shiyin” in the App Store, or download it from the <a href="/en/iphone/">iPhone page</a>.',
          'The first time you open it, allow the microphone (to record) and speech recognition (for the live transcript, which runs on the iPhone).',
          'Tap the record button at the bottom of the meeting list to start. You can record before signing in; transcription picks up once you do.',
        ]) },
        { id: 'sign-in', h2: 'Sign in', body: '<p>Go to Settings → Account:</p>' + ul([
          '<strong>Shiyin Cloud</strong>: tap Sign In and use your Google or Apple account.',
          '<strong>Company server</strong>: if your company runs a Shiyin server, enter the address it gave you, or open its join link (for example by scanning a QR code). Transcription and notes follow your company’s settings.',
        ]) + '<p>You can be signed in to one at a time.</p>' },
        { id: 'cloud-processing', h2: 'Cloud Processing', body: '<p>After you sign in, Shiyin asks whether to use Shiyin Cloud to transcribe and summarize (a company server shows its own name):</p>' + ul([
          '<strong>Turn On Cloud Processing</strong>: finished recordings are uploaded and transcribed, speakers are identified and notes are written, and you can ask questions and share.',
          '<strong>Not Now</strong>: recording and the live transcript work as usual, but nothing is sent, and meetings wait with “Cloud processing off”. Later, tap Turn On Cloud Processing on the meeting, or turn on Cloud Processing on the Settings home page, and it continues right away.',
        ]) + '<p>The Cloud Processing switch is on the Settings home page, and you can turn it off at any time. While it’s off, recordings, transcripts and questions are never sent to the server. iCloud sync is set separately.</p>' },
        { id: 'record', h2: 'Recording', body: '<p>Tap the record button to start. You can lock the screen or switch to another app while recording, and Shiyin keeps going; the Live Activity on the Lock Screen and in the Dynamic Island shows how long you’ve been recording.</p>' },
        { id: 'during', h2: 'While recording', body: '<p>Switch between these in the middle of the recording screen:</p>' + ul([
          '<strong>Live transcript</strong>: text appears as people speak, using the iPhone’s built-in recognition on the device.',
          '<strong>My notes</strong>: every line gets the recording time automatically, and the notes are used when the meeting notes are written.',
          '<strong>Ask</strong>: ask about what’s been said so far, and tap a source in the answer to jump back to that line (needs Cloud Processing).',
        ]) + '<p>You can also bookmark moments and take photos of slides or a whiteboard from the recording screen; the photos are added to the meeting.</p>' },
        { id: 'shortcuts', h2: 'Widgets and shortcuts', body: ul([
          '<strong>Widgets</strong>: Quick Record and Action Items on the Home Screen, and a record button on the Lock Screen.',
          '<strong>Control Center and the Action button</strong>: add Start Recording to record with one press, without opening the app.',
          '<strong>Long-press the app icon</strong>: Start Recording and Send Feedback.',
          '<strong>Siri and Shortcuts</strong>: say “Record with Shiyin”, or use Start Recording, Stop Recording and Bookmark in the Shortcuts app.',
        ]) },
        { id: 'share-in', h2: 'Share in from Voice Memos and other apps', body: ol([
          'In Voice Memos, tap a recording, then … → Share.',
          'Choose Shiyin (if it isn’t in the first row, swipe to More).',
          'Shiyin opens the import screen; check the date and title, import, and transcription starts.',
        ]) + '<p>Recordings and videos in messaging apps and mail work the same way: share them to Shiyin. The meeting date comes from when the recording was made, and a Voice Memos recording’s name becomes the title. For long recordings, Voice Memos takes a moment to prepare the file before Shiyin opens.</p>' },
        { id: 'files', h2: 'Import from Files and Photos', body: ul([
          '<strong>Files</strong>: tap + in the meeting list and choose a recording, a video, or an srt, vtt or txt transcript from Files.',
          '<strong>Photos</strong>: choose a video from Photos.',
          '<strong>.shiyin bundles</strong>: a whole meeting exported from Shiyin on a Mac, Windows PC or iPhone brings its recording, transcript, speakers and notes along.',
        ]) },
        { id: 'plans', h2: 'Shiyin Cloud allowances', body: table(['', 'Free', 'Standard', 'Pro'], [
          ['Cloud transcription', '120 minutes a month', '15 hours a month', '42 hours a month'],
          ['Longest meeting', '1 hour', '2 hours', '4 hours'],
          ['Cloud notes', '10 a month (small model)', '200 a month (large model)', 'Unlimited (large model)'],
          ['Signed-in devices', '2', '5', '10'],
        ]) + '<p>See <a href="/en/pricing/#cloud">Pricing</a>; prices for your region are shown in the App Store.</p>' },
        { id: 'subscribe', h2: 'Subscribe, restore and cancel', body: ul([
          '<strong>Upgrade</strong>: Settings → Account → Upgrade Plan…, then choose Standard or Pro, monthly or yearly, and pay with your Apple Account. A first monthly subscription gets an introductory first month.',
          '<strong>Restore Purchases</strong>: after switching phones or reinstalling, tap Restore Purchases on the same screen.',
          '<strong>Cancel</strong>: in Settings → Apple Account → Subscriptions on your iPhone, or with Manage Subscription on the upgrade screen. You keep your plan until the end of the period, then return to Free.',
          '<strong>Running out</strong>: when a recording is longer than your plan allows, or this period’s allowance is used up, cloud transcription and notes pause and the recording stays on your iPhone. They continue when the allowance resets or after you upgrade.',
        ]) },
        { id: 'icloud', h2: 'iCloud sync', body: '<p>In Settings → iCloud, turn on Sync This iPhone’s Meetings with iCloud, and your meetings (with recordings) are stored in your own iCloud. On a new phone or after reinstalling, sign in with the same Apple Account and they come back.</p>' + ul([
          'Recordings download when you need them, as you open the meeting.',
          'If the same meeting is changed on two devices, the latest change wins.',
          'With sync on, iCloud Backup doesn’t back up Shiyin’s meetings separately (sync already keeps a copy).',
          'iCloud sync stays in your Apple Account; it isn’t Cloud Processing, and we can’t access it.',
        ]) },
        { id: 'computers', h2: 'Working with Mac and Windows', body: '<p>Move meetings between the iPhone and Shiyin on a computer with .shiyin bundles: export the whole meeting (.shiyin) from the meeting screen on your iPhone, send it with AirDrop, mail or Files, and import it in Shiyin on the computer (on a Mac you can also drag it into the window). The recording, transcript, speaker names, notes and your own notes all come along. It works the other way round too.</p>' },
        { id: 'privacy', h2: 'What is sent', body: '<p>Recordings, transcripts and notes on the iPhone are stored in Shiyin’s own space. With Cloud Processing on, the server you sign in to receives:</p>' + ul([
          'Recordings, uploaded for transcription and deleted from the server afterwards.',
          'For notes, questions and transcript correction: the transcript text, your own notes and the glossary.',
          'Meetings you share.',
        ]) + '<p>With Cloud Processing off, none of this is sent. The iPhone app doesn’t send anonymous usage statistics. See the <a href="/en/privacy/#iphone">Privacy Policy</a> for details.</p>' },
        { id: 'sign-out', h2: 'Signing out', body: '<p>Use Sign Out in Settings → Account. Your meetings stay on the iPhone, and anything not yet transcribed waits until you sign in again.</p>' },
        { id: 'delete', h2: 'Deleting your account', body: '<p>When signed in to Shiyin Cloud, Settings → Account → Delete Account… opens the account deletion page. If you subscribed on iPhone through Apple, cancel first in Settings → Apple Account → Subscriptions; otherwise Apple keeps charging you after the account is deleted. Within 60 days of deletion, signing in with the same account lets you download your data or restore the account.</p><p>Deleting the Shiyin app deletes its meetings on the iPhone; if iCloud sync is on, the copy in iCloud is managed in Settings → Apple Account → iCloud on your iPhone.</p>' },
      ],
    },
  },

  {
    slug: 'troubleshooting',
    updated: '2026-12-29',
    zh: {
      sections: [
        NOTARIZED ? { id: 'blocked', h2: '更新時說「新版的簽章不符」', body: `<p>比 5.5.3 舊的拾音不認得 Apple 認證的新簽章，app 裡的更新會停在「新版的簽章跟目前的拾音不符」。到官網下載最新的 DMG，把拾音拖進「應用程式」取代舊的一次就好，會議資料都會保留；之後的更新照常在 app 裡完成。</p>` } : { id: 'blocked', h2: '第一次打開被擋下來', body: `<p>拾音沒有經過 Apple 公證。先按「完成」（不要按「丟到垃圾桶」），到「系統設定 → 隱私權與安全性」，往下捲到「安全性」按「強制打開」，再按一次「強制打開」並輸入密碼。只要做一次，見<a href="../getting-started/#install">安裝</a>。</p>` },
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
        ]) + win('zh', '只用 CPU 時比較慢，有 NVIDIA、AMD 顯示卡會自動加速；也可以在會議頁改用拾音雲端轉錄，或改成「快速辨識」。見 <a href="../windows/#gpu">Windows 版</a>。') },
        { id: 'two-meetings', h2: '忘了停，兩場錄在一起', body: `<p>在逐字稿裡第二場開始的那一句按右鍵，選「從這裡分成兩場…」。錄音、逐字稿、標記重點會從那裡切開，各自重新整理會議紀錄；30 天內可以從「更多」還原。線上會議結束時拾音也會倒數 60 秒後自動停止。</p>` },
        { id: 'report', h2: '回報問題', body: `<p>「輔助說明 → 回報問題…」會附上版本和環境（不含會議內容），按「在 GitHub 回報」用瀏覽器送出。也可以直接到 GitHub 的 Issues 留言。</p>` },
      ],
    },
    en: {
      sections: [
        NOTARIZED ? { id: 'blocked', h2: 'An update says the new version’s signature doesn’t match', body: `<p>Versions of Shiyin older than 5.5.3 don’t recognize the new Apple-notarized signature, so the in-app update stops with “The new version’s signature doesn’t match this Shiyin”. Download the latest DMG from the website and drag Shiyin to Applications to replace the old one, just this once. Your meetings are kept, and later updates work in the app as usual.</p>` } : { id: 'blocked', h2: 'macOS blocks the first launch', body: `<p>Shiyin isn’t notarized by Apple. Click Done (not Move to Trash), open System Settings → Privacy &amp; Security, scroll down to Security and click Open Anyway, then Open Anyway again and enter your password. You only do this once; see <a href="../getting-started/#install">Install</a>.</p>` },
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
        ]) + win('en', 'CPU-only transcription is slower; NVIDIA and AMD graphics cards are used automatically. You can also switch to Shiyin Cloud on the meeting page, or to Quick recognition. See <a href="../windows/#gpu">Windows</a>.') },
        { id: 'two-meetings', h2: 'I forgot to stop and two meetings ended up in one', body: `<p>Right-click the line in the transcript where the second meeting starts and choose Split Meeting Here…. The recording, transcript and bookmarks are split there, and each meeting gets its own notes; you can undo it from More within 30 days. Shiyin also stops recording 60 seconds after an online meeting ends.</p>` },
        { id: 'report', h2: 'Reporting a problem', body: `<p>Help → Report a Problem… includes the version and environment (no meeting content); click Report on GitHub to send it from your browser. You can also open an issue on GitHub directly.</p>` },
      ],
    },
  },
];

if (!RECORDS) {
  for (const doc of DOCS) for (const lang of DOC_LANGS) doc[lang].sections = doc[lang].sections.filter((x) => !x.unreleased);
}

export const docBySlug = (slug) => DOCS.find((d) => d.slug === slug);

// ── 主題和小頁（docs/website.md §19）：一個主題一個總覽頁（/guides/<主題>/），底下一頁講一件事的小頁（/guides/<主題>/<小頁>/）。
// 小頁的內容從上面 DOCS 的段落搬：from 是 [舊的頁, 段落 id]；只有一段時 h1 就是那一段的標題，好幾段時寫 h1、每段變成 h2。
// desc 是一句話的說明：小頁的開頭、總覽和指南首頁的卡片、搜尋結果都用它。
const P = (slug, from, zh, en) => ({ slug, from: from.map((f) => f.split('.')), zh, en });

export const TOPICS = [
  {
    id: 'getting-started', icon: 'start',
    zh: { name: '開始使用', lead: '下載、安裝、第一次打開要做的事，大約五分鐘。' },
    en: { name: 'Getting started', lead: 'Download, install and set up Shiyin. It takes about five minutes.' },
    pages: [
      P('requirements', ['getting-started.requirements'], { desc: '拾音需要的晶片、系統、記憶體和磁碟空間。' }, { desc: 'The chip, macOS version, memory and disk space Shiyin needs.' }),
      P('install', ['getting-started.install', 'getting-started.welcome'], { h1: '安裝和第一次打開', desc: NOTARIZED ? '用 DMG 安裝，和第一次打開的四步引導。' : '用 DMG 安裝、第一次打開被擋下來時怎麼辦，和四步的引導。' }, { h1: 'Install and first launch', desc: NOTARIZED ? 'Install from the DMG and go through the four-step setup.' : 'Install from the DMG, get past the first-launch block, and go through the four-step setup.' }),
      P('summarizer', ['getting-started.summarizer'], { desc: '整理會議紀錄要用哪個 AI：自己的訂閱、API key、拾音雲端，或不整理。' }, { desc: 'Which AI writes your meeting notes: your own subscription, an API key, Shiyin Cloud, or none.' }),
      P('first-meeting', ['getting-started.first-meeting'], { desc: '從按下錄音到拿到會議紀錄，第一場會議怎麼錄。' }, { desc: 'From pressing Record to getting your notes: your first meeting.' }),
    ],
  },
  {
    id: 'recording', icon: 'mic',
    zh: { name: '錄音', lead: '錄現場或線上會議，邊錄邊看逐字稿、做筆記；不用派機器人加入會議。' },
    en: { name: 'Recording', lead: 'Record in-person or online meetings and follow the transcript as you go, with no bot joining the call.' },
    pages: [
      P('sources', ['recording.start'], { desc: '按「錄音」開始，選麥克風、電腦聲音或兩個一起錄。' }, { desc: 'Press Record and choose the microphone, computer audio, or both.' }),
      P('reminders', ['recording.meeting-reminder'], { desc: 'Zoom、Meet、Teams 一開會，拾音就問你要不要錄。' }, { desc: 'Shiyin asks whether to record as soon as a Zoom, Meet or Teams call starts.' }),
      P('live-transcript', ['recording.live'], { desc: '邊錄邊看逐字稿，筆記的每一行自動記下錄音時間。' }, { desc: 'Watch the transcript as you record; every line of your notes gets a timestamp.' }),
      P('screenshots', ['recording.screenshots'], { desc: '把共享的投影片、畫面截下來，放進這場會議。' }, { desc: 'Capture shared slides and screens into the meeting.' }),
      P('translation', ['recording.translation'], { desc: '英文、日文、韓文會議的逐字稿即時翻成中文，還有浮動字幕。' }, { desc: 'Translate the live transcript as you record, with floating captions.' }),
      P('mic-pause', ['recording.mic-pause'], { desc: '只停掉自己的麥克風，對方的聲音照錄，逐字稿標出暫停的時段。' }, { desc: 'Mute just your microphone while computer audio keeps recording.' }),
      P('island', ['recording.island'], { desc: '錄音時螢幕上方的小島：看時間、暫停、標記重點。' }, { desc: 'The island at the top of the screen: the time, pause and bookmarks while you record.' }),
      P('audio-warnings', ['recording.warnings', 'recording.timer', 'recording.speakers-hint'], { h1: '收音提醒和定時停止', desc: '收不到聲音時提醒你、錄到指定時間自動停止，和人多的會議怎麼錄。' }, { h1: 'Audio warnings and the stop timer', desc: 'Warnings when the audio drops out, stopping at a set time, and recording big meetings.' }),
    ],
  },
  {
    id: 'transcription', icon: 'wave',
    zh: { name: '轉錄', lead: '停止錄音後，拾音在這台電腦上重新轉錄一次、分出說話者，比即時逐字稿準。' },
    en: { name: 'Transcription', lead: 'After you stop, Shiyin transcribes the recording again on your computer and tells the speakers apart. It’s more accurate than the live transcript.' },
    pages: [
      P('final', ['transcription.final'], { desc: '停止錄音後在電腦上重新轉錄，比即時逐字稿準，錄音不上傳。' }, { desc: 'After you stop, the recording is transcribed again on your computer, more accurately, without uploading it.' }),
      P('engines', ['transcription.engines'], { desc: 'Breeze ASR 25、Whisper、Qwen3-ASR、macOS 內建，各適合什麼會議。' }, { desc: 'Breeze ASR 25, Whisper, Qwen3-ASR or the built-in macOS engine, and which meetings each suits.' }),
      P('language', ['transcription.language'], { desc: '中文、英文、日文、廣東話、韓文會議，和自動偵測會議語言。' }, { desc: 'Mandarin, English, Japanese, Cantonese and Korean meetings, and automatic language detection.' }),
      P('speakers', ['transcription.speakers', 'transcription.speakers-fix'], { desc: '分出誰在說話、記住聲音自動帶入名字，分錯時怎麼修。' }, { desc: 'Who said what, remembered voices, and fixing speaker mistakes.' }),
      P('glossary', ['transcription.glossary'], { desc: '把產品名、人名加進詞彙表，轉錄和整理都會參考。' }, { desc: 'Add product and people names so transcripts and notes get them right.' }),
      P('editing', ['transcription.edit', 'transcription.edit-meeting'], { h1: '校正和編輯', desc: '改逐字稿的字、刪掉一段，裁剪、分割、合併會議。' }, { h1: 'Correcting and editing', desc: 'Fix words, delete passages, and trim, split or merge meetings.' }),
      P('import', ['transcription.import'], { desc: '把手機、錄音筆錄的檔案匯入轉錄。' }, { desc: 'Import recordings from your phone or a voice recorder.' }),
    ],
  },
  {
    id: 'notes', icon: 'doc',
    zh: { name: '會議紀錄', lead: '轉錄完自動整理成摘要、決議、待辦和未決問題，每一條都能點回錄音聽原話；也可以直接問會議。' },
    en: { name: 'Meeting notes', lead: 'Once transcribed, the meeting becomes a summary, decisions, action items and open questions, each linked back to the recording. You can also ask your meetings questions.' },
    pages: [
      P('contents', ['notes.draft', 'notes.contents'], { h1: '會議紀錄的內容', desc: '摘要、決議、待辦和未決問題；草稿先出來，正式版好了自動換上。' }, { h1: 'What’s in the notes', desc: 'A summary, decisions, action items and open questions: a draft first, then the final version.' }),
      P('mindmap', ['notes.mindmap'], { desc: '把紀錄畫成心智圖，點時間點就從那裡播。' }, { desc: 'See the notes as a mind map and play from any point.' }),
      P('to-confirm', ['notes.confirm'], { desc: '沒把握的人名、日期先問你，回答後修正紀錄。' }, { desc: 'Names and dates the AI isn’t sure about become questions; your answers fix the notes.' }),
      P('templates', ['notes.templates', 'notes.versions'], { h1: '範本、編輯和版本', desc: '依會議類型換範本、直接改紀錄，改錯了復原上一版。' }, { h1: 'Templates, edits and versions', desc: 'Pick a template for the kind of meeting, edit the notes, and restore earlier versions.' }),
      P('documents', ['notes.documents'], { desc: '附上簡報、文件，整理時一起參考。' }, { desc: 'Attach slides and documents for the AI to use when writing the notes.' }),
      P('reminders', ['notes.reminders'], { desc: '把待辦加到 Mac 的提醒事項。' }, { desc: 'Send action items to Reminders on your Mac.' }),
      P('what-is-sent', ['notes.summarizer'], { desc: '整理會議紀錄時送出去的是什麼、送到哪裡。' }, { desc: 'What is sent when the notes are written, and where it goes.' }),
      P('ask', ['ask.one', 'ask.all', 'ask.tips', 'ask.ai-tools'], { h1: '問會議', desc: '問一場或所有會議，回答先給結論、每一點附上出處。' }, { h1: 'Ask your meetings', desc: 'Ask one meeting or all of them; answers lead with the conclusion and cite where each point came from.' }),
    ],
  },
  {
    id: 'organize', icon: 'folder',
    zh: { name: '整理和分享', lead: '會議多了，用資料夾整理、讓拾音自動歸類；要給別人時匯出、分享或用 email 寄出。' },
    en: { name: 'Organize and share', lead: 'Keep meetings in folders or let Shiyin file them, and export, share or email them when someone else needs them.' },
    pages: [
      P('folders', ['organize.sidebar', 'organize.folders'], { h1: '側欄和資料夾', desc: '側欄怎麼看、資料夾怎麼建，拖曳就能整理。' }, { h1: 'The sidebar and folders', desc: 'Find your way around the sidebar and drag meetings into folders.' }),
      P('rules', ['organize.rules'], { desc: '設好條件，新會議自動放進資料夾。' }, { desc: 'Set rules so new meetings file themselves.' }),
      P('find', ['organize.view', 'organize.search'], { h1: '排序、篩選和搜尋', desc: '依日期、資料夾分組，只看待確認的會議，搜尋所有會議。' }, { h1: 'Sort, filter and search', desc: 'Group by date or folder, filter the list, and search every meeting.' }),
      P('people', ['organize.people'], { desc: '跟每個人開過的會、他負責的待辦。' }, { desc: 'Every meeting with someone and the action items they own.' }),
      P('editing', ['organize.three-ways', 'organize.trash'], { h1: '修改、刪除和垃圾桶', desc: '每樣東西都能直接改、按右鍵或用鍵盤；刪掉的會議在垃圾桶。' }, { h1: 'Editing, deleting and the trash', desc: 'Change anything in place, from the context menu or the keyboard; deleted meetings go to the trash.' }),
      P('export', ['share-export.export', 'share-export.bundle'], { desc: 'Word、PDF、Markdown、字幕檔，或把整場會議存成 .shiyin。' }, { desc: 'Word, PDF, Markdown, subtitles, or the whole meeting as a .shiyin file.' }),
      P('share', ['share-export.share'], { desc: '透過公司的伺服器把會議分享給同事。' }, { desc: 'Share meetings with coworkers through your company server.' }),
      P('email', ['share-export.email'], { desc: '用自己的郵件 app 把會議寄給沒有拾音的人。' }, { desc: 'Email a meeting from your own mail app to people who don’t use Shiyin.' }),
      P('mcp', ['share-export.mcp'], { desc: '讓 Claude Code、Codex 這類 AI 工具直接讀你的會議。' }, { desc: 'Let AI tools like Claude Code and Codex read your meetings.' }),
    ],
  },
  {
    id: 'account', icon: 'building',
    zh: { name: '公司和帳號', lead: '登入拾音雲端，轉錄、整理可以交給雲端；公司也可以架自己的拾音伺服器，員工登入後資料不出公司。不登入也能用所有本機的功能。' },
    en: { name: 'Company and account', lead: 'Sign in to Shiyin Cloud to hand transcription and notes to the cloud, or to your company’s own Shiyin server so everything stays inside the company. Without signing in, every local feature still works.' },
    pages: [
      P('cloud', ['account.cloud'], { h1: '拾音雲端', desc: '在電腦上登入拾音雲端：雲端轉錄、整理，方案和升級。' }, { h1: 'Shiyin Cloud', desc: 'Sign in to Shiyin Cloud on your computer: cloud transcription and notes, plans and upgrading.' }),
      P('sign-in', ['account.sign-in'], { desc: '第一次打開時，或之後在設定裡登入公司的伺服器。' }, { desc: 'Sign in to your company server at first launch or later in Settings.' }),
      P('server', ['account.transcribe', 'account.company'], { desc: '轉錄、整理交給公司的伺服器，公司的詞彙表這些東西自動帶入。' }, { desc: 'Hand transcription and notes to the company server, and get what your company provides, like its glossary.' }),
      P('company-rules', ['account.policy'], { h1: '公司的規定', desc: '公司規定錄音和會議留多久、匯出加浮水印時，拾音怎麼做。' }, { h1: 'Company policies', desc: 'What Shiyin does when your company sets how long recordings and meetings are kept, or watermarks exports.' }),
      { ...P('cloud-records', ['account.records'], { h1: '雲端紀錄', desc: '把會議存到公司的伺服器，在其他電腦同步、用手機的瀏覽器看。' }, { h1: 'Cloud records', desc: 'Store meetings on the company server, sync them to your other computers and read them in a browser on your phone.' }), unreleased: true },
      P('what-company-sees', ['account.privacy'], { desc: '登入後公司看得到什麼、看不到什麼。' }, { desc: 'What your company can and can’t see once you sign in.' }),
      P('for-companies', ['account.for-companies'], { desc: '想在公司導入拾音伺服器時怎麼開始。' }, { desc: 'How to get started with a Shiyin server at your company.' }),
    ],
  },
  {
    id: 'privacy', icon: 'lock',
    zh: { name: '隱私和資料', lead: '錄音、轉錄、說話者辨識都在你的電腦上完成；只有你選的整理工具會收到文字。' },
    en: { name: 'Privacy and data', lead: 'Recording, transcription and speaker identification all happen on your computer; only the summarizer you choose receives text.' },
    pages: [
      P('storage', ['privacy.where'], { desc: '錄音、逐字稿、資料庫存在電腦的哪裡。' }, { desc: 'Where recordings, transcripts and the database are stored on your computer.' }),
      P('what-is-sent', ['privacy.flow'], { desc: '什麼留在電腦上、什麼會送出去、送給誰。' }, { desc: 'What stays on your computer, what is sent, and to whom.' }),
      P('usage-stats', ['privacy.usage', 'privacy.report'], { h1: '匿名統計和回報問題', desc: '每天送的匿名統計有什麼、怎麼關；回報問題時附上什麼。' }, { h1: 'Anonymous statistics and problem reports', desc: 'What the daily anonymous statistics contain and how to turn them off, and what a problem report includes.' }),
      P('offline', ['privacy.offline'], { desc: '完全不連網也能錄音、轉錄。' }, { desc: 'Recording and transcription work with no network at all.' }),
    ],
  },
  {
    id: 'iphone', icon: 'phone',
    zh: { name: 'iPhone 版', lead: 'iPhone 版怎麼錄、怎麼登入和打開雲端處理、額度和訂閱、iCloud 和跟電腦互通。' },
    en: { name: 'iPhone', lead: 'Recording on iPhone, signing in and turning on Cloud Processing, allowances and subscriptions, iCloud and working with your computer.' },
    pages: [
      P('start', ['iphone.requirements', 'iphone.install', 'iphone.sign-in', 'iphone.cloud-processing'], { h1: '開始用', desc: '下載、允許麥克風、登入，打開雲端處理之後錄完就會轉錄、整理。' }, { h1: 'Getting started', desc: 'Download, allow the microphone, sign in, and turn on Cloud Processing so recordings are transcribed and summarized.' }),
      P('recording', ['iphone.record', 'iphone.during', 'iphone.shortcuts'], { h1: '錄音', desc: '鎖定螢幕也照錄、錄音中的即時逐字稿和提問，小工具、控制中心和 Siri。' }, { h1: 'Recording', desc: 'Keep recording with the screen locked, the live transcript and Ask, plus widgets, Control Center and Siri.' }),
      P('import', ['iphone.share-in', 'iphone.files'], { h1: '分享進來、匯入', desc: '把語音備忘錄、LINE、郵件的錄音分享給拾音，或從檔案、照片匯入。' }, { h1: 'Share in and import', desc: 'Share recordings from Voice Memos and other apps, or import from Files and Photos.' }),
      P('plans', ['iphone.plans', 'iphone.subscribe'], { h1: '額度和方案', desc: '拾音雲端每個方案的額度、在 app 裡訂閱、回復購買和取消。' }, { h1: 'Allowances and plans', desc: 'Shiyin Cloud allowances, subscribing in the app, restoring and canceling.' }),
      P('sync', ['iphone.icloud', 'iphone.computers'], { h1: 'iCloud 和電腦', desc: '用 iCloud 同步會議、換手機也在；用 .shiyin 封包跟 Mac、Windows 互通。' }, { h1: 'iCloud and your computer', desc: 'Sync meetings with iCloud so they survive a new phone, and move them to Mac or Windows with .shiyin bundles.' }),
      P('account', ['iphone.privacy', 'iphone.sign-out', 'iphone.delete'], { h1: '帳號和隱私', desc: '雲端處理打開時送出什麼、登出，和刪除帳號。' }, { h1: 'Account and privacy', desc: 'What is sent with Cloud Processing on, signing out, and deleting your account.' }),
    ],
  },
  {
    id: 'reference', icon: 'book',
    zh: { name: '參考', lead: '快捷鍵、Windows 版不同的地方，和遇到狀況時的解法。' },
    en: { name: 'Reference', lead: 'Keyboard shortcuts, how the Windows version differs, and fixes for common problems.' },
    pages: [
      P('shortcuts', ['shortcuts.recording', 'shortcuts.general', 'shortcuts.windows'], { h1: '快捷鍵', desc: '錄音中的快捷鍵大多在其他 app 裡也能按，不用切回拾音。' }, { h1: 'Keyboard shortcuts', desc: 'Most recording shortcuts work from any app, so you don’t have to switch back to Shiyin.' }),
      P('windows', ['windows.requirements', 'windows.install', 'windows.gpu'], { h1: 'Windows 版：需求和安裝', desc: 'Windows 11 的需求、安裝檔和顯示卡加速。' }, { h1: 'Windows: requirements and setup', desc: 'Windows 11 requirements, the installer and GPU acceleration.' }),
      P('windows-differences', ['windows.differences'], { h1: 'Windows 版不同的地方', desc: 'Windows 版跟 Mac 版不一樣的地方。' }, { h1: 'How the Windows version differs', desc: 'Where the Windows version differs from the Mac version.' }),
      P('troubleshooting', ['troubleshooting.blocked', 'troubleshooting.computer-audio', 'troubleshooting.own-voice', 'troubleshooting.bluetooth', 'troubleshooting.summarize-failed', 'troubleshooting.speakers', 'troubleshooting.terms', 'troubleshooting.slow', 'troubleshooting.two-meetings', 'troubleshooting.report'], { h1: '常見問題和疑難排解', desc: '錄不到聲音、整理失敗、轉錄很慢這類狀況怎麼解決。' }, { h1: 'FAQ and troubleshooting', desc: 'What to do when audio is missing, notes fail or transcription is slow.' }),
    ],
  },
];

// 主題的單色小圖示（細線、跟字同色）；教學文章那組也一個
if (!RECORDS) for (const topic of TOPICS) if (topic.pages) topic.pages = topic.pages.filter((p) => !p.unreleased);

const ICONS = {
  start: '<path d="M4 17V3.5M4 4h9.5l-1.8 3 1.8 3H4"/>',
  mic: '<path d="M10 2.8a2.6 2.6 0 0 1 2.6 2.6v4.2a2.6 2.6 0 0 1-5.2 0V5.4A2.6 2.6 0 0 1 10 2.8zM5 9.6a5 5 0 0 0 10 0M10 14.6v2.8"/>',
  wave: '<path d="M3 10h1.5M6 7v6M9 4.5v11M12 7.5v5M15 6v8M17.5 10H17"/>',
  doc: '<path d="M5.5 2.8h6.2l3.3 3.3v10.6a.6.6 0 0 1-.6.6H5.5a.6.6 0 0 1-.6-.6V3.4a.6.6 0 0 1 .6-.6zM11.5 2.8v3.5H15M7.5 10h5M7.5 13h5"/>',
  folder: '<path d="M2.8 5.2c0-.9.7-1.6 1.6-1.6h3.4l1.7 1.9h6.1c.9 0 1.6.7 1.6 1.6v7.5c0 .9-.7 1.6-1.6 1.6H4.4c-.9 0-1.6-.7-1.6-1.6z"/>',
  building: '<path d="M4 17V4.2c0-.4.3-.7.7-.7h6.6c.4 0 .7.3.7.7V17M12 8h3.3c.4 0 .7.3.7.7V17M2.8 17h14.4M6.5 6.5h2.5M6.5 9.5h2.5M6.5 12.5h2.5"/>',
  lock: '<rect x="4.5" y="8.8" width="11" height="8" rx="1.8"/><path d="M7 8.8V6.6a3 3 0 0 1 6 0v2.2"/>',
  phone: '<rect x="5.5" y="2.2" width="9" height="15.6" rx="2"/><path d="M8.8 15.2h2.4"/>',
  book: '<path d="M10 5.2C8.5 4 6.4 3.5 3.5 3.6v11.6c2.9-.1 5 .4 6.5 1.6 1.5-1.2 3.6-1.7 6.5-1.6V3.6c-2.9-.1-5 .4-6.5 1.6zM10 5.2v11.6"/>',
  articles: '<path d="M3.5 4.5h9v11.3a.7.7 0 0 1-.7.7H5a1.5 1.5 0 0 1-1.5-1.5zM12.5 7.5h3v8a1.5 1.5 0 0 1-3 0M6 7.5h4M6 10.5h4M6 13.5h2.5"/>',
};
export const topicIcon = (name) => `<svg class="docs-icon" width="18" height="18" viewBox="0 0 20 20" fill="none" stroke="currentColor" stroke-width="1.4" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true">${ICONS[name]}</svg>`;

// 主題、小頁有中文、英文；日文先連到英文（§19）
const docLang = (lang) => (DOC_LANGS.includes(lang) ? lang : 'en');
export const topicById = (id) => TOPICS.find((t) => t.id === id);

/** 主題總覽的網址（首頁的「了解細節」連 recording、transcription、notes、organize、privacy、account）；日文回傳英文 */
export function docPath(lang, slug) {
  return `${content[docLang(lang)].prefix}/guides/${slug}/`;
}
/** 小頁的網址 */
export const pagePath = (lang, topic, page) => `${content[docLang(lang)].prefix}/guides/${topic}/${page}/`;

// 教學文章的網址（guides.mjs 的六篇）
const articlePath = (lang, slug) => `${content[lang].prefix}/guides/${slug}/`;

// 段落 → 它搬到的小頁（段落裡的相對連結「../舊的頁/#段落」要換成新的網址）
const SECTION_HOME = new Map();
for (const t of TOPICS) for (const p of t.pages) for (const [doc, id] of p.from) SECTION_HOME.set(`${doc}.${id}`, { topic: t.id, page: p });
// 舊的一頁整頁連過來（沒有 #段落）時：對到的主題總覽或小頁
const OLD_PAGE = { 'getting-started': ['getting-started'], recording: ['recording'], transcription: ['transcription'], notes: ['notes'], ask: ['notes', 'ask'], organize: ['organize'], 'share-export': ['organize', 'export'], account: ['account'], privacy: ['privacy'], shortcuts: ['reference', 'shortcuts'], windows: ['reference', 'windows'], troubleshooting: ['reference', 'troubleshooting'] };

function resolveLinks(lang, html) {
  return html.replace(/href="\.\.\/([a-z-]+)\/(?:#([a-z-]+))?"/g, (m, doc, id) => {
    if (id && SECTION_HOME.has(`${doc}.${id}`)) {
      const { topic, page } = SECTION_HOME.get(`${doc}.${id}`);
      // 小頁只有這一段時連到小頁本身；好幾段併在一起時加上段落的錨點
      return `href="${pagePath(lang, topic, page.slug)}${page.from.length > 1 ? `#${id}` : ''}"`;
    }
    const [topic, page] = OLD_PAGE[doc] ?? [doc];
    return `href="${page ? pagePath(lang, topic, page) : docPath(lang, topic)}"`;
  });
}

/** 小頁的內容：h1、一句開頭、段落（好幾段時每段一個 h2；只有一段時沒有 h2） */
export function pageContent(lang, topic, page) {
  const l = docLang(lang);
  const sections = page.from.map(([doc, id]) => {
    const s = docBySlug(doc)[l].sections.find((x) => x.id === id);
    return { ...s, body: resolveLinks(lang, s.body) };
  });
  const h1 = page[l].h1 ?? sections[0].h2;
  const updated = page.from.map(([doc]) => docBySlug(doc).updated).sort().at(-1);
  return { h1, desc: page[l].desc, sections, single: sections.length === 1, updated, lang: l };
}

/** 側欄、上一頁下一頁的順序：每個主題的總覽、它的小頁，最後是教學文章 */
export function guideOrder(lang) {
  const l = docLang(lang);
  const items = [];
  for (const t of TOPICS) {
    items.push({ key: t.id, href: docPath(lang, t.id), label: t[l].name, topic: t.id, english: l !== lang, overview: true });
    for (const p of t.pages) items.push({ key: `${t.id}/${p.slug}`, href: pagePath(lang, t.id, p.slug), label: pageContent(lang, t, p).h1, topic: t.id, english: l !== lang });
  }
  for (const g of GUIDES.filter((x) => x[lang])) items.push({ key: g.slug, href: articlePath(lang, g.slug), label: g[lang].h1, topic: 'articles' });
  return items;
}

/** 目前這一頁在哪個主題（側欄預設打開那一個） */
const topicOf = (lang, current) => guideOrder(lang).find((i) => i.key === current)?.topic;

// 搜尋框（docs-search.ts 讓它動；沒有 JavaScript 時整塊藏著）
const searchBox = (lang, big = false) => {
  const ui = DOCS_UI[lang];
  return `<div class="docs-search${big ? ' big' : ''}" data-empty="${ui.noResults}" hidden>
<input type="search" placeholder="${ui.search}" aria-label="${ui.search}" autocomplete="off" spellcheck="false">
<div class="docs-results" role="listbox" aria-label="${ui.results}"></div>
</div>`;
};

/** 左邊的面板：搜尋框、每個主題一個可以收合的 <details>（目前的主題打開）；手機上收成內容上面的下拉。
 *  search：指南首頁上面已經有大的搜尋框，面板裡就不放 */
export function docsSidebar(lang, current, { search = true } = {}) {
  const ui = DOCS_UI[lang];
  const order = guideOrder(lang);
  const open = topicOf(lang, current);
  const link = (i) => `<a href="${i.href}"${i.key === current ? ' aria-current="page"' : ''}${i.english ? ' hreflang="en" lang="en"' : ''}>${i.label}</a>`;
  const topics = [...TOPICS.map((t) => ({ id: t.id, icon: t.icon })), { id: 'articles', icon: 'articles' }].map(({ id, icon }) => {
    const items = order.filter((i) => i.topic === id);
    if (!items.length) return '';
    const overview = items.find((i) => i.overview);
    const pages = items.filter((i) => !i.overview);
    const name = overview ? overview.label : ui.articles;
    const head = overview
      ? `<a href="${overview.href}"${overview.key === current ? ' aria-current="page"' : ''}${overview.english ? ' hreflang="en" lang="en"' : ''}>${name}${overview.english ? `<span class="docs-tag">${ui.english}</span>` : ''}</a>`
      : `<span>${name}</span>`;
    return `<details class="docs-topic"${id === open ? ' open' : ''}>
<summary>${topicIcon(icon)}${head}<i class="docs-chev" aria-hidden="true"></i></summary>
<ul>${pages.map((i) => `<li>${link(i)}</li>`).join('')}</ul>
</details>`;
  }).join('\n');
  const currentLabel = order.find((i) => i.key === current)?.label ?? ui.h1;
  return `<aside class="docs-panel">
${search ? searchBox(lang) : ''}
<nav class="docs-topics" aria-label="${ui.menu}">
${topics}
</nav>
</aside>
<details class="docs-menu">
<summary><span class="docs-menu-label">${ui.menu}</span><span class="docs-menu-current">${currentLabel}</span></summary>
<div class="docs-menu-body">
${search ? searchBox(lang) : ''}
<nav class="docs-topics" aria-label="${ui.menu}">
${topics}
</nav>
</div>
</details>`;
}

/** 指南首頁上面的大搜尋框 */
export const docsSearchBig = (lang) => searchBox(lang, true);

/** 上一頁、下一頁（跨主題連續） */
export function docsPager(lang, current) {
  const ui = DOCS_UI[lang];
  const order = guideOrder(lang);
  const i = order.findIndex((x) => x.key === current);
  if (i < 0) return '';
  const link = (x, cls, label) => (x ? `<a class="${cls}" href="${x.href}"${x.english ? ' hreflang="en"' : ''}><span>${label}</span>${x.label}</a>` : '<span></span>');
  return `<nav class="docs-pager" aria-label="${ui.previous} / ${ui.next}">
${link(order[i - 1], 'prev', ui.previous)}
${link(order[i + 1], 'next', ui.next)}
</nav>`;
}

/** 麵包屑：指南 › 主題 › 這一頁（最後一個不連） */
export function docsCrumbs(lang, trail) {
  const ui = DOCS_UI[lang];
  const parts = [{ name: ui.h1, href: `${content[lang].prefix}/guides/` }, ...trail];
  return `<nav class="crumbs" aria-label="${ui.crumbs}">${parts.map((p, i) => (i < parts.length - 1 && p.href ? `<a href="${p.href}">${p.name}</a>` : `<span>${p.name}</span>`)).join('<span aria-hidden="true">›</span>')}</nav>`;
}

/** 這一頁的小標題（右邊的「這一頁」）：兩個以上才出現 */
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

// 純文字：行內的標籤（粗體、連結、程式碼）直接拿掉，段落、清單這類換成空白
const plainText = (html) => html.replace(/<\/?(?:strong|em|b|i|a|code|kbd|span|mark)(?:\s[^>]*)?>/g, '').replace(/<[^>]+>/g, ' ').replace(/&[a-z#0-9]+;/g, ' ').replace(/\s+/g, ' ').trim();

/** 搜尋用的索引（寫進每一頁的 <script type="application/json">）：[標題, 網址, 主題, 一句話, [[小標題, 錨點]], 內文] */
export function searchIndex(lang) {
  const l = docLang(lang);
  const rows = [];
  for (const t of TOPICS) {
    rows.push([t[l].name, docPath(lang, t.id), '', t[l].lead, [], '']);
    for (const p of t.pages) {
      const c = pageContent(lang, t, p);
      rows.push([c.h1, pagePath(lang, t.id, p.slug), t[l].name, c.desc, c.single ? [] : c.sections.map((s) => [s.h2, s.id]), plainText(c.sections.map((s) => s.body).join(' '))]);
    }
  }
  for (const g of GUIDES.filter((x) => x[lang])) {
    const { headings } = anchorArticle(lang, g[lang].body);
    rows.push([g[lang].h1, articlePath(lang, g.slug), DOCS_UI[lang].articles, g[lang].description, headings.map((h) => [h.text, h.id]), plainText(g[lang].body).slice(0, 1500)]);
  }
  return `<script type="application/json" id="docs-index">${JSON.stringify(rows).replace(/</g, '\\u003c')}</script>`;
}
