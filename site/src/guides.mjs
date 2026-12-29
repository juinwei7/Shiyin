// 指南：教學和比較頁的內容（docs/website.md §14.2）。這裡的 HTML 是自己寫的，會原樣輸出。
//
// 每一篇：slug（網址，三種語言共用）、published／updated（YYYY-MM-DD，updated 會顯示在頁面上、寫進 sitemap）、
// 各語言的 title（<title>）、description、h1、lead、body（HTML，用 h2、p、ul、ol、表格用 table()）、
// faq（[問題, 回答]，選填）。沒有寫的語言就沒有那一頁。內容改了要更新 updated。
// 寫法照 §14.2：每個事實附來源或查證日期、比較要公平、跟 app 用同樣的詞。

// 雲端紀錄（把會議存到雲端）開放之後，「錄音什麼時候會離開電腦」要多列一項（docs/website.md §21）
const RECORDS = process.env.SHIYIN_CLOUD_RECORDS === '1';

const MEET_HELP = 'https://support.google.com/meet/answer/12849897';
const GEMINI_NOTES_HELP = 'https://support.google.com/meet/answer/14754931';
const BREEZE = 'https://huggingface.co/MediaTek-Research/Breeze-ASR-25';
const BREEZE_NEWS = 'https://inside.com.tw/article/38853-mediatek-research-mr-breeze-asr25';
const GITHUB = 'https://github.com/juinwei7/Shiyin';
const APPLE_CK_ENCRYPTED = 'https://developer.apple.com/documentation/cloudkit/ckrecord/encryptedvalues';
const APPLE_ICLOUD_SECURITY = 'https://support.apple.com/zh-tw/102651';
// 比較頁的來源（2026-12-29 查證）
const SRC = {
  notta: 'https://www.notta.ai/zh-tw/pricing',
  otter: 'https://otter.ai/pricing',
  granola: 'https://www.granola.ai/pricing',
  granolaSecurity: 'https://www.granola.ai/security',
  yating: 'https://asr.yating.tw/',
  yatingApp: 'https://apps.apple.com/tw/app/id1343659994',
  nottaLanguages: 'https://www.notta.ai/zh-tw/multilingual-transcription',
  nottaDesktop: 'https://www.notta.ai/en/features/bot-free',
  notion: 'https://www.notion.com/pricing',
  notionNotes: 'https://www.notion.com/help/how-to-use-notion-notetaker',
  notionPrivacy: 'https://www.notion.com/help/notion-notetaker-security-and-privacy',
  teams: 'https://support.microsoft.com/en-us/teams/meetings/start-stop-and-download-live-transcripts-in-microsoft-teams-meetings',
  teamsRecap: 'https://support.microsoft.com/en-us/teams/copilot/catch-up-on-meetings-with-microsoft-365-copilot-in-teams',
  macwhisper: 'https://www.macwhisper.com/',
  meetilyPricing: 'https://meetily.ai/pricing',
  anarlogRepo: 'https://github.com/fastrepl/anarlog',
  minutesRepo: 'https://github.com/silverstein/minutes',
  meetily: 'https://meetily.ai/llms.txt',
  meetilyRepo: 'https://github.com/Zackriya-Solutions/meetily',
  anarlog: 'https://anarlog.so/pricing',
  minutes: 'https://useminutes.app',
};

const table = (head, rows) => `<div class="table"><table>
<thead><tr>${head.map((h) => `<th scope="col">${h}</th>`).join('')}</tr></thead>
<tbody>
${rows.map(([first, ...rest]) => `<tr><th scope="row">${first}</th>${rest.map((c) => `<td>${c}</td>`).join('')}</tr>`).join('\n')}
</tbody>
</table></div>`;

export const GUIDES = [
  {
    slug: 'icloud-sync-mac-iphone',
    published: '2026-12-16',
    updated: '2026-12-16',
    zh: {
      title: 'Mac 和 iPhone 怎麼同步會議記錄？用自己的 iCloud，加密後才上傳｜拾音 Shiyin',
      description: '拾音的 Mac 版和 iPhone 版可以用 iCloud 同步會議：iPhone 錄、Mac 轉錄整理，兩台都能改。這篇說明怎麼打開、會同步什麼，以及資料怎麼加密、誰讀得到。',
      h1: 'Mac 和 iPhone 用 iCloud 同步會議記錄',
      lead: '在 iPhone 錄面對面的會議，回到座位 Mac 上已經有了；在 Mac 錄的線上會議，出門用 iPhone 看紀錄。拾音 Shiyin 用你自己的 iCloud 同步，會議在裝置上加密後才上傳，拾音的伺服器碰不到。',
      body: `
<h2>可以怎麼用</h2>
<ul>
<li><strong>iPhone 錄、Mac 轉</strong>：iPhone 沒打開「雲端處理」時，錄好的會議同步到 Mac，由 Mac 在本機轉錄、整理，逐字稿和會議紀錄再同步回 iPhone。錄音不經過拾音的伺服器。</li>
<li><strong>Mac 錄、iPhone 看</strong>：在 Mac 錄的 Zoom、Teams、Google Meet 會議，在 iPhone 上看會議紀錄和逐字稿；要聽錄音時，打開那場就會下載。</li>
<li><strong>哪一台都能改</strong>：改標題、說話者的名字、會議紀錄、筆記，換資料夾、丟進垃圾桶，另一台幾秒內跟著變。</li>
<li><strong>換手機、重裝 app</strong>：登入同一個 Apple 帳號、打開同步，會議就會回來。</li>
</ul>

<h2>怎麼打開</h2>
<p>兩台要登入同一個 Apple 帳號；Mac 用官網下載的拾音 6.0.0 以後的版本。</p>
<ol>
<li>Mac：拾音的設定 → 帳號，最下面的「iCloud 同步」，打開「用 iCloud 同步這台的會議」。第一次會問這台現有的會議要「全部存上去」還是「只存之後的」。</li>
<li>iPhone：拾音的設定 → iCloud，打開「用 iCloud 同步這支 iPhone 的會議」。</li>
<li>想馬上同步一次：Mac 側欄的「匯入」、iPhone 會議清單的「＋」都有「iCloud 同步」。</li>
</ol>
<p class="note">開關打不開時，下面會寫原因。最常見的是這台 Mac 沒有登入 iCloud：到「系統設定」登入 Apple 帳號、打開 iCloud 就好。</p>

<h2>會同步什麼</h2>
${table(['項目', '同步嗎'], [
  ['會議的資訊、逐字稿、說話者的名字', '同步'],
  ['會議紀錄、我的筆記、重點標記', '同步'],
  ['參考文件、錄音中的截圖', '同步'],
  ['錄音', '同步，壓縮成 AAC（麥克風＋電腦聲音的雙聲道一小時約 29 MB）。Mac 全部下載；iPhone 打開那場才下載'],
  ['資料夾、垃圾桶', '同步'],
  ['聲紋、認識的人、範本、詞彙表、設定、API key', '不同步，留在各自的裝置'],
])}
<p>錄音中、轉錄中、整理中的會議，等做完才傳。斷線或關掉拾音時，下次打開接著傳。</p>

<h2>資料存在哪裡、誰讀得到</h2>
<ul>
<li>會議存在你自己的 iCloud（Apple CloudKit 的私人資料庫），只有登入同一個 Apple 帳號的 Mac、iPhone 讀得到。</li>
<li>會議內容和錄音在你的裝置上先加密（AES-GCM）才上傳。會議的資訊和加密用的金鑰放在 CloudKit 的加密欄位，一樣在裝置上加密後才存進 iCloud（<a href="${APPLE_CK_ENCRYPTED}">Apple 的說明</a>）。</li>
<li>想連 Apple 都讀不到：在 Apple 帳號打開「進階資料保護」，CloudKit 的加密欄位和檔案就是端對端加密，只有你登入的裝置解得開（<a href="${APPLE_ICLOUD_SECURITY}">Apple 的說明</a>，2026-12-16 查證）。</li>
<li>拾音的伺服器不經手，也讀不到。iCloud 同步不算「雲端處理」：iPhone 關掉雲端處理時照樣同步，要停就關掉 iCloud 同步。</li>
<li>佔的是你自己的 iCloud 空間。空間滿了同步會停下來，設定和側欄寫「iCloud 的空間不夠」，空出空間後接著傳。</li>
<li>Mac 版是開源的，同步和加密的程式在 <a href="${GITHUB}">GitHub</a> 上看得到。</li>
</ul>
<p class="note">iPhone 錄的會議由 Mac 整理時，用的是 Mac 設定的整理工具：選 ChatGPT、Claude 或 API 的話，逐字稿的文字會送給它。想全部留在自己的電腦上，可以改用本機模型，做法見〈<a href="/guides/offline-transcription-mac/">會議錄音不想上傳？在 Mac 上離線轉逐字稿</a>〉。</p>

<h2>兩台都改了同一場</h2>
<p>以最後改的那一台為準，整場用那一份，不跳提示。比的是什麼時候改的，不是什麼時候傳上去的：iPhone 沒網路時改的，連上網後照改的時間比。</p>

<h2>關掉、刪除</h2>
<ul>
<li>關掉「用 iCloud 同步這台的會議」：這台不再同步，各台裝置上的會議都留著。</li>
<li>不想讓某一場放在 iCloud：Mac 上那場的「⋯」或右鍵 →「不再同步這場…」。iCloud 裡的這場會刪掉，這台的留著，之後也不會自動放上去。</li>
<li>設定裡的「刪除 iCloud 裡的會議…」：刪掉 iCloud 裡的全部會議，各台裝置上的不會刪。</li>
<li>Mac 的空間不夠：打開「這台電腦只留最近的錄音」。已經在 iCloud 的錄音，超過天數、也這麼久沒聽的，Mac 就不留；逐字稿和會議紀錄照樣在，要聽時再下載。</li>
</ul>
`,
      faq: [
        ['要另外付費嗎？', '拾音不另外收費。用的是你自己的 iCloud 空間，不夠時跟 Apple 升級 iCloud+。'],
        ['iPhone 錄的會議，Mac 要開著才會轉錄嗎？', '要。Mac 開著拾音時會下載錄音、轉錄、整理，再傳回 iPhone；Mac 關著時等下次打開再做。iPhone 打開雲端處理的話，iPhone 自己就會轉錄。'],
        ['錄音會佔滿 iPhone 嗎？', '不會。iPhone 平常只放文字，打開那場會議、要聽的時候才下載錄音。'],
        ['Windows 可以用嗎？', 'iCloud 同步只在 Mac、iPhone。Windows 的拾音可以把會議匯出成 .shiyin 封包，在另一台匯入。'],
        ['自己從原始碼建置的 Mac 版可以用嗎？', '不行。iCloud 要 Apple 發的權限，只有官網下載的正式版有；自己建置的版本，設定裡不會出現這一段。'],
      ],
    },
  },

  {
    slug: 'google-meet-transcript',
    published: '2026-10-21',
    updated: '2026-12-28',
    zh: {
      title: 'Google Meet 中文逐字稿怎麼做？內建功能和自己錄的差別｜拾音 Shiyin',
      description: 'Google Meet 內建的逐字稿和 Gemini「幫我做筆記」已經支援繁體中文。這篇說明怎麼打開、哪些方案能用、有什麼限制，以及用不了內建功能時，怎麼在自己的電腦上錄成中文逐字稿。',
      h1: 'Google Meet 中文逐字稿和會議記錄怎麼做',
      lead: 'Meet 內建的逐字稿已經支援繁體中文，公司有合適的 Workspace 方案就能直接開。沒有方案、參加別人的會議開不了，或想把錄音和逐字稿留在自己的電腦，可以用拾音 Shiyin 自己錄。',
      body: `
<h2>Meet 內建的逐字稿能用中文嗎？</h2>
<p>可以。Google 的說明把繁體中文列在會議逐字稿支援的語言裡（<a href="${MEET_HELP}">Google Meet 說明：轉錄功能</a>），Gemini 的「幫我做筆記」也支援（<a href="${GEMINI_NOTES_HELP}">Google Meet 說明：幫我做筆記</a>）。2026 年 10 月查證時兩個都還沒有中文，這篇在 2026 年 12 月 28 日重新查證後改寫。</p>

<h2>怎麼打開內建的逐字稿</h2>
<ol>
<li>用電腦加入會議，按右下角的「會議工具」→「轉錄」→「開始語音轉錄」，再按「開始」。</li>
<li>畫面右上角出現「擷取中」就是開始了，會議裡每個人都看得到。</li>
<li>會議結束後，逐字稿存在主辦人的 Google 雲端硬碟。主辦人、共同主辦人和打開轉錄的人會收到附連結的信。</li>
</ol>
<p>還想要摘要和待辦，就按右上角的「幫我做筆記」，開始前在設定的「會議語言」選中文。會後會產生一份 Google 文件。</p>

<h2>內建功能的限制</h2>
<ul>
<li><strong>免費的 Gmail 帳號不能用</strong>：逐字稿要 Workspace 的 Business Standard、Business Plus、Enterprise、Workspace Individual 等版本；「幫我做筆記」要符合資格的 Workspace 版本或 Google AI 方案。</li>
<li><strong>參加別人的會議時不一定能開</strong>：逐字稿只有主辦人那個網域（通常是同一家公司）的人能開；主辦人打開「主辦人管理設定」後，只剩主辦人和共同主辦人能開。</li>
<li><strong>「幫我做筆記」一場只能用一種語言</strong>：Google 寫明同一場會議用多種語言還不支援。中文裡只夾幾個英文詞時效果如何，說明沒有寫，我們也還沒有實測。</li>
<li><strong>中文的筆記只有標準長度</strong>：內容比較詳細的「更長」還沒有中文。</li>
<li><strong>iPhone、iPad 不能開逐字稿</strong>：只有電腦和 Android 裝置可以。</li>
</ul>

<h2>用不了內建功能時：在自己的電腦上錄</h2>
<p>你在電腦上聽得到的聲音都可以錄下來，由自己的電腦轉成逐字稿。這樣不用付費方案，不用主辦人開權限，也不用請會議機器人加入。</p>
<p>拾音 Shiyin 是免費的會議記錄 app，有 Mac 版（macOS 26、Apple Silicon）和 <a href="/windows/">Windows 版</a>（Windows 11）。Mac 上的步驟：</p>
<ol>
<li>開會前打開拾音，錄音來源選「麥克風＋電腦聲音」。</li>
<li>按「錄音」（⌘R）。第一次錄電腦聲音時，macOS 會詢問「錄製系統音訊」的權限，按允許。拾音偵測到 Google Meet 開始用麥克風時，也會提醒你要不要開始錄音。</li>
<li>開會時左邊是即時逐字稿。右邊可以做筆記，每換一行會記下當時的錄音時間；重要的地方按「標記重點」。</li>
<li>會議結束按停止。拾音先用即時逐字稿整理一份草稿，同時在 Mac 上重新轉錄、分出說話者，完成後換成正式的會議紀錄：摘要、決議、待辦和未決問題，每一條都附時間點，點了就聽到原話。</li>
</ol>
<p>你的聲音和電腦播出的聲音會分別錄在左右聲道，戴耳機開會也錄得到其他人。</p>

<h2>中文夾英文也轉得出來</h2>
<p>拾音轉錄中文用的是聯發創新基地開源的 Breeze ASR 25，針對台灣中文和中英夾雜訓練過。在中英夾雜的測試資料上，它的錯誤率比原本的 Whisper large-v2 少了約 56%（<a href="${BREEZE}">模型說明</a>）。「deploy」「Q3 roadmap」這類詞比較不會被聽成中文字。詳細的比較在<a href="/guides/mandarin-english-transcription/">中英夾雜的會議逐字稿</a>這篇。</p>

<h2>錄音會上傳嗎？</h2>
<p>不會。錄音、轉錄和說話者辨識都在你的電腦上完成。只有整理會議紀錄時，逐字稿的文字會送到你選的整理工具（例如你自己的 ChatGPT 或 Claude 訂閱）；也可以選本機的模型，或「不整理」只留逐字稿。哪些資料會送出去，在<a href="/guides/offline-transcription-mac/">離線轉錄</a>這篇有完整的表。</p>

<h2>幾種做法比較</h2>
${table(['做法', '中文', '費用', '內容存在哪裡', '其他人看得到嗎'], [
  ['Meet 內建逐字稿', '支援', '部分 Workspace 付費方案', '主辦人的 Google 雲端硬碟', '會顯示「擷取中」'],
  ['Gemini「幫我做筆記」', '支援，一場一種語言', '部分 Workspace 付費方案或 Google AI 方案', '主辦人的 Google 雲端硬碟', '會顯示「擷取中」'],
  ['雲端會議記錄服務（機器人加入會議）', '多數支援', '多為月費制', '服務商的雲端', '會看到機器人加入'],
  ['在自己的電腦上錄（拾音）', '支援，含中英夾雜', '免費', '你的電腦', '不會出現在會議裡'],
])}

<h2>怎麼選</h2>
<ul>
<li><strong>公司已經有 Workspace 方案、開的多半是內部會議</strong>：先用 Meet 內建的。不用裝東西，逐字稿會附在日曆活動上，受邀的同事都打得開。</li>
<li><strong>沒有付費方案、常參加客戶或廠商開的會、中英文混著講，或想把錄音留在自己的電腦</strong>：用拾音自己錄。同一個 app 也能錄 Zoom、Teams 和現場的會議。</li>
</ul>
`,
      faq: [
        ['免費的 Gmail 帳號可以用 Meet 的中文逐字稿嗎？', '不行，內建的逐字稿要特定的 Workspace 付費版本，「幫我做筆記」要 Workspace 或 Google AI 方案。免費帳號可以用拾音在自己的電腦上錄、轉成逐字稿。'],
        ['其他與會者會知道我在錄音嗎？', '拾音不會加入會議，Meet 裡不會顯示。錄音前請先告知與會者，有些公司也有規定。'],
        ['Meet 錄影存到雲端硬碟的檔案可以轉嗎？', '可以。把下載下來的 mp4 拖進拾音的視窗就會轉錄，一樣會分出說話者、整理成會議紀錄。'],
        ['拾音要付費嗎？', '拾音的 Mac 版和 Windows 版免費、開源。整理會議紀錄用的是你自己的 ChatGPT、Claude 訂閱或 API 額度；選「不整理」就沒有任何費用。'],
        ['Windows 可以用嗎？', '可以。拾音的 Windows 版（Windows 11，x64 和 ARM）一樣錄得到 Meet 裡對方的聲音、轉成中文逐字稿，<a href="/windows/">看 Windows 版</a>。'],
      ],
    },
  },

  {
    slug: 'record-online-meetings-mac',
    published: '2026-10-21',
    updated: '2026-12-28',
    zh: {
      title: 'Mac 怎麼錄 Zoom、Teams、Google Meet 會議？不用 BlackHole、不用機器人｜拾音 Shiyin',
      description: '在 Mac 上錄線上會議的幾種方法比較：會議軟體內建錄影、BlackHole 虛擬音效卡、會議機器人，以及直接錄系統音訊、邊錄邊出逐字稿的做法。',
      h1: '在 Mac 上錄 Zoom、Teams、Google Meet 會議',
      lead: '以前在 Mac 上錄對方的聲音，要裝 BlackHole 這類虛擬音效卡。現在 macOS 可以讓 app 直接錄電腦播出的聲音。這篇比較幾種錄線上會議的方法，並說明用拾音邊錄邊出逐字稿的步驟。',
      body: `
<h2>幾種常見的方法</h2>
${table(['方法', '要做什麼', '缺點'], [
  ['會議軟體內建的錄影', '在 Zoom、Teams、Meet 裡按錄影', '通常要主辦人允許，有的要付費方案；錄完是影片檔，逐字稿要另外處理'],
  ['虛擬音效卡（BlackHole、Loopback）', '安裝音效驅動程式，在「音訊 MIDI 設定」建立多重輸出裝置', '設定步驟多；用多重輸出裝置時，鍵盤的音量鍵不能調音量'],
  ['雲端會議記錄服務的機器人', '把服務的機器人邀進會議', '所有人都看得到機器人；錄音上傳到服務商；有些公司不允許'],
  ['直接錄系統音訊（拾音）', '第一次錄音時允許「錄製系統音訊」', '要 macOS 26 和 Apple Silicon'],
])}

<h2>用拾音錄線上會議</h2>
<ol>
<li><a href="/#download">下載拾音</a>，第一次打開時照引導允許麥克風、下載轉錄模型（約 1.7 GB；下載好之前會先用 macOS 內建的辨識）。</li>
<li>錄音來源選「麥克風＋電腦聲音」。只想錄對方時選「只錄電腦聲音」。</li>
<li>會議開始時按「錄音」（⌘R），在其他 app 裡按 ⌃⌥⌘R 也可以。第一次錄電腦聲音時，macOS 會詢問「錄製系統音訊」的權限，按允許。</li>
<li>錄音中可以把主視窗關掉，選單列會顯示錄音中，可以暫停或停止。</li>
<li>會議結束按停止。拾音在 Mac 上轉錄、分出說話者，整理成會議紀錄。</li>
</ol>
<p>拾音偵測到 Zoom、Teams、Google Meet 開始用麥克風時，會提醒你要不要開始錄音；會議好像結束時提醒你停止。它只會提醒，不會自己開始錄。</p>

<h2>錄音時要注意的地方</h2>
<ul>
<li><strong>戴耳機也錄得到</strong>：錄的是電腦播出的聲音，不是喇叭的聲音再被麥克風收進去。</li>
<li><strong>你和對方分開錄</strong>：你的聲音和電腦的聲音錄在左右兩個聲道，轉錄、分說話者時比較準。</li>
<li><strong>整台 Mac 的聲音都會錄到</strong>：通知音、音樂也會進去，開會時先關掉。</li>
<li><strong>沒收到聲音會提醒</strong>：超過 15 秒沒收到電腦的聲音，或麥克風沒收到聲音、聲音太小、背景太吵，錄音畫面都會提醒你。</li>
<li><strong>中途換耳機沒關係</strong>：錄音中接上或拔掉耳機、換了輸出裝置，會自動接上繼續錄。</li>
<li><strong>先告知與會者</strong>：錄音前跟大家說一聲。</li>
</ul>

<h2>錄完之後</h2>
<p>停止後馬上會有一份用即時逐字稿整理的草稿，正式轉錄完再換成正式版：摘要、決議、待辦、未決問題，每一條都附時間點，點了就從那裡播。會議紀錄可以匯出成 Markdown、PDF、Word；逐字稿可以存成 txt、srt、vtt 或 Word。</p>
<p>Google Meet 也有內建的中文逐字稿，怎麼開、哪些方案能用，請看<a href="/guides/google-meet-transcript/">Google Meet 中文逐字稿</a>這篇。</p>
`,
      faq: [
        ['會議軟體會通知其他人我在錄音嗎？', '不會。拾音不加入會議，也不經過會議軟體，所以會議裡不會顯示錄音中。錄音前請自己告知與會者。'],
        ['支援哪些會議軟體？', '只要聲音是從這台 Mac 播出來的都可以：Zoom、Microsoft Teams、Google Meet、Webex、Slack、LINE 通話都行。'],
        ['可以錄現場的會議嗎？', '可以，錄音來源選「只錄麥克風」。人多、比較吵時，可以先選「大約幾個人」，說話者會分得比較準。'],
        ['需要哪個版本的 macOS？', 'macOS 26 以上，Apple Silicon（M1 以上），記憶體 8 GB 以上。'],
      ],
    },
    en: {
      title: 'How to Record Zoom, Teams and Google Meet on a Mac | Shiyin',
      description: 'Four ways to record online meetings on a Mac, compared: built-in recording, BlackHole, meeting bots, and capturing system audio with a live transcript.',
      h1: 'How to record Zoom, Teams and Google Meet on a Mac',
      lead: 'Recording the other side of a call on a Mac used to mean installing a virtual audio driver like BlackHole. macOS now lets apps capture the computer’s audio directly. Here is how the common methods compare, and how to record with a live transcript in Shiyin.',
      body: `
<h2>The common methods</h2>
${table(['Method', 'What you do', 'Downsides'], [
  ['Built-in recording', 'Click Record in Zoom, Teams or Meet', 'Usually needs the host’s permission, sometimes a paid plan; you get a video file and still need a transcript'],
  ['Virtual audio driver (BlackHole, Loopback)', 'Install an audio driver and build a Multi-Output Device in Audio MIDI Setup', 'Fiddly setup; the volume keys don’t work while a Multi-Output Device is selected'],
  ['A meeting bot from a cloud note taker', 'Invite the bot to the call', 'Everyone sees the bot; audio goes to the vendor; some companies don’t allow it'],
  ['Capture system audio directly (Shiyin)', 'Allow “System Audio Recording” the first time', 'Needs macOS 26 and Apple Silicon'],
])}

<h2>Recording a call with Shiyin</h2>
<ol>
<li><a href="/en/#download">Download Shiyin</a>. On first launch, allow the microphone and download the transcription models (about 1.7 GB; macOS built-in recognition is used until they’re ready).</li>
<li>Set the source to “Microphone + computer audio”. To record only the other side, choose “Computer audio only”.</li>
<li>When the meeting starts, click Record (⌘R), or press ⌃⌥⌘R from any app. The first time, macOS asks for System Audio Recording permission: click Allow.</li>
<li>You can close the main window while recording. The menu bar shows that you’re recording and lets you pause or stop.</li>
<li>Click Stop when the meeting ends. Shiyin transcribes on your Mac, tells the speakers apart and writes the meeting notes.</li>
</ol>
<p>When Zoom, Teams or Google Meet starts using the microphone, Shiyin asks whether to record, and reminds you to stop when the meeting seems to be over. It only asks; it never starts recording on its own.</p>

<h2>Things to know</h2>
<ul>
<li><strong>Headphones are fine.</strong> Shiyin records what the Mac plays, not what the speakers put back into the microphone.</li>
<li><strong>You and the others are on separate channels.</strong> Your microphone and the computer audio are recorded to the left and right channels, which helps transcription and speaker identification.</li>
<li><strong>All of the Mac’s audio is captured.</strong> Notification sounds and music get recorded too, so mute them during the call.</li>
<li><strong>Silence gets flagged.</strong> If no computer audio arrives for 15 seconds, or the microphone hears nothing, is too quiet or the room is too noisy, the recording screen tells you.</li>
<li><strong>Switching headphones mid-call is fine.</strong> Shiyin reconnects to the new output and keeps recording.</li>
<li><strong>Tell people you’re recording.</strong></li>
</ul>

<h2>After the meeting</h2>
<p>Draft notes appear right after you stop, written from the live transcript, and are replaced when the final transcript is ready: a summary, decisions, action items and open questions, each with a timestamp that plays the moment it came from. Export notes as Markdown, PDF or Word, and transcripts as txt, srt, vtt or Word.</p>
`,
      faq: [
        ['Will the meeting app tell others I’m recording?', 'No. Shiyin doesn’t join the meeting or go through the meeting app, so nothing shows up in the call. Tell the other participants yourself.'],
        ['Which meeting apps work?', 'Anything that plays audio on your Mac: Zoom, Microsoft Teams, Google Meet, Webex, Slack huddles and so on.'],
        ['Can it record in-person meetings?', 'Yes. Choose “Microphone only”. In a crowded or noisy room, tell Shiyin roughly how many people there are and speakers are separated more accurately.'],
        ['Which macOS version do I need?', 'macOS 26 or later on Apple Silicon (M1 or later), with 8 GB of memory or more.'],
      ],
    },
  },

  {
    slug: 'mandarin-english-transcription',
    published: '2026-10-21',
    updated: '2026-12-29',
    zh: {
      title: '中英夾雜的會議逐字稿怎麼轉才準？Breeze ASR 25 和 Whisper 比較｜拾音 Shiyin',
      description: '台灣會議常常中文夾英文，一般語音辨識容易把英文聽成中文字。這篇整理 Breeze ASR 25 和 Whisper 的錯誤率比較，以及在 Mac、Windows 上用它轉錄、校正專有名詞的方法。',
      h1: '中英夾雜的會議逐字稿怎麼轉才準',
      lead: '台灣的會議常常一句話裡夾英文，語音辨識很容易把英文聽成中文字。這篇說明原因、Breeze ASR 25 改善了多少，以及在 Mac、Windows 上用它轉錄的方法。',
      body: `
<h2>為什麼中英夾雜容易轉錯</h2>
<p>多數語音辨識模型的訓練資料以單一語言為主。一句中文講到一半換成英文，模型常常照前面的語言繼續猜，把「deploy」寫成發音相近的中文字，或乾脆換成中文的說法。產品名、縮寫、人名這類訓練資料裡少見的詞，錯得更多。</p>

<h2>Breeze ASR 25 是什麼</h2>
<p>Breeze ASR 25 是聯發創新基地（MediaTek Research）在 2025 年 6 月開源的語音辨識模型，以 OpenAI 的 Whisper large-v2 為基礎，加強台灣中文和中英夾雜，授權是 Apache 2.0（<a href="${BREEZE}">Hugging Face 模型頁</a>、<a href="${BREEZE_NEWS}">INSIDE 報導</a>）。</p>
<p>模型頁公布的錯誤率（WER，越低越好）：</p>
${table(['測試資料', 'Whisper large-v2', 'Whisper large-v3', 'Breeze ASR 25'], [
  ['CSZS-zh-en（中英夾雜）', '29.49', '26.43', '13.01'],
  ['ASCEND（中英混合對話）', '21.14', '23.22', '17.74'],
  ['Common Voice 16 zh-TW（台灣中文）', '9.84', '8.95', '7.97'],
])}
<p>中英夾雜的那一組，Breeze ASR 25 的錯誤率比 large-v2 少 56%、比 large-v3 少 51%；中英混合對話少 16% 和 24%，台灣中文少 19% 和 11%。</p>
<p class="note">數字取自模型頁，2026 年 12 月查證。實際會議的準確度還會受收音距離、雜音、搶話影響。</p>

<h2>在 Mac、Windows 上用 Breeze ASR 25</h2>
<p>模型本身要自己架環境才能跑。拾音把它包進 Mac 和 Windows 的 app，用 whisper.cpp 在本機執行，不用裝 Python 或 ffmpeg：</p>
<ol>
<li><a href="/#download">下載拾音</a>（Mac 或 Windows），第一次打開時下載轉錄模型（約 1.7 GB）。</li>
<li>按「錄音」開始錄，或把已經錄好的音檔、影片（m4a、mp3、wav、mp4、mov 等）拖進視窗。</li>
<li>停止後拾音在本機轉錄，逐字稿每一段都標上說話者和時間點。</li>
</ol>
<p>英文會議同樣用 Breeze ASR 25，日文、韓文會議改用 Whisper large-v3-turbo，廣東話會議用 Qwen3-ASR。開始錄音後拾音會自己判斷是哪一種語言。</p>

<h2>讓專有名詞也轉對</h2>
<ul>
<li><strong>詞彙表</strong>：把產品名、人名、縮寫加進詞彙表，轉錄時會當成提示。</li>
<li><strong>逐字稿校正</strong>：轉錄完，整理工具會依詞彙表和上下文，找出可能聽錯的字（同音字、專有名詞）標在逐字稿裡，你按「接受」才會改，也可以還原。</li>
<li><strong>用詞修正</strong>：同一個錯字可以整場一起改，逐字稿和會議紀錄一起換。</li>
<li><strong>詞彙表建議</strong>：拾音會從參加者、說話者名字、校正過的字建議要加進詞彙表的詞。</li>
</ul>

<h2>不適合的情況</h2>
<p>拾音目前不支援台語。會議裡台語很多的話，可以考慮專門支援台語的服務，例如雅婷逐字稿。</p>
`,
      faq: [
        ['一定要網路嗎？', '只有第一次下載模型時要。之後轉錄、分說話者都在本機，不需要網路。'],
        ['可以只用 macOS 內建的辨識嗎？', '可以，在 Mac 的設定裡改用 macOS 內建辨識，不用下載模型、速度快很多，但不會參考詞彙表，中英夾雜的準確度也比較差。'],
        ['錄音會上傳嗎？', '預設不會。轉錄在你的電腦上完成，整理會議紀錄時，逐字稿的文字會送到你選的整理工具。自己選了用拾音雲端或公司的伺服器轉錄時，錄音才會上傳。'],
        ['支援台語嗎？', '目前不支援。我們試過聯發科開源的台語模型，準確度還不夠用在會議紀錄，有更好的模型會再評估。會議語言可以選中文、英文、日文、廣東話或韓文。'],
      ],
    },
  },

  {
    slug: 'offline-transcription-mac',
    published: '2026-10-21',
    updated: '2026-12-29',
    zh: {
      title: '會議錄音不想上傳？Mac 離線轉逐字稿的方法｜拾音 Shiyin',
      description: '大部分逐字稿服務要把錄音上傳到雲端。這篇說明在 Mac 上離線轉錄會議、分說話者的方法，哪些步驟會用到網路，以及完全不連網的設定。',
      h1: '會議錄音不想上傳？在 Mac 上離線轉逐字稿',
      lead: '大部分逐字稿服務要把錄音上傳到雲端。如果會議內容不能外流，可以讓轉錄完全在自己的 Mac 上完成。這篇說明哪些步驟可以離線、哪些會用到網路。',
      body: `
<h2>什麼時候需要離線轉錄</h2>
<ul>
<li>公司規定不能用雲端錄音服務，或不能讓會議機器人加入。</li>
<li>跟客戶、律師、醫師的對話，或人資面談這類要保密的內容。</li>
<li>不想讓錄音存在別人的伺服器上。雲端服務會不會保留錄音、拿去改進模型，各家規定不同，要看各自的服務條款。</li>
</ul>

<h2>拾音的每個步驟在哪裡做</h2>
${table(['步驟', '在哪裡做', '要網路嗎'], [
  ['錄音', '你的 Mac', '不用'],
  ['錄音中的即時逐字稿', '你的 Mac（macOS 內建的語音辨識）', '不用'],
  ['正式轉錄', '你的 Mac（whisper.cpp＋Breeze ASR 25；日文、韓文、廣東話用別的模型）', '只有第一次下載模型時要'],
  ['說話者辨識、記住聲紋', '你的 Mac', '不用'],
  ['整理會議紀錄、對會議提問', '你選的整理工具', '用 ChatGPT、Claude 或 API 時要；用本機的 Ollama、LM Studio，或選「不整理」就不用'],
])}
<p>用 ChatGPT、Claude 或 API 整理時，送出去的是文字：逐字稿、你的筆記和詞彙表、會議標題和日期這類基本資料、你加入的參考文件讀出來的文字，錄音中有截圖時截圖也會一起送。錄音檔不會送出去。</p>
<p>錄音檔只有在你自己打開會上傳的功能時才會離開 Mac，例如用拾音雲端或公司的拾音伺服器轉錄${RECORDS ? '、把會議存到雲端' : ''}、用 iCloud 同步（在裝置上加密後才上傳）、分享會議。這類功能都沒打開，錄音就只在這台 Mac。</p>

<h2>完全不連網的設定</h2>
<ol>
<li>在有網路的時候先把轉錄模型下載好（第一次打開的引導，或設定的「模型與空間」）。</li>
<li>在 Mac 上裝好 Ollama 或 LM Studio，下載一個本機模型。</li>
<li>拾音的設定 → 整理工具，選「OpenAI 相容 API」，網址填 Ollama 或 LM Studio 的本機網址（不用 key）。</li>
<li>或者整理工具選「不整理」，只留逐字稿。</li>
</ol>
<p class="note">本機模型整理出來的會議紀錄好不好，要看模型大小和你的 Mac 記憶體。小模型可能漏掉細節，建議先拿一場會議試試。</p>

<h2>資料存在哪裡</h2>
<p>錄音、逐字稿、會議紀錄和聲紋都存在這台 Mac 的「~/Library/Application Support/Shiyin」裡。刪除的會議會先放進垃圾桶，30 天內可以還原。「輔助說明 → 回報問題…」只會附上版本和環境，不含會議內容。</p>
<p>拾音是開源的（AGPL-3.0 授權），原始碼在 <a href="${GITHUB}">GitHub</a>，想確認它有沒有偷偷上傳資料，可以自己看。</p>

<h2>用 Windows、iPhone 也可以嗎</h2>
<p>Windows 11 可以：<a href="/windows/">拾音的 Windows 版</a>一樣在自己的電腦上轉錄，有 NVIDIA 或 AMD 顯示卡時比較快。iPhone 不行：<a href="/iphone/">iPhone 版</a>在手機上錄音、看即時逐字稿，正式轉錄要靠伺服器；想留在自己的裝置上，就把會議同步到 Mac 轉錄。</p>

<h2>跟雲端服務比</h2>
<p>雲端服務的好處是不用自己的電腦轉錄、在網頁上就能看，也比較容易跟同事一起編輯。離線轉錄的代價是要有一台夠力的 Mac（Apple Silicon、8 GB 以上記憶體），轉錄速度看電腦而定。各家工具在哪裡轉錄，看<a href="/guides/meeting-notes-apps-compared/">會議記錄工具比較</a>。</p>
`,
      faq: [
        ['即時逐字稿會上傳嗎？', '不會。錄音中的即時逐字稿用的是 macOS 內建、在裝置上執行的語音辨識。'],
        ['聲紋會傳到哪裡嗎？', '不會。聲紋只存在這台 Mac，可以在設定裡查看、刪除，或整個關掉。'],
        ['離線轉錄會比較不準嗎？', '不一定。拾音用的 Breeze ASR 25 針對台灣中文和中英夾雜訓練過，在中英夾雜的測試資料上，錯誤率比 Whisper large-v2 少 56%（<a href="/guides/mandarin-english-transcription/">數字和來源</a>）。'],
        ['可以給同事看嗎？', '可以匯出成 Markdown、PDF、Word，或把整場會議打包成 .shiyin 傳給同事，對方用拾音雙擊就能匯入。'],
      ],
    },
    en: {
      title: 'Local Meeting Transcription on a Mac, Fully Offline | Shiyin',
      description: 'How to transcribe meetings and identify speakers entirely on your Mac: which steps need the internet, and how to set up a fully offline workflow.',
      h1: 'Local meeting transcription on a Mac',
      lead: 'Most transcription services upload your recordings to the cloud. If a meeting can’t leave your hands, the whole transcript can be made on your own Mac. Here is which steps stay offline and which use the internet.',
      body: `
<h2>When local transcription matters</h2>
<ul>
<li>Your company doesn’t allow cloud recording services or meeting bots.</li>
<li>Conversations with clients, lawyers or doctors, or HR interviews that must stay confidential.</li>
<li>You’d rather not keep recordings on someone else’s servers. Whether a cloud service keeps audio or uses it to improve its models depends on its terms.</li>
</ul>

<h2>Where each step happens in Shiyin</h2>
${table(['Step', 'Where', 'Internet?'], [
  ['Recording', 'Your Mac', 'No'],
  ['Live transcript while recording', 'Your Mac (macOS on-device speech recognition)', 'No'],
  ['Final transcription', 'Your Mac (whisper.cpp with Breeze ASR 25, Whisper large-v3-turbo for Japanese and Korean, or Qwen3-ASR for Cantonese)', 'Only to download the models once'],
  ['Speaker identification and voiceprints', 'Your Mac', 'No'],
  ['Meeting notes and questions', 'The summarizer you choose', 'Yes with ChatGPT, Claude or an API; no with a local model in Ollama or LM Studio, or with “Don’t summarize”'],
])}
<p>When notes are written with ChatGPT, Claude or an API, what’s sent is text: the transcript, your notes and glossary, basic details such as the meeting title and date, and the text of any reference documents you add, plus any screenshots you took during the meeting. The audio isn’t sent.</p>
<p>The recording leaves your Mac only if you turn on a feature that uploads it, such as transcription on Shiyin Cloud or your company’s Shiyin server, ${RECORDS ? 'storing meetings in the cloud, ' : ''}iCloud sync (encrypted on the device first) or sharing a meeting. With no such feature on, it stays on this Mac.</p>

<h2>A fully offline setup</h2>
<ol>
<li>Download the transcription models while you’re online (during first launch, or in Settings → Models & Storage).</li>
<li>Install Ollama or LM Studio and download a local model.</li>
<li>In Shiyin, open Settings → Summarizer, choose “OpenAI-compatible API” and enter the local Ollama or LM Studio address (no key needed).</li>
<li>Or choose “Don’t summarize” and keep just the transcript.</li>
</ol>
<p class="note">How good the notes are depends on the local model and your Mac’s memory. Small models can miss details, so try one meeting first.</p>

<h2>Where your data lives</h2>
<p>Recordings, transcripts, notes and voiceprints are stored in ~/Library/Application Support/Shiyin on your Mac. Deleted meetings go to a trash you can restore from for 30 days. Help → Report a Problem only includes your version and setup, never meeting content.</p>
<p>Shiyin is open source under the GNU AGPL-3.0. The code is on <a href="${GITHUB}">GitHub</a> if you want to check for yourself that nothing is uploaded.</p>

<h2>What about Windows and iPhone?</h2>
<p>Windows 11 works the same way: <a href="/en/windows/">Shiyin for Windows</a> transcribes on your own PC, faster with an NVIDIA or AMD graphics card. The <a href="/en/iphone/">iPhone app</a> records and shows a live transcript on the phone, but its final transcript is made on a server. To keep a phone recording local, sync the meeting to your Mac and transcribe it there.</p>

<h2>Compared with cloud services</h2>
<p>Cloud services work in the browser, don’t need a powerful computer, and make editing with colleagues easier. Local transcription needs a capable Mac (Apple Silicon, 8 GB of memory or more), and its speed depends on that Mac. See <a href="/en/guides/meeting-notes-apps-compared/">where each app transcribes</a>.</p>
`,
      faq: [
        ['Is the live transcript uploaded?', 'No. The live transcript uses the speech recognition built into macOS, which runs on the device.'],
        ['Where do voiceprints go?', 'Nowhere. They stay on your Mac, and you can view, delete or turn them off in Settings.'],
        ['Which languages can it transcribe?', 'English, Chinese (including Mandarin mixed with English), Japanese, Cantonese and Korean (experimental). Shiyin detects English, Chinese, Japanese and Korean after you start recording.'],
        ['Can I share notes with colleagues?', 'Export them as Markdown, PDF or Word, or send the whole meeting as a .shiyin file that opens in Shiyin with a double-click.'],
      ],
    },
    ja: {
      title: 'Mac で会議をローカル文字起こし（ボット不要・無料・オープンソース）｜拾音 Shiyin',
      description: '録音をクラウドにアップロードせず、Mac の中で会議を文字起こしして話者を識別する方法。インターネットが必要な場面と、完全にオフラインで使う設定も説明します。',
      h1: 'Mac で会議をローカル文字起こしする',
      lead: '多くの文字起こしサービスは録音をクラウドにアップロードします。拾音なら、録音から文字起こし、話者の識別まで Mac の中で完結します。日本語の会議にも対応しています。',
      body: `
<h2>日本語の会議の文字起こし</h2>
<ul>
<li>日本語の会議は Whisper large-v3-turbo で文字起こしします。初めて日本語の会議を文字起こしするときに、モデル（約 570 MB）をダウンロードします。</li>
<li>録音中のリアルタイム文字起こしは、macOS に内蔵された端末上の音声認識を使います。</li>
<li>録音を始めて約 10 秒で、日本語・英語・中国語・韓国語のどれかを自動で判定します。</li>
<li>議事録と文字起こしは日本語で作られ、PDF と Word には日本語のフォントが使われます。</li>
</ul>
<p class="note">アプリの表示は英語、繁体字中国語、簡体字中国語のみです。日本語の macOS では英語で表示されます。</p>

<h2>どこで処理されるか</h2>
${table(['処理', '場所', 'インターネット'], [
  ['録音', 'あなたの Mac', '不要'],
  ['録音中のリアルタイム文字起こし', 'あなたの Mac（macOS 内蔵の音声認識）', '不要'],
  ['文字起こし', 'あなたの Mac（whisper.cpp）', '最初にモデルをダウンロードするときだけ必要'],
  ['話者の識別、声の記憶', 'あなたの Mac', '不要'],
  ['議事録の作成、会議への質問', '選んだまとめツール', 'ChatGPT、Claude、API を使うときは必要。ローカルの Ollama、LM Studio、または「Don’t summarize」なら不要'],
])}
<p>ChatGPT、Claude、API で議事録を作るときに送られるのはテキスト（文字起こし、メモと用語集、タイトルや日付などの基本情報、追加した参考資料の文字）と、録音中に撮ったスクリーンショットです。録音ファイルは送られません。</p>
<p>録音が Mac の外に出るのは、アップロードする機能を自分でオンにしたときだけです。たとえば、拾音クラウドや会社の拾音サーバーでの文字起こし、${RECORDS ? '会議のクラウド保存、' : ''}iCloud 同期（端末で暗号化してからアップロード）、会議の共有です。</p>

<h2>オンライン会議もボットなしで録音</h2>
<p>録音ソースを「Microphone + computer audio」にすると、Zoom、Teams、Google Meet の相手の声も録音されます。会議にボットを参加させる必要はなく、ほかの参加者の画面には何も表示されません。初めてコンピュータの音声を録音するとき、macOS が「システムオーディオ録音」の許可を求めるので、許可してください。</p>

<h2>完全にオフラインで使う</h2>
<ol>
<li>インターネットにつながっているときに、文字起こしのモデルをダウンロードしておきます。</li>
<li>Ollama か LM Studio をインストールして、ローカルのモデルをダウンロードします。</li>
<li>拾音の Settings → Summarizer で「OpenAI-compatible API」を選び、Ollama か LM Studio のローカルのアドレスを入力します（キーは不要）。</li>
<li>または「Don’t summarize」を選んで、文字起こしだけを残します。</li>
</ol>
<p class="note">ローカルのモデルで作る議事録の質は、モデルの大きさと Mac のメモリによって変わります。まず 1 回の会議で試してください。</p>

<h2>データの保存場所</h2>
<p>録音、文字起こし、議事録、声のデータはすべて Mac の「~/Library/Application Support/Shiyin」に保存されます。拾音は AGPL-3.0 ライセンスのオープンソースで、コードは <a href="${GITHUB}">GitHub</a> で確認できます。</p>
`,
      faq: [
        ['料金はかかりますか？', '拾音は無料です。議事録の作成には、手持ちの ChatGPT や Claude のサブスクリプション、または API の利用料がかかります。「Don’t summarize」を選べば費用はかかりません。'],
        ['必要な環境は？', 'macOS 26 以降、Apple シリコン（M1 以降）、メモリ 8 GB 以上です。Windows 11（x64、ARM）用の<a href="/ja/windows/">Windows 版</a>もあります。'],
        ['話者は分けられますか？', 'はい。話者を自動で識別し、名前を付けると声を覚えて次の会議から自動で名前を入れます。間違いは統合や行ごとの修正で直せます。'],
        ['アプリは日本語で表示されますか？', 'いいえ。アプリの表示は英語、繁体字中国語、簡体字中国語のみです。会議の言語は日本語を選べます。'],
      ],
    },
  },

  {
    slug: 'chatgpt-claude-meeting-notes',
    published: '2026-10-21',
    updated: '2026-12-29',
    zh: {
      title: '用 ChatGPT、Claude 整理會議記錄：用現有的訂閱就好｜拾音 Shiyin',
      description: '已經有 ChatGPT 或 Claude 的訂閱，就不一定要再訂會議記錄工具。這篇比較手動把逐字稿貼給 ChatGPT，和用拾音自動整理、每一條附時間點的差別。',
      h1: '用自己的 ChatGPT、Claude 訂閱整理會議記錄',
      lead: '很多人已經有 ChatGPT 或 Claude 的訂閱。與其再付一份會議記錄工具的月費，可以讓它們直接幫你整理。這篇比較手動貼逐字稿，和讓拾音自動整理的差別。',
      body: `
<h2>手動把逐字稿貼給 ChatGPT 的麻煩</h2>
<ul>
<li>要先有逐字稿。錄音、轉逐字稿要另外處理。</li>
<li>一小時的會議逐字稿很長，有時要分段貼。</li>
<li>整理出來的內容沒有時間點，看到可疑的地方，要回頭在錄音裡找。</li>
<li>每次都要重打一樣的提示詞，格式也不一定每次一樣。</li>
<li>人名、專有名詞聽錯了，AI 也只能照錯的寫。</li>
</ul>

<h2>拾音怎麼用你的訂閱</h2>
<p>Claude Code（claude 指令）和 Codex（codex 指令）是 Anthropic、OpenAI 官方的命令列工具，登入後用的是你的 Claude、ChatGPT 訂閱。拾音錄完、轉錄完以後，把逐字稿、你的筆記和詞彙表交給它，照範本整理成會議紀錄：</p>
<ul>
<li><strong>摘要、決議、待辦、未決問題</strong>，每一條後面都有時間點，點了從錄音那裡開始播。</li>
<li><strong>待確認</strong>：AI 不確定的人名、專有名詞、負責人和期限會列出來問你，你回答後再依答案修正紀錄，不會自己亂猜。</li>
<li><strong>範本</strong>：一般會議、一對一、訪談、課堂／演講、腦力激盪，也可以自己做。</li>
<li><strong>對會議提問</strong>：例如「預算最後決定多少？」，回答附時間點，也可以一次問所有會議。</li>
</ul>

<h2>設定步驟</h2>
<ol>
<li>照官方說明安裝 Claude Code 或 Codex，在終端機登入一次（Mac、Windows 都一樣）。已經裝了 Codex 桌面版（Mac 上新版叫 ChatGPT）、在裡面登入過的話，拾音會直接用它附的 codex，不用另外安裝；只有 Claude 桌面版的話，還是要另外安裝 Claude Code，拾音的設定裡會附上安裝指令。</li>
<li>打開拾音的設定 → 整理工具，選 Claude Code 或 Codex。</li>
<li>之後每場會議停止錄音，就會自動整理。</li>
</ol>
<p>沒有訂閱也可以用 API key（Anthropic、OpenAI、Gemini，或 Groq、OpenRouter 這類 OpenAI 相容的服務），或本機的 Ollama、LM Studio。都不想設定的話，登入拾音雲端，免費方案每月可以整理 10 次。</p>

<h2>會送出哪些資料、要多少錢</h2>
<p>送給整理工具的是文字：逐字稿、你的筆記和詞彙表、會議標題和日期這類基本資料、你加入的參考文件讀出來的文字，有截圖時連截圖一起送，錄音檔不會送給整理工具。拾音本身免費；整理用到的是你訂閱方案的額度，或 API 的用量。各方案能用多少，以 OpenAI、Anthropic 當時的規定為準。</p>
<p>不想讓任何文字離開 Mac 的話，看<a href="/guides/offline-transcription-mac/">離線轉錄</a>這篇。</p>
`,
      faq: [
        ['一定要訂閱嗎？', '不用。可以用 API key 按用量付費、用本機模型，或選「不整理」只留逐字稿，完全免費。'],
        ['整理得好不好？', '看你選的模型。拾音會把不確定的地方列在「待確認」，每一條也都有時間點可以回頭聽，方便你檢查。'],
        ['可以改整理的格式嗎？', '可以。設定裡的範本可以修改，也可以自己做新的範本。'],
        ['會議紀錄可以改嗎？', '可以直接編輯，每次修改都會留版本，可以復原。'],
      ],
    },
    en: {
      title: 'Meeting Notes with Your ChatGPT or Claude Subscription | Shiyin',
      description: 'You may not need another subscription. Pasting a transcript into ChatGPT by hand, compared with letting Shiyin write timestamped notes for you.',
      h1: 'Meeting notes with your own ChatGPT or Claude subscription',
      lead: 'Plenty of people already pay for ChatGPT or Claude. Instead of adding another monthly plan for a meeting note taker, you can have them write the notes. Here is how pasting a transcript by hand compares with letting Shiyin do it.',
      body: `
<h2>The trouble with pasting a transcript into ChatGPT</h2>
<ul>
<li>You need a transcript first, which means recording and transcribing somewhere else.</li>
<li>An hour-long transcript is long, and sometimes has to be pasted in parts.</li>
<li>The notes come back without timestamps, so checking a doubtful line means hunting through the recording.</li>
<li>You type the same prompt every time, and the format drifts.</li>
<li>If a name or term was misheard, the AI repeats the mistake.</li>
</ul>

<h2>How Shiyin uses your subscription</h2>
<p>Claude Code (the <code>claude</code> command) and Codex (the <code>codex</code> command) are the official command-line tools from Anthropic and OpenAI. Once you sign in, they run on your Claude or ChatGPT plan. After a meeting is transcribed, Shiyin hands them the transcript, your notes and your glossary, and they write the notes from a template:</p>
<ul>
<li><strong>Summary, decisions, action items and open questions</strong>, each with a timestamp that plays the original audio.</li>
<li><strong>To confirm</strong>: names, terms, owners and due dates the AI isn’t sure about are listed for you to answer, and the notes are revised from your answers instead of guessed.</li>
<li><strong>Templates</strong>: General meeting, One-on-one, Interview, Lecture / talk, Brainstorm, or your own.</li>
<li><strong>Ask your meetings</strong>: “What budget did we settle on?” gets an answer with timestamps, across one meeting or all of them.</li>
</ul>

<h2>Setup</h2>
<ol>
<li>Install Claude Code or Codex following the official instructions and sign in once in Terminal. If you already use the Codex desktop app (now called ChatGPT on the Mac) and are signed in there, Shiyin uses the codex that comes with it, so there’s nothing else to install. The Claude desktop app isn’t enough on its own: install Claude Code as well, and Shiyin shows the install command in Settings.</li>
<li>In Shiyin, open Settings → Summarizer and choose Claude Code or Codex.</li>
<li>From then on, notes are written automatically when you stop recording.</li>
</ol>
<p>No subscription? Use an API key (Anthropic, OpenAI, Gemini, or OpenAI-compatible services such as Groq and OpenRouter), or a local model in Ollama or LM Studio. To skip the setup, sign in to Shiyin Cloud: the free plan writes notes 10 times a month.</p>

<h2>What is sent, and what it costs</h2>
<p>The summarizer gets text: the transcript, your notes and glossary, basic details such as the meeting title and date, and the text of any reference documents you add, plus any screenshots you took. The audio never goes. Shiyin itself is free; writing notes uses your plan’s allowance or your API usage, subject to whatever limits OpenAI and Anthropic set for your plan.</p>
<p>To keep every word on your Mac, see <a href="/en/guides/offline-transcription-mac/">local meeting transcription</a>.</p>
`,
      faq: [
        ['Do I need a subscription?', 'No. You can pay per use with an API key, run a local model, or choose “Don’t summarize” and keep just the transcript for free.'],
        ['How good are the notes?', 'That depends on the model. Shiyin lists what it isn’t sure about under “To confirm”, and every item has a timestamp so you can check it against the recording.'],
        ['Can I change the format?', 'Yes. Edit the templates in Settings or make your own.'],
        ['Can I edit the notes?', 'Yes. Edit them directly; every change is versioned and can be undone.'],
      ],
    },
  },

  {
    slug: 'meeting-notes-apps-compared',
    published: '2026-10-21',
    updated: '2026-12-29',
    zh: {
      title: '會議記錄工具比較 2026：拾音、Notta、Otter、Granola、Notion、雅婷｜拾音 Shiyin',
      description: '比較十種會議記錄、逐字稿工具的價格、錄音在哪裡轉、要不要會議機器人、中文支援和平台，包含 Teams、Google Meet 內建的功能，也寫出拾音不適合的情況。2026 年 12 月查證，附來源。',
      h1: '會議記錄工具比較：拾音和其他常見工具差在哪',
      lead: '選會議記錄工具，最常卡在三件事：錄音能不能上傳、中文夾英文轉得準不準、要不要再付一份月費。下面照這三件事整理十種工具。拾音是我們自己做的，所以也寫出它不適合的情況。',
      body: `
<h2>先說結論</h2>
<ul>
<li><strong>錄音不想上傳、會議常常中文夾英文</strong>：拾音。Mac 和 Windows 版免費、在自己的電腦上轉錄。只用 Mac、會議語言很多種，也可以看 MacWhisper。</li>
<li><strong>公司已經付費用 Teams 或 Google Workspace</strong>：先看你的方案有沒有內建的逐字稿。兩個都支援繁體中文，有的話不用多裝東西。</li>
<li><strong>會議裡常講台語</strong>：雅婷逐字稿。</li>
<li><strong>筆記本來就都放在 Notion</strong>：Notion 的 AI 會議筆記，要 Business 以上的方案。</li>
<li><strong>要派機器人代替你進會議</strong>：Notta 或 Otter。</li>
</ul>

<h2>一覽表</h2>
${table(['工具', '價格', '錄音在哪裡轉', '會議機器人', '中文', '平台'], [
  ['拾音', 'App 免費，Mac、Windows 版開源（AGPL-3.0）；拾音雲端可以不用，每月 2 小時免費，要更多從 NT$299 起', 'Mac、Windows：你的電腦。iPhone：拾音雲端或公司的伺服器', '不用', '支援，針對台灣中文夾英文；也支援廣東話', 'Mac（macOS 26、Apple Silicon）、Windows 11、iPhone 和 iPad'],
  ['Notta', '免費每月 120 分鐘、每次最多 3 分鐘；Pro 年繳每月 US$8.17，1,800 分鐘', '雲端（AWS）', '有，可進 Zoom、Teams、Meet、Webex；不用機器人的電腦版還是 Beta', '支援；自訂詞彙只列英文、日文', '網頁、手機、Chrome 外掛、電腦（Beta）'],
  ['Otter', '免費每月 300 分鐘、每次最多 30 分鐘；Pro 年繳每月 US$8.33，1,200 分鐘', '雲端', '有，可進 Zoom、Teams、Meet', '列出簡體中文和廣東話，沒有列繁體', '網頁、手機、Mac、Windows'],
  ['Granola', '免費版保留 30 天紀錄；Business 每人每月 US$14', '傳到轉錄服務（Deepgram、AssemblyAI）；電腦版不保留錄音', '不用', '有多語言，沒有列出是哪些', 'Mac、Windows、iOS、Android'],
  ['Notion AI 會議筆記', '要 Business 以上的方案，官網標示每人每月 US$20', '傳到 Notion 的合作廠商轉錄，廠商不保留錄音', '不用', '支援繁體中文、廣東話', 'Notion 的電腦版、網頁和手機（手機只錄麥克風）'],
  ['Teams 內建逐字稿', '說明頁沒有寫費用，看公司的 Microsoft 365 方案；AI 重點整理要 Teams Premium 或 Copilot 授權', 'Microsoft 的雲端，存在主辦人的 OneDrive', '不用', '支援中文（繁體，台灣）', '只能從電腦版開始'],
  ['Google Meet 內建', '逐字稿要 Workspace Business Standard 以上等版本；「幫我做筆記」要符合資格的 Workspace 或 Google AI 方案', 'Google 的雲端，存在主辦人的雲端硬碟', '不用', '支援繁體中文；「幫我做筆記」一場只能用一種語言', '逐字稿：電腦、Android'],
  ['雅婷逐字稿', '可免費下載；價格要登入才看得到', '上傳到雅婷的服務', '不用，用 Chrome 外掛錄 Google Meet', '支援，包含台語、廣東話和中英夾雜', '網頁、iPhone、Chrome 外掛'],
  ['Meetily', '社群版免費、開源（MIT）；Pro 年繳每月 US$10', '你的電腦', '不用', 'Whisper 支援的語言，含中文', 'Mac、Windows、Linux、iPhone'],
  ['MacWhisper', '有免費版；Pro 一次付清 64 歐元', '你的 Mac', '不用', '用 Whisper 等模型，官網寫 100 種語言', 'Mac'],
])}
<p class="note">價格和功能取自各家的官網或說明文件，2026 年 12 月 29 日查證，來源列在最下面。之後可能會變，決定前請看各家官網。</p>

<h2>拾音的不同之處</h2>
<ul>
<li><strong>在自己的電腦上轉錄</strong>：Mac、Windows 版的轉錄、說話者辨識、聲紋都在本機。整理時送出去的是文字（逐字稿、筆記、參考文件）和會議中的截圖，不送錄音檔；改用本機的 Ollama、LM Studio 就完全不連網（<a href="/guides/offline-transcription-mac/">離線轉錄</a>）。電腦跑得慢的話，可以自己選拾音雲端轉錄，這時錄音才會上傳，轉完就刪掉。</li>
<li><strong>台灣中文夾英文</strong>：用 Breeze ASR 25，在中英夾雜的測試資料上，錯誤率比 Whisper large-v2 少 56%、比 large-v3 少 51%（<a href="/guides/mandarin-english-transcription/">詳細比較</a>）。</li>
<li><strong>說話者辨識免費</strong>：自動分出說話者，記住聲音，下次自動帶名字；分錯了可以合併、改某一句。</li>
<li><strong>不用再付月費</strong>：整理用你已經有的 ChatGPT、Claude 訂閱（<a href="/guides/chatgpt-claude-meeting-notes/">怎麼設定</a>）。</li>
<li><strong>紀錄查得回原話</strong>：每一條都附時間點，AI 不確定的人名和期限會列在「待確認」問你。</li>
<li><strong>不用機器人</strong>：直接錄電腦的聲音，會議裡不會多一個筆記助理（<a href="/guides/record-online-meetings-mac/">錄線上會議的方法</a>）。</li>
</ul>

<h2>其他工具比較適合的情況</h2>
<ul>
<li><strong>要用 Android 手機錄</strong>：拾音沒有 Android 版。Notta、Otter、Granola 都有手機 app。</li>
<li><strong>用 iPhone 錄，但錄音不能上傳</strong>：拾音的 iPhone 版轉錄要靠伺服器（拾音雲端或公司自己架的）。要全部在自己的裝置上做，先在 iPhone 錄，再用 iCloud 或檔案傳到 Mac 轉錄。</li>
<li><strong>會議裡常講台語</strong>：雅婷逐字稿支援台語，拾音不支援。</li>
<li><strong>要用 Linux</strong>：Meetily 有 Linux 版。</li>
<li><strong>團隊要在網頁上一起編輯</strong>：Notion、Notta、Otter 比較方便。</li>
<li><strong>Mac 比較舊</strong>：拾音要 macOS 26 和 Apple Silicon（M1 以上），Intel Mac 不能用。</li>
</ul>

<h2>資料來源</h2>
<p>都是各家自己的頁面，2026 年 12 月 29 日讀的。</p>
<ul>
<li>Notta：<a href="${SRC.notta}">價格方案</a>、<a href="${SRC.nottaLanguages}">支援的語言</a>、<a href="${SRC.nottaDesktop}">不用機器人的電腦版</a></li>
<li>Otter：<a href="${SRC.otter}">價格方案</a></li>
<li>Granola：<a href="${SRC.granola}">價格方案</a>、<a href="${SRC.granolaSecurity}">安全性說明</a></li>
<li>Notion：<a href="${SRC.notion}">價格方案</a>、<a href="${SRC.notionNotes}">AI 會議筆記的說明</a>、<a href="${SRC.notionPrivacy}">安全性和隱私</a></li>
<li>Microsoft Teams：<a href="${SRC.teams}">會議逐字稿</a>、<a href="${SRC.teamsRecap}">AI 重點整理</a></li>
<li>Google Meet：<a href="${MEET_HELP}">會議轉錄稿</a>、<a href="${GEMINI_NOTES_HELP}">幫我做筆記</a></li>
<li>雅婷逐字稿：<a href="${SRC.yating}">官網</a>、<a href="${SRC.yatingApp}">App Store</a></li>
<li>Meetily：<a href="${SRC.meetilyPricing}">價格方案</a>、<a href="${SRC.meetilyRepo}">GitHub</a></li>
<li>MacWhisper：<a href="${SRC.macwhisper}">官網</a></li>
</ul>
`,
      faq: [
        ['拾音真的免費嗎？', '是。拾音 app 免費，在 Mac、Windows 上轉錄不用帳號，也沒有時數限制。用 ChatGPT、Claude 訂閱或 API 整理時，會用到你自己的額度。拾音雲端是另外的選擇：每月 2 小時免費，要更多才訂閱。'],
        ['哪一個中文最準？', '我們沒有用同一批錄音測過所有工具，所以不排名次。拾音用的 Breeze ASR 25 在中英夾雜的測試資料上，錯誤率比 Whisper large-v2 少 56%。最準的方法是拿你自己的一場會議試試。'],
        ['Teams、Google Meet 已經有逐字稿了，還需要別的工具嗎？', '方案有包含、會議都在同一個平台上，內建的就夠用。會議分散在好幾個平台、常開現場會議、你不是主辦人，或錄音不能放在會議平台的雲端時，另外的工具比較方便。'],
        ['可以把其他工具的逐字稿匯進拾音嗎？', '可以匯入 srt、vtt、txt 逐字稿，拾音會照樣整理成會議紀錄。'],
        ['拾音會一直免費嗎？', '拾音的 Mac、Windows 版是 AGPL-3.0 授權的開源專案，原始碼在 GitHub，任何人都可以下載、修改。'],
      ],
    },
    en: {
      title: 'Open-Source Granola and Otter Alternatives, Compared (2026)',
      description: 'Shiyin, Meetily, Anarlog, Minutes and MacWhisper compared with Granola and Otter: price, where audio is transcribed, bots and platforms. Checked December 2026.',
      h1: 'Open-source alternatives to Granola and Otter',
      lead: 'Granola and Otter are two of the best-known AI meeting note takers, and both process audio in the cloud. The apps below can record and transcribe on your own computer. We make Shiyin, so this page also says where another app fits better.',
      body: `
<h2>The short answer</h2>
<ul>
<li><strong>Free local notes with automatic speaker names, or meetings in Mandarin mixed with English:</strong> Shiyin, on a Mac or a Windows 11 PC.</li>
<li><strong>Linux, or many other languages:</strong> Meetily or Anarlog on Linux (Anarlog’s is in beta); Meetily and Minutes use Whisper, which covers far more languages than Shiyin.</li>
<li><strong>A one-time purchase for the Mac:</strong> MacWhisper Pro.</li>
<li><strong>Shared team notes in the cloud:</strong> Granola or Otter.</li>
</ul>

<h2>Apps that transcribe on your computer</h2>
${table(['App', 'Price', 'Transcription', 'Speaker identification', 'Notes written by', 'Platforms'], [
  ['Shiyin', 'Free, open source (AGPL-3.0)', 'On your computer: Breeze ASR 25, Whisper large-v3-turbo for Japanese and Korean, Qwen3-ASR for Cantonese. Optional cloud transcription', 'Automatic and free; remembers voices across meetings', 'Your Claude or ChatGPT subscription (Claude Code, Codex), an API key, a local model, or Shiyin Cloud', 'macOS 26 on Apple silicon; Windows 11 (x64, ARM); iPhone and iPad (transcribed on a server)'],
  ['Meetily', 'Community edition free (MIT); Pro $10/user/month billed annually', 'On your computer: Whisper or Parakeet', 'The pricing page lists it under Pro; the GitHub page says it’s included', 'Claude, Groq or OpenAI API, or local Ollama', 'macOS on Apple silicon, Windows, Linux, iPhone'],
  ['Anarlog (formerly Hyprnote)', 'Free (MIT); Pro $14/person/month or $140/year', 'On-device on the free plan; cloud on Pro', 'Manual labels free; better identification on Pro', 'Your own API keys, or cloud models on Pro', 'macOS 15 or later (Apple silicon or Intel); Windows and Linux in beta'],
  ['Minutes', 'Free (MIT), no paid tier', 'On your computer: Whisper or Parakeet', 'Yes', 'Any LLM; can use your Claude subscription', 'Mac on Apple silicon, Windows; Linux command line'],
  ['MacWhisper', 'Free version; Pro €64 once', 'On your Mac', 'Automatic', 'Your own API keys, or Ollama and LM Studio', 'Mac'],
])}
<p class="note">The first four publish their source code. MacWhisper is listed because it also transcribes locally.</p>

<h2>The cloud tools they replace</h2>
${table(['App', 'Price', 'Where audio is processed', 'Meeting bot', 'Platforms'], [
  ['Granola', 'Free with 30 days of history; Business $14/user/month', 'Sent to transcription providers (Deepgram, AssemblyAI); the desktop apps don’t keep audio', 'No', 'Mac, Windows, iOS, Android'],
  ['Otter', 'Free with 300 minutes a month, 30 minutes per conversation; Pro $8.33/user/month billed annually', 'Otter’s cloud', 'Yes, joins Zoom, Teams and Meet', 'Web, Mac, Windows, iOS, Android'],
])}
<p class="note">Prices and features come from each vendor’s own site or repository, checked on 29 December 2026. They change, so check the links below before deciding.</p>

<h2>Where Shiyin is different</h2>
<ul>
<li><strong>Speaker identification is free.</strong> Speakers are separated automatically, voices are remembered for later meetings, and you can merge speakers or reassign single lines.</li>
<li><strong>Built for Mandarin mixed with English.</strong> Breeze ASR 25 has a 56% lower error rate than Whisper large-v2, and 51% lower than large-v3, on a Mandarin-English code-switching test set (<a href="${BREEZE}">model card</a>).</li>
<li><strong>Notes you can check.</strong> Every item has a timestamp that plays the original audio, and names or dates the AI isn’t sure about are listed under “To confirm” instead of guessed.</li>
<li><strong>Your own subscription.</strong> Notes are written by the Claude or ChatGPT plan you already pay for (<a href="/en/guides/chatgpt-claude-meeting-notes/">how it works</a>).</li>
<li><strong>No bot, no virtual audio driver.</strong> It records the computer’s audio directly (<a href="/en/guides/record-online-meetings-mac/">how to record calls</a>).</li>
</ul>

<h2>When another app fits better</h2>
<ul>
<li><strong>You use Linux.</strong> Shiyin has no Linux version. Meetily ships one, and Anarlog’s is in beta.</li>
<li><strong>You meet in other languages.</strong> Shiyin covers English, Chinese, Japanese, Cantonese and Korean. Whisper-based apps cover many more.</li>
<li><strong>You have an Intel Mac or an older macOS.</strong> Anarlog runs on Intel Macs from macOS 15.</li>
<li><strong>Your team edits notes together.</strong> Granola, Otter and Anarlog Pro are built for that.</li>
<li><strong>You record on Android.</strong> Granola and Otter have Android apps; Shiyin doesn’t.</li>
<li><strong>You want everything to stay on your phone.</strong> Shiyin’s iPhone app records on the phone but transcribes on a server. To keep it local, move the recording to your Mac and transcribe there.</li>
</ul>

<h2>Sources</h2>
<p>All are the vendors’ own pages, read on 29 December 2026.</p>
<ul>
<li>Meetily: <a href="${SRC.meetilyPricing}">pricing</a>, <a href="${SRC.meetily}">llms.txt</a>, <a href="${SRC.meetilyRepo}">GitHub</a></li>
<li>Anarlog: <a href="${SRC.anarlog}">pricing</a>, <a href="${SRC.anarlogRepo}">GitHub</a></li>
<li>Minutes: <a href="${SRC.minutes}">website</a>, <a href="${SRC.minutesRepo}">GitHub</a></li>
<li>MacWhisper: <a href="${SRC.macwhisper}">website</a></li>
<li>Granola: <a href="${SRC.granola}">pricing</a>, <a href="${SRC.granolaSecurity}">security</a></li>
<li>Otter: <a href="${SRC.otter}">pricing</a></li>
</ul>
`,
      faq: [
        ['Is Shiyin really free?', 'Yes. The app is free, and transcribing on a Mac or Windows PC needs no account and has no time limit. Your own AI subscription or API usage applies if you use one to write notes. Shiyin Cloud is optional: 2 hours a month are free, and paid plans add more.'],
        ['Which is the most accurate?', 'We haven’t tested every app on the same recordings, so we don’t rank them. Try one of your own meetings in each.'],
        ['Can I import transcripts from another app?', 'Yes. Shiyin imports srt, vtt and txt transcripts and writes meeting notes from them.'],
        ['Does Shiyin work on Windows?', 'Yes. <a href="/en/windows/">Shiyin for Windows</a> runs on Windows 11 (x64 and ARM) with the same main features as the Mac version. iCloud sync is only on Mac and iPhone.'],
      ],
    },
  },
];
