// 企業版的分頁（website.md §18）：公司自己架的拾音伺服器。只寫私人伺服器專案已經做好的功能（公司版的 SR*），
// 不寫拾音雲端、價格、方案；還沒做的（公司聲紋庫、公告、兩步驟驗證、AD／LDAP、SAML、部門…）和還沒在真的環境測過的（Microsoft 365 登入、內建整理模型）不寫。
// compare 是個人版和企業版的對照（方案頁 2026-12-17 起不放，只在這一頁，website.md §25.2）。
// 這裡的 HTML 是自己寫的，會原樣輸出（同 content.mjs）；信箱、圖裡的字經過 escape。

// 內容改了就改這個日期（sitemap、結構化資料的 dateModified）
export const enterpriseUpdated = '2026-12-12';

// 雲端紀錄（R144）要伺服器開放才看得到：SHIYIN_CLOUD_RECORDS=1 才把那一段、那一題放進頁面（docs/website.md §21）
const RECORDS = process.env.SHIYIN_CLOUD_RECORDS === '1';

export const enterprise = {
  zh: {
    title: '拾音企業版｜在公司自己的伺服器轉錄、整理會議',
    description: '在公司自己的主機架一台拾音伺服器：員工照常用 Mac、Windows 的拾音，錄音用公司的顯示卡轉錄，整理用公司選的模型，同事之間可以分享會議。公司詞彙表、Google Workspace 登入、管理後台和稽核紀錄，會議資料不出公司。',
    navLabel: '企業版',
    mailSubject: '拾音企業版洽詢',
    button: '寫信洽詢',
    hero: {
      h1: '讓整間公司用拾音，會議資料不出公司',
      // 首屏的一兩句（docs/website.md §4.10），細節在指南的 account 那一頁
      lead: '在公司的主機架一台拾音伺服器：轉錄、整理都在公司裡做，同事之間還能分享會議。',
      mail: (a) => `或直接寫信到 ${a}`,
    },
    // 個人版和企業版差在哪（首屏下面；方案頁的功能對照表也用 rows）
    compare: {
      h2: '個人版和企業版差在哪',
      lead: '拾音本身免費、開源，一個人就能用全部的功能；企業版是在公司的主機多架一台拾音伺服器，讓整間公司一起用。',
      cards: [
        { name: '個人版', price: '免費', who: '一個人在自己的電腦上用', rows: [
          ['資料放哪', '全部在自己的電腦'],
          ['轉錄', '在自己的電腦上做'],
          ['整理', '自己的 Claude、ChatGPT、Gemini 訂閱或 API'],
          ['分享', '匯出檔案，或用 email 寄出'],
          ['管理', '不用帳號，自己管'],
        ] },
        { name: '企業版', price: '寫信洽詢', who: '整間公司一起用，資料不出公司', rows: [
          ['資料放哪', '員工的電腦，加上公司自己的伺服器'],
          ['轉錄', '公司的 NVIDIA 顯示卡，或公司指定的服務'],
          ['整理', '公司選的模型，員工不用自己的 API key'],
          ['分享', '透過公司的伺服器分享給同事，有期限和存取紀錄'],
          ['管理', '管理後台、用量報表、稽核紀錄、公司規定'],
        ] },
      ],
      head: '功能',
      plans: ['個人版', '企業版'],
      rows: [
        ['錄音、即時逐字稿、我的筆記', true, true],
        ['在電腦上轉錄、分出說話者', true, true],
        ['待確認、問會議、心智圖', true, true],
        ['資料夾、人物、搜尋、匯出', true, true],
        ['轉錄交給公司的伺服器（顯示卡）', false, true],
        ['整理工具', '自己的訂閱或 API', '公司選的模型，或自己的'],
        ['透過公司的伺服器分享給同事', false, true],
        ['公司詞彙表', false, true],
        ['公司帳號登入（Google Workspace、帳號密碼）', false, true],
        ['管理後台、用量報表、稽核紀錄', false, true],
        ['公司規定：資料保留、匯出浮水印、公司標誌', false, true],
        ['敏感資訊遮蔽、伺服器資料庫加密', false, true],
        ['Mac、Windows', true, true],
        ['iPhone', '用拾音雲端', '登入公司的伺服器'],
        ['費用', '免費', '寫信洽詢'],
      ],
    },
    features: [
      {
        id: 'data',
        h2: '錄音、逐字稿都留在公司',
        short: '轉錄在公司自己的主機上跑，錄音轉完就刪。',
        points: ['用公司的 NVIDIA 顯示卡轉錄', '整理用公司選的模型', '整理的內容只轉送，不存、不寫進 log'],
        docs: 'account',
        more: '了解企業伺服器的細節',
      },
      {
        id: 'share',
        h2: '把會議分享給同事',
        short: '分享給同事，對方用拾音匯入或在瀏覽器直接看。',
        points: ['預設只有公司裡登入的人打得開', '可以設期限、隨時停止分享', '每一次打開、下載都有紀錄'],
        docs: 'account',
        more: '了解企業伺服器的細節',
      },
      {
        id: 'glossary',
        h2: '公司的詞，每個人的拾音都認得',
        short: '管理者維護一份詞彙表，全公司的拾音自動帶入。',
        points: ['產品名、客戶名一次貼上', '轉錄、校正、整理都會參考', '不用每個人各自加'],
        docs: 'account',
        more: '了解企業伺服器的細節',
      },
      {
        id: 'signin',
        h2: '用公司帳號登入',
        short: '員工用公司的 Google Workspace 帳號登入。',
        points: ['只有允許的網域進得來', '離職停用後 24 小時內失效', '也能用帳號密碼登入'],
        docs: 'account',
        more: '了解企業伺服器的細節',
      },
      {
        id: 'security',
        h2: '敏感資料多一層保護',
        short: '整理前先把個資換成代號，伺服器的資料庫也能整個加密。',
        points: ['身分證、信用卡、電話、Email 換成代號才送去整理，回來再換回原文', '公司自訂的客戶名、專案代號也能遮', '資料庫和備份用 AES-256 加密，金鑰另外保存'],
        docs: 'account',
        more: '了解企業伺服器的細節',
      },
      {
        id: 'admin',
        h2: '一個後台管好全部',
        short: '帳號、用量、設定、稽核紀錄，都在一個網頁後台。',
        points: ['用量報表可以匯出 CSV', '每人上限、每月預算、異常提醒', '稽核紀錄不能刪改'],
        docs: 'account',
        more: '了解企業伺服器的細節',
      },
      {
        id: 'policy',
        h2: '公司的規定，每台電腦自動照做',
        short: '錄音留幾天、匯出要不要浮水印，後台設一次就好。',
        points: ['錄音、會議到期自動清掉，快到期先提醒', '匯出的 PDF、Word 加上公司的浮水印', '帳號頁顯示公司的標誌和這些規定'],
        docs: 'account',
        more: '了解企業伺服器的細節',
      },
      {
        id: 'records',
        unreleased: true,
        h2: '換一台電腦，會議都還在',
        short: '員工的會議加密存在公司的伺服器，其他電腦登入就同步，手機用瀏覽器看。',
        points: ['每台電腦都能改，幾分鐘內同步', '手機、平板用網頁版看紀錄、聽錄音', '共用資料夾：放進去的會議，資料夾的成員都看得到', '管理者只看得到幾場、多大，看不到內容'],
        docs: 'account',
        more: '了解企業伺服器的細節',
      },
      {
        id: 'apps',
        h2: '員工照常用拾音',
        short: 'Mac、Windows、iPhone 的拾音登入就能用，操作跟平常一樣。',
        points: ['員工不用自己的 API key', '點邀請連結就能登入', '沒登入時照舊在本機做完'],
        docs: 'account',
        more: '了解企業伺服器的細節',
      },
    ],
    // 部署與授權（怎麼導入的前面）
    deploy: {
      h2: '部署與授權',
      items: [
        ['裝在公司自己的主機', 'Linux 主機加 NVIDIA 顯示卡，Docker Compose 一個指令裝好、附安裝說明。機房不能連外網也能裝，模型事先放進去就好。'],
        ['授權碼', '寫公司名稱、人數和到期日，伺服器自己驗證，不用連到外面。人數算啟用中的員工帳號，停用的不算。'],
        ['需要的功能再打開', '分享會議、敏感資訊遮蔽、資料庫加密、匯出浮水印這些功能，授權有包含的由管理者在後台開關；關掉不會刪資料。'],
        ['到期也不鎖資料', '到期後還有 14 天寬限。之後不能送新的轉錄、整理，但已經轉好的會議、分享出去的都還看得到，資料不刪。'],
      ],
    },
    steps: {
      h2: '怎麼導入',
      items: [
        ['寫信給我們', '說一下大概多少人用、打算裝在哪台主機，我們回覆怎麼開始。'],
        ['在公司的主機裝伺服器', '一台有 NVIDIA 顯示卡的 Linux 主機，用 Docker Compose 一個指令裝好，附安裝說明；第一次啟動時自動下載模型。'],
        ['員工登入', '在後台照五個步驟設定登入方式、整理模型和轉錄引擎，把邀請連結傳給同事；員工在拾音登入就能用。'],
      ],
    },
    faq: {
      h2: '常見問題',
      items: [
        ['需要什麼樣的主機？', '一台 Linux 主機（x86_64，建議 Ubuntu 22.04 或 24.04），有 NVIDIA 顯示卡（驅動支援 CUDA 12.6 以上），裝好 Docker 和 NVIDIA Container Toolkit。磁碟要放模型（約 2.3 GB）和轉錄中的錄音（一小時約 115 MB，轉完就刪）。另外要一個員工電腦信任的 HTTPS 網址，由公司的反向代理轉到這台主機。'],
        ['沒有顯示卡可以嗎？', '可以啟動，改用 CPU 轉錄，但很慢，只適合先試試看。正式使用建議 NVIDIA 顯示卡；有好幾張時自動全部用上，也可以在後台指定只用哪幾張。'],
        ['沒有顯示卡，可以把轉錄交給外部的服務嗎？', '可以。管理者在後台把轉錄改成送到機房自架的 OpenAI 相容服務、OpenAI 或 Google Gemini。這時錄音會離開這台主機，所以員工的拾音會在「設定 → 帳號」寫清楚錄音送到哪個服務、用哪個模型。'],
        ['會議資料會送到拾音嗎？', '不會。伺服器裝在公司自己的主機，錄音、逐字稿、分享的會議都在那台主機上，拾音的開發者拿不到。會連到外面的只有公司自己設定的服務：下載模型（機房不能連外網時可以事先放進去）、Google 登入、寄信，和整理用的模型 API（機房自架的就不出公司）；管理者把轉錄交給外部的服務時，錄音也會送到那個服務。'],
        ['管理者看得到會議內容嗎？', '看不到。後台只記誰、什麼時候、錄音多長、用了多少 token，不記錄音、逐字稿、提示詞、會議名稱。分享的會議加密存放，後台看得到誰分享給誰、多大、什麼時候到期，看不到標題和內容。'],
        ['員工電腦上的會議會留多久？', '由公司決定。管理者可以規定錄音留幾天、會議留幾天：到期時員工的拾音自己刪掉錄音檔（逐字稿和會議紀錄留著），會議超過期限就移到垃圾桶；錄音快到期的會議會先提示，可以先匯出。沒設定就一直留著。'],
        ['雲端紀錄存了什麼？管理者看得到嗎？', '員工自己打開才會存：逐字稿、會議紀錄、筆記、參考文件和壓縮過的錄音，加密存在公司的伺服器。管理者在後台只看得到每個人存了幾場、佔多少空間、最後同步的時間，看不到標題和內容；可以設每人的空間上限，也可以刪掉某個人的雲端紀錄（例如離職時）。', 'records'],
        ['整理用哪個模型？', '管理者在後台選一個，全公司共用：機房自架的 OpenAI 相容伺服器（例如 vLLM、Ollama、LM Studio），或 OpenAI、Anthropic（Claude）、Gemini 的 API。員工在拾音的整理工具選「公司」就好。'],
        ['授權怎麼算？', '照人數和期間：授權寫公司名稱、人數上限和到期日。人數算啟用中的員工帳號，停用的不算；滿了就不能新增或邀請，已經有帳號的人照常用。到期後寬限 14 天，續約時貼上新的授權碼馬上生效，不用重新安裝。'],
        ['可以只用部分功能嗎？', '可以。分享會議、敏感資訊遮蔽、資料庫加密、匯出浮水印、員工端的資料保留、自訂品牌都能個別打開，依授權包含的項目，由管理者在後台開關。'],
        ['整理時，身分證字號、電話會送到模型嗎？', '打開敏感資訊遮蔽就不會：伺服器先把身分證字號、信用卡號、銀行帳號、電話、Email 和公司自訂的詞換成代號再送去整理，模型的回覆回來後再換回原文。中文唸出來的數字（例如「零九一二…」）抓不到，人名要加進自訂的詞。'],
        ['伺服器上的資料有加密嗎？', '分享的會議一律加密存放。打開資料庫加密後，整個資料庫和自動備份都用 AES-256 加密，金鑰另外保存，備份檔外流也解不開。'],
        ['iPhone 可以用嗎？', '可以。iPhone 版的拾音登入公司的伺服器，錄音交給公司的伺服器轉錄、整理，會議紀錄存在 iPhone。'],
        ['可以用 Microsoft 365、AD 登入嗎？', '目前支援 Google Workspace 和帳號密碼。需要其他登入方式，寫信告訴我們你們用什麼。'],
        ['跟免費下載的拾音有什麼不同？', '拾音本身免費、開源，一個人在自己的電腦上就能錄音、轉錄、整理。企業版多了一台全公司共用的伺服器：用公司的顯示卡轉錄、公司統一的整理模型、公司詞彙表、同事之間分享會議、管理後台和稽核紀錄。員工沒登入時，拾音跟平常一樣。逐項的差別見上面的「<a href="#compare">個人版和企業版差在哪</a>」。'],
        ['可以先試用嗎？', '寫信告訴我們大概多少人用、有沒有 NVIDIA 顯示卡的主機，我們會回覆怎麼在你們的主機上先裝起來試。'],
      ],
    },
    cta: {
      h2: '想在公司導入拾音？',
      p: '寫信告訴我們你們的情況，我們會回覆怎麼開始。',
    },
    // 示意圖裡的字
    art: {
      company: '公司',
      server: '拾音伺服器',
      recording: '錄音',
      gpu: '公司的顯示卡',
      transcript: '逐字稿',
      deleted: '錄音轉完就刪',
      meeting: '週會',
      people: '同事',
      link: '公司裡登入的人',
      expiry: '30 天',
      log: '存取紀錄',
      glossary: '公司詞彙表',
      terms: ['產品名', '客戶名', '同事的名字', '專有名詞'],
      signin: '用公司帳號登入',
      password: '帳號密碼',
      nav: ['首頁', '人員', '用量', '設定', '系統'],
      signedIn: '已登入公司的伺服器',
      rules: '公司規定',
      policy: ['錄音保留 90 天', '會議保留 1 年', '匯出加浮水印'],
      watermark: '公司內部文件',
      encrypted: '加密存放',
      web: '網頁版',
      secOriginal: '原文',
      secSent: '送去整理的',
      secRows: ['A 公司的報價', '0912-345-678', 'A123456789'],
      secTokens: ['[TERM-1] 的報價', '[PHONE-1]', '[ID-1]'],
      dbEncrypted: '資料庫用 AES-256 加密',
    },
    alt: {
      hero: '示意圖：公司裡的 Mac、Windows 電腦連到公司自己的拾音伺服器',
      data: '示意圖：錄音交給公司的顯示卡轉成逐字稿，錄音轉完就刪',
      share: '示意圖：分享會議給同事，連結只有公司裡登入的人打得開、30 天到期',
      glossary: '示意圖：公司詞彙表自動帶到每個人的拾音',
      signin: '示意圖：用 Google Workspace 或帳號密碼登入',
      admin: '示意圖：管理後台的用量頁',
      apps: '示意圖：Mac、Windows 和 iPhone 的拾音都登入了公司的伺服器',
      policy: '示意圖：後台設定的公司規定（錄音、會議保留多久、匯出加浮水印）套用到員工匯出的文件',
      records: '示意圖：會議加密存在公司的伺服器，Mac、Windows 和手機的網頁版都看得到',
      security: '示意圖：整理前把客戶名、電話、身分證字號換成代號再送去整理，伺服器的資料庫用 AES-256 加密',
    },
  },

  en: {
    title: 'Shiyin Enterprise | Transcribe and summarize meetings on your own server',
    description: 'Run a Shiyin server on your own hardware. Employees keep using Shiyin on Mac and Windows; recordings are transcribed on your GPUs and summarized with the model you choose, and colleagues can share meetings. A company glossary, Google Workspace sign-in, an admin console and audit log. Meeting data stays in-house.',
    navLabel: 'Enterprise',
    mailSubject: 'Shiyin Enterprise inquiry',
    button: 'Email us',
    hero: {
      h1: 'Shiyin for your whole company, with meeting data that stays in-house',
      // 首屏的一兩句（docs/website.md §4.10），細節在指南的 account 那一頁
      lead: 'Run a Shiyin server on your company’s own machine: transcription and notes stay in-house, and colleagues can share meetings.',
      mail: (a) => `Or write to ${a}`,
    },
    compare: {
      h2: 'Personal vs. Enterprise',
      lead: 'Shiyin itself is free and open source, and one person can use every feature. Enterprise adds a Shiyin server on your company’s own machine so the whole company can use it together.',
      cards: [
        { name: 'Personal', price: 'Free', who: 'For one person on their own computer', rows: [
          ['Where data lives', 'All on your own computer'],
          ['Transcription', 'On your own computer'],
          ['Summarizer', 'Your own Claude, ChatGPT or Gemini subscription, or an API key'],
          ['Sharing', 'Export files or send them by email'],
          ['Management', 'No account; you manage it yourself'],
        ] },
        { name: 'Enterprise', price: 'Get in touch', who: 'For the whole company, with data staying inside', rows: [
          ['Where data lives', 'Employees’ computers plus your company’s own server'],
          ['Transcription', 'Your company’s NVIDIA GPUs, or a service your company chooses'],
          ['Summarizer', 'A model your company chooses; employees don’t need their own API keys'],
          ['Sharing', 'Share with coworkers through the company server, with expiry and access logs'],
          ['Management', 'Admin console, usage reports, audit log and company policies'],
        ] },
      ],
      head: 'Feature',
      plans: ['Personal', 'Enterprise'],
      rows: [
        ['Recording, live transcript, my notes', true, true],
        ['Transcription and speakers on your computer', true, true],
        ['Questions to confirm, Ask, mind map', true, true],
        ['Folders, People, search, export', true, true],
        ['Transcription on the company server (GPU)', false, true],
        ['Summarizer', 'Your own subscription or API key', 'The company’s model, or your own'],
        ['Share with coworkers through the company server', false, true],
        ['Company glossary', false, true],
        ['Company sign-in (Google Workspace, username and password)', false, true],
        ['Admin console, usage reports, audit log', false, true],
        ['Company policies: data retention, export watermarks, company logo', false, true],
        ['Sensitive data redaction, server database encryption', false, true],
        ['Mac and Windows', true, true],
        ['iPhone', 'With Shiyin Cloud', 'Signs in to the company server'],
        ['Price', 'Free', 'Get in touch'],
      ],
    },
    features: [
      {
        id: 'data',
        h2: 'Recordings and transcripts stay in your company',
        short: 'Transcription runs on your own server, and recordings are deleted once transcribed.',
        points: ['Transcribed on your NVIDIA GPUs', 'Summarized by the model you choose', 'Notes requests are passed through, never stored or logged'],
        docs: 'account',
        more: 'More about the enterprise server',
      },
      {
        id: 'share',
        h2: 'Share meetings with colleagues',
        short: 'Share meetings with colleagues: they import them into Shiyin or read them in a browser.',
        points: ['Only people signed in at your company can open them', 'Set an expiry or stop sharing any time', 'Every open and download is logged'],
        docs: 'account',
        more: 'More about the enterprise server',
      },
      {
        id: 'glossary',
        h2: 'Your company’s words, recognized by everyone',
        short: 'Admins keep one glossary, and every Shiyin in the company picks it up.',
        points: ['Paste in product and client names at once', 'Used for transcripts, corrections and notes', 'Nobody has to add terms one by one'],
        docs: 'account',
        more: 'More about the enterprise server',
      },
      {
        id: 'signin',
        h2: 'Sign in with company accounts',
        short: 'Employees sign in with their Google Workspace account.',
        points: ['Only your allowed domains get in', 'Suspended accounts lose access within 24 hours', 'Email and password sign-in works too'],
        docs: 'account',
        more: 'More about the enterprise server',
      },
      {
        id: 'security',
        h2: 'Extra protection for sensitive data',
        short: 'Personal data is swapped for placeholders before summarizing, and the server database can be fully encrypted.',
        points: ['ID numbers, card numbers, phone numbers and email addresses become placeholders before summarizing, then are put back', 'Your own words too, like client names and project code names', 'The database and backups are encrypted with AES-256, with the key kept separately'],
        docs: 'account',
        more: 'More about the enterprise server',
      },
      {
        id: 'admin',
        h2: 'One console for everything',
        short: 'People, usage, settings and the audit log in one web console.',
        points: ['Export usage reports as CSV', 'Per-person limits, monthly budgets, alerts', 'An audit log nobody can edit'],
        docs: 'account',
        more: 'More about the enterprise server',
      },
      {
        id: 'policy',
        h2: 'Company rules, followed on every computer',
        short: 'Decide once in the console how long recordings are kept and whether exports carry a watermark.',
        points: ['Recordings and meetings are cleared when they expire, with a warning first', 'PDF and Word exports carry the company watermark', 'The account page shows the company logo and these rules'],
        docs: 'account',
        more: 'More about the enterprise server',
      },
      {
        id: 'records',
        unreleased: true,
        h2: 'Switch computers and your meetings are still there',
        short: 'Meetings are stored encrypted on the company server, sync to every computer you sign in on, and open in a browser on your phone.',
        points: ['Edit on any computer; changes sync within minutes', 'Read notes and play recordings on a phone or tablet in the web version', 'Shared folders: everyone in the folder sees the meetings put in it', 'Admins see only how many meetings and how much space, never the content'],
        docs: 'account',
        more: 'More about the enterprise server',
      },
      {
        id: 'apps',
        h2: 'Employees keep using Shiyin',
        short: 'Shiyin on Mac, Windows and iPhone just signs in and works the same as always.',
        points: ['No personal API keys needed', 'Sign in from an invite link', 'Works locally as before when signed out'],
        docs: 'account',
        more: 'More about the enterprise server',
      },
    ],
    deploy: {
      h2: 'Deployment and licensing',
      items: [
        ['On your company’s own machine', 'A Linux machine with an NVIDIA GPU, set up with one Docker Compose command and an installation guide. It works in data centers without internet access too; just put the models in place beforehand.'],
        ['License key', 'It lists your company name, number of users and expiry date, and the server verifies it on its own without connecting anywhere. Only active employee accounts count; deactivated ones don’t.'],
        ['Turn on what you need', 'Sharing, sensitive data redaction, database encryption, export watermarks and more: if your license includes them, admins switch them on in the console. Turning one off doesn’t delete any data.'],
        ['Expiry never locks your data', 'There’s a 14-day grace period after expiry. After that, new transcription and summaries stop, but meetings already transcribed and anything shared stay available, and nothing is deleted.'],
      ],
    },
    steps: {
      h2: 'How to get started',
      items: [
        ['Email us', 'Tell us roughly how many people will use it and where you plan to install it, and we’ll reply with next steps.'],
        ['Install the server on your machine', 'A Linux machine with an NVIDIA GPU and one Docker Compose command, with an installation guide. Models download automatically on first launch.'],
        ['Employees sign in', 'Follow the five setup steps in the console (sign-in methods, summarizer model, transcription engine), then send colleagues the invitation link. Employees sign in from Shiyin and they’re ready.'],
      ],
    },
    faq: {
      h2: 'Questions',
      items: [
        ['What kind of machine do we need?', 'A Linux machine (x86_64, Ubuntu 22.04 or 24.04 recommended) with an NVIDIA GPU (driver supporting CUDA 12.6 or later), Docker and the NVIDIA Container Toolkit. Disk space for the models (about 2.3 GB) and recordings being transcribed (about 115 MB per hour, deleted when done). You also need an HTTPS address that employees’ computers trust, forwarded to the machine by your reverse proxy.'],
        ['Can we run it without a GPU?', 'It starts and transcribes on the CPU, but slowly, so it’s only good for trying things out. For real use we recommend an NVIDIA GPU. Multiple GPUs are used automatically, or you can choose which ones in the console.'],
        ['Without a GPU, can an outside service do the transcription?', 'Yes. In the console an admin can send transcription to a self-hosted OpenAI-compatible service, OpenAI or Google Gemini instead. Recordings then leave this machine, so each employee’s Shiyin states in Settings → Account which service and model the recordings go to.'],
        ['Is any meeting data sent to Shiyin?', 'No. The server runs on your own machine, and recordings, transcripts and shared meetings stay there, out of reach of Shiyin’s developer. The only outside connections are services you set up yourself: model downloads (or place the models in advance if the machine is offline), Google sign-in, email, and the summarizer model’s API (a self-hosted model stays in-house). If an admin sends transcription to an outside service, recordings go to that service too.'],
        ['Can admins see meeting content?', 'No. The console records who, when, how long the recording was and how many tokens were used, never audio, transcripts, prompts or meeting titles. Shared meetings are stored encrypted: admins see who shared with whom, the size and the expiry date, but not the title or content.'],
        ['How long do meetings stay on employees’ computers?', 'That’s up to the company. An admin can set how many days recordings and meetings are kept: when the time is up, each employee’s Shiyin deletes the audio file (the transcript and notes stay) and moves meetings past their limit to the trash. Meetings whose recording is about to be deleted show a notice first, so it can be exported. With nothing set, everything is kept.'],
        ['What do cloud records store, and can admins see them?', 'Nothing is stored until an employee turns it on. Then transcripts, notes, reference documents and compressed recordings are stored encrypted on the company server. In the console admins see only how many meetings each person has stored, how much space they use and when they last synced, never titles or content. Admins can set a space limit per person and delete one person’s cloud records, for example when they leave.', 'records'],
        ['Which model writes the meeting notes?', 'An admin picks one for the whole company in the console: a self-hosted OpenAI-compatible server (such as vLLM, Ollama or LM Studio) or the OpenAI, Anthropic (Claude) or Gemini API. Employees just choose “Company” as their summarizer in Shiyin.'],
        ['How does licensing work?', 'By number of users and term: the license lists your company name, the maximum number of users and an expiry date. Only active employee accounts count, not deactivated ones; when it’s full you can’t add or invite more, while existing accounts keep working. There’s a 14-day grace period after expiry, and a renewed license key takes effect as soon as you paste it, with no reinstall.'],
        ['Can we use only some features?', 'Yes. Sharing, sensitive data redaction, database encryption, export watermarks, retention on employees’ computers and custom branding can each be turned on separately; admins switch on whatever your license includes.'],
        ['Are ID numbers or phone numbers sent to the model when summarizing?', 'Not with sensitive data redaction on: the server replaces ID numbers, card numbers, bank account numbers, phone numbers, email addresses and your own listed words with placeholders before summarizing, then puts the originals back in the model’s reply. Numbers spoken as words in the transcript can’t be detected, and names need to be added to your own word list.'],
        ['Is data on the server encrypted?', 'Shared meetings are always stored encrypted. With database encryption on, the whole database and its automatic backups are encrypted with AES-256 and the key is kept separately, so a leaked backup can’t be opened.'],
        ['Does it work on iPhone?', 'Yes. Shiyin for iPhone signs in to the company server, the company server transcribes and summarizes the recordings, and meeting notes stay on the iPhone.'],
        ['Can employees sign in with Microsoft 365 or AD?', 'Today it supports Google Workspace and username and password. If you need another sign-in method, email us what you use.'],
        ['How is this different from the free Shiyin?', 'Shiyin itself is free and open source: one person can record, transcribe and summarize on their own computer. The enterprise edition adds a server shared by the whole company: transcription on your GPUs, one company summarizer, a company glossary, meeting sharing between colleagues, and an admin console with audit log. Employees who don’t sign in use Shiyin as usual. See “<a href="#compare">Personal vs. Enterprise</a>” above for a side-by-side comparison.'],
        ['Can we try it first?', 'Email us roughly how many people would use it and whether you have a machine with an NVIDIA GPU, and we’ll reply with how to set up a trial on your own machine.'],
      ],
    },
    cta: {
      h2: 'Bring Shiyin to your company',
      p: 'Tell us about your team and we’ll reply with how to get started.',
    },
    art: {
      company: 'Your company',
      server: 'Shiyin server',
      recording: 'Recording',
      gpu: 'Your GPUs',
      transcript: 'Transcript',
      deleted: 'Audio deleted after transcription',
      meeting: 'Weekly sync',
      people: 'Colleagues',
      link: 'People signed in at your company',
      expiry: '30 days',
      log: 'Access log',
      glossary: 'Company glossary',
      terms: ['Product names', 'Clients', 'Colleagues', 'Jargon'],
      signin: 'Company sign-in',
      password: 'Email & password',
      nav: ['Home', 'People', 'Usage', 'Settings', 'System'],
      signedIn: 'Signed in to the company server',
      rules: 'Company rules',
      policy: ['Keep recordings 90 days', 'Keep meetings 1 year', 'Watermark exports'],
      watermark: 'Internal use only',
      encrypted: 'Stored encrypted',
      web: 'Web',
      secOriginal: 'Original',
      secSent: 'Sent to the model',
      secRows: ['Quote for Acme Corp', '0912-345-678', 'A123456789'],
      secTokens: ['Quote for [TERM-1]', '[PHONE-1]', '[ID-1]'],
      dbEncrypted: 'Database encrypted with AES-256',
    },
    alt: {
      hero: 'Illustration: Macs and Windows PCs in a company connected to the company’s own Shiyin server',
      data: 'Illustration: a recording is transcribed on the company’s GPUs, and the audio is deleted afterwards',
      share: 'Illustration: a meeting shared with colleagues through a link only people signed in at the company can open, expiring in 30 days',
      glossary: 'Illustration: the company glossary reaching every employee’s Shiyin',
      signin: 'Illustration: signing in with Google Workspace or email and password',
      admin: 'Illustration: the usage page of the admin console',
      apps: 'Illustration: Shiyin on a Mac, a Windows PC and an iPhone, all signed in to the company server',
      policy: 'Illustration: company rules set in the console (how long recordings and meetings are kept, watermarked exports) applied to an exported document',
      records: 'Illustration: meetings stored encrypted on the company server and available on Mac, Windows and the web version on a phone',
      security: 'Illustration: a client name, phone number and ID number become placeholders before summarizing, and the server database is encrypted with AES-256',
    },
  },

  ja: {
    title: '拾音 企業向け｜自社サーバーで会議の文字起こし・議事録',
    description: '自社のマシンに拾音サーバーを設置します。社員はいつもどおり Mac・Windows の拾音を使い、録音は社内の GPU で文字起こしされ、会社が選んだモデルでまとめられます。同僚同士の会議共有、社内の用語集、Google Workspace でのサインイン、管理画面と監査ログ。会議のデータは社外に出ません。',
    navLabel: '企業向け',
    mailSubject: '拾音 企業向けのお問い合わせ',
    button: 'メールで問い合わせる',
    hero: {
      h1: '会社全体で拾音を。会議のデータは社外に出しません',
      // 首屏的一兩句（docs/website.md §4.10），細節在指南的 account 那一頁
      lead: '自社のマシンに拾音サーバーを設置。文字起こしも議事録も社内で完結し、同僚同士で会議を共有できます。',
      mail: (a) => `または ${a} まで直接メールでどうぞ`,
    },
    compare: {
      h2: '個人版と企業向けの違い',
      lead: '拾音は無料のオープンソースで、ひとりですべての機能を使えます。企業向けは、自社のマシンに拾音サーバーを 1 台置いて、会社全体で使えるようにするものです。',
      cards: [
        { name: '個人版', price: '無料', who: '自分のパソコンでひとりで使う', rows: [
          ['データの保存先', 'すべて自分のパソコン'],
          ['文字起こし', '自分のパソコンで'],
          ['まとめ', '自分の Claude、ChatGPT、Gemini のサブスクリプションか API'],
          ['共有', 'ファイルに書き出すか、メールで送る'],
          ['管理', 'アカウント不要、自分で管理'],
        ] },
        { name: '企業向け', price: 'お問い合わせ', who: '会社全体で使い、データは社外に出さない', rows: [
          ['データの保存先', '社員のパソコンと自社のサーバー'],
          ['文字起こし', '自社の NVIDIA GPU、または会社が指定したサービス'],
          ['まとめ', '会社が選んだモデル（社員は自分の API キー不要）'],
          ['共有', '自社サーバー経由で同僚に共有（期限とアクセス記録つき）'],
          ['管理', '管理画面、利用レポート、監査ログ、会社のルール'],
        ] },
      ],
      head: '機能',
      plans: ['個人版', '企業向け'],
      rows: [
        ['録音、リアルタイム文字起こし、メモ', true, true],
        ['パソコン上での文字起こしと話者分け', true, true],
        ['確認事項、質問、マインドマップ', true, true],
        ['フォルダ、人物、検索、書き出し', true, true],
        ['会社のサーバー（GPU）で文字起こし', false, true],
        ['議事録ツール', '自分のサブスクリプションか API', '会社のモデル、または自分のもの'],
        ['会社のサーバー経由で同僚と共有', false, true],
        ['会社の用語集', false, true],
        ['会社アカウントでのサインイン（Google Workspace、ユーザー名とパスワード）', false, true],
        ['管理画面、利用レポート、監査ログ', false, true],
        ['会社のルール：データの保存期間、書き出しの透かし、会社のロゴ', false, true],
        ['機密情報のマスキング、サーバーのデータベース暗号化', false, true],
        ['Mac、Windows', true, true],
        ['iPhone', '拾音クラウドで', '会社のサーバーにサインイン'],
        ['料金', '無料', 'お問い合わせ'],
      ],
    },
    features: [
      {
        id: 'data',
        h2: '録音も文字起こしも社内に',
        short: '文字起こしは自社のマシンで。録音は文字起こし後に削除します。',
        points: ['自社の NVIDIA GPU で文字起こし', '会社が選んだモデルで議事録を作成', '議事録の内容は中継するだけで、保存もログもしない'],
        docs: 'account',
        more: 'エンタープライズサーバーについて詳しく',
      },
      {
        id: 'share',
        h2: '会議を同僚と共有',
        short: '同僚に会議を共有。拾音に取り込むか、ブラウザでそのまま見られます。',
        points: ['開けるのは社内でログインした人だけ', '期限の設定やいつでも共有停止が可能', '開封とダウンロードはすべて記録'],
        docs: 'account',
        more: 'エンタープライズサーバーについて詳しく',
      },
      {
        id: 'glossary',
        h2: '社内の言葉を、全員の拾音が覚える',
        short: '管理者が用語集をひとつ管理すれば、社内の拾音に自動で反映。',
        points: ['製品名や顧客名をまとめて貼り付け', '文字起こし・校正・議事録で参照', '一人ひとりが登録する必要なし'],
        docs: 'account',
        more: 'エンタープライズサーバーについて詳しく',
      },
      {
        id: 'signin',
        h2: '会社のアカウントでサインイン',
        short: '社員は会社の Google Workspace アカウントでログイン。',
        points: ['許可したドメインだけがログイン可能', '退職者の停止は 24 時間以内に反映', 'メールとパスワードでのログインも可'],
        docs: 'account',
        more: 'エンタープライズサーバーについて詳しく',
      },
      {
        id: 'security',
        h2: '機密データをもう一段守る',
        short: 'まとめる前に個人情報を記号に置き換え、サーバーのデータベースもまるごと暗号化できます。',
        points: ['身分証番号、カード番号、電話番号、メールアドレスを記号に置き換えてからまとめ、戻ってきたら元に戻す', '顧客名やプロジェクトのコード名など、会社で決めた言葉も隠せる', 'データベースとバックアップを AES-256 で暗号化、鍵は別に保管'],
        docs: 'account',
        more: 'エンタープライズサーバーについて詳しく',
      },
      {
        id: 'admin',
        h2: 'ひとつの管理画面ですべて',
        short: 'アカウント、利用量、設定、監査ログをひとつの管理画面で。',
        points: ['利用量レポートを CSV で書き出し', '個人の上限、月の予算、異常の通知', '改ざんできない監査ログ'],
        docs: 'account',
        more: 'エンタープライズサーバーについて詳しく',
      },
      {
        id: 'policy',
        h2: '会社のルールを、すべての PC で自動適用',
        short: '録音を何日残すか、書き出しに透かしを入れるかを、管理画面で一度決めるだけ。',
        points: ['録音・会議は期限が来たら自動で整理、事前にお知らせ', '書き出した PDF・Word に会社の透かしを追加', 'アカウント画面に会社のロゴとルールを表示'],
        docs: 'account',
        more: 'エンタープライズサーバーについて詳しく',
      },
      {
        id: 'records',
        unreleased: true,
        h2: 'PC を替えても、会議はそのまま',
        short: '会議は暗号化して会社のサーバーに保存。サインインした PC に同期し、スマートフォンではブラウザで確認できます。',
        points: ['どの PC でも編集でき、数分で同期', 'スマートフォンやタブレットは Web 版で議事録と録音を確認', '共有フォルダ：入れた会議はフォルダのメンバー全員が見られる', '管理者に見えるのは件数と容量だけ、内容は見えません'],
        docs: 'account',
        more: 'エンタープライズサーバーについて詳しく',
      },
      {
        id: 'apps',
        h2: '社員はいつもどおり拾音を使うだけ',
        short: 'Mac・Windows・iPhone の拾音はログインするだけ。使い方はいつもどおり。',
        points: ['社員個人の API キーは不要', '招待リンクからすぐログイン', 'ログインしていなければ従来どおり手元で処理'],
        docs: 'account',
        more: 'エンタープライズサーバーについて詳しく',
      },
    ],
    deploy: {
      h2: '導入とライセンス',
      items: [
        ['自社のマシンに設置', 'NVIDIA の GPU を積んだ Linux マシンに、Docker Compose のコマンドひとつで設置できます（インストールガイド付き）。インターネットにつながらない環境でも、モデルを事前に置けば設置できます。'],
        ['ライセンスキー', '会社名、人数、有効期限が書かれたキーを、サーバーが外部に接続せずに自分で検証します。人数は有効な社員アカウントだけを数え、無効にしたアカウントは数えません。'],
        ['必要な機能だけオンに', '会議の共有、機密情報のマスキング、データベース暗号化、書き出しの透かしなどは、ライセンスに含まれていれば管理者が管理画面でオンにします。オフにしてもデータは消えません。'],
        ['期限が切れてもデータはロックしない', '期限後も 14 日間の猶予があります。その後は新しい文字起こしとまとめが止まりますが、文字起こし済みの会議や共有したものはそのまま見られ、データは削除しません。'],
      ],
    },
    steps: {
      h2: '導入の流れ',
      items: [
        ['メールでご連絡ください', 'おおよその利用人数と、設置する予定のマシンを教えてください。始め方をご案内します。'],
        ['自社のマシンにサーバーを設置', 'NVIDIA の GPU がある Linux マシンに、Docker Compose のコマンドひとつで入ります。インストール手順書付きで、モデルは初回起動時に自動でダウンロードされます。'],
        ['社員がサインイン', '管理画面の 5 つのステップでサインイン方法、まとめのモデル、文字起こしエンジンを設定し、招待リンクを同僚に送ります。社員が拾音でサインインすれば使い始められます。'],
      ],
    },
    faq: {
      h2: 'よくある質問',
      items: [
        ['どんなマシンが必要ですか？', 'Linux マシン（x86_64、Ubuntu 22.04 か 24.04 を推奨）と NVIDIA の GPU（CUDA 12.6 以降に対応したドライバー）、Docker と NVIDIA Container Toolkit です。ディスクにはモデル（約 2.3 GB）と文字起こし中の録音（1 時間あたり約 115 MB、終われば削除）を置きます。ほかに、社員の PC が信頼する HTTPS のアドレスを用意し、社内のリバースプロキシからこのマシンに転送します。'],
        ['GPU がなくても使えますか？', '起動はでき、CPU で文字起こししますが、とても遅いので試用向けです。本番では NVIDIA の GPU をおすすめします。GPU が複数あれば自動ですべて使い、管理画面で使う GPU を選ぶこともできます。'],
        ['GPU がない場合、文字起こしを外部のサービスに任せられますか？', 'できます。管理者が管理画面で、文字起こしの送り先を社内で動かす OpenAI 互換のサービス、OpenAI、Google Gemini のいずれかに変更できます。この場合、録音はこのマシンの外に出るため、社員の拾音は「設定 → アカウント」に、録音がどのサービスのどのモデルに送られるかを表示します。'],
        ['会議のデータが拾音に送られることはありますか？', 'ありません。サーバーは自社のマシンで動き、録音、文字起こし、共有した会議はそのマシンの中にあって、拾音の開発者は見られません。外部に接続するのは自社で設定したサービスだけです：モデルのダウンロード（インターネットにつながらない環境では事前に配置できます）、Google のサインイン、メール送信、まとめに使うモデルの API（社内で動かすモデルなら社外に出ません）。管理者が文字起こしを外部のサービスに任せた場合は、録音もそのサービスに送られます。'],
        ['管理者は会議の内容を見られますか？', '見られません。管理画面に残るのは、誰が、いつ、どれくらいの長さの録音を、何トークン使ったかだけで、録音、文字起こし、プロンプト、会議名は記録しません。共有した会議は暗号化して保存され、管理者に見えるのは誰が誰に共有したか、サイズ、期限だけで、タイトルや内容は見えません。'],
        ['社員の PC にある会議はいつまで残りますか？', '会社が決められます。管理者は録音と会議をそれぞれ何日残すかを設定できます。期限が来ると、社員の拾音が録音ファイルを削除し（文字起こしと議事録は残ります）、期限を過ぎた会議はゴミ箱に移します。録音がまもなく削除される会議には事前にお知らせが出て、先に書き出せます。設定しなければずっと残ります。'],
        ['クラウド記録には何が保存されますか？管理者は見られますか？', '社員が自分でオンにしたときだけ保存されます。文字起こし、議事録、メモ、参考資料、圧縮した録音を、暗号化して会社のサーバーに保存します。管理者に見えるのは、各自が保存した件数、使用容量、最後に同期した日時だけで、タイトルや内容は見えません。ひとりあたりの容量の上限を決めたり、退職時などに特定の人のクラウド記録を削除したりできます。', 'records'],
        ['まとめにはどのモデルを使いますか？', '管理者が管理画面で、会社全体で使うモデルをひとつ選びます。社内で動かす OpenAI 互換のサーバー（vLLM、Ollama、LM Studio など）か、OpenAI、Anthropic（Claude）、Gemini の API です。社員は拾音のまとめツールで「Company」を選ぶだけです。'],
        ['ライセンスはどう数えますか？', '人数と期間で決まります。ライセンスには会社名、人数の上限、有効期限が書かれています。数えるのは有効な社員アカウントだけで、無効にしたアカウントは数えません。上限に達すると追加や招待はできませんが、すでにアカウントがある人はそのまま使えます。期限後は 14 日間の猶予があり、更新したライセンスキーは貼り付けた時点で有効になり、再インストールは不要です。'],
        ['一部の機能だけ使えますか？', 'はい。会議の共有、機密情報のマスキング、データベース暗号化、書き出しの透かし、社員 PC のデータ保存期間、カスタムブランドは個別にオンにできます。ライセンスに含まれるものを管理者が管理画面でオンにします。'],
        ['まとめるとき、身分証番号や電話番号はモデルに送られますか？', '機密情報のマスキングをオンにすれば送られません。サーバーが身分証番号、カード番号、銀行口座番号、電話番号、メールアドレスと会社で決めた言葉を記号に置き換えてからまとめに送り、返ってきた内容を元に戻します。文字起こしで言葉として話された数字は検出できず、人名は独自の言葉に追加する必要があります。'],
        ['サーバー上のデータは暗号化されていますか？', '共有した会議は常に暗号化して保存します。データベース暗号化をオンにすると、データベース全体と自動バックアップを AES-256 で暗号化し、鍵は別に保管します。バックアップが流出しても開けません。'],
        ['iPhone でも使えますか？', 'はい。iPhone 版の拾音が会社のサーバーにサインインし、録音の文字起こしとまとめは会社のサーバーで行い、議事録は iPhone に残ります。'],
        ['Microsoft 365 や AD でサインインできますか？', '現在は Google Workspace とユーザー名・パスワードに対応しています。ほかのサインイン方法が必要な場合は、お使いのものをメールでお知らせください。'],
        ['無料の拾音とは何が違いますか？', '拾音そのものは無料のオープンソースで、ひとりでも自分の PC で録音、文字起こし、まとめができます。企業向けでは会社全体で使うサーバーが加わります：社内の GPU での文字起こし、会社共通のまとめモデル、社内の用語集、同僚同士の会議共有、管理画面と監査ログ。サインインしない社員はこれまでどおり使えます。項目ごとの違いは上の「<a href="#compare">個人版と企業向けの違い</a>」をご覧ください。'],
        ['試してみることはできますか？', 'おおよその利用人数と、NVIDIA の GPU があるマシンをお持ちかどうかをメールでお知らせください。自社のマシンで試す方法をご案内します。'],
      ],
    },
    cta: {
      h2: '拾音を会社に導入しませんか',
      p: '状況をお聞かせください。始め方をご案内します。',
    },
    art: {
      company: '社内',
      server: '拾音サーバー',
      recording: '録音',
      gpu: '社内の GPU',
      transcript: '文字起こし',
      deleted: '録音は文字起こし後に削除',
      meeting: '定例会議',
      people: '同僚',
      link: '社内でサインインした人',
      expiry: '30 日',
      log: 'アクセス記録',
      glossary: '社内の用語集',
      terms: ['製品名', '顧客名', '同僚の名前', '専門用語'],
      signin: '会社アカウントでサインイン',
      password: 'メールとパスワード',
      nav: ['ホーム', 'ユーザー', '利用量', '設定', 'システム'],
      signedIn: '会社のサーバーにサインイン済み',
      rules: '会社のルール',
      policy: ['録音は 90 日保存', '会議は 1 年保存', '書き出しに透かし'],
      watermark: '社内限り',
      encrypted: '暗号化して保存',
      web: 'Web 版',
      secOriginal: '元の文',
      secSent: 'まとめに送る文',
      secRows: ['A 社への見積もり', '0912-345-678', 'A123456789'],
      secTokens: ['[TERM-1] への見積もり', '[PHONE-1]', '[ID-1]'],
      dbEncrypted: 'データベースを AES-256 で暗号化',
    },
    alt: {
      hero: 'イラスト：社内の Mac と Windows の PC が、自社の拾音サーバーにつながっている',
      data: 'イラスト：録音が社内の GPU で文字起こしされ、録音は終わると削除される',
      share: 'イラスト：社内でサインインした人だけが開ける、30 日で期限が切れるリンクで会議を同僚と共有する',
      glossary: 'イラスト：社内の用語集が社員それぞれの拾音に届く',
      signin: 'イラスト：Google Workspace かメールとパスワードでサインインする',
      admin: 'イラスト：管理画面の利用量のページ',
      apps: 'イラスト：Mac、Windows、iPhone の拾音がどれも会社のサーバーにサインインしている',
      policy: 'イメージ：管理画面で決めた会社のルール（録音・会議の保存期間、書き出しの透かし）が、社員の書き出した文書に適用される',
      records: 'イメージ：会議を暗号化して会社のサーバーに保存し、Mac、Windows、スマートフォンの Web 版で確認できる',
      security: 'イラスト：まとめる前に顧客名、電話番号、身分証番号を記号に置き換え、サーバーのデータベースは AES-256 で暗号化',
    },
  },
};

// 頁面主體（website.md §18）：首屏、左右交錯的功能、導入三步、常見問題、最後再放一次洽詢。
// 版面、動畫的 class 照 §4.6、§4.7（split、split-reverse、data-reveal），樣式在 style.css
export function enterpriseBody(lang, { contact, escape }) {
  const t = enterprise[lang];
  const mailto = escape(`mailto:${contact}?subject=${encodeURIComponent(t.mailSubject)}`);
  const address = `<a href="${escape(`mailto:${contact}`)}">${escape(contact)}</a>`;
  const button = `<a class="download" href="${mailto}">${t.button}</a>`;
  const art = (id) => ART[id](t.art, escape, t.alt[id]);
  // 細節在指南的 account 那一頁（docs/website.md §19）；日文還沒有功能頁，連到英文
  const docs = lang === 'zh' ? '/guides/account/' : '/en/guides/account/';
  // 第一段功能的圖放左邊，跟首屏（圖在右邊）錯開
  const features = t.features.filter((f) => RECORDS || !f.unreleased).map((f, i) => `<section class="split${i % 2 === 0 ? ' split-reverse' : ''}" id="${f.id}" data-reveal>
  <div class="split-text">
    <h2>${f.h2}</h2>
    <p class="lead">${f.short}</p>
    <ul class="points">${f.points.map((x) => `<li>${TICK}${x}</li>`).join('')}</ul>
    <p class="more-link"><a href="${docs}"${lang === 'ja' ? ' hreflang="en"' : ''}>${f.more} →</a></p>
  </div>
  <div class="split-media">${art(f.id)}</div>
</section>`).join('\n\n');

  const c = t.compare;
  const cell = (v) => v === true ? `<td class="yes">${TICK}<span class="sr">${YES[lang]}</span></td>`
    : v === false ? `<td><span aria-hidden="true">—</span><span class="sr">${NO[lang]}</span></td>`
    : `<td>${v}</td>`;
  const compare = `<section class="ent-wide part ent-compare" id="compare" data-reveal>
  <h2>${c.h2}</h2>
  <p class="lead">${c.lead}</p>
  <div class="ent-cards">
${c.cards.map((card, i) => `    <div class="ent-card${i === 1 ? ' ent-card-company' : ''}">
      <div class="ent-card-head"><h3>${card.name}</h3><span class="ent-price">${card.price}</span></div>
      <p class="ent-who">${card.who}</p>
      <dl>${card.rows.map(([k, v]) => `<div><dt>${k}</dt><dd>${v}</dd></div>`).join('')}</dl>
    </div>`).join('\n')}
  </div>
  <div class="ent-table">
    <table>
      <thead><tr><th scope="col">${c.head}</th>${c.plans.map((p) => `<th scope="col">${p}</th>`).join('')}</tr></thead>
      <tbody>
${c.rows.map(([label, ...values]) => `        <tr><th scope="row">${label}</th>${values.map(cell).join('')}</tr>`).join('\n')}
      </tbody>
    </table>
  </div>
</section>`;

  return `<section class="split split-hero" data-reveal>
  <div class="split-text">
    <h1>${t.hero.h1}</h1>
    <p class="lead">${t.hero.lead}</p>
    <div class="actions">${button}</div>
    <small>${t.hero.mail(address)}</small>
  </div>
  <div class="split-media">${art('hero')}</div>
</section>

${compare}

${features}

<section class="col part ent-deploy" data-reveal>
  <h2>${t.deploy.h2}</h2>
  <div class="ent-deploy-grid">
${t.deploy.items.map(([h, p]) => `    <div><h3>${h}</h3><p>${p}</p></div>`).join('\n')}
  </div>
</section>

<section class="col part ent-steps" data-reveal>
  <h2>${t.steps.h2}</h2>
  <ol class="steps-list">
${t.steps.items.map(([h, p]) => `    <li><h3>${h}</h3><p>${p}</p></li>`).join('\n')}
  </ol>
</section>

<section class="col part faq" data-reveal>
  <h2>${t.faq.h2}</h2>
${t.faq.items.filter(([, , flag]) => RECORDS || !flag).map(([q, a]) => `  <details><summary>${q}</summary><p>${a}</p></details>`).join('\n')}
</section>

<section class="col part ent-cta" data-reveal>
  <h2>${t.cta.h2}</h2>
  <p>${t.cta.p}</p>
  <div class="actions">${button}</div>
  <p class="ent-mail">${address}</p>
</section>`;
}

// 對照表打勾、沒有的格子給報讀軟體的字（同方案頁）
const YES = { zh: '有', en: 'Included', ja: 'あり' };
const NO = { zh: '沒有', en: 'Not included', ja: 'なし' };

const TICK = '<svg width="16" height="16" viewBox="0 0 16 16" fill="none" stroke="currentColor" stroke-width="1.8" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true"><path d="M3.5 8.4l3 3 6-6.6"/></svg>';

// ── 示意圖：inline SVG，顏色只用網站的 CSS 變數（淺色、深色自動跟著換），字跟著網頁的字體 ──
// 之後換成真的後台截圖時，把 split-media 裡的 SVG 換成圖片就好

const C = {
  bg: 'fill:var(--soft)',
  card: 'fill:var(--bg);stroke:var(--line);stroke-width:1.5',
  line: 'fill:var(--line)',
  muted: 'fill:var(--muted)',
  text: 'fill:var(--text)',
  dim: 'fill:var(--text);fill-opacity:.72',
  accent: 'fill:var(--accent)',
  onAccent: 'fill:var(--on-accent)',
  tint: 'fill:var(--accent);fill-opacity:.14',
  half: 'fill:var(--accent);fill-opacity:.38',
  stroke: 'fill:none;stroke:var(--accent);stroke-width:2;stroke-linecap:round;stroke-linejoin:round',
  strokeMuted: 'fill:none;stroke:var(--muted);stroke-width:2;stroke-linecap:round;stroke-linejoin:round',
  strokeOn: 'fill:none;stroke:var(--on-accent);stroke-width:2;stroke-linecap:round;stroke-linejoin:round',
  dashed: 'fill:none;stroke:var(--accent);stroke-width:2;stroke-dasharray:7 7',
  ring: 'fill:none;stroke:var(--accent);stroke-width:1.5',
};

const rect = (x, y, w, h, r, s) => `<rect x="${x}" y="${y}" width="${w}" height="${h}" rx="${r}" style="${s}"/>`;
const circle = (cx, cy, r, s) => `<circle cx="${cx}" cy="${cy}" r="${r}" style="${s}"/>`;
const path = (d, s) => `<path d="${d}" style="${s}"/>`;
const label = (x, y, s, { size = 17, weight, anchor, style = C.muted } = {}) =>
  `<text x="${x}" y="${y}" font-size="${size}"${weight ? ` font-weight="${weight}"` : ''}${anchor ? ` text-anchor="${anchor}"` : ''} style="${style}">${s}</text>`;
// 估字寬（排標籤、膠囊用）：中日文一個字一個字高，英文約 0.56 個字高
const textWidth = (s, size) => [...s].reduce((w, ch) => w + (ch.codePointAt(0) > 0x2e7f ? size : size * 0.56), 0);

const svg = (alt, escape, body) =>
  `<svg class="art" viewBox="0 0 560 400" role="img" aria-label="${escape(alt)}">${rect(0, 0, 560, 400, 24, C.bg)}${body}</svg>`;

// 打勾的小圓
const check = (cx, cy, r = 9, on = false) =>
  circle(cx, cy, r, on ? C.accent : C.tint) + path(`M${cx - r * 0.42} ${cy}l${r * 0.3} ${r * 0.32} ${r * 0.56}-${r * 0.62}`, on ? C.strokeOn : C.stroke);
// 小鎖頭
const lock = (x, y) => rect(x, y + 6, 13, 10, 2.5, C.accent) + path(`M${x + 3} ${y + 6}v-2.5a3.5 3.5 0 0 1 7 0v2.5`, C.stroke);
// 筆電：螢幕、底座
const laptop = (x, y, w, content) => {
  const h = Math.round(w * 0.62);
  return rect(x, y, w, h, 8, C.card) + content + rect(x - 10, y + h, w + 20, 9, 4.5, C.line);
};
// 螢幕裡的幾行字
const screenLines = (x, y, w) =>
  rect(x, y, Math.round(w * 0.45), 8, 4, C.accent) + rect(x, y + 18, w, 6, 3, C.line) + rect(x, y + 31, Math.round(w * 0.8), 6, 3, C.line) + rect(x, y + 44, Math.round(w * 0.6), 6, 3, C.line);
// 箭頭（往右、往下）
const arrowRight = (x1, x2, y) => path(`M${x1} ${y}H${x2}M${x2 - 7} ${y - 7}l7 7-7 7`, C.stroke);
const arrowHeadDown = (x, y) => path(`M${x - 7} ${y - 7}l7 7 7-7`, C.stroke);

const ART = {
  // 首屏：虛線框起來的「公司」，裡面的 Mac、Windows 連到拾音伺服器
  hero(a, escape, alt) {
    const tag = escape(a.company);
    const tagWidth = Math.round(textWidth(a.company, 16) + 50);
    const server = [128, 182, 236].map((y) =>
      rect(340, y, 150, 44, 10, C.card) + circle(360, y + 22, 5, C.accent) + circle(377, y + 22, 5, C.line) + rect(396, y + 18, 76, 8, 4, C.line)).join('');
    return svg(alt, escape,
      rect(24, 52, 512, 324, 20, C.dashed)
      + rect(44, 37, tagWidth, 30, 15, C.bg) + lock(56, 43) + label(78, 58, tag, { size: 16, weight: 700, style: C.accent })
      + laptop(70, 100, 130, screenLines(84, 114, 102)) + label(135, 218, 'Mac', { size: 16, anchor: 'middle' })
      + laptop(70, 245, 130, screenLines(84, 259, 102)) + label(135, 362, 'Windows', { size: 16, anchor: 'middle' })
      + path('M212 140C270 140 282 204 340 204', C.stroke) + path('M212 286C270 286 282 204 340 204', C.stroke)
      + circle(276, 172, 4.5, C.accent) + circle(276, 245, 4.5, C.accent)
      + server + label(415, 312, escape(a.server), { size: 17, weight: 700, anchor: 'middle', style: C.text }));
  },

  // 資料留在公司：錄音 → 公司的顯示卡 → 逐字稿，下面寫錄音轉完就刪
  data(a, escape, alt) {
    const wave = [18, 34, 52, 30, 64, 44, 24, 56, 36, 20, 12].map((h, i) => rect(53 + i * 11, 185 - h / 2, 6, h, 3, C.accent)).join('');
    const pins = [250, 270, 290, 310].map((x) => rect(x - 2, 122, 4, 13, 2, C.line) + rect(x - 2, 235, 4, 13, 2, C.line)).join('');
    const transcript = circle(396, 128, 7, C.accent) + rect(410, 123, 70, 9, 4.5, C.dim)
      + rect(389, 144, 116, 7, 3.5, C.line) + rect(389, 158, 92, 7, 3.5, C.line)
      + circle(396, 190, 7, C.muted) + rect(410, 185, 60, 9, 4.5, C.dim)
      + rect(389, 206, 116, 7, 3.5, C.line) + rect(389, 220, 104, 7, 3.5, C.line) + rect(389, 234, 72, 7, 3.5, C.line);
    const note = textWidth(a.deleted, 16) + 26;
    const nx = Math.round(280 - note / 2);
    return svg(alt, escape,
      rect(36, 100, 148, 170, 14, C.card) + wave + label(110, 302, escape(a.recording), { anchor: 'middle' })
      + arrowRight(194, 220, 185)
      + pins + rect(230, 135, 100, 100, 14, C.card) + rect(250, 155, 60, 60, 8, C.tint)
      + label(280, 191, 'GPU', { size: 18, weight: 700, anchor: 'middle', style: C.accent }) + label(280, 302, escape(a.gpu), { anchor: 'middle' })
      + arrowRight(340, 366, 185)
      + rect(376, 100, 148, 170, 14, C.card) + transcript + label(450, 302, escape(a.transcript), { anchor: 'middle' })
      + check(nx + 9, 346) + label(nx + 26, 352, escape(a.deleted), { size: 16 }));
  },

  // 分享：會議卡、同事的頭像、只有公司裡登入的人打得開的連結、30 天到期、存取紀錄
  share(a, escape, alt) {
    const avatars = circle(166, 168, 17, 'fill:var(--soft);stroke:var(--bg);stroke-width:3') + label(166, 174, 'C', { size: 15, weight: 700, anchor: 'middle', style: C.dim })
      + circle(134, 168, 17, 'fill:var(--line);stroke:var(--bg);stroke-width:3') + label(134, 174, 'B', { size: 15, weight: 700, anchor: 'middle', style: C.dim })
      + circle(102, 168, 17, 'fill:var(--accent);stroke:var(--bg);stroke-width:3') + label(102, 174, 'A', { size: 15, weight: 700, anchor: 'middle', style: C.onAccent });
    const pill = Math.round(textWidth(a.expiry, 15) + 46);
    const logX = 84 + pill + 22;
    return svg(alt, escape,
      rect(56, 48, 448, 304, 16, C.card)
      + label(84, 96, escape(a.meeting), { size: 20, weight: 700, style: C.text }) + rect(84, 110, 120, 7, 3.5, C.line)
      + rect(84, 134, 392, 1.5, 0, C.line)
      + avatars + label(198, 174, escape(a.people))
      + rect(84, 206, 392, 48, 12, C.bg) + lock(102, 221) + label(126, 236, escape(a.link), { size: 16, style: C.text })
      + rect(84, 280, pill, 34, 17, C.ring) + circle(105, 297, 7, C.ring) + path('M105 293v4l3 2', C.stroke)
      + label(120, 302, escape(a.expiry), { size: 15, weight: 700, style: C.accent })
      + path(`M${logX} 290h14M${logX} 297h14M${logX} 304h9`, C.strokeMuted) + label(logX + 22, 302, escape(a.log), { size: 15 }));
  },

  // 公司詞彙表：上面是後台的詞彙表，往下帶到兩台電腦
  glossary(a, escape, alt) {
    let x = 134, y = 92, chips = '';
    a.terms.forEach((term, i) => {
      const w = Math.round(textWidth(term, 15) + 26);
      if (x + w > 426) { x = 134; y += 40; }
      chips += rect(x, y, w, 30, 15, i === 0 ? C.tint : 'fill:var(--soft);stroke:var(--line);stroke-width:1')
        + label(x + w / 2, y + 20, escape(term), { size: 15, anchor: 'middle', style: i === 0 ? C.accent : C.dim });
      x += w + 10;
    });
    const mini = (sx, sy) => rect(sx, sy, 34, 12, 6, C.tint) + rect(sx + 40, sy, 28, 12, 6, C.tint) + rect(sx + 74, sy, 22, 12, 6, C.tint)
      + rect(sx, sy + 24, 102, 6, 3, C.line) + rect(sx, sy + 37, 80, 6, 3, C.line) + rect(sx, sy + 50, 60, 6, 3, C.line);
    return svg(alt, escape,
      rect(110, 36, 340, 150, 16, C.card) + label(134, 74, escape(a.glossary), { size: 18, weight: 700, style: C.text }) + chips
      + path('M280 186V214M280 214H170V242M280 214H390V242', C.stroke) + arrowHeadDown(170, 244) + arrowHeadDown(390, 244)
      + laptop(105, 252, 130, mini(119, 266)) + label(170, 372, 'Mac', { size: 16, anchor: 'middle' })
      + laptop(325, 252, 130, mini(339, 266)) + label(390, 372, 'Windows', { size: 16, anchor: 'middle' }));
  },

  // 登入：公司帳號的登入卡，Google Workspace、帳號密碼兩個按鈕，下面是允許的網域
  signin(a, escape, alt) {
    const domain = '@company.com';
    const dx = Math.round(280 - (textWidth(domain, 15) + 26) / 2);
    return svg(alt, escape,
      rect(150, 40, 260, 320, 18, C.card)
      + circle(280, 104, 30, C.tint) + circle(280, 96, 9, C.accent) + path('M263 121c2-9 9-13 17-13s15 4 17 13z', C.accent)
      + label(280, 168, escape(a.signin), { size: 17, weight: 700, anchor: 'middle', style: C.text })
      + rect(176, 192, 208, 42, 10, C.accent) + label(280, 218, 'Google Workspace', { size: 15, weight: 700, anchor: 'middle', style: C.onAccent })
      + rect(176, 246, 208, 42, 10, C.card) + label(280, 272, escape(a.password), { size: 15, anchor: 'middle', style: C.text })
      + check(dx + 9, 322) + label(dx + 26, 327, domain, { size: 15 }));
  },

  // 管理後台：側欄的五類（用量選著）、三個數字方塊、用量的長條圖、兩行列表
  admin(a, escape, alt) {
    const nav = a.nav.map((name, i) => {
      const y = 110 + i * 38;
      return (i === 2 ? rect(38, y - 21, 106, 31, 8, C.tint) : '')
        + label(52, y, escape(name), { size: 15, weight: i === 2 ? 700 : undefined, style: i === 2 ? C.accent : C.muted });
    }).join('');
    const tiles = [176, 296, 416].map((x, i) =>
      rect(x, 96, 100, 64, 10, C.bg) + rect(x + 14, 112, 44, 7, 3.5, C.line) + rect(x + 14, 130, 58, 14, 4, i === 0 ? C.accent : C.dim)).join('');
    const bars = [30, 42, 38, 55, 48, 62, 58, 70, 52, 66, 80, 74, 88, 84].map((h, i) =>
      rect(178 + i * 24, 274 - h, 16, h, 3, i === 13 ? C.accent : C.half)).join('');
    const rows = [302, 336].map((y) => circle(188, y, 9, C.line) + rect(206, y - 4, 110, 8, 4, C.line) + rect(440, y - 4, 76, 8, 4, C.line)).join('');
    return svg(alt, escape,
      rect(24, 36, 512, 328, 14, C.card)
      + circle(46, 56, 5, C.line) + circle(62, 56, 5, C.line) + circle(78, 56, 5, C.line) + rect(25, 74, 510, 1.5, 0, C.line)
      + path('M25.75 75.5H154V363.25H38.75A13 13 0 0 1 25.75 350.25Z', C.bg) + nav
      + tiles + bars + rect(176, 274, 340, 1.5, 0, C.line)
      + rows + rect(176, 318, 340, 1, 0, C.line));
  },

  // 公司的規定：左邊一張卡三條規定都打勾，右邊一份匯出的文件、頁尾是浮水印
  policy(a, escape, alt) {
    const rows = a.policy.map((text, i) => {
      const y = 166 + i * 54;
      return check(76, y - 6, 11, true) + label(100, y, escape(text), { size: 16, style: C.dim });
    }).join('');
    const lines = [112, 130, 148, 178, 196, 214, 232, 262].map((y, i) => rect(372, y, [112, 126, 96, 126, 118, 126, 80, 104][i], 6, 3, C.line)).join('');
    return svg(alt, escape,
      rect(36, 76, 286, 250, 16, C.card) + label(62, 118, escape(a.rules), { size: 18, weight: 700, style: C.text }) + rows
      + arrowRight(330, 346, 200)
      + rect(354, 50, 162, 300, 10, C.card) + rect(372, 80, 76, 10, 5, C.dim) + lines
      + rect(366, 306, 138, 28, 7, C.tint) + label(435, 325, escape(a.watermark), { size: 12, weight: 700, anchor: 'middle', style: C.accent }));
  },

  // 雲端紀錄：上面是公司的伺服器（鎖頭、加密存放），往下分到 Mac、手機的網頁版、Windows
  records(a, escape, alt) {
    const phone = rect(256, 216, 48, 84, 9, C.card) + rect(266, 232, 20, 6, 3, C.accent) + rect(266, 246, 28, 5, 2.5, C.line) + rect(266, 257, 24, 5, 2.5, C.line) + rect(266, 268, 28, 5, 2.5, C.line);
    return svg(alt, escape,
      rect(180, 40, 200, 70, 12, C.card) + lock(200, 62) + label(224, 81, escape(a.server), { size: 16, weight: 700, style: C.text })
      + label(280, 134, escape(a.encrypted), { size: 14, anchor: 'middle' })
      + path('M280 148V176M280 176H130V204M280 176H430V204M280 176V204', C.stroke) + arrowHeadDown(130, 206) + arrowHeadDown(280, 206) + arrowHeadDown(430, 206)
      + laptop(75, 216, 110, screenLines(89, 230, 82)) + label(130, 318, 'Mac', { size: 16, anchor: 'middle' })
      + phone + label(280, 324, escape(a.web), { size: 16, anchor: 'middle' })
      + laptop(375, 216, 110, screenLines(389, 230, 82)) + label(430, 318, 'Windows', { size: 16, anchor: 'middle' }));
  },

  // Mac、Windows：筆電和桌機的螢幕上是同一個拾音，角落打勾，下面寫已登入公司的伺服器
  // 敏感資訊遮蔽、資料庫加密：左邊原文、右邊送去整理的（代號），下面一顆鎖
  security(a, escape, alt) {
    const rows = (x, list, style) => list.map((r, i) => label(x + 20, 150 + i * 44, escape(r), { size: 16, style })).join('');
    const pill = Math.round(textWidth(a.dbEncrypted, 15) + 58);
    const px = Math.round(280 - pill / 2);
    return svg(alt, escape,
      rect(28, 70, 230, 200, 16, C.card) + label(48, 108, escape(a.secOriginal), { size: 15, weight: 700 })
      + rows(28, a.secRows, C.dim)
      + arrowRight(266, 296, 170)
      + rect(302, 70, 230, 200, 16, C.card) + label(322, 108, escape(a.secSent), { size: 15, weight: 700, style: C.accent })
      + rows(302, a.secTokens, C.accent)
      + rect(px, 306, pill, 40, 20, C.tint) + lock(px + 20, 314) + label(px + 44, 331, escape(a.dbEncrypted), { size: 15, weight: 700, style: C.accent }));
  },
  apps(a, escape, alt) {
    const screen = (x, y, w, h) =>
      rect(x + 10, y + 12, 50, h - 24, 6, C.bg) + rect(x + 18, y + 26, 30, 6, 3, C.half) + rect(x + 18, y + 40, 26, 6, 3, C.line) + rect(x + 18, y + 54, 32, 6, 3, C.line)
      + rect(x + 72, y + 20, 80, 9, 4.5, C.dim)
      + rect(x + 72, y + 42, w - 90, 6, 3, C.line) + rect(x + 72, y + 56, w - 108, 6, 3, C.line) + rect(x + 72, y + 70, w - 98, 6, 3, C.line)
      + rect(x + 72, y + 92, 50, 6, 3, C.accent) + rect(x + 72, y + 106, w - 116, 6, 3, C.line)
      + check(x + w - 20, y + 20, 8, true);
    const pill = Math.round(textWidth(a.signedIn, 15) + 56);
    const px = Math.round(280 - pill / 2);
    return svg(alt, escape,
      rect(44, 86, 224, 144, 12, C.card) + circle(156, 93, 2.5, C.line) + screen(44, 86, 224, 144)
      + rect(28, 230, 256, 12, 6, C.line) + rect(136, 230, 40, 5, 2.5, 'fill:var(--muted);fill-opacity:.4')
      + label(156, 282, 'Mac', { size: 16, anchor: 'middle' })
      + rect(300, 78, 224, 144, 8, C.card) + screen(300, 78, 224, 144)
      + rect(400, 222, 24, 26, 0, C.line) + rect(372, 246, 80, 9, 4.5, C.line)
      + label(396, 282, 'Windows', { size: 16, anchor: 'middle' })
      // iPhone：疊在 Windows 螢幕的右下角
      + rect(470, 150, 58, 112, 12, C.card) + rect(487, 157, 24, 6, 3, C.line)
      + rect(478, 174, 30, 6, 3, C.half) + rect(478, 188, 42, 5, 2.5, C.line) + rect(478, 200, 36, 5, 2.5, C.line) + rect(478, 212, 40, 5, 2.5, C.line)
      + check(499, 240, 7, true)
      + label(499, 282, 'iPhone', { size: 16, anchor: 'middle' })
      + rect(px, 312, pill, 38, 19, C.tint) + check(px + 26, 331, 9, true)
      + label(px + 42, 336, escape(a.signedIn), { size: 15, weight: 700, style: C.accent }));
  },
};
