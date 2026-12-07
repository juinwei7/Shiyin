// 方案頁（docs/website.md §4.12）：個人版免費、企業版寫信洽詢，下面拾音雲端（付費訂閱）的價格表、功能對照表和常見問題。
// 不寫價格；之後要收費時在 plans 加一個方案、compare 的每一列加一格就好（欄數照 plans 的數量排）。
// 功能只寫 5.5.0 已經有的；企業版照私人伺服器專案已經做好的寫（還沒做的密碼連結、只能看、Microsoft 365 不寫）。
// 拾音雲端（cloud）：Paddle 的審核要網站上有價格（2026-12-01 使用者同意先放、標即將推出；登入、結帳頁照舊關著）。
// 2026-12-07 起列 iPhone 在 App Store 的價格（docs/website.md §22.3；跟 App Store Connect 一樣，改了兩邊一起改），官網訂閱（Paddle）的價格寫在下面那一行。
// 價格、額度要跟拾音雲端的方案表（雲端的 0001、0004、0005 migration，後台的方案頁）一樣，改了兩邊一起改。

// 雲端紀錄的那一列要伺服器開放才放（docs/website.md §21）
const RECORDS = process.env.SHIYIN_CLOUD_RECORDS === '1';

// 內容改了就改這個日期（sitemap、結構化資料的 dateModified）
export const pricingUpdated = '2026-12-07';

// compare 的每一格：true 打勾、false 沒有、字串直接寫
export const pricing = {
  zh: {
    title: '方案：個人版免費、拾音雲端訂閱、企業版寫信洽詢｜拾音 Shiyin',
    description: '拾音個人版（Mac、Windows）免費、開源，全部功能都能用，不用帳號。拾音雲端是付費訂閱：雲端轉錄、雲端整理和分享，iPhone 版靠它轉錄、整理，免費方案每月 120 分鐘。企業版在公司自己的主機架伺服器：轉錄、整理在公司裡做，同事之間可以分享會議。',
    navLabel: '方案',
    h1: '方案',
    lead: '個人用免費、全部功能都能用；要雲端轉錄、整理和分享，訂閱拾音雲端；公司要讓大家一起用、資料不出公司，選企業版。',
    plans: [
      {
        id: 'personal', name: '個人版', price: '免費', note: '下載就能用，不用帳號。',
        cta: { label: '下載拾音', href: 'download' },
        intro: '',
        features: [
          '錄音中即時逐字稿，錄麥克風和電腦聲音',
          '在你的電腦上轉錄，錄音不上傳',
          '分出說話者，記住聲音自動帶入名字',
          '用你自己的 Claude、ChatGPT、Gemini 訂閱或 API 整理',
          '待確認、問會議，回答附時間點',
          '資料夾、人物、搜尋所有會議',
          '匯出 Markdown、PDF、Word、字幕檔',
          'Mac 和 Windows 都有',
        ],
      },
      {
        id: 'enterprise', name: '企業版', price: '寫信洽詢', note: '在公司自己的主機架一台拾音伺服器。',
        cta: { label: '寫信洽詢', href: 'mail' }, more: { label: '看企業版的說明', href: 'enterprise' },
        intro: '個人版的全部，再加上：',
        features: [
          '用公司的 NVIDIA 顯示卡轉錄',
          '整理用公司選的模型，員工不用自己的 API key',
          '同事之間分享會議：網頁版、期限、存取紀錄',
          '公司詞彙表，全公司的拾音自動帶入',
          '用公司帳號登入（Google Workspace 或帳號密碼）',
          '管理後台：員工、用量報表、稽核紀錄',
        ],
      },
    ],
    compare: {
      h2: '功能對照',
      head: '功能',
      rows: [
        ['錄音、即時逐字稿、我的筆記', true, true],
        ['在電腦上轉錄、分出說話者', true, true],
        ['轉錄交給公司的伺服器（顯示卡）', false, true],
        ['整理工具', '自己的訂閱或 API', '公司選的模型，或自己的'],
        ['待確認、問會議、心智圖', true, true],
        ['資料夾、人物、搜尋', true, true],
        ['匯出、用 email 寄出', true, true],
        ['透過公司的伺服器分享給同事', false, true],
        ['公司詞彙表', false, true],
        ['公司帳號登入、管理後台、稽核紀錄', false, true],
        ['Mac、Windows', true, true],
        ['費用', '免費', '寫信洽詢'],
      ],
    },
    cloud: {
      h2: '拾音雲端',
      badge: 'iPhone 版可以用',
      lead: '轉錄和整理在我們臺灣的伺服器做，用 Google 或 Apple 帳號登入。目前用在 iPhone 版，iPhone 的轉錄、整理都靠它；電腦版之後開放，在電腦上不用拾音雲端，也能用拾音的全部功能。',
      head: '項目',
      plans: [
        { name: 'Free', price: '免費', sub: '' },
        { name: 'Standard', price: 'NT$349／月', sub: '第一次訂閱首月 NT$249<br>年繳 NT$3,490' },
        { name: 'Pro', price: 'NT$799／月', sub: '第一次訂閱首月 NT$699<br>年繳 NT$7,990' },
      ],
      rows: [
        ['雲端轉錄', '每月 120 分鐘', '每月 15 小時', '每月 42 小時'],
        ['一場最長', '30 分鐘', '2 小時', '4 小時'],
        ['雲端整理', '每月 10 次（小模型）', '每月 200 次（大模型）', '不限次數（大模型）'],
        ['分享', '1 GB、最長 7 天、連結要設密碼', '10 GB、最長 30 天、可以公開連結', '50 GB、不限期限、可以公開連結'],
        ...(RECORDS ? [['雲端紀錄（各台裝置同步、網頁上看）', '沒有', '10 GB', '50 GB']] : []),
        ['同時登入的裝置', '2 台', '5 台', '10 台'],
      ],
      note: '<strong>在 iPhone 訂閱</strong>：以上是 App Store 在臺灣的價格（含稅）。在 app 裡訂閱，用 Apple 帳號付款，在 iPhone 的「設定 → Apple 帳號 → 訂閱」管理和取消，續訂、退款照 Apple 的規定。',
      noteWeb: '<strong>官網訂閱（即將推出）</strong>：Standard NT$299／月（首月 NT$199、年繳 NT$2,990）、Pro NT$699／月（首月 NT$599、年繳 NT$6,990），付款由 Paddle 處理，第一次付款 7 天內可以全額退款，見<a href="{{refund}}">退款政策</a>。訂閱即表示同意<a href="{{terms}}">使用條款</a>和<a href="{{privacy}}">隱私權政策</a>。',
    },
    faq: {
      h2: '常見問題',
      items: [
        ['真的免費嗎？', '是。個人版（Mac、Windows）的全部功能都免費、不用帳號，原始碼在 GitHub。iPhone 版免費下載，轉錄、整理用拾音雲端，免費方案每月有固定的額度。要收費的只有拾音雲端的付費方案（Standard、Pro），在電腦上不用也能用拾音的全部功能。'],
        ['整理工具的費用誰付？', '整理用你自己選的工具。用 Claude、ChatGPT 的訂閱（透過 Claude Code、Codex）不會另外收費；用 API 的話照各家的用量計費，一小時的會議通常不到台幣 10 元。也可以選「不整理」，只要逐字稿。'],
        ['企業版怎麼買？', '寫信說明大概多少人、打算裝在哪台主機，我們回覆怎麼導入。伺服器裝在你們公司自己的主機，員工照常用拾音，登入公司的伺服器就好。'],
        ['資料存在哪裡？', '個人版：錄音、逐字稿、會議紀錄都在你的電腦，送到整理工具的是文字（有截圖時連截圖），錄音檔不送。企業版：轉錄、整理在公司的伺服器做，錄音轉完就刪；分享的會議存在公司的伺服器，到停止分享或到期。iPhone 版：錄音、逐字稿、會議紀錄存在 iPhone；打開雲端處理後，錄音送到你登入的伺服器轉錄（轉完就刪），整理、提問送逐字稿的文字。'],
      ],
    },
  },
  en: {
    title: 'Pricing: Free for Personal Use, Shiyin Cloud Subscriptions, Enterprise on Request | Shiyin',
    description: 'Shiyin for Mac and Windows is free and open source for personal use, with every feature and no account. Shiyin Cloud is a paid subscription for cloud transcription, cloud notes and sharing; the iPhone app uses it to transcribe and write notes, with 120 free minutes a month. The enterprise edition runs on your company’s own server: transcription and notes stay inside, and coworkers can share meetings.',
    navLabel: 'Pricing',
    h1: 'Pricing',
    lead: 'Free for personal use, with every feature. Subscribe to Shiyin Cloud for cloud transcription, notes and sharing. For a whole company that wants its data to stay in-house, there’s the enterprise edition.',
    plans: [
      {
        id: 'personal', name: 'Personal', price: 'Free', note: 'Download and go. No account needed.',
        cta: { label: 'Download Shiyin', href: 'download' },
        intro: '',
        features: [
          'Live transcript while you record the mic and computer audio',
          'Transcribed on your computer; recordings are never uploaded',
          'Speakers identified, with names filled in from voices it knows',
          'Notes from your own Claude, ChatGPT or Gemini subscription or API key',
          'Questions to confirm and Ask, with timestamps in every answer',
          'Folders, People and search across all meetings',
          'Export to Markdown, PDF, Word and subtitles',
          'For Mac and Windows',
        ],
      },
      {
        id: 'enterprise', name: 'Enterprise', price: 'Get in touch', note: 'A Shiyin server on your company’s own machine.',
        cta: { label: 'Email us', href: 'mail' }, more: { label: 'About the enterprise edition', href: 'enterprise' },
        intro: 'Everything in Personal, plus:',
        features: [
          'Transcription on your company’s NVIDIA GPUs',
          'Notes from the model your company picks; no personal API keys',
          'Share meetings with coworkers: web view, expiry, access log',
          'A company glossary every Shiyin picks up automatically',
          'Sign in with company accounts (Google Workspace or a password)',
          'Admin console: people, usage reports, audit log',
        ],
      },
    ],
    compare: {
      h2: 'Compare',
      head: 'Feature',
      rows: [
        ['Recording, live transcript, my notes', true, true],
        ['Transcription and speakers on your computer', true, true],
        ['Transcription on the company server (GPU)', false, true],
        ['Summarizer', 'Your own subscription or API key', 'The company’s model, or your own'],
        ['Questions to confirm, Ask, mind map', true, true],
        ['Folders, People, search', true, true],
        ['Export and send by email', true, true],
        ['Share with coworkers through the company server', false, true],
        ['Company glossary', false, true],
        ['Company sign-in, admin console, audit log', false, true],
        ['Mac and Windows', true, true],
        ['Price', 'Free', 'Get in touch'],
      ],
    },
    cloud: {
      h2: 'Shiyin Cloud',
      badge: 'Available on iPhone',
      lead: 'Transcription and notes run on our servers in Taiwan, and you sign in with Google or Apple. It’s in the iPhone app now (the iPhone relies on it to transcribe and write notes) and is coming to the desktop apps later. On a computer, every Shiyin feature works without it.',
      head: 'Included',
      plans: [
        { name: 'Free', price: 'Free', sub: '' },
        { name: 'Standard', price: 'NT$349/mo', sub: 'NT$249 for your first month<br>or NT$3,490/year' },
        { name: 'Pro', price: 'NT$799/mo', sub: 'NT$699 for your first month<br>or NT$7,990/year' },
      ],
      rows: [
        ['Cloud transcription', '120 minutes a month', '15 hours a month', '42 hours a month'],
        ['Longest meeting', '30 minutes', '2 hours', '4 hours'],
        ['Cloud notes', '10 a month (small model)', '200 a month (large model)', 'Unlimited (large model)'],
        ['Sharing', '1 GB, up to 7 days, password links', '10 GB, up to 30 days, public links', '50 GB, no time limit, public links'],
        ...(RECORDS ? [['Cloud records (sync across devices, view on the web)', 'Not included', '10 GB', '50 GB']] : []),
        ['Signed-in devices', '2', '5', '10'],
      ],
      note: '<strong>Subscribing on iPhone</strong>: these are the App Store prices in Taiwan, including tax; other regions see local prices in the App Store. Subscribe in the app with your Apple Account, and manage or cancel in Settings → Apple Account → Subscriptions on your iPhone; renewals and refunds follow Apple’s terms.',
      noteWeb: '<strong>Subscribing on the website (coming soon)</strong>: Standard NT$299/month (NT$199 for the first month, or NT$2,990/year) and Pro NT$699/month (NT$599 for the first month, or NT$6,990/year), with payments handled by Paddle and your first payment fully refundable within 7 days (see the <a href="{{refund}}">Refund Policy</a>). By subscribing, you agree to the <a href="{{terms}}">Terms of Use</a> and <a href="{{privacy}}">Privacy Policy</a>.',
    },
    faq: {
      h2: 'Questions',
      items: [
        ['Is it really free?', 'Yes. Every personal feature on Mac and Windows is free, with no account, and the source code is on GitHub. The iPhone app is a free download and uses Shiyin Cloud to transcribe and write notes, with a free monthly allowance. The only paid products are Shiyin Cloud’s Standard and Pro plans; on a computer, every Shiyin feature works without them.'],
        ['Who pays for the summarizer?', 'You use the tool you pick. A Claude or ChatGPT subscription (through Claude Code or Codex) costs nothing extra; an API key is billed by usage, usually well under US$0.50 for an hour-long meeting. You can also skip notes and keep just the transcript.'],
        ['How do I get the enterprise edition?', 'Email us roughly how many people and which machine you’d install it on, and we’ll reply with how to set it up. The server runs on your company’s own machine; people keep using Shiyin and sign in to it.'],
        ['Where is my data?', 'Personal: recordings, transcripts and notes stay on your computer, and the summarizer gets text (plus any screenshots), never the recording. Enterprise: transcription and notes happen on the company server, recordings are deleted once transcribed, and shared meetings stay on the company server until sharing stops or expires. iPhone: recordings, transcripts and notes are stored on the iPhone; with Cloud Processing on, the recording goes to the server you sign in to for transcription (and is deleted afterwards), and notes and questions send the transcript text.'],
      ],
    },
  },
  ja: {
    title: '料金：個人は無料、拾音クラウドのサブスクリプション、企業向けはお問い合わせ｜拾音 Shiyin',
    description: '拾音の Mac 版・Windows 版は個人なら無料・オープンソースで、すべての機能をアカウントなしで使えます。拾音クラウドはクラウド文字起こし、クラウド要約、共有の有料サブスクリプションで、iPhone 版は文字起こしと議事録に使います（無料プランで毎月 120 分）。企業向けは自社のマシンにサーバーを設置し、文字起こしと議事録を社内で行い、同僚と会議を共有できます。',
    navLabel: '料金',
    h1: '料金',
    lead: '個人での利用は無料で、すべての機能を使えます。クラウド文字起こし、要約、共有には拾音クラウドのサブスクリプションを。会社全体で使い、データを社外に出したくない場合は企業向けをどうぞ。',
    plans: [
      {
        id: 'personal', name: '個人', price: '無料', note: 'ダウンロードしてすぐ使えます。アカウントは不要です。',
        cta: { label: '拾音をダウンロード', href: 'download' },
        intro: '',
        features: [
          '録音中のリアルタイム文字起こし（マイクとパソコンの音）',
          'パソコン上で文字起こし、録音はアップロードしない',
          '話者を分け、覚えた声には名前を自動で入れる',
          '自分の Claude、ChatGPT、Gemini のサブスクリプションか API で議事録',
          '確認事項と質問（Ask）、回答には時刻付き',
          'フォルダ、人物、すべての会議を検索',
          'Markdown、PDF、Word、字幕ファイルに書き出し',
          'Mac と Windows に対応',
        ],
      },
      {
        id: 'enterprise', name: '企業向け', price: 'お問い合わせ', note: '自社のマシンに拾音サーバーを設置します。',
        cta: { label: 'メールで問い合わせる', href: 'mail' }, more: { label: '企業向けの説明を見る', href: 'enterprise' },
        intro: '個人のすべてに加えて：',
        features: [
          '自社の NVIDIA GPU で文字起こし',
          '会社が選んだモデルで議事録、社員は自分の API キー不要',
          '同僚と会議を共有：Web 表示、期限、アクセス記録',
          '会社の用語集を全員の拾音に自動で反映',
          '会社のアカウントでサインイン（Google Workspace またはパスワード）',
          '管理画面：社員、利用状況レポート、監査ログ',
        ],
      },
    ],
    compare: {
      h2: '機能の比較',
      head: '機能',
      rows: [
        ['録音、リアルタイム文字起こし、メモ', true, true],
        ['パソコン上での文字起こしと話者分け', true, true],
        ['会社のサーバー（GPU）で文字起こし', false, true],
        ['議事録ツール', '自分のサブスクリプションか API', '会社のモデル、または自分のもの'],
        ['確認事項、質問、マインドマップ', true, true],
        ['フォルダ、人物、検索', true, true],
        ['書き出し、メールで送る', true, true],
        ['会社のサーバー経由で同僚と共有', false, true],
        ['会社の用語集', false, true],
        ['会社アカウントでのサインイン、管理画面、監査ログ', false, true],
        ['Mac、Windows', true, true],
        ['料金', '無料', 'お問い合わせ'],
      ],
    },
    cloud: {
      h2: '拾音クラウド',
      badge: 'iPhone 版で利用可能',
      lead: '文字起こしと要約を台湾にある私たちのサーバーで行い、Google か Apple のアカウントでログインします。いまは iPhone 版で使え、iPhone の文字起こしと議事録は拾音クラウドで行います。パソコン版は今後対応する予定で、パソコンでは使わなくても拾音のすべての機能を使えます。',
      head: '内容',
      plans: [
        { name: 'Free', price: '無料', sub: '' },
        { name: 'Standard', price: 'NT$349／月', sub: '初回のご契約は初月 NT$249<br>年払い NT$3,490' },
        { name: 'Pro', price: 'NT$799／月', sub: '初回のご契約は初月 NT$699<br>年払い NT$7,990' },
      ],
      rows: [
        ['クラウド文字起こし', '毎月 120 分', '毎月 15 時間', '毎月 42 時間'],
        ['1 回の会議の上限', '30 分', '2 時間', '4 時間'],
        ['クラウド要約', '毎月 10 回（小さいモデル）', '毎月 200 回（大きいモデル）', '回数無制限（大きいモデル）'],
        ['共有', '1 GB、最長 7 日、リンクはパスワード付き', '10 GB、最長 30 日、公開リンク可', '50 GB、期限なし、公開リンク可'],
        ...(RECORDS ? [['クラウド記録（端末間で同期、ウェブで閲覧）', 'なし', '10 GB', '50 GB']] : []),
        ['同時にログインできる端末', '2 台', '5 台', '10 台'],
      ],
      note: '<strong>iPhone で購読</strong>：表示は App Store の台湾での価格（税込み）で、ほかの地域の価格は App Store に表示されます。アプリ内で Apple アカウントを使って購読し、iPhone の「設定 → Apple アカウント → サブスクリプション」で管理・解約できます。更新と返金は Apple の規定に従います。',
      noteWeb: '<strong>ウェブで購読（近日公開）</strong>：Standard 月 NT$299（初月 NT$199、年払い NT$2,990）、Pro 月 NT$699（初月 NT$599、年払い NT$6,990）。お支払いは Paddle が処理し、初回のお支払いは 7 日以内なら全額返金します（<a href="{{refund}}">返金ポリシー</a>）。ご契約により<a href="{{terms}}">利用規約</a>と<a href="{{privacy}}">プライバシーポリシー</a>に同意したものとみなされます。',
    },
    faq: {
      h2: 'よくある質問',
      items: [
        ['本当に無料ですか？', 'はい。Mac 版・Windows 版の個人向けの機能はすべて無料で、アカウントも不要です。ソースコードは GitHub にあります。iPhone 版は無料でダウンロードでき、文字起こしと議事録には拾音クラウド（毎月の無料枠あり）を使います。有料なのは拾音クラウドの Standard と Pro だけで、パソコンでは使わなくても拾音のすべての機能を使えます。'],
        ['議事録ツールの費用は誰が払いますか？', '自分で選んだツールを使います。Claude や ChatGPT のサブスクリプション（Claude Code、Codex 経由）なら追加の費用はかかりません。API キーの場合は各社の従量課金で、1 時間の会議ならたいてい数十円程度です。議事録を作らず文字起こしだけにすることもできます。'],
        ['企業向けはどうやって導入しますか？', 'おおよその人数と設置予定のマシンをメールでお知らせください。導入方法をご返信します。サーバーは自社のマシンで動き、社員はいつもどおり拾音を使ってサインインするだけです。'],
        ['データはどこに保存されますか？', '個人：録音、文字起こし、議事録はすべてパソコンの中にあり、議事録ツールに送るのはテキスト（スクリーンショットがあればそれも）で、録音ファイルは送りません。企業向け：文字起こしと議事録は会社のサーバーで行い、録音は文字起こしが終わると削除します。共有した会議は共有を止めるか期限が来るまで会社のサーバーに保存されます。iPhone 版：録音、文字起こし、議事録は iPhone に保存されます。クラウド処理をオンにすると、録音はサインインしたサーバーで文字起こしし（終わると削除）、議事録と質問には文字起こしのテキストを送ります。'],
      ],
    },
  },
};

const TICK = '<svg width="16" height="16" viewBox="0 0 16 16" fill="none" stroke="currentColor" stroke-width="1.8" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true"><path d="M3.5 8.4l3 3 6-6.6"/></svg>';
// 讀螢幕用的「有／沒有」
const YES = { zh: '有', en: 'Included', ja: 'あり' };
const NO = { zh: '沒有', en: 'Not included', ja: 'なし' };

/**
 * 方案頁的主體（不含頁首頁尾，主線用 layout 包起來）。
 * contact：洽詢信箱；escape：pages.mjs 的跳脫；enterpriseHref、downloadHref、guidesHref：這個語言的網址
 */
export function pricingBody(lang, { contact, escape, enterpriseHref, downloadHref, guidesHref, refundHref, termsHref, privacyHref }) {
  const t = pricing[lang];
  const c = t.cloud;
  const links = { refund: refundHref, terms: termsHref, privacy: privacyHref };
  const fill = (html) => Object.entries(links).reduce((out, [key, href]) => out.replaceAll(`{{${key}}}`, escape(href)), html);
  const mailto = `mailto:${contact}?subject=${encodeURIComponent(`${t.plans.find((p) => p.id === 'enterprise').name}｜Shiyin`)}`;
  const href = { download: downloadHref, mail: mailto, enterprise: enterpriseHref, guides: guidesHref };
  const plans = t.plans.map((plan) => `<div class="pr-plan pr-${plan.id}">
    <h2 class="pr-name">${plan.name}</h2>
    <p class="pr-price">${plan.price}</p>
    <p class="pr-note">${plan.note}</p>
    <p class="pr-cta"><a class="download" href="${escape(href[plan.cta.href])}">${plan.cta.label}</a>${plan.more ? `<a class="pr-more" href="${escape(href[plan.more.href])}">${plan.more.label} →</a>` : ''}</p>
    ${plan.intro ? `<p class="pr-intro">${plan.intro}</p>` : ''}
    <ul class="pr-list">${plan.features.map((f) => `<li>${TICK}${f}</li>`).join('')}</ul>
  </div>`).join('\n  ');
  const cell = (v) => v === true ? `<td class="pr-yes">${TICK}<span class="pr-sr">${YES[lang]}</span></td>`
    : v === false ? `<td class="pr-no"><span aria-hidden="true">—</span><span class="pr-sr">${NO[lang]}</span></td>`
    : `<td>${v}</td>`;
  const rows = t.compare.rows.map(([label, ...values]) => `      <tr><th scope="row">${label}</th>${values.map(cell).join('')}</tr>`).join('\n');
  return `<section class="pr-hero col" data-reveal>
  <h1>${t.h1}</h1>
  <p class="lead">${t.lead}</p>
</section>

<section class="pr-plans" data-reveal>
  ${plans}
</section>

<section class="pr-compare pr-cloud" id="cloud" data-reveal>
  <h2>${c.h2} <span class="pr-badge">${c.badge}</span></h2>
  <p class="pr-cloud-lead">${c.lead}</p>
  <div class="pr-table">
  <table>
    <thead><tr><th scope="col">${c.head}</th>${c.plans.map((p) => `<th scope="col"><span class="pr-cloud-name">${p.name}</span><span class="pr-cloud-price">${p.price}</span>${p.sub ? `<span class="pr-cloud-sub">${p.sub}</span>` : ''}</th>`).join('')}</tr></thead>
    <tbody>
${c.rows.map(([label, ...values]) => `      <tr><th scope="row">${label}</th>${values.map((v) => `<td>${v}</td>`).join('')}</tr>`).join('\n')}
    </tbody>
  </table>
  </div>
  <div class="pr-cloud-cards">
${c.plans.map((p, i) => `    <div class="pr-cloud-card">
      <h3 class="pr-cloud-name">${p.name}</h3>
      <p class="pr-cloud-price">${p.price}</p>${p.sub ? `\n      <p class="pr-cloud-sub">${p.sub}</p>` : ''}
      <dl>${c.rows.map(([label, ...values]) => `<div><dt>${label}</dt><dd>${values[i]}</dd></div>`).join('')}</dl>
    </div>`).join('\n')}
  </div>
  <p class="pr-cloud-note">${fill(c.note)}</p>
  <p class="pr-cloud-note">${fill(c.noteWeb)}</p>
</section>

<section class="pr-compare" data-reveal>
  <h2>${t.compare.h2}</h2>
  <div class="pr-table">
  <table>
    <thead><tr><th scope="col">${t.compare.head}</th>${t.plans.map((p) => `<th scope="col">${p.name}</th>`).join('')}</tr></thead>
    <tbody>
${rows}
    </tbody>
  </table>
  </div>
</section>

<section class="col part faq" data-reveal>
  <h2>${t.faq.h2}</h2>
${t.faq.items.map(([q, a]) => `  <details><summary>${q}</summary><p>${a}</p></details>`).join('\n')}
</section>`;
}
