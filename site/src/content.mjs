// 網站上所有的文字（中文、英文、日文）。這裡的 HTML 是自己寫的，會原樣輸出；從 GitHub 讀來的版本說明另外跳脫。
// 用詞跟 app 一致：整理工具、待確認、逐字稿、標記重點、不整理。

export const GITHUB = 'https://github.com/juinwei7/Shiyin';
// 公司導入企業伺服器的洽詢（website.md §17）：Cloudflare Email Routing 轉到作者的信箱
export const CONTACT = 'shiyin@weibuilds.com';
// Discord 社群的邀請連結（永久）；網站上一律連 /discord（_redirects 轉過去），換邀請碼只改這裡
export const DISCORD = 'https://discord.gg/bnZBUzWsEn';
const AMI = 'https://groups.inf.ed.ac.uk/ami/corpus/';
// Mac 版換成 Apple 認證的簽章之後（website.md §6.2、design §112.6）：site.yml 帶 repo 變數 SHIYIN_DEVELOPER_ID，
// 安裝步驟剩兩步、不放被擋的示範
export const NOTARIZED = process.env.SHIYIN_DEVELOPER_ID === '1';

export const content = {
  zh: {
    lang: 'zh-Hant',
    label: '中文',
    ogLocale: 'zh_TW',
    prefix: '',
    images: '/images',
    og: 'og.png?v=10',
    ogAlt: 'Mac、Windows 和 iPhone 的會議紀錄 app',
    notesLang: 'zh',
    appName: '拾音',
    meta: {
      title: '拾音 Shiyin｜Mac 會議記錄、逐字稿 app，免費開源、錄音不上傳',
      description: '在 Mac 上錄音、轉逐字稿、整理成會議紀錄。Zoom、Meet、Teams 不用機器人也錄得到，中文夾英文也轉得準，錄音留在你的電腦。每一條紀錄都附時間點，點一下就聽得到原話。免費、開源。',
      changelogTitle: '版本說明：Mac、Windows 每一版的更新｜拾音 Shiyin',
      changelogDescription: '會議記錄 app 拾音 Shiyin 每一版改了什麼：Mac 和 Windows 的新功能、改善和修正，附發布日期和下載連結，最新的在最上面。',
      notFoundTitle: '找不到這個頁面｜拾音 Shiyin',
    },
    seo: {
      appName: '拾音 Shiyin',
      category: '會議記錄、逐字稿',
      features: ['錄音中即時逐字稿', '錄麥克風和電腦聲音（Zoom、Google Meet、Teams），不用機器人進會議', '在 Mac 本機轉錄，錄音不上傳', '台灣中文夾英文的轉錄（Breeze ASR 25）', '說話者辨識、記住聲紋', '用自己的 Claude、ChatGPT 訂閱或 API 整理會議紀錄', '每一條紀錄附時間點，點了聽原話', '對會議提問', '中文、英文、日文、廣東話、韓文會議', '錄音島：開會時在螢幕上方看得到、控制錄音', '人物：跟每個人開過的會、他負責的待辦', '資料夾：拖曳整理，設條件自動歸類', '錄音中把英文、日文、韓文的逐字稿翻成中文，浮動字幕視窗', '分享會議：透過公司的伺服器或用 email 寄出'],
    },
    nav: { features: '功能', changelog: '版本說明', languages: '語言', label: '網站', menu: '選單', skip: '跳到內容' },
    // 首屏的標語、公告列、頁首的下載、頁尾（docs/website.md §4.12、§29.1）。
    // <wbr>：Safari 在 word-break: keep-all 時不把「，」後面當成可以換行，窄的時候會把「。」單獨擠到下一行
    slogan: '專心開會，<wbr>紀錄交給拾音。',
    announce: { label: (v, s) => `拾音 ${v}：${s}`, close: '關閉公告' },
    head: { download: '下載' },
    fold: { requirements: '系統需求' },
    footerCols: { product: '產品', resources: '資源', about: '關於', language: '語言', download: '下載', windows: 'Windows 版', articles: '教學文章', issues: '回報問題', license: '授權（AGPL-3.0）', contact: '聯絡我們', copyright: '© 2026 拾音 Shiyin' },
    intro: {
      h1: 'Mac 上的會議紀錄 app',
      lead: '開完會，摘要、決議和待辦就整理好了。',
      small: '需要 macOS 26 和 Apple Silicon',
    },
    // 介紹影片（docs/website.md §15）。seconds、uploaded 是這支影片的長度和上線日期；
    // 換影片時連同 description 裡的秒數一起改，build.mjs 會跟影片檔的實際長度比
    video: {
      file: 'zh',
      seconds: 24,
      uploaded: '2026-12-27',
      name: '拾音 Shiyin 介紹影片',
      description: '24 秒看懂拾音：開會時按一下錄音，它邊聽邊記、分出誰說了什麼；會一開完，摘要、決議和待辦就寫好了。之後有人說「我哪有說」，點一下待辦就放原話給他聽。錄音不上傳，在你自己的電腦轉成文字。',
    },
    shots: {
      summary: '拾音的會議紀錄畫面：摘要、決議、待辦，每一條後面都有時間點',
      recording: '錄音中的畫面：左邊是即時逐字稿，右邊是我的筆記',
      transcript: '逐字稿畫面：每一段都標上說話者和時間點',
      mindmap: '心智圖：會議標題在中間，議題、決議、待辦、未決問題往兩邊展開；下面的播放條標出每個議題從哪裡講到哪裡',
      organize: '側欄的資料夾在原地展開，不在資料夾裡的會議列在「其他會議」；在會議上按右鍵，選「移到資料夾」',
      // Mac 的截圖全是虛構的示範會議（docs/website.md §16.5），不用寫出處
      macCredit: '',
    },
    privacy: {
      docs: 'privacy',
      more: '了解隱私的細節',
      // 企業伺服器（R52.1、design §36）：Mac 首頁和 Windows 頁的隱私區塊都顯示
      enterpriseContact: `想在公司導入、架自己的企業伺服器，看<a href="/enterprise/">企業版的說明</a>，或寫信到 <a href="mailto:${CONTACT}">${CONTACT}</a>。`,
    },
    download: {
      rows: [
        ['系統', 'macOS 26 以上，Apple Silicon（M1 以上）'],
        ['記憶體', '8 GB 以上'],
        ['磁碟空間', '轉錄模型約 1.7 GB，第一次使用時下載（下載好之前先用 macOS 內建辨識）；日文、韓文會議另外約 570 MB，廣東話會議另外約 2.5 GB'],
        ['費用', '免費，AGPL-3.0 授權開源'],
      ],
      firstOpen: '第一次打開：',
      steps: NOTARIZED ? [
        '打開 DMG，把拾音拖進「應用程式」。',
        '第一次打開時 macOS 會問「這是從網路下載的 app，確定要打開嗎？」，按「打開」就好（拾音經過 Apple 公證）。',
      ] : [
        '打開 DMG，把拾音拖進「應用程式」。',
        '第一次打開時 macOS 會擋下來（拾音沒有 Apple 開發者簽章）：按「完成」，不要按「丟到垃圾桶」。',
        '到「系統設定 → 隱私權與安全性」，往下捲到「安全性」，按「強制打開」，再按一次「強制打開」並輸入密碼。',
      ],
      note: '之後有新版時，拾音會在 app 裡問你要不要更新。',
      windows: {
        h3: 'Windows 版',
        button: '下載 Windows 版',
        more: '系統需求和安裝步驟',
      },
      // 下載區的 Mac 那一台（docs/website.md §29.8）
      mac: { h3: 'Mac 版', button: '下載 Mac 版', more: '系統需求和安裝步驟' },
    },
    share: { button: '把下載連結傳到電腦', title: '下載拾音 Shiyin', body: '在電腦上打開這個連結下載拾音：', copied: '已複製連結' },
    platformYou: '你正在用',
    faq: {
      items: [
        ['拾音是什麼？', '拾音 Shiyin 是免費的會議記錄 app，有 Mac、Windows 版（開源）和 iPhone 版。它錄下現場或 Zoom、Google Meet、Teams 的會議，不用派機器人進會議；電腦版在你自己的電腦上轉成逐字稿、分出說話者，再用你的 ChatGPT、Claude 或拾音雲端整理成摘要、決議和待辦，每一條都能點回原話。中文用聯發創新基地的 Breeze ASR 25 轉錄，適合台灣中文夾英文。拾音由台灣的獨立開發者製作。'],
        ['要付費嗎？', '拾音免費。整理會議紀錄用的是你自己的 Claude、ChatGPT 訂閱或 API 額度；選「不整理」就只有逐字稿，不會有任何費用。'],
        ['需要網路嗎？', '錄音、轉錄、說話者辨識都不需要。第一次下載轉錄模型、整理會議紀錄和對會議提問時需要。'],
        ['Intel 的 Mac 能用嗎？', '不能。拾音需要 Apple Silicon（M1 以上）和 macOS 26 以上，因為轉錄在你的 Mac 上跑模型。用 Intel 電腦的話，Windows 版可以在 Windows 11 上用。'],
        ['沒有 Claude、ChatGPT 訂閱，還能整理會議紀錄嗎？', '可以。本機裝 Ollama 或 LM Studio，整理工具選「OpenAI 相容 API」，免費、整理也在這台電腦上；也可以填 Anthropic、OpenAI、Gemini 的 API key，或登入拾音雲端用免費方案的額度（每月 10 次整理）。只要逐字稿就選「不整理」，不需要任何帳號。'],
        ['換電腦，會議怎麼搬過去？', '整場會議可以匯出成 .shiyin 封包（錄音、逐字稿、說話者、紀錄和筆記都帶著），在另一台拾音匯入；Mac 和 iPhone 也可以用 iCloud 同步。聲紋只存在原本那台，不會放進封包。'],
        ['支援哪些語言？', '介面有繁體中文、簡體中文和英文；會議可以是中文、英文、日文、廣東話或韓文（實驗性）。開始錄音後會自動判斷中文、英文、日文、韓文。'],
        ['用 Safari 開 Google Meet 時，為什麼錄不到我自己的聲音？', 'Safari 會用 macOS 的回音消除佔住麥克風，這段時間其他 app 從同一支麥克風幾乎收不到聲音，這是 macOS 的限制；對方的聲音不受影響。改用 Chrome 開會，或讓會議和拾音用不同的麥克風（例如會議用耳機、拾音用內建麥克風）就錄得到。'],
        ['可以轉錄已經錄好的檔案嗎？', '可以。把錄音或影片拖進視窗就會轉錄，也可以匯入 srt、vtt、txt 逐字稿。'],
        ['錄音忘了停，兩場會議錄在一起怎麼辦？', '在逐字稿裡第二場開始的那一句按右鍵，選「從這裡分成兩場…」。錄音、逐字稿、標記重點會從那裡切開，變成兩場會議，各自重新整理會議紀錄；30 天內可以從「更多」還原。另外，線上會議結束時拾音會倒數 60 秒後自動停止錄音（按「繼續錄」就不停）；錄音中 15 分鐘沒人說話時會提醒你，30 分鐘會自動停止。'],
        ['可以在 Claude Code、Codex 裡問我的會議嗎？', '可以。在設定 → AI 工具打開「讓 AI 工具讀取會議」，按一下就加到 Claude Code、Codex、Claude Desktop、Cursor、GitHub Copilot 這類 AI 工具（MCP），拾音不用開著。在 AI 工具裡問「上週的待辦有哪些」，回答會附上會議和時間點的連結。預設只能讀；在設定裡允許的話，AI 工具也能幫你改會議紀錄、取代聽錯的字，或把會議移到垃圾桶。讀到的內容會交給那個 AI 工具處理。'],
      ],
      windows: {
        q: '有 Windows 版或手機版嗎？',
        dev: '目前只有 Mac 版。Windows 版正在開發，功能會跟 Mac 版一樣。',
      },
    },
    footer: { tagline: '拾音 Shiyin，個人開發的會議紀錄 app。<br>Mac、Windows 版開源。', },
    // Windows 版的頁面（docs/website.md §16）：有 Windows 版的 release 才產生
    windowsPage: {
      title: '拾音 Shiyin for Windows｜Windows 會議記錄、逐字稿 app，免費開源、錄音不上傳',
      description: '在 Windows 11 上錄音、轉逐字稿、整理成會議紀錄。Zoom、Meet、Teams 不用機器人也錄得到，中文夾英文也轉得準，錄音留在你的電腦；有 NVIDIA 顯示卡時轉錄更快。免費、開源。',
      h1: 'Windows 上的會議紀錄 app',
      lead: '開完會，摘要、決議和待辦就整理好了。',
      small: '需要 Windows 11（x64 或 ARM）',
      shots: {
        summary: '拾音 Windows 版的會議紀錄畫面：上面是與會的人，摘要每一條後面都有時間點，下面是播放條和議題',
      },
      privacy: {
        docs: 'privacy',
        more: '了解隱私的細節',
      },
      download_: {
        rows: [
          ['系統', 'Windows 11（x64 或 ARM）'],
          ['記憶體', '8 GB 以上'],
          ['磁碟空間', '模型約 2 GB，第一次使用時下載（下載好之前先用快速辨識）；顯示卡加速另外約 1.1 GB（NVIDIA）或 60 MB（AMD）；日文、韓文會議另外約 570 MB，廣東話會議另外約 2.5 GB'],
          ['顯示卡', '不需要；有 NVIDIA 或 AMD 顯示卡時自動用它轉錄'],
          ['費用', '免費，AGPL-3.0 授權開源'],
        ],
        arm: 'ARM 的電腦（例如 Snapdragon）下載這個',
        x64: 'Intel、AMD 的電腦下載這個',
        firstOpen: '安裝：',
        steps: [
          '雙擊下載的安裝檔。不用系統管理員權限，幾秒就裝好，開始功能表和桌面會有「拾音」。',
          '出現「Windows 已保護您的電腦」時，按「其他資訊」→「仍要執行」。拾音還沒有程式碼簽章，新的程式 Windows 都會先擋一次。',
          '第一次打開會有引導：允許麥克風、下載模型、選整理工具。',
        ],
        smartscreen: {
          caption: 'SmartScreen 的畫面（示意）',
          title: 'Windows 已保護您的電腦',
          body: 'Microsoft Defender SmartScreen 已防止某個無法辨識的應用程式啟動。執行此應用程式可能會讓您的電腦暴露在風險之中。',
          more: '其他資訊',
          app: '應用程式：',
          publisher: '發行者：不明的發行者',
          run: '仍要執行',
          dont: '不要執行',
        },
        sac: '開著「智慧型應用程式控制」時，沒有簽章的 app 會被直接擋下、沒有「仍要執行」可以按：到「Windows 安全性 → 應用程式與瀏覽器控制 → 智慧型應用程式控制設定」關掉它，或等有正式簽章的版本。',
        note: '安裝檔不一定是最新的版本：裝好後打開拾音，它會自己在背景下載最新版，關掉再打開就換好了。之後的新版也是這樣更新。',
      },
      faq: [
        ['拾音 Windows 版是什麼？', '拾音 Shiyin 是免費、開源的會議記錄 app，這是 Windows 11 的版本，主要功能跟 Mac 版一樣（iCloud 同步只有 Mac 和 iPhone 有）。它錄下現場或 Zoom、Google Meet、Teams 的會議，不用派機器人進會議；在你自己的電腦上轉成逐字稿、分出說話者，再用你的 ChatGPT、Claude 或拾音雲端整理成摘要、決議和待辦，每一條都能點回原話。'],
        ['要付費嗎？', '拾音免費。整理會議紀錄用的是你自己的 Claude、ChatGPT 訂閱或 API 額度；選「不整理」就只有逐字稿，不會有任何費用。'],
        ['沒有 Claude、ChatGPT 訂閱，還能整理會議紀錄嗎？', '可以。本機裝 Ollama 或 LM Studio，整理工具選「OpenAI 相容 API」，免費、整理也在這台電腦上；也可以填 Anthropic、OpenAI、Gemini 的 API key，或登入拾音雲端用免費方案的額度（每月 10 次整理）。'],
        ['沒有 NVIDIA 顯示卡可以用嗎？', '可以。有 AMD 顯示卡（含 Radeon 內顯）時，拾音會自動下載 AMD 顯示卡加速（約 20 MB），用顯示卡轉錄。Intel 顯示卡會先跟 CPU 比過一次，結果一樣又比較快才用。其他電腦轉錄用 CPU，比較慢：40 分鐘的會議在一台桌機約 30 分鐘，筆電會更久。等不及的話，可以在「設定 → 轉錄」把「正式轉錄」改成「快速辨識」，快很多但比較不準。'],
        ['為什麼 Windows 會擋下來？', '拾音還沒有程式碼簽章，SmartScreen 對新的、沒有簽章的程式都會先擋一次，按「其他資訊」→「仍要執行」就能安裝。開著「智慧型應用程式控制」時沒有「仍要執行」可以按，要先關掉它，或等有正式簽章的版本。'],
        ['Mac 和 Windows 的會議可以互通嗎？', '可以。在一邊匯出 .shiyin 封包，另一邊匯入，錄音、逐字稿、說話者的名字、會議紀錄和筆記都會帶過去。記住的說話者聲音不會帶過去，兩邊用的辨識模型不一樣。'],
        ['需要網路嗎？', '錄音、轉錄、說話者辨識都不需要。第一次下載模型、整理會議紀錄和對會議提問時需要。'],
        ['支援 Windows 10 嗎？', '不支援。Windows 10 已經停止支援，錄電腦聲音（不錄到拾音自己的聲音）也要用到 Windows 11 才有的功能。'],
      ],
    },
    guides: {
      nav: '指南',
      updated: (d) => `最後更新：${d}`,
      faq: '常見問題',
      author: (url) => `作者 <a href="${url}">weiwei</a>，拾音的開發者。`,
      cta: { h2: '試試拾音', p: '免費、開源，在你自己的電腦上轉錄。Mac 要 macOS 26 和 Apple Silicon，Windows 要 Windows 11；也有 iPhone 版。', button: '下載拾音', more: '看所有功能' },
    },
    changelog: {
      h1: '版本說明',
      lead: '每一版改了什麼。有新版時，拾音會在 app 裡問你要不要更新。',
      follow: `想第一時間知道新版本，可以到 <a href="${GITHUB}">GitHub</a> 點星或按 Watch。`,
      name: '拾音',
      download: '下載',
      release: 'GitHub Release',
      search: '找功能，例如：字幕', searchLabel: '搜尋版本說明', found: '{n} 個版本提到「{q}」', none: '沒有找到「{q}」，試試別的詞。',
      older: '顯示更早的版本（{n} 個）', months: '依月份', rss: '用 RSS 訂閱', feedTitle: '拾音版本說明',
    },
    notFound: {
      h1: '找不到這個頁面',
      p: '網址可能打錯了，或這個頁面已經移走。',
      home: '回首頁',
      changelog: '看版本說明',
    },
    date: (iso) => formatDate(iso, 'zh'),
  },

  en: {
    lang: 'en',
    label: 'English',
    ogLocale: 'en_US',
    prefix: '/en',
    images: '/images/en',
    og: 'og-en.png?v=10',
    ogAlt: 'A meeting-notes app for Mac, Windows and iPhone',
    notesLang: 'en',
    appName: 'Shiyin',
    meta: {
      title: 'Shiyin: Free Meeting Notes App for Mac, Transcribed Locally',
      description: 'Record Zoom, Meet and Teams without a bot, transcribe on your Mac, and get notes where every item plays back what was said. Free and open source.',
      changelogTitle: 'Release Notes for Mac and Windows | Shiyin',
      changelogDescription: 'What changed in each version of Shiyin, the meeting notes app for Mac and Windows: new features, improvements and fixes, with dates and downloads.',
      notFoundTitle: 'Page not found | Shiyin',
    },
    seo: {
      appName: 'Shiyin',
      category: 'Meeting notes, transcription',
      features: ['Live transcript while recording', 'Records the microphone and computer audio (Zoom, Google Meet, Teams) with no bot', 'Local transcription on your Mac; recordings are never uploaded', 'Transcription tuned for Mandarin mixed with English (Breeze ASR 25)', 'Speaker identification with voiceprints', 'Meeting notes from your own Claude or ChatGPT subscription or API key', 'Every note has a timestamp that plays the original audio', 'Ask your meetings questions', 'English, Chinese, Japanese, Cantonese and Korean meetings', 'The recording island: see and control the recording at the top of the screen', 'People: every meeting with someone and the action items they own', 'Folders: drag meetings in, or file them automatically with rules', 'Live translation of the transcript and a floating captions window', 'Share meetings through your company server or by email'],
    },
    nav: { features: 'Features', changelog: 'Release notes', languages: 'Language', label: 'Site', menu: 'Menu', skip: 'Skip to content' },
    slogan: 'Focus on the meeting. Shiyin takes the notes.',
    announce: { label: (v, s) => `Shiyin ${v}: ${s}`, close: 'Dismiss' },
    head: { download: 'Download' },
    fold: { requirements: 'Requirements' },
    footerCols: { product: 'Product', resources: 'Resources', about: 'About', language: 'Language', download: 'Download', windows: 'Windows', articles: 'Articles', issues: 'Report an issue', license: 'License (AGPL-3.0)', contact: 'Contact', copyright: '© 2026 Shiyin' },
    intro: {
      h1: 'A meeting-notes app for your Mac',
      lead: 'Your meeting ends; the summary, decisions and action items are ready.',
      small: 'Requires macOS 26 and Apple Silicon',
    },
    video: {
      file: 'en',
      seconds: 52,
      uploaded: '2026-10-21',
      name: 'Shiyin intro video',
      description: 'Shiyin in 52 seconds: press Record and read the live transcript, then get meeting notes with speakers and timestamps. Shiyin asks when it isn’t sure, and you can ask the meeting questions.',
    },
    shots: {
      summary: 'Meeting notes in Shiyin: summary, decisions and action items, each with a timestamp',
      recording: 'Recording: the live transcript on the left, my notes on the right',
      transcript: 'The transcript: every segment labeled with its speaker and time',
      mindmap: 'The mind map: the meeting title in the middle, with topics, decisions, action items and open questions branching out; the playback bar below shows where each topic starts and ends',
      organize: 'Folders open in place in the sidebar, and meetings that aren’t in a folder are listed under Other Meetings; right-click a meeting and choose Move to Folder',
      // Mac 的錄音畫面是 AMI 的片段（docs/website.md §16.5）
      macCredit: `The live transcript in this screenshot is an excerpt from the <a href="${AMI}">AMI Meeting Corpus</a> (ES2004a, CC BY 4.0).`,
    },
    privacy: {
      docs: 'privacy',
      more: 'More about privacy',
      enterpriseContact: `To set up a Shiyin enterprise server for your company, see <a href="/en/enterprise/">Shiyin for companies</a> or email <a href="mailto:${CONTACT}">${CONTACT}</a>.`,
    },
    download: {
      rows: [
        ['System', 'macOS 26 or later, Apple Silicon (M1 or later)'],
        ['Memory', '8 GB or more'],
        ['Disk space', 'About 1.7 GB of transcription models, downloaded on first use (macOS built-in recognition is used until then), plus about 570 MB for Japanese and Korean meetings and about 2.5 GB for Cantonese meetings'],
        ['Price', 'Free, open source under the GNU AGPL-3.0'],
      ],
      firstOpen: 'Opening it the first time:',
      steps: NOTARIZED ? [
        'Open the DMG and drag Shiyin to Applications.',
        'The first time you open it, macOS asks whether to open an app downloaded from the internet: click Open (Shiyin is notarized by Apple).',
      ] : [
        'Open the DMG and drag Shiyin to Applications.',
        'macOS blocks Shiyin the first time you open it, because it isn’t notarized by Apple: click Done, not Move to Trash.',
        'Go to System Settings → Privacy & Security, scroll down to Security and click Open Anyway, then click Open Anyway again and enter your password.',
      ],
      note: 'When a new version is out, Shiyin asks you in the app whether to update.',
      windows: {
        h3: 'Windows',
        button: 'Download for Windows',
        more: 'Requirements and install steps',
      },
      mac: { h3: 'Mac', button: 'Download for Mac', more: 'Requirements and install steps' },
    },
    share: { button: 'Send the link to your computer', title: 'Download Shiyin', body: 'Open this link on your computer to download Shiyin: ', copied: 'Link copied' },
    platformYou: 'This device',
    faq: {
      items: [
        ['What is Shiyin?', 'Shiyin (拾音) is a free meeting notes app for Mac, Windows (both open source) and iPhone. It records in-person meetings and Zoom, Google Meet or Teams calls without a bot. On a computer it transcribes on the machine itself and tells speakers apart, then writes a summary, decisions and action items with your ChatGPT or Claude subscription, an API key, a local model or Shiyin Cloud. Every item links back to the moment it was said. It handles English, Chinese (including Mandarin mixed with English), Japanese, Cantonese and Korean, and is made by an independent developer in Taiwan.'],
        ['Does it cost anything?', 'Shiyin is free. Meeting notes are written with your own Claude or ChatGPT subscription or API credit. Choose “Don’t summarize” and you get just the transcript, at no cost.'],
        ['Does it need the internet?', 'Recording, transcription and speaker identification don’t. Downloading the transcription models the first time, writing the notes and asking your meetings questions do.'],
        ['Does it run on an Intel Mac?', 'No. Shiyin needs Apple silicon (M1 or later) and macOS 26 or later, because transcription runs a model on your Mac. On an Intel computer, Shiyin for Windows runs on Windows 11.'],
        ['I don’t have a Claude or ChatGPT subscription. Can it still write notes?', 'Yes. Install Ollama or LM Studio and choose the OpenAI-compatible API as the summarizer: it’s free and the notes are written on your computer. You can also enter an Anthropic, OpenAI or Gemini API key, or sign in to Shiyin Cloud and use the free plan (10 notes a month). If you only want transcripts, choose “Don’t summarize”; no account needed.'],
        ['How do I move my meetings to a new computer?', 'Export a meeting as a .shiyin bundle (recording, transcript, speakers, notes and your own notes) and import it in Shiyin on the other computer. Macs and iPhones can also sync through iCloud. Voiceprints stay on the original computer and aren’t included.'],
        ['Which languages does it support?', 'The interface is in English, Traditional Chinese and Simplified Chinese. Meetings can be in English, Chinese, Japanese, Cantonese or Korean (experimental); Shiyin detects English, Chinese, Japanese and Korean after you start recording.'],
        ['Why is my own voice missing when I use Google Meet in Safari?', 'Safari holds the microphone for macOS echo cancellation, and while it does, other apps get almost nothing from the same microphone. This is a macOS limitation; the other participants are still recorded. Join the meeting in Chrome instead, or use different microphones for the meeting and Shiyin (for example a headset for the meeting and the built-in microphone for Shiyin).'],
        ['Can it transcribe a recording I already have?', 'Yes. Drag the audio or video file into the window and it’s transcribed. You can also import srt, vtt or txt transcripts.'],
        ['I forgot to stop recording and two meetings ended up in one. What can I do?', 'In the transcript, right-click the line where the second meeting starts and choose Split Meeting Here…. The recording, transcript and bookmarks are split there into two meetings, and each gets its own notes; you can undo it from More within 30 days. Shiyin also stops recording 60 seconds after an online meeting ends (click Keep Recording to continue), reminds you after 15 minutes without anyone speaking, and stops recording after 30.'],
        ['Can I ask about my meetings in Claude Code or Codex?', 'Yes. Turn on “Let AI tools read meetings” in Settings → AI Tools and add Shiyin to AI tools like Claude Code, Codex, Claude Desktop, Cursor and GitHub Copilot with one click (MCP); Shiyin doesn’t need to be open. Ask “What are last week’s action items?” and the answer links to the meetings and timestamps. By default AI tools can only read; if you allow it in Settings, they can also edit notes, replace misheard words or move meetings to the Trash. What they read is handled by that AI tool.'],
      ],
      windows: {
        q: 'Is there a Windows or phone version?',
        dev: 'Not yet. Shiyin is Mac only for now; a Windows version with the same features is in development.',
      },
    },
    footer: { tagline: 'Shiyin, a meeting-notes app by an independent developer.<br>The Mac and Windows apps are open source.', },
    windowsPage: {
      title: 'Shiyin for Windows: Free Meeting Notes App, Transcribed Locally',
      description: 'Record Zoom, Meet and Teams without a bot, transcribe on your Windows 11 PC, and get notes where every item plays back what was said. Free and open source.',
      h1: 'A meeting-notes app for Windows',
      lead: 'Your meeting ends; the summary, decisions and action items are ready.',
      small: 'Requires Windows 11 (x64 or ARM)',
      shots: {
        summary: 'Meeting notes in Shiyin for Windows: the speakers, a summary with a timestamp on every point, and the playback bar with topics',
      },
      privacy: {
        docs: 'privacy',
        more: 'More about privacy',
      },
      download_: {
        rows: [
          ['System', 'Windows 11 (x64 or ARM)'],
          ['Memory', '8 GB or more'],
          ['Disk space', 'About 2 GB of models, downloaded on first use (Quick recognition is used until then); GPU acceleration takes about 1.1 GB more with NVIDIA or 60 MB with AMD; about 570 MB more for Japanese and Korean meetings and about 2.5 GB more for Cantonese meetings'],
          ['Graphics', 'Not required; NVIDIA and AMD graphics are used automatically for transcription'],
          ['Price', 'Free, open source under the GNU AGPL-3.0'],
        ],
        arm: 'For ARM PCs (such as Snapdragon), download this one',
        x64: 'For Intel and AMD PCs, download this one',
        firstOpen: 'Installing:',
        steps: [
          'Double-click the installer. No administrator rights needed; it installs in seconds and adds Shiyin to the Start menu and desktop.',
          'If “Windows protected your PC” appears, click “More info” → “Run anyway”. Shiyin isn’t code-signed yet, so Windows holds back new apps the first time.',
          'The first time it opens, a guide walks you through the microphone, downloading the models and choosing a summarizer.',
        ],
        smartscreen: {
          caption: 'The SmartScreen window (illustration)',
          title: 'Windows protected your PC',
          body: 'Microsoft Defender SmartScreen prevented an unrecognized app from starting. Running this app might put your PC at risk.',
          more: 'More info',
          app: 'App: ',
          publisher: 'Publisher: Unknown publisher',
          run: 'Run anyway',
          dont: 'Don’t run',
        },
        sac: 'With Smart App Control on, unsigned apps are blocked outright, with no “Run anyway”. Turn it off in Windows Security → App & browser control → Smart App Control settings, or wait for a signed release.',
        note: 'The installer may not be the newest version: once Shiyin is running, it downloads the latest version in the background and switches to it the next time you quit and reopen it. Later versions arrive the same way.',
      },
      faq: [
        ['What is Shiyin for Windows?', 'Shiyin (拾音) is a free, open-source meeting notes app, and this is its Windows 11 version, with the same main features as the Mac app (iCloud sync is only on Mac and iPhone). It records in-person meetings and Zoom, Google Meet or Teams calls without a bot, transcribes on your own PC, tells speakers apart, and writes a summary, decisions and action items with your ChatGPT or Claude subscription, an API key, a local model or Shiyin Cloud. Every item links back to the moment it was said.'],
        ['Does it cost anything?', 'Shiyin is free. Meeting notes are written with your own Claude or ChatGPT subscription or API credit. Choose “Don’t summarize” and you get just the transcript, at no cost.'],
        ['I don’t have a Claude or ChatGPT subscription. Can it still write notes?', 'Yes. Install Ollama or LM Studio and choose the OpenAI-compatible API as the summarizer: it’s free and the notes are written on your computer. You can also enter an Anthropic, OpenAI or Gemini API key, or sign in to Shiyin Cloud and use the free plan (10 notes a month).'],
        ['Does it work without an NVIDIA graphics card?', 'Yes. With AMD graphics (including Radeon integrated graphics), Shiyin downloads AMD GPU acceleration automatically (about 20 MB) and transcribes on the GPU. With Intel graphics, it compares the GPU with the CPU once and uses the GPU only if the results match and it’s faster. Other PCs transcribe on the CPU, which is slower: a 40-minute meeting took about 30 minutes on a desktop, and laptops take longer. In a hurry? Set “Transcription” to “Quick recognition” in Settings → Transcription: much faster, but less accurate.'],
        ['Why does Windows block it?', 'Shiyin isn’t code-signed yet, and SmartScreen holds back new, unsigned apps. Click “More info” → “Run anyway” to install. With Smart App Control on there’s no “Run anyway”; turn it off first, or wait for a signed release.'],
        ['Can I move meetings between Mac and Windows?', 'Yes. Export a .shiyin package on one and import it on the other: the recording, transcript, speaker names, meeting notes and your notes all come along. Remembered voices don’t, because the two versions use different recognition models.'],
        ['Does it need the internet?', 'Recording, transcription and speaker identification don’t. Downloading the models the first time, writing the notes and asking your meetings questions do.'],
        ['Does it run on Windows 10?', 'No. Windows 10 is no longer supported, and recording computer audio (without Shiyin’s own sounds) relies on a Windows 11 feature.'],
      ],
    },
    guides: {
      nav: 'Guides',
      updated: (d) => `Last updated: ${d}`,
      faq: 'Questions',
      author: (url) => `By <a href="${url}">weiwei</a>, the developer of Shiyin. `,
      cta: { h2: 'Try Shiyin', p: 'Free, open source, and transcribed on your own computer. Needs macOS 26 on Apple silicon, or Windows 11. There’s an iPhone app too.', button: 'Download Shiyin', more: 'See all features' },
    },
    changelog: {
      h1: 'Release notes',
      lead: 'What changed in each version. When a new version is out, Shiyin asks you in the app whether to update.',
      follow: `To hear about new versions first, star or watch Shiyin on <a href="${GITHUB}">GitHub</a>.`,
      name: 'Shiyin',
      download: 'Download',
      release: 'GitHub Release',
      search: 'Find a feature, e.g. captions', searchLabel: 'Search release notes', found: 'Versions mentioning “{q}”: {n}', none: 'Nothing found for “{q}”. Try another word.',
      older: 'Show older versions ({n})', months: 'By month', rss: 'Subscribe via RSS', feedTitle: 'Shiyin release notes',
    },
    notFound: {
      h1: 'Page not found',
      p: 'The address may be mistyped, or the page has moved.',
      home: 'Go to the home page',
      changelog: 'See the release notes',
    },
    date: (iso) => formatDate(iso, 'en'),
  },

  // app 沒有日文介面（日本的 macOS 會顯示英文），所以按鈕名稱照英文寫
  ja: {
    lang: 'ja',
    label: '日本語',
    ogLocale: 'ja_JP',
    prefix: '/ja',
    images: '/images/en',
    og: 'og-ja.png?v=10',
    ogAlt: 'Mac・Windows・iPhone の議事録アプリ',
    notesLang: 'en',
    appName: '拾音',
    meta: {
      title: '拾音 Shiyin｜Mac の議事録・文字起こしアプリ（無料、ローカル処理）',
      description: 'Mac で録音して文字起こしし、議事録にまとめます。Zoom、Meet、Teams もボットなしで録音でき、録音は自分のパソコンに残ります。議事録の各項目のタイムスタンプをクリックすれば実際の発言を聞けます。無料、オープンソース。',
      changelogTitle: 'リリースノート（Mac・Windows）｜拾音 Shiyin',
      changelogDescription: '議事録・文字起こしアプリ「拾音 Shiyin」の各バージョンの変更点です。Mac と Windows の新機能、改善、修正を、公開日とダウンロードのリンクつきで新しい順に載せています（英語）。',
      notFoundTitle: 'ページが見つかりません｜拾音 Shiyin',
    },
    seo: {
      appName: '拾音 Shiyin',
      category: '會議記錄、逐字稿',
      features: ['錄音中即時逐字稿', '錄麥克風和電腦聲音（Zoom、Google Meet、Teams），不用機器人進會議', '在 Mac 本機轉錄，錄音不上傳', '台灣中文夾英文的轉錄（Breeze ASR 25）', '說話者辨識、記住聲紋', '用自己的 Claude、ChatGPT 訂閱或 API 整理會議紀錄', '每一條紀錄附時間點，點了聽原話', '對會議提問', '中文、英文、日文、廣東話、韓文會議'],
    },
    nav: { features: '機能', changelog: 'リリースノート', languages: '言語', label: 'サイト', menu: 'メニュー', skip: '本文へスキップ' },
    slogan: '会議に集中。<wbr>議事録は拾音に。',
    announce: { label: (v, s) => `拾音 ${v}：${s}`, close: '閉じる' },
    head: { download: 'ダウンロード' },
    fold: { requirements: '動作環境' },
    footerCols: { product: '製品', resources: 'リソース', about: 'このサイトについて', language: '言語', download: 'ダウンロード', windows: 'Windows 版', articles: '記事', issues: '問題を報告', license: 'ライセンス（AGPL-3.0）', contact: 'お問い合わせ', copyright: '© 2026 拾音 Shiyin' },
    intro: {
      h1: 'Mac の議事録アプリ',
      lead: '会議が終われば、要約・決定事項・ToDo がまとまっています。',
      small: 'macOS 26 と Apple シリコンが必要です',
    },
    video: {
      file: 'en',
      seconds: 52,
      uploaded: '2026-10-21',
      name: '拾音 Shiyin 紹介動画',
      description: '52 秒でわかる拾音：録音を押すと話しながら文字起こしが表示され、停止すると話者を分けた議事録が自動でまとまります。自信がないところは先に質問し、会議に直接質問することもできます。（英語版の動画です）',
    },
    shots: {
      summary: '拾音の議事録画面：要約、決定事項、ToDo の各項目にタイムスタンプが付いている',
      recording: '録音中の画面：左がリアルタイムの文字起こし、右が自分のメモ',
      transcript: '文字起こしの画面：段落ごとに話者と時間が付いている',
      mindmap: 'マインドマップ：中央に会議名、まわりに議題・決定事項・ToDo・未解決の問題が広がる。下の再生バーには議題ごとの区間が表示される',
      organize: 'サイドバーのフォルダはその場で開き、フォルダに入っていない会議は「Other Meetings」に並ぶ。会議を右クリックして「Move to Folder」を選ぶ',
      macCredit: `この画面の文字起こしは <a href="${AMI}">AMI Meeting Corpus</a>（ES2004a、CC BY 4.0）の抜粋です`,
    },
    privacy: {
      docs: 'privacy',
      more: 'プライバシーについて詳しく',
      enterpriseContact: `会社でエンタープライズサーバーを導入したい場合は、<a href="/ja/enterprise/">企業向けの説明</a>をご覧いただくか、<a href="mailto:${CONTACT}">${CONTACT}</a> までメールでご連絡ください。`,
    },
    download: {
      rows: [
        ['システム', 'macOS 26 以降、Apple シリコン（M1 以降）'],
        ['メモリ', '8 GB 以上'],
        ['ディスク容量', '文字起こしモデル約 1.7 GB（初回使用時にダウンロード。それまでは macOS の音声認識を使います）。日本語・韓国語の会議用にさらに約 570 MB、広東語の会議用に約 2.5 GB'],
        ['表示言語', '英語、繁体字中国語、簡体字中国語（日本語表示には対応していません）'],
        ['価格', '無料、AGPL-3.0 ライセンスのオープンソース'],
      ],
      firstOpen: '初めて開くとき：',
      steps: NOTARIZED ? [
        'DMG を開き、拾音を「アプリケーション」フォルダにドラッグします。',
        '初めて開くとき、インターネットからダウンロードしたアプリを開くか macOS に確認されるので、「開く」をクリックします（拾音は Apple の公証を受けています）。',
      ] : [
        'DMG を開き、拾音を「アプリケーション」フォルダにドラッグします。',
        '拾音は Apple の公証を受けていないため、初めて開くときは macOS にブロックされます。「完了」をクリックしてください（「ゴミ箱に入れる」は押さないでください）。',
        '「システム設定」→「プライバシーとセキュリティ」の「セキュリティ」で「このまま開く」をクリックし、もう一度「このまま開く」を押してパスワードを入力します。',
      ],
      note: '新しいバージョンが出ると、アプリの中で更新するかどうか確認されます。',
      windows: {
        h3: 'Windows 版',
        button: 'Windows 版をダウンロード',
        more: '動作環境とインストール手順',
      },
      mac: { h3: 'Mac 版', button: 'Mac 版をダウンロード', more: '動作環境とインストール手順' },
    },
    share: { button: 'ダウンロードのリンクを PC に送る', title: '拾音 Shiyin をダウンロード', body: 'PC でこのリンクを開くと拾音をダウンロードできます：', copied: 'リンクをコピーしました' },
    platformYou: 'お使いの端末',
    faq: {
      items: [
        ['拾音とは何ですか？', '拾音（Shiyin、シーイン）は、Mac、Windows（どちらもオープンソース）、iPhone で使える無料の議事録アプリです。対面の会議も Zoom、Google Meet、Teams の会議も、ボットを参加させずに録音できます。パソコン版は自分のパソコンの中で文字起こしと話者の識別を行い、ChatGPT や Claude のサブスクリプション、API、ローカルのモデル、拾音クラウドのいずれかで要約・決定事項・ToDo にまとめます。どの項目も元の発言に戻れます。台湾の個人開発者が作っています。'],
        ['料金はかかりますか？', '拾音は無料です。議事録のまとめには、ご自身の Claude、ChatGPT のサブスクリプションか API の利用枠を使います。「Don’t summarize」を選べば文字起こしだけになり、費用はかかりません。'],
        ['インターネット接続は必要ですか？', '録音、文字起こし、話者の識別には不要です。文字起こしモデルの初回ダウンロード、議事録のまとめ、会議への質問には必要です。'],
        ['Intel の Mac でも使えますか？', '使えません。文字起こしを Mac 上のモデルで行うため、Apple シリコン（M1 以降）と macOS 26 以降が必要です。Intel のパソコンなら、Windows 版を Windows 11 で使えます。'],
        ['Claude や ChatGPT のサブスクリプションがなくても、議事録をまとめられますか？', 'できます。Ollama か LM Studio を入れて、まとめ役に「OpenAI 互換 API」を選べば無料で、処理もお使いの端末で行われます。Anthropic、OpenAI、Gemini の API キーを使うか、拾音クラウドの無料プラン（毎月 10 回）も使えます。文字起こしだけなら「Don’t summarize」を選べば、アカウントは不要です。'],
        ['新しいパソコンに会議を移すには？', '会議ごとに .shiyin ファイル（録音、文字起こし、話者、議事録、メモを含む）として書き出し、もう一方の拾音で読み込みます。Mac と iPhone は iCloud でも同期できます。声紋は元の端末にだけ残ります。'],
        ['どの言語に対応していますか？', '会議は日本語、英語、中国語、広東語、韓国語（試験的）に対応し、録音を始めると日本語・英語・中国語・韓国語を自動で判別します。アプリの表示は英語、繁体字中国語、簡体字中国語で、日本語表示には対応していません。'],
        ['Safari で Google Meet を開くと、自分の声が録音されないのはなぜですか？', 'Safari は macOS のエコーキャンセルでマイクを占有するため、その間はほかのアプリが同じマイクからほとんど音を拾えません。macOS の制限で、相手の声は録音されます。Chrome で会議に参加するか、会議と拾音で別のマイクを使ってください（会議はヘッドセット、拾音は内蔵マイクなど）。'],
        ['録音済みのファイルも文字起こしできますか？', 'できます。音声や動画のファイルをウインドウにドラッグすると文字起こしされます。srt、vtt、txt の文字起こしも読み込めます。'],
        ['録音を止め忘れて、2 つの会議が 1 つの録音になってしまったら？', '文字起こしで 2 つ目の会議が始まる一文を右クリックし、「Split Meeting Here…」を選びます。録音、文字起こし、Bookmark がそこで分かれて 2 つの会議になり、それぞれ議事録をまとめ直します。30 日以内なら「More」から元に戻せます。また、オンライン会議が終わると 60 秒のカウントダウンのあと録音を止めます（「Keep Recording」で続行）。録音中に 15 分間だれも話さないとお知らせし、30 分で自動的に録音を止めます。'],
        ['Claude Code や Codex から会議について質問できますか？', 'できます。設定 → AI Tools で「Let AI tools read meetings」をオンにすると、ワンクリックで Claude Code、Codex、Claude Desktop、Cursor、GitHub Copilot などの AI ツールに追加できます（MCP）。拾音を開いておく必要はありません。「先週のアクションアイテムは？」と聞くと、会議と時刻へのリンク付きで答えます。最初は読み取りだけで、設定で許可すれば、議事録の修正、聞き間違えた言葉の置き換え、会議を Trash に移すことも頼めます。読んだ内容はその AI ツールで処理されます。'],
      ],
      windows: {
        q: 'Windows 版やスマートフォン版はありますか？',
        dev: '今のところ Mac 版だけです。Mac 版と同じ機能の Windows 版を開発中です。',
      },
    },
    footer: { tagline: '拾音 Shiyin、個人開発の議事録アプリ。<br>Mac 版・Windows 版はオープンソースです。', },
    windowsPage: {
      title: '拾音 Shiyin for Windows｜Windows の議事録・文字起こしアプリ（無料、ローカル処理）',
      description: 'Windows 11 で録音して文字起こしし、議事録にまとめます。Zoom、Meet、Teams もボットなしで録音でき、録音は自分のパソコンに残ります。NVIDIA のグラフィックスカードがあると文字起こしが速くなります。無料、オープンソース。',
      h1: 'Windows の議事録アプリ',
      lead: '会議が終われば、要約・決定事項・ToDo がまとまっています。',
      small: 'Windows 11（x64 または ARM）が必要です',
      shots: {
        summary: '拾音 Windows 版の議事録の画面：参加者、各項目にタイムスタンプが付いた要約、議題つきの再生バー',
      },
      privacy: {
        docs: 'privacy',
        more: 'プライバシーについて詳しく',
      },
      download_: {
        rows: [
          ['システム', 'Windows 11（x64 または ARM）'],
          ['メモリ', '8 GB 以上'],
          ['ディスク容量', 'モデル約 2 GB（初回使用時にダウンロード。それまでは Quick recognition を使います）。GPU アクセラレーション用に NVIDIA ではさらに約 1.1 GB、AMD では約 60 MB、日本語・韓国語の会議用にさらに約 570 MB、広東語の会議用に約 2.5 GB'],
          ['グラフィックス', '不要。NVIDIA、AMD のグラフィックスがあれば自動で文字起こしに使います'],
          ['表示言語', '英語、繁体字中国語、簡体字中国語（日本語表示には対応していません）'],
          ['価格', '無料、AGPL-3.0 ライセンスのオープンソース'],
        ],
        arm: 'ARM の PC（Snapdragon など）はこちら',
        x64: 'Intel・AMD の PC はこちら',
        firstOpen: 'インストール：',
        steps: [
          'ダウンロードしたインストーラーをダブルクリックします。管理者権限は不要で、数秒でインストールされ、スタートメニューとデスクトップに拾音が追加されます。',
          '「Windows によって PC が保護されました」と表示されたら「詳細情報」→「実行」を押します。拾音にはまだコード署名がないため、新しいアプリは最初に一度止められます。',
          '初めて開くとガイドが表示されます。マイクの許可、モデルのダウンロード、まとめツールの選択を行います。',
        ],
        smartscreen: {
          caption: 'SmartScreen の画面（イメージ）',
          title: 'Windows によって PC が保護されました',
          body: 'Microsoft Defender SmartScreen は認識されないアプリの起動を停止しました。このアプリを実行すると、PC に問題が起こる可能性があります。',
          more: '詳細情報',
          app: 'アプリ：',
          publisher: '発行元：不明な発行元',
          run: '実行',
          dont: '実行しない',
        },
        sac: '「スマート アプリ コントロール」がオンのときは、署名のないアプリはそのままブロックされ、「実行」ボタンも出ません。「Windows セキュリティ」→「アプリとブラウザーの制御」→「スマート アプリ コントロールの設定」でオフにするか、署名付きのバージョンをお待ちください。',
        note: 'インストーラーは最新バージョンとは限りません。インストール後に起動すると、最新バージョンがバックグラウンドでダウンロードされ、終了して開き直すと切り替わります。その後の新しいバージョンも同じように更新されます。',
      },
      faq: [
        ['拾音 Windows 版とは何ですか？', '拾音（Shiyin、シーイン）は無料でオープンソースの議事録アプリで、これは Windows 11 版です。主な機能は Mac 版と同じです（iCloud 同期は Mac と iPhone のみ）。対面の会議も Zoom、Google Meet、Teams の会議も、ボットを参加させずに録音でき、自分のパソコンの中で文字起こしと話者の識別を行い、要約・決定事項・ToDo にまとめます。どの項目も元の発言に戻れます。'],
        ['料金はかかりますか？', '拾音は無料です。議事録のまとめには、ご自身の Claude、ChatGPT のサブスクリプションか API の利用枠を使います。「Don’t summarize」を選べば文字起こしだけになり、費用はかかりません。'],
        ['Claude や ChatGPT のサブスクリプションがなくても、議事録をまとめられますか？', 'できます。Ollama か LM Studio を入れて、まとめ役に「OpenAI 互換 API」を選べば無料で、処理もお使いの端末で行われます。Anthropic、OpenAI、Gemini の API キーを使うか、拾音クラウドの無料プラン（毎月 10 回）も使えます。'],
        ['NVIDIA のグラフィックスカードがなくても使えますか？', '使えます。AMD のグラフィックス（Radeon の内蔵グラフィックスを含む）があれば、AMD 用の GPU アクセラレーション（約 20 MB）を自動でダウンロードし、GPU で文字起こしします。Intel のグラフィックスは一度 CPU と比べ、結果が同じで速いときだけ使います。それ以外の PC は CPU で文字起こしするので時間がかかり、40 分の会議がデスクトップで約 30 分、ノート PC ではさらにかかります。急ぐときは「Settings → Transcription」で「Transcription」を「Quick recognition」にすると、ずっと速くなりますが精度は下がります。'],
        ['Windows にブロックされるのはなぜですか？', '拾音にはまだコード署名がなく、SmartScreen は署名のない新しいアプリを一度止めます。「詳細情報」→「実行」でインストールできます。「スマート アプリ コントロール」がオンのときは「実行」が出ないので、先にオフにするか、署名付きのバージョンをお待ちください。'],
        ['Mac と Windows で会議を移せますか？', 'はい。片方で .shiyin パッケージを書き出し、もう片方で読み込むと、録音、文字起こし、話者の名前、議事録、メモがそのまま移ります。覚えた話者の声は移りません。両者で認識モデルが違うためです。'],
        ['インターネット接続は必要ですか？', '録音、文字起こし、話者の識別には不要です。モデルの初回ダウンロード、議事録のまとめ、会議への質問には必要です。'],
        ['Windows 10 で動きますか？', '動きません。Windows 10 はサポートが終了しており、パソコンの音声の録音（拾音自身の音を除く）に Windows 11 の機能を使っています。'],
      ],
    },
    guides: {
      nav: 'ガイド',
      updated: (d) => `最終更新：${d}`,
      faq: 'よくある質問',
      author: (url) => `筆者 <a href="${url}">weiwei</a>（拾音の開発者）。`,
      cta: { h2: '拾音を試す', p: '無料、オープンソース。文字起こしは自分のパソコンで行います。Mac は macOS 26 と Apple シリコン、Windows は Windows 11 が必要です。iPhone 版もあります。', button: '拾音をダウンロード', more: 'すべての機能を見る' },
    },
    changelog: {
      h1: 'リリースノート',
      lead: '各バージョンの変更点です（英語で記載しています）。新しいバージョンが出ると、アプリの中で更新するかどうか確認されます。',
      follow: `新しいバージョンをいち早く知りたい方は、<a href="${GITHUB}">GitHub</a> でスターまたは Watch してください。`,
      name: '拾音',
      download: 'ダウンロード',
      release: 'GitHub Release',
      search: '機能を探す（英語）例：captions', searchLabel: 'リリースノートを検索', found: '「{q}」を含むバージョン：{n}', none: '「{q}」は見つかりませんでした。別の言葉で試してください。',
      older: '以前のバージョンを表示（{n} 件）', months: '月別', rss: 'RSS で購読', feedTitle: '拾音 リリースノート',
    },
    notFound: {
      h1: 'ページが見つかりません',
      p: 'URL が間違っているか、ページが移動した可能性があります。',
      home: 'ホームに戻る',
      changelog: 'リリースノートを見る',
    },
    date: (iso) => formatDate(iso, 'ja'),
  },
};

export const LANGS = Object.keys(content);

// 發布日期用台灣時間；中文 2026-10-16，英文 October 16, 2026，日文 2026年10月16日
// 版本說明的月份清單（docs/website.md §26.2）：跟日期一樣照台北時間分月
export const monthOf = (iso) => formatDate(iso, 'zh').slice(0, 7);
export function monthLabel(lang, month) {
  const [y, m] = month.split('-').map(Number);
  if (lang === 'en') return new Intl.DateTimeFormat('en-US', { timeZone: 'UTC', year: 'numeric', month: 'long' }).format(Date.UTC(y, m - 1, 1));
  return lang === 'ja' ? `${y}年${m}月` : `${y} 年 ${m} 月`;
}

function formatDate(iso, lang) {
  const d = new Date(iso);
  if (lang === 'ja') {
    return new Intl.DateTimeFormat('ja-JP', { timeZone: 'Asia/Taipei', year: 'numeric', month: 'long', day: 'numeric' }).format(d);
  }
  if (lang === 'en') {
    return new Intl.DateTimeFormat('en-US', { timeZone: 'Asia/Taipei', year: 'numeric', month: 'long', day: 'numeric' }).format(d);
  }
  return new Intl.DateTimeFormat('en-CA', { timeZone: 'Asia/Taipei', year: 'numeric', month: '2-digit', day: '2-digit' }).format(d);
}
