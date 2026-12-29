// 首頁的文字（docs/website.md §29）：中文、英文、日文。「|」是可以換行的位置（look.mjs 的 ph）。
// 示範會議是官網截圖的那一場（scripts/dev/site-shots/）：真的時間、真的原話

// [開始, 幾秒, 第幾個人]
const SEG_ZH = [[3, 15.6, 0], [20.6, 17.4, 0], [39.6, 17.7, 1], [59.9, 15.6, 2], [79.5, 11.5, 0], [92.2, 16.7, 2], [110.1, 8.4, 0], [121.7, 17, 3], [139.9, 21.5, 1], [163.4, 2.9, 0], [169.5, 12.5, 3], [183.2, 14.6, 0], [201, 16.7, 2], [219.3, 4.9, 0], [225.4, 11.5, 2], [238.1, 11.8, 1], [252.5, 13.9, 0], [269, 12.5, 0], [282.7, 19.1, 1], [303.4, 14.9, 1], [319.5, 3.6, 0], [326.3, 12.9, 1], [341.8, 11.8, 0], [354.8, 11.5, 1], [369.5, 18.7, 3], [389.4, 13.9, 1], [404.9, 22.5, 0], [431.4, 10.5, 1], [445.9, 18.4, 2], [467.5, 10.5, 1], [479.2, 8.4, 0], [490.8, 19.8, 1], [513.8, 9.8, 0], [526.2, 6.3, 0], [533.7, 17.7, 3], [553, 3.6, 0], [557.8, 19.4, 3], [580.4, 12.2, 2], [594.2, 16, 3], [612.2, 12.9, 0], [627.7, 16, 3], [645.3, 14.2, 1], [662.7, 14.9, 0], [678.8, 14.9, 3], [696.9, 11.5, 0], [710.4, 16, 2], [729.6, 13.6, 2], [747.2, 3.9, 0], [752.7, 21.8, 2], [775.7, 13.2, 3], [792.1, 12.9, 0], [808.2, 19.8, 2], [832, 13.2, 0], [846.8, 14.6, 2], [863.4, 13.6, 0], [878.2, 15.3, 2], [896.7, 11.8, 1], [912.5, 12.2, 0], [925.9, 12.2, 2], [941.3, 16.3, 3], [958.8, 15.3, 1], [977.3, 13.6, 0], [992.5, 12.5, 2], [1007.6, 7.4, 0], [1019, 37, 0]];

export const H = {
  zh: {
    download: '免費下載 Mac 版',
    downloadWindows: '免費下載 Windows 版',
    keep: '錄音留在你的電腦，不上傳。',
    // 筆電的選單列：示範那一場是 10/19 下午兩點開的
    mac: { menu: ['拾音', '檔案', '編輯', '顯示方式', '視窗', '輔助說明'], clock: '10月19日 週一 下午2:01' },

    // 一條聲音：scripts/dev/site-shots/make-demo-zh.py 那一場
    sound: {
      length: 1063,
      // [開始, 幾秒, 第幾個人]
      seg: SEG_ZH,
      people: ['林佳怡', '陳志明', '王建宏', '張雅婷'],
      pause: '暫停', play: '播放',
      find: {
        h2: '講過的話，找得回來。', p: '每一行紀錄，都對得到當時那一句。', head: '決議',
        // [紀錄的那一行, 開始, 誰, 當時那一句]
        rows: [
          ['桂花拿鐵配方定案，|糖漿改為前一天預調。', 110.1, 0, '好，那桂花拿鐵的配方就這樣定案。'],
          ['栗子燕麥拿鐵改用 Oatly 燕麥奶。', 183.2, 0, '好，那就改用 Oatly。'],
          ['上市日期從 10 月 1 日|延到 10 月 15 日。', 252.5, 0, '好，那上市日期就從十月一號|延到十月十五號。'],
          ['Instagram 宣傳預算先抓 5 萬元，|KOL 以中小型帳號為主。', 404.9, 0, '好，那 Instagram 宣傳預算先抓五萬。'],
        ],
      },
      who: {
        h2: '誰說的，分得出來。', p: '記住聲音，下次開會自動帶名字。', head: '逐字稿',
        rows: [
          ['很多人說，聞起來很像小時候的桂花糕。', 39.6, 1],
          ['不過桂花糖漿|一杯要多壓兩下，|尖峰時段會拖慢出杯。', 59.9, 2],
          ['那糖漿可以先預調嗎？|前一天晚上先調好一桶。', 79.5, 0],
          ['栗子燕麥拿鐵的燕麥奶|十月會缺貨，建議改用 Oatly。', 121.7, 3],
        ],
      },
      topics: {
        h2: '十八分鐘，整理成五件事。', p: '照議題分段，要聽哪一段就按哪一段。',
        // [議題, 開始, 重點, 窄的畫面上的短名字]
        items: [
          ['秋季新品配方與上市日期', 3, [['桂花糖漿前一天預調、冷藏可放三天', 92.2], ['栗子拿鐵改用 Oatly，一杯多約 3 元', 169.5], ['員工訓練分兩梯，上市延到 10/15', 225.4]], '配方與上市'],
          ['Instagram 與 KOL 宣傳預算', 269, [['預告期用 Reels 拍桂花糖漿的製作過程', 282.7], ['預算從 8 萬降到 5 萬，KOL 找中小型帳號', 341.8], ['KOL 到門市拍攝|要先通知店長排人力', 445.9]], '宣傳預算'],
          ['PayLink 會員點數活動', 526.2, [['上市第一週點數加倍，|拉回三個月沒消費的會員', 533.7], ['POS 要新增商品分類規則，|10/10 前上線測試', 594.2], ['備案：買新品送第二杯半價券', 627.7]], '會員點數'],
          ['門市 POS 點餐系統當機', 696.9, [['信義店上週五中午當機兩次，|有客人直接離開', 729.6], ['懷疑 Uber Eats、foodpanda 訂單|同時進來時卡住', 752.7], ['找不到原因就先準備備用 iPad', 808.2]], 'POS 當機'],
          ['試吃活動與門市人力', 863.4, [['先在信義、中山兩間人流多的門市試辦', 896.7], ['試吃時發小卡，|請客人掃 QR code 加入 PayLink', 958.8], ['商場場地費下次會議決定', 1007.6]], '試吃活動'],
        ],
      },
    },

    gallery: {
      h2: '開會的時候，你只要開會。', lead: '錄音、翻譯、確認、找答案，拾音在旁邊做。',
      prev: '上一張', next: '下一張', label: '開會時的拾音', more: '了解更多',
      tiles: [
        { art: 'island', wide: true, wall: 'gold-2', b: '抬頭就知道錄了多久。', p: '滑到螢幕上方，暫停、標記重點都在那裡，不用切回拾音。', slug: 'recording/island' },
        { art: 'people', b: '會議裡不會多一個機器人。', p: '直接錄電腦的聲音，Zoom、Meet、Teams 對方講的也錄得到。', slug: 'recording/sources' },
        { art: 'subtitle', wide: true, wall: 'gold-3', b: '英文會議，看中文字幕。', p: '英文、日文、韓文邊講邊翻，字幕浮在會議視窗上面。', slug: 'recording/translation' },
        { art: 'confirm', b: '沒把握的，先問你。', p: '聽不準的人名、日期會列出來。你選了，紀錄就跟著改。', slug: 'notes/to-confirm' },
        { art: 'mindmap', wide: true, wall: 'pearl', b: '一張圖看完整場會議。', p: '議題、決議和待辦攤開來，點一下就聽到那一段。', slug: 'notes/mindmap' },
        { art: 'ask', b: '問一句，就找到。', p: '問這一場，或一次問所有會議，答案都附上出處。', slug: 'notes/ask' },
      ],
    },
    art: {
      island: {
        time: '12:47', mic: '麥克風', computer: '電腦聲音', line: '那上市日期就從十月一號|延到十月十五號，讓門市有時間做訓練。', buttons: ['暫停', '標記重點', '停止並轉錄'],
        slide: ['Fall launch plan', 'Recipe: final', 'Store training: two rounds', 'Launch: October 15'], people: ['陳志明', '王建宏', '張雅婷'],
      },
      people: { head: '參與者', rows: ['林佳怡（你）', '陳志明', '王建宏', '張雅婷'] },
      subtitle: { people: ['Emma Lin', 'Kevin Wang', 'Grace Chang', '你'], fromLang: 'en', toLang: 'zh-Hant', from: 'Let’s move the launch to October 15.', to: '我們把上市日期改到 10 月 15 日。' },
      confirm: { label: '待確認', q: '「包裝設計下週三前給」，|是哪一天？', a: ['10 月 21 日', '10 月 28 日'], task: '完成桂花拿鐵的包裝設計', who: '陳志明' },
      ask: { q: '上市日期為什麼延後？', a: '主要是門市訓練來不及。|28\u00A0間門市要分兩梯，|至少要兩個禮拜。', from: '來源', cites: [['03:21', '二十八間門市排下來|至少要兩個禮拜'], ['03:45', '訓練可以分兩梯，|一梯先做北區']] },
      mindmap: { src: '/images/mindmap.avif', png: '/images/mindmap.png', alt: '心智圖：會議標題在中間，議題、決議、待辦和未決問題往兩邊展開' },
    },

    mixed: {
      h2: '中英夾雜|也轉得準。', p: ['用的是為台灣華語訓練的模型，在你的電腦上跑。', '產品名、人名加進詞彙表，轉得更準。'], more: '轉錄怎麼做的',
      rows: [
        ['02:19', 1, '[Oatly] 其實不錯，我們在 [Instagram] 上可以標注他們。'],
        ['06:09', 3, '粉絲兩萬左右的帳號|互動率反而最高，[CPM] 也比較便宜。'],
        ['12:32', 2, '[IT] 懷疑是 [Uber Eats] 跟 [foodpanda] 的訂單同時進來。'],
      ],
      glossary: ['詞彙', ['Lumio', 'Oatly', 'PayLink', 'KOL', 'foodpanda', '桂花拿鐵']],
    },

    tools: {
      h2: '用你自己的 |ChatGPT\u00A0或\u00A0Claude。', p: ['已經在付的訂閱就能拿來整理，不用再多付一份。', '沒有訂閱，也能用 API key，或讓自己的電腦來跑。'], more: '怎麼選整理工具',
      head: '用什麼整理會議紀錄',
      items: [['ChatGPT', '用你的訂閱，不另外收費'], ['Claude', '用你的訂閱，不另外收費'], ['Gemini', '用你的 API key'], ['Ollama、LM Studio', '在自己的電腦上跑'], ['不整理', '只要逐字稿']],
    },

    privacy: {
      h2: '錄音不會|離開你的電腦。', lead: '轉錄、分辨誰在說話都在本機做，拔掉網路也能跑。',
      art: { wifi: 'Wi‑Fi', clock: '下午2:21', title: 'Lumio 秋季新品上市規劃會議', status: '轉錄中 64%', here: '在這台 Mac 上轉錄',
        // 轉錄時畫面上先放錄音中的即時逐字稿
        lines: [['00:03', '今天主要是確認|秋季新品的上市時程，順便看一下行銷預算|跟門市的準備狀況。'], ['00:20', '桂花拿鐵上週試喝的回饋|大家應該都看過了，整體分數是四點三分。'], ['00:39', '問卷裡面最多人提到的是香氣，很多人說|聞起來很像小時候的桂花糕。']] },
      local: ['留在你的電腦', '錄音檔、轉錄、記住的說話者聲音，還有所有的會議和紀錄。'],
      sent: ['整理、提問的時候才送出去', '逐字稿的文字、你的筆記和詞彙表、會議標題和日期、你截的圖，只送到你選的整理工具。'],
      // 例外要講清楚：登入公司的伺服器後預設用公司的轉錄；拾音雲端、把會議存到雲端（帳號裡的開關）、iCloud、分享都要自己選
      chosen: { mac: '錄音只有在你登入公司的伺服器、選用拾音雲端轉錄、把會議存到雲端或 iCloud，或分享會議時，才會送出去。', windows: '錄音只有在你登入公司的伺服器、選用拾音雲端轉錄、把會議存到雲端，或分享會議時，才會送出去。' },
    },

    film: { say: '開完會，還要寫半小時|會議紀錄？', play: (s) => `播放 ${s} 秒的介紹影片` },

    more: {
      h2: '還有這些',
      items: [
        ['資料夾', '拖進去，或設條件|讓新會議自動放好。', 'organize'],
        ['範本', '一對一、訪談、課堂，|照場合換整理的方式。', 'notes/templates'],
        ['記住說話者', '同一個人下次開會，|名字自動帶進來。', 'transcription/speakers'],
        ['匯出', '存成 Word、PDF、Markdown，|逐字稿也有字幕檔。', 'organize/export'],
        ['分享', '透過公司的伺服器傳給同事，|或用 email 寄出。', 'organize/share'],
        ['舊的錄音檔', '把錄音或影片拖進視窗，|一樣轉錄、整理。', 'transcription/import'],
        ['讓 AI 工具讀會議', '在 Claude Code、Codex 裡|直接問你的會議。', 'organize/mcp'],
        ['會議紀錄怎麼改', '每一行都能直接改，|改錯了可以回到上一版。', 'notes'],
        ['公司自己架', '資料留在公司的伺服器，|同事登入就能用。', '/enterprise/'],
      ],
    },

    get: {
      h2: '免費下載',
      lead: (n, github) => `Mac 和 Windows 版在 ${github} 開源，|不用註冊，也沒有試用期。${n ? `已經下載 ${n} 次。` : ''}`,
      star: ['拾音是個人的開源專案。|覺得好用的話，到 GitHub 點一顆星，|能讓更多人看到它。', '在 GitHub 點星'],
      whatsNew: (v) => `${v} 改了什麼`,
    },
    faq: '常見問題',
    guides: '更多說明',
  },

  en: {
    download: 'Download for Mac',
    downloadWindows: 'Download for Windows',
    keep: 'Recordings stay on your computer.',
    mac: { menu: ['Shiyin', 'File', 'Edit', 'View', 'Window', 'Help'], clock: 'Mon Oct 19  2:01 PM' },

    // 示範會議的英文版（scripts/dev/site-shots/make-demo-en.py）真的時間、真的原話
    sound: {
      length: 833,
      seg: [[3, 12.8, 0], [17.8, 12.8, 0], [32.2, 16.3, 1], [51.1, 14.3, 2], [69.4, 8.8, 0], [79.4, 13.3, 2], [93.9, 7.3, 0], [104.4, 14.3, 3], [119.9, 13.3, 1], [135.2, 3.8, 0], [142.2, 11.8, 3], [155.2, 10.3, 0], [168.7, 12.8, 2], [183.1, 4.8, 0], [189.1, 8.3, 2], [198.6, 9.3, 1], [210.5, 10.8, 0], [223.9, 4.8, 0], [229.9, 14.8, 1], [246.3, 12.8, 1], [260.3, 2.3, 0], [265.8, 7.3, 1], [275.7, 11.8, 0], [288.7, 9.3, 1], [301.2, 13.3, 3], [315.7, 9.8, 1], [327.1, 12.8, 0], [343.9, 7.8, 1], [355.7, 15.8, 2], [374.7, 9.3, 1], [385.2, 6.3, 0], [394.7, 11.8, 1], [409.7, 5.3, 0], [417.6, 2.8, 0], [421.6, 14.8, 3], [438, 3.3, 0], [442.5, 15.3, 3], [461, 10.3, 2], [472.9, 11.8, 3], [486.7, 9.3, 0], [498.6, 10.8, 3], [511, 9.3, 1], [523.5, 8.3, 0], [533, 8.3, 3], [544.5, 7.8, 0], [554.3, 13.3, 2], [570.8, 11.3, 2], [586.1, 2.8, 0], [590.5, 12.8, 2], [604.5, 9.3, 3], [617, 10.3, 0], [630.5, 16.3, 2], [650.8, 9.8, 0], [662.2, 11.8, 2], [676, 8.8, 0], [686, 10.3, 2], [699.5, 9.8, 1], [713.3, 7.3, 0], [721.8, 10.3, 2], [735.3, 10.8, 3], [747.3, 10.3, 1], [760.8, 12.3, 0], [774.7, 13.8, 2], [791.1, 6.3, 0], [801.4, 25.3, 0]],
      people: ['Emma Lin', 'Daniel Chen', 'Kevin Wang', 'Grace Chang'],
      pause: 'Pause', play: 'Play',
      find: {
        h2: 'Go back to the exact words.', p: 'Every line in your notes links to the moment it was said.', head: 'Decisions',
        rows: [
          ['Osmanthus Latte recipe is final; syrup is pre-mixed the night before.', 93.9, 0, 'Great, then the Osmanthus Latte recipe is final.'],
          ['Chestnut Oat Latte switches to Oatly.', 155.2, 0, 'Okay, let’s switch to Oatly.'],
          ['Launch moves from October 1 to October 15.', 210.5, 0, 'Okay, the launch moves from October 1st to October 15th.'],
          ['Instagram budget is $50,000, mostly mid-size influencers.', 327.1, 0, 'Okay, the Instagram budget is fifty thousand, mostly mid-size influencers.'],
        ],
      },
      who: {
        h2: 'See who said what.', p: 'Shiyin remembers voices and fills in the names next time.', head: 'Transcript',
        rows: [
          ['A lot of them said it smells like the osmanthus cakes they had as kids.', 32.2, 1],
          ['Each cup needs two extra pumps of osmanthus syrup, and that slows us down at peak hours.', 51.1, 2],
          ['Can we pre-mix the syrup? Like we do with caramel, make a batch the night before.', 69.4, 0],
          ['The oat milk we use will be out of stock in October. They suggest switching to Oatly.', 104.4, 3],
        ],
      },
      topics: {
        h2: 'Fourteen minutes, five topics.', p: 'Notes follow the agenda. Press a topic to hear that part.',
        // 第五個是色帶上的字（放得下時）；沒有就是議題的名稱
        items: [
          ['Fall drinks and launch date', 3, [['Pre-mix osmanthus syrup; keeps three days refrigerated', 79.4], ['Chestnut latte switches to Oatly, about $3 more per cup', 142.2], ['Training in two rounds; launch moves to 10/15', 189.1]], 'Drinks and date'],
          ['Instagram and influencer budget', 223.9, [['Teaser Reels show how the syrup is made', 229.9], ['Budget cut from 80K to 50K; mid-size influencers', 275.7], ['Tell store managers before influencers film', 355.7]], 'Ad budget', 'Instagram and influencers'],
          ['PayLink points promotion', 417.6, [['Double points in launch week to win back lapsed members', 421.6], ['New POS category rule, testing before 10/10', 472.9], ['Backup: second drink half price', 498.6]], 'Points', 'PayLink points'],
          ['Store POS freezes', 544.5, [['Xinyi froze twice last Friday; customers left', 570.8], ['Suspected sync issue with Uber Eats and foodpanda orders', 590.5], ['Backup iPads if the cause isn’t found', 630.5]], 'POS freezes'],
          ['Tasting event and staffing', 676, [['Start at the two busiest stores, Xinyi and Zhongshan', 699.5], ['Hand out cards with a PayLink QR code', 747.3], ['Venue fee decided at the next meeting', 791.1]], 'Tasting', 'Tasting and staffing'],
        ],
      },
    },

    gallery: {
      h2: 'All you do is have the meeting.', lead: 'Recording, translating, checking, finding answers: Shiyin does it alongside.',
      prev: 'Previous', next: 'Next', label: 'Shiyin during a meeting', more: 'Learn more',
      tiles: [
        { art: 'island', wide: true, wall: 'gold-2', b: 'Glance up to see it’s recording.', p: ' Move the pointer to the top of the screen to pause or bookmark, without switching back to Shiyin.', slug: 'recording/island' },
        { art: 'people', b: 'No bot joins the call.', p: ' Shiyin records your computer’s audio, so you get both sides of Zoom, Meet and Teams.', slug: 'recording/sources' },
        { art: 'subtitle', wide: true, wall: 'gold-3', b: 'They speak Chinese, you read English.', p: ' Chinese, Japanese and Korean are translated as people talk, in captions that float over the call.', slug: 'recording/translation' },
        { art: 'confirm', b: 'It asks when it isn’t sure.', p: ' Names and dates it didn’t catch are listed. Pick an answer and the notes change to match.', slug: 'notes/to-confirm' },
        { art: 'mindmap', wide: true, wall: 'pearl', b: 'The whole meeting in one picture.', p: ' Topics, decisions and action items spread out. Click one to hear that part.', slug: 'notes/mindmap' },
        { art: 'ask', b: 'Ask, and there it is.', p: ' Ask one meeting or all of them. Every answer cites where it was said.', slug: 'notes/ask' },
      ],
    },
    art: {
      island: {
        time: '12:47', mic: 'Microphone', computer: 'Computer audio', line: 'The launch moves from October 1st to October 15th. I’ll update the timeline and let the store managers know.', buttons: ['Pause', 'Bookmark', 'Stop & Transcribe'],
        slide: ['Fall launch plan', 'Recipe: final', 'Store training: two rounds', 'Launch: October 15'], people: ['Daniel Chen', 'Kevin Wang', 'Grace Chang'],
      },
      people: { head: 'Participants', rows: ['Emma Lin (you)', 'Daniel Chen', 'Kevin Wang', 'Grace Chang'] },
      subtitle: { people: ['陳志明', '王建宏', '張雅婷', 'You'], fromLang: 'zh-Hant', toLang: 'en', from: '我們把上市日期改到 10 月 15 日。', to: 'Let’s move the launch to October 15.' },
      confirm: { label: 'To confirm', q: '“Packaging by next Wednesday.” Which date is that?', a: ['October 21', 'October 28'], task: 'Finish the Osmanthus Latte packaging', who: 'Daniel Chen' },
      ask: { q: 'Why did the launch move?', a: 'Store training couldn’t be done in time. Scheduling 28 stores takes at least two weeks.', from: 'Sources', cites: [['02:48', 'scheduling 28 stores takes at least two weeks'], ['03:09', 'We can train in two rounds, north first']] },
      mindmap: { src: '/images/en/mindmap.avif', png: '/images/en/mindmap.png', alt: 'The mind map: the meeting title in the middle, with topics, decisions, action items and open questions on either side' },
    },

    mixed: {
      h2: 'Names and jargon, |spelled right.', p: ['Add product and people names to the glossary, and the transcript gets them right.', 'Meetings that switch between Chinese and English work too, all on your own computer.'], more: 'How transcription works',
      rows: [
        ['01:59', 1, '[Oatly] is a good fit. The brand has a loyal following, so we can tag them on [Instagram].'],
        ['05:01', 3, 'Accounts with around twenty thousand followers had the best engagement, and the [CPM] was lower too.'],
        ['09:50', 2, 'IT suspects it’s [Uber Eats] and [foodpanda] orders arriving at the same time.'],
      ],
      glossary: ['Glossary', ['Lumio', 'Oatly', 'PayLink', 'Reels', 'foodpanda', 'Osmanthus Latte']],
    },

    tools: {
      h2: 'Use the ChatGPT or Claude |you already have.', p: ['The subscription you already pay for writes the notes. There’s nothing more to buy.', 'No subscription? Use an API key, or a model running on your own computer.'], more: 'Choosing a summarizer',
      head: 'Summarize meetings with',
      items: [['ChatGPT', 'Your subscription'], ['Claude', 'Your subscription'], ['Gemini', 'Your API key'], ['Ollama, LM Studio', 'On your own computer'], ['None', 'Just the transcript']],
    },

    privacy: {
      h2: 'Your recordings |never leave your computer.', lead: 'Transcription and speaker identification run on your computer, even with the internet off.',
      art: { wifi: 'Wi‑Fi', clock: '2:21 PM', title: 'Lumio Fall Launch Planning', status: 'Transcribing 64%', here: 'Transcribing on this Mac',
        lines: [['00:03', 'Today we need to lock the launch schedule for the fall drinks, and check the marketing budget and store readiness.'], ['00:17', 'You’ve all seen last week’s tasting feedback for the Osmanthus Latte. It scored 4.3 overall.'], ['00:32', 'A lot of them said it smells like the osmanthus cakes they had as kids.']] },
      local: ['Stays on your computer', 'Recordings, transcription, the voices Shiyin remembers, and all of your meetings and notes.'],
      sent: ['Sent only for notes and questions', 'The transcript text, your notes and glossary, the meeting title and date, and any screenshots you took. Only the summarizer you choose gets them.'],
      chosen: { mac: 'A recording is sent only if you sign in to your company’s server, choose to transcribe with Shiyin Cloud, store your meetings in the cloud or iCloud, or share the meeting.', windows: 'A recording is sent only if you sign in to your company’s server, choose to transcribe with Shiyin Cloud, store your meetings in the cloud, or share the meeting.' },
    },

    film: { say: 'Still writing notes |half an hour after the meeting?', play: (s) => `Watch the ${s}-second film` },

    more: {
      h2: 'And the rest',
      items: [
        ['Folders', 'Drag meetings in, or let rules file new ones for you.', 'organize'],
        ['Templates', 'One-on-ones, interviews and lectures each get their own kind of notes.', 'notes/templates'],
        ['Known voices', 'Name a speaker once, and they’re named in the next meeting.', 'transcription/speakers'],
        ['Export', 'Word, PDF and Markdown, plus caption files for transcripts.', 'organize/export'],
        ['Share', 'Send meetings to coworkers through your company’s server, or by email.', 'organize/share'],
        ['Old recordings', 'Drop in an audio or video file and it’s transcribed the same way.', 'transcription/import'],
        ['Your AI tools', 'Ask about your meetings right inside Claude Code or Codex.', 'organize/mcp'],
        ['Editing the notes', 'Change any line, and go back to an earlier version if you need to.', 'notes'],
        ['Your company’s server', 'Data stays on the company’s server. Coworkers just sign in.', '/enterprise/'],
      ],
    },

    get: {
      h2: 'Free to download',
      lead: (n, github) => `The Mac and Windows versions are open source on ${github}. No account, no trial period.${n ? ` Downloaded ${n} times so far.` : ''}`,
      star: ['Shiyin is a personal open-source project. If you find it useful, a star on GitHub helps more people find it.', 'Star on GitHub'],
      whatsNew: (v) => `What’s new in ${v}`,
    },
    faq: 'Questions',
    guides: 'More to read',
  },

  // 日文：app 的介面是英文，會議的內容是日文（design §18）。沒有自己的示範會議，時間用中文那一場的
  ja: {
    download: 'Mac 版をダウンロード',
    downloadWindows: 'Windows 版をダウンロード',
    keep: '録音はパソコンの外に出ません。',
    mac: { menu: ['Shiyin', 'File', 'Edit', 'View', 'Window', 'Help'], clock: '10月19日(月) 14:01' },

    sound: {
      length: 1063,
      seg: SEG_ZH,
      people: ['田中', '佐藤', '小川', '中村'],
      pause: '一時停止', play: '再生',
      find: {
        h2: '話した内容に、すぐ戻れる。', p: '議事録のどの行からも、その発言を聞き直せます。', head: '決定事項',
        rows: [
          ['金木犀ラテのレシピを確定。シロップは前日に仕込む。', 110.1, 0, 'では、金木犀ラテのレシピはこれで確定です。'],
          ['栗のオーツラテは Oatly に切り替える。', 183.2, 0, 'では、Oatly に切り替えましょう。'],
          ['発売日を10月1日から10月15日に延期。', 252.5, 0, 'では、発売日は10月1日から10月15日に延期します。'],
          ['Instagram の広告予算はひとまず50万円。', 404.9, 0, 'では、Instagram の予算はひとまず50万円で。'],
        ],
      },
      who: {
        h2: '誰の発言か、ひと目でわかる。', p: '声を覚えて、次の会議から名前が入ります。', head: '文字起こし',
        rows: [
          ['子どものころの金木犀のお菓子みたい、という声が多かったです。', 39.6, 1],
          ['ただ、シロップを1杯に2プッシュ多く使うので、ピーク時に提供が遅れます。', 59.9, 2],
          ['シロップを前の晩にまとめて仕込んでおくのはどうですか？', 79.5, 0],
          ['オーツミルクが10月に欠品するので、Oatly への切り替えを勧められています。', 121.7, 3],
        ],
      },
      topics: {
        h2: '18分の会議が、5つの議題に。', p: '議題ごとに整理。聞きたいところを押すだけです。',
        items: [
          ['秋の新商品と発売日', 3, [['シロップは前日に仕込み、冷蔵で3日もつ', 92.2], ['栗ラテは Oatly に、1杯あたり約15円増', 169.5], ['研修は2回に分け、発売は10月15日に', 225.4]], '新商品と発売日'],
          ['Instagram の宣伝予算', 269, [['予告期間はシロップ作りを Reels で見せる', 282.7], ['予算は80万円から50万円に、中小規模の投稿者へ', 341.8], ['店舗での撮影は先に店長へ連絡', 445.9]], '宣伝予算'],
          ['PayLink のポイント施策', 526.2, [['発売1週目はポイント2倍で会員を呼び戻す', 533.7], ['POS に商品分類を追加、10月10日までにテスト', 594.2], ['代案：2杯目半額クーポン', 627.7]], 'ポイント', 'ポイント施策'],
          ['店舗の POS 停止', 696.9, [['渋谷店で金曜の昼に2回停止、帰ったお客さまも', 729.6], ['デリバリーの注文が重なると止まる疑い', 752.7], ['原因がわからなければ予備の iPad を用意', 808.2]], 'POS 停止'],
          ['試飲イベントと人員', 863.4, [['人通りの多い2店舗から始める', 896.7], ['PayLink の QR コード入りカードを配る', 958.8], ['会場費は次回の会議で決める', 1007.6]], '試飲'],
        ],
      },
    },

    gallery: {
      h2: '会議中は、会議だけ。', lead: '録音も翻訳も確認も、拾音がそばで進めます。',
      prev: '前へ', next: '次へ', label: '会議中の拾音', more: '詳しく見る',
      tiles: [
        { art: 'island', wide: true, wall: 'gold-2', b: '録音時間は、画面の上に。', p: 'カーソルを上に重ねると、拾音に戻らなくても一時停止やブックマークができます。', slug: 'recording/island' },
        { art: 'people', b: '会議にボットは入りません。', p: 'パソコンの音を直接録音するので、Zoom、Meet、Teams の相手の声も入ります。', slug: 'recording/sources' },
        { art: 'subtitle', wide: true, wall: 'gold-3', b: '中国語の会議に、英語の字幕。', p: '中国語や韓国語を話すそばから英語に訳し、会議の上に字幕で表示します。', slug: 'recording/translation' },
        { art: 'confirm', b: '自信がないときは、質問します。', p: '聞き取れなかった名前や日付を一覧に。答えると、議事録も直ります。', slug: 'notes/to-confirm' },
        { art: 'mindmap', wide: true, wall: 'pearl', b: '会議の全体を、1枚の図で。', p: '議題、決定事項、ToDo を広げて表示。クリックするとその発言を再生します。', slug: 'notes/mindmap' },
        { art: 'ask', b: '聞けば、見つかる。', p: 'この会議にも、すべての会議にも質問できます。答えには出典が付きます。', slug: 'notes/ask' },
      ],
    },
    art: {
      island: {
        time: '12:47', mic: 'Microphone', computer: 'Computer audio', line: '発売日は10月1日から10月15日に延期して、店舗の研修の時間を取ります。', buttons: ['Pause', 'Bookmark', 'Stop & Transcribe'],
        slideLang: 'ja', slide: ['秋の新商品プラン', 'レシピ：確定', '店舗の研修：2回', '発売：10月15日'], people: ['佐藤', '小川', '中村'],
      },
      people: { head: '参加者', rows: ['田中（自分）', '佐藤', '小川', '中村'] },
      subtitle: { people: ['陳志明', '王建宏', '張雅婷', '自分'], fromLang: 'zh-Hant', toLang: 'en', from: '我們把上市日期改到 10 月 15 日。', to: 'Let’s move the launch to October 15.' },
      confirm: { label: 'To confirm', q: 'パッケージの期限「来週水曜」は、どちらの日ですか？', a: ['10月21日', '10月28日'], task: '金木犀ラテのパッケージを仕上げる', who: '小川' },
      ask: { q: '発売が延期になったのはなぜ？', a: '店舗の研修が間に合わないためです。28店舗のシフトを組むのに、少なくとも2週間かかります。', from: 'Sources', cites: [['03:21', '28店舗のシフトを組むと、少なくとも2週間かかります'], ['03:45', '研修は2回に分けて、先に北エリアから']] },
      mindmap: { src: '/images/en/mindmap.avif', png: '/images/en/mindmap.png', alt: 'マインドマップ：中央に会議名、左右に議題、決定事項、ToDo、未解決の問題が広がる' },
    },

    mixed: {
      h2: '製品名も人名も、|正しい表記で。', p: ['用語集に登録しておくと、文字起こしも議事録も正しい表記になります。', '日本語の会議は Whisper で、パソコンの中だけで文字起こしします。'], more: '文字起こしの仕組み',
      rows: [
        ['02:19', 1, '[Oatly] はいいと思います。[Instagram] でタグ付けもできます。'],
        ['06:09', 3, 'フォロワー2万人くらいのほうが反応がよくて、[CPM] も安かったです。'],
        ['12:32', 2, 'IT は [Uber Eats] と [出前館] の注文が重なったせいではないかと見ています。'],
      ],
      glossary: ['Glossary', ['Lumio', 'Oatly', 'PayLink', 'Reels', '出前館', '金木犀ラテ']],
    },

    tools: {
      h2: 'いつもの ChatGPT や |Claude でまとめる。', p: ['契約中のプランをそのまま使えます。追加の支払いはありません。', '契約がなくても、API キーや、自分のパソコンで動くモデルが使えます。'], more: 'まとめツールの選び方',
      head: '議事録をまとめるツール',
      items: [['ChatGPT', '契約中のプラン'], ['Claude', '契約中のプラン'], ['Gemini', '自分の API キー'], ['Ollama、LM Studio', '自分のパソコンで動作'], ['なし', '文字起こしだけ']],
    },

    privacy: {
      h2: '録音は、|パソコンの外に出ません。', lead: '文字起こしも話者の識別もパソコンの中で。インターネットを切っていても動きます。',
      art: { wifi: 'Wi‑Fi', clock: '14:21', title: 'Lumio 秋の新商品 発売スケジュール会議', status: 'Transcribing 64%', here: 'Transcribing on this Mac',
        lines: [['00:03', '今日は秋の新商品のスケジュールと、宣伝の予算、店舗の準備状況を確認します。'], ['00:20', '先週の試飲の結果は、平均4.3点でした。'], ['00:39', '子どものころの金木犀のお菓子みたい、という声が多かったです。']] },
      local: ['パソコンに残るもの', '録音、文字起こし、覚えた話者の声、すべての会議と議事録。'],
      sent: ['議事録と質問のときだけ送るもの', '文字起こしのテキスト、メモと用語集、会議名と日付、撮ったスクリーンショット。送り先は、選んだまとめツールだけです。'],
      chosen: { mac: '録音が送られるのは、会社のサーバーにサインインしたとき、または拾音クラウドでの文字起こし、クラウドや iCloud への会議の保存、会議の共有を選んだときだけです。', windows: '録音が送られるのは、会社のサーバーにサインインしたとき、または拾音クラウドでの文字起こし、クラウドへの会議の保存、会議の共有を選んだときだけです。' },
    },

    film: { say: '会議のあと、|まだ30分も議事録を書きますか？', play: (s) => `${s}秒の紹介動画を見る（英語）` },

    more: {
      h2: 'ほかにも',
      items: [
        ['フォルダ', 'ドラッグで整理。条件を決めれば、自動で振り分けます。', 'organize'],
        ['テンプレート', '1on1、インタビュー、授業。場面に合わせてまとめ方を変えられます。', 'notes/templates'],
        ['話者を覚える', '一度名前を付けると、次の会議から自動で入ります。', 'transcription/speakers'],
        ['書き出し', 'Word、PDF、Markdown。文字起こしは字幕ファイルでも。', 'organize/export'],
        ['共有', '会社のサーバーで同僚に渡すか、メールで送れます。', 'organize/share'],
        ['過去の録音', '音声や動画をウィンドウに入れると、同じように文字起こしします。', 'transcription/import'],
        ['AI ツールから読む', 'Claude Code や Codex から、会議について質問できます。', 'organize/mcp'],
        ['議事録の編集', 'どの行も直せます。間違えたら前の版に戻せます。', 'notes'],
        ['会社のサーバー', 'データは社内のサーバーに。同僚はサインインするだけです。', '/enterprise/'],
      ],
    },

    get: {
      h2: '無料でダウンロード',
      lead: (n, github) => `Mac 版と Windows 版は ${github} で公開しているオープンソースです。登録も試用期間もありません。${n ? `これまでに ${n} 回ダウンロードされました。` : ''}`,
      star: ['拾音は個人のオープンソースプロジェクトです。気に入ったら GitHub でスターを付けていただけると、より多くの人に届きます。', 'GitHub でスター'],
      whatsNew: (v) => `${v} の変更点`,
    },
    faq: 'よくある質問',
    guides: 'もっと読む',
  },
};
