// 方案頁（docs/website.md §25、§29.11）：主角是一般使用者：拾音 app 免費、要雲端就選一個拾音雲端方案（先問一個月開幾小時的會、月繳／年繳、
// 三個方案、一個帳號每台都一樣、完整比較、保證、還沒有拾音的下載、常見問題），企業版只在最下面一段。
// 價格、額度要跟拾音雲端的方案表（雲端的 migration、後台的方案頁）一樣，改了兩邊一起改；App Store 的價格跟 App Store Connect 一樣。
// 個人頁的「方案」（cloud.ts）向 API 拿價格、額度，卡片的樣子共用 plans.css。

import { big, ph, questions, compareTable } from './look.mjs';

// 雲端紀錄的那一列要伺服器開放才放（docs/website.md §21）
const RECORDS = process.env.SHIYIN_CLOUD_RECORDS === '1';

// 內容改了就改這個日期（sitemap、結構化資料的 dateModified）
export const pricingUpdated = '2026-12-29';

// 官網訂閱（Paddle）的價格：月繳、第一次訂閱的首月、年繳（新台幣、含稅）
const PRICES = { standard: { month: 299, intro: 199, year: 2990 }, pro: { month: 699, intro: 599, year: 6990 } };
// 每月雲端轉錄的小時數：算「每小時會議約多少錢」（§25.1）
const HOURS = { standard: 15, pro: 42 };
// 每月雲端轉錄的額度（「適合你」的分界，§26.3）
const FREE_HOURS = 2;
const PLANS = ['free', 'standard', 'pro'];
const FEATURED = 'standard';

const perHour = (id, interval) => Math.round(PRICES[id][interval] / (interval === 'year' ? 12 : 1) / HOURS[id]);
const fmt = (text, values) => text.replace(/\{(\w+)\}/g, (_, key) => values[key]);
const title = (id) => id[0].toUpperCase() + id.slice(1);

export const pricing = {
  zh: {
    title: '方案與價格：拾音免費，拾音雲端每月 NT$299 起｜拾音 Shiyin',
    description: '拾音 app（Mac、Windows、iPhone）免費下載。拾音雲端把轉錄和整理交給雲端：Free 每月 2 小時；Standard 每月 15 小時 NT$299（第一次訂閱首月 NT$199）；Pro 每月 42 小時 NT$699。7 天內全額退款、隨時取消。',
    navLabel: '方案',
    h1: '選一個跟你開會頻率|合的方案',
    lead: '拾音 app 免費。登入拾音雲端，轉錄和整理交給雲端：不用自己設定 AI、電腦不用跑模型，iPhone、Mac、Windows 同一個帳號。',
    billing: { label: '付款週期', month: '月繳', year: '年繳', save: '付 10 個月用 12 個月' },
    flag: '推薦',
    hours: { q: '你一個月大概開幾小時的會？', options: [`${FREE_HOURS} 小時以內`, `${FREE_HOURS + 1}～${HOURS.standard} 小時`, `${HOURS.standard + 1}～${HOURS.pro} 小時`, `超過 ${HOURS.pro} 小時`], you: '適合你',
      free: '免費方案一場最長 1 小時；常開超過一小時的會，選 Standard。',
      more: `電腦版在你自己的電腦上轉錄不限時數、免費；雲端最多每月 ${HOURS.pro} 小時。` },
    plans: {
      free: { fit: '偶爾開會，先試試', price: '免費', after: '不用信用卡，登入就能用', cta: '免費開始',
        points: ['每月 2 小時，一場最長 1 小時', '每月 10 次整理，用小模型', '分享 1 GB，連結要設密碼', '同時登入 2 台裝置'] },
      standard: { fit: '每週固定開會',
        points: ['每月 15 小時，一場最長 2 小時', '尖峰時段優先轉錄，排在免費方案前面', '每月 200 次整理，用大模型', '分享 10 GB，可以公開連結', '同時登入 5 台裝置'] },
      pro: { fit: '天天開會、長訪談和工作坊',
        points: ['每月 42 小時，一場最長 4 小時', '尖峰時段最優先轉錄，排第一順位', '整理不限次數，用大模型', '分享 50 GB，不限期限', '同時登入 10 台裝置'] },
    },
    intro: '第一次訂閱，首月',
    afterIntro: '第二個月起 NT${amount}／月',
    perMonth: '／月',
    perYear: '／年',
    yearAfter: '等於每月 NT${monthly}',
    ctaIntro: '首月 NT${intro} 開始',
    ctaYear: '訂閱年繳',
    unit: '每小時會議約 NT${n}',
    assure: '7 天內全額退款，隨時可以取消。拾音看不到你的卡號。',
    redeem: '有兌換碼嗎？在這裡兌換',
    every: {
      h2: '一個帳號，每台都一樣。',
      lead: '不管選哪一個方案，這些都有。',
      items: [['同一個帳號', '在 iPhone、Mac、Windows 登入，額度一起用。'], ['分出誰說的', '記住聲音，下次自動帶入名字。'], ['直接問會議', '回答附時間點，點一下聽原話。'], ['匯出', 'Markdown、PDF、Word，逐字稿也有字幕檔。']],
    },
    compare: {
      h2: '方案比較',
      lead: '額度每個月重算；在 iPhone、Mac、Windows 登入同一個帳號都能用。',
      feature: '項目',
      groups: [
        ['雲端轉錄', [['每月', '2 小時', '15 小時', '42 小時'], ['一場最長', '1 小時', '2 小時', '4 小時'], ['同時轉錄', '1 場', '2 場', '3 場'], ['尖峰時段的順序', '一般', '優先', '最優先']]],
        ['雲端整理', [['每月', '10 次', '200 次', '不限'], ['模型', '小模型', '大模型', '大模型']]],
        ['分享', [['空間', '1 GB', '10 GB', '50 GB'], ['期限最長', '7 天', '30 天', '不限'], ['公開連結（不用登入就能看）', false, true, true]]],
        ...(RECORDS ? [['雲端紀錄', [['空間（各台裝置同步、網頁上看）', false, '10 GB', '50 GB']]]] : []),
        ['裝置', [['同時登入', '2 台', '5 台', '10 台']]],
      ],
    },
    guarantees: {
      h2: '放心試',
      items: [
        ['7 天內全額退款', '第一次在官網訂閱，付款後 7 天內寫信給我們，全額退款。', 'refund'],
        ['隨時取消', '在「我的訂閱」就能取消，這一期結束前照常使用，之後不再扣款。', null],
        ['安全付款', 'Paddle 是這筆交易的賣方，處理付款、收據和稅金；拾音看不到你的卡號。', null],
      ],
      refund: '看退款政策',
    },
    app: {
      h2: '還沒有拾音？',
      text: '電腦版免費、開源，不登入也能用：在你的電腦上轉錄，用你自己的 Claude、ChatGPT 或 Gemini 整理。iPhone 版的轉錄和整理用拾音雲端。',
      cta: '下載拾音',
      iphone: '看 iPhone 版',
    },
    faq: {
      h2: '常見問題',
      items: [
        ['額度用完會怎樣？', '這個月的雲端轉錄或整理先停下來，下個月重算，或升級馬上就有更多額度。電腦上的拾音照樣可以在本機轉錄、用你自己的工具整理。'],
        ['尖峰時段要排很久嗎？', '雲端轉錄照順序排隊，訂閱的會議排在免費的前面，Pro 再排在 Standard 前面。人多的時候，你的會議先轉，不用跟在一長串免費的後面等。'],
        ['可以隨時取消嗎？', '可以。在「我的訂閱」按取消，這一期結束前照常使用，之後回到免費方案，不會再扣款。'],
        ['可以退款嗎？', '第一次在官網訂閱（月繳或年繳），付款後 7 天內寫信給我們就全額退款。詳細見退款政策。'],
        ['錄音會留在雲端嗎？', '不會。錄音送到我們在臺灣的伺服器轉錄，轉完就刪；整理、提問送的是逐字稿的文字。'],
        ['在 iPhone 訂閱和在官網訂閱有什麼不同？', '在 iPhone 的拾音裡用 Apple 帳號訂閱，價格是 App Store 的（臺灣 Standard NT$349／月、年繳 NT$3,490，Pro NT$799／月、年繳 NT$7,990），由 Apple 處理付款。不管在哪裡訂閱，同一個帳號在 iPhone、Mac、Windows 都套用。'],
        ['會有收據嗎？', '有。每次付款 Paddle 都會寄收據到你的信箱，也可以在「我的訂閱」的「付款和收據」查。'],
        ['不訂閱也能整理會議嗎？', '可以。電腦版可以用你自己的 Claude、ChatGPT 訂閱（透過 Claude Code、Codex）或 API key 整理，也可以只要逐字稿。'],
      ],
    },
    enterprise: {
      h2: '公司要一起用，資料不能出公司？',
      text: '企業版把拾音伺服器裝在公司自己的主機：轉錄、整理在公司裡做，同事之間可以分享會議。',
      cta: '了解企業版',
    },
  },
  en: {
    title: 'Pricing: Shiyin Is Free, Shiyin Cloud from NT$299 a Month | Shiyin',
    description: 'The Shiyin app for Mac, Windows and iPhone is free. Shiyin Cloud handles transcription and notes in the cloud: Free with 2 hours a month, Standard with 15 hours for NT$299 a month (NT$199 for your first month), Pro with 42 hours for NT$699 a month. Full refund within 7 days, cancel anytime.',
    navLabel: 'Pricing',
    h1: 'Pick the plan that fits how often you meet',
    lead: 'The Shiyin app is free. Sign in to Shiyin Cloud to hand transcription and notes to the cloud: no AI to set up, no models running on your computer, and one account across iPhone, Mac and Windows.',
    billing: { label: 'Billing period', month: 'Monthly', year: 'Yearly', save: 'Pay for 10 months, get 12' },
    flag: 'Recommended',
    hours: { q: 'About how many hours of meetings a month?', options: [`Up to ${FREE_HOURS}`, `${FREE_HOURS + 1}–${HOURS.standard}`, `${HOURS.standard + 1}–${HOURS.pro}`, `Over ${HOURS.pro}`], you: 'Fits you',
      free: 'Free meetings are limited to 1 hour each. If yours often run longer, pick Standard.',
      more: `The desktop app transcribes on your own computer, free with no hour limit. The cloud goes up to ${HOURS.pro} hours a month.` },
    plans: {
      free: { fit: 'For the occasional meeting', price: 'NT$0', after: 'No credit card, just sign in', cta: 'Start free',
        points: ['2 hours a month, meetings up to 1 hour', '10 notes a month with the small model', '1 GB of sharing, password-protected links', '2 signed-in devices'] },
      standard: { fit: 'For weekly meetings',
        points: ['15 hours a month, meetings up to 2 hours', 'Priority transcription at busy times, ahead of Free', '200 notes a month with the large model', '10 GB of sharing, public links', '5 signed-in devices'] },
      pro: { fit: 'For daily meetings, long interviews and workshops',
        points: ['42 hours a month, meetings up to 4 hours', 'Top priority at busy times, ahead of every other plan', 'Unlimited notes with the large model', '50 GB of sharing, no time limit', '10 signed-in devices'] },
    },
    intro: 'Your first month',
    afterIntro: 'Then NT${amount} a month',
    perMonth: '/mo',
    perYear: '/year',
    yearAfter: 'Works out to NT${monthly} a month',
    ctaIntro: 'Start for NT${intro}',
    ctaYear: 'Subscribe yearly',
    unit: 'About NT${n} per hour of meetings',
    assure: 'Full refund within 7 days, and you can cancel anytime. We never see your card number.',
    redeem: 'Have a code? Redeem it here',
    every: {
      h2: 'One account, every device.',
      lead: 'Whichever plan you pick, you get all of this.',
      items: [['One account', 'Sign in on iPhone, Mac and Windows and share one allowance.'], ['Who said what', 'Shiyin remembers voices and fills in names next time.'], ['Ask about a meeting', 'Answers come with timestamps. Click one to hear the original.'], ['Export', 'Markdown, PDF and Word, plus subtitles for transcripts.']],
    },
    compare: {
      h2: 'Compare plans',
      lead: 'Allowances reset every month. Sign in with the same account on iPhone, Mac and Windows.',
      feature: 'Feature',
      groups: [
        ['Cloud transcription', [['Per month', '2 hours', '15 hours', '42 hours'], ['Longest meeting', '1 hour', '2 hours', '4 hours'], ['At the same time', '1', '2', '3'], ['Order at busy times', 'Regular', 'Priority', 'Top priority']]],
        ['Cloud notes', [['Per month', '10', '200', 'Unlimited'], ['Model', 'Small', 'Large', 'Large']]],
        ['Sharing', [['Space', '1 GB', '10 GB', '50 GB'], ['Longest link', '7 days', '30 days', 'No limit'], ['Public links (no sign-in needed)', false, true, true]]],
        ...(RECORDS ? [['Cloud records', [['Space (sync across devices, view on the web)', false, '10 GB', '50 GB']]]] : []),
        ['Devices', [['Signed in at once', '2', '5', '10']]],
      ],
    },
    guarantees: {
      h2: 'Try it without the risk',
      items: [
        ['Full refund within 7 days', 'Email us within 7 days of your first website payment and we’ll refund it in full.', 'refund'],
        ['Cancel anytime', 'Cancel under My subscription. You keep your plan until the end of the period and aren’t charged again.', null],
        ['Secure payment', 'Paddle is the seller of record and handles payment, receipts and tax. We never see your card number.', null],
      ],
      refund: 'Refund Policy',
    },
    app: {
      h2: 'Don’t have Shiyin yet?',
      text: 'The desktop app is free and open source and works without signing in: it transcribes on your computer and writes notes with your own Claude, ChatGPT or Gemini. The iPhone app uses Shiyin Cloud to transcribe and write notes.',
      cta: 'Download Shiyin',
      iphone: 'Shiyin for iPhone',
    },
    faq: {
      h2: 'Questions',
      items: [
        ['What happens when I run out?', 'Cloud transcription or notes pause until your allowance resets next month, or upgrade for more right away. Shiyin on your computer can still transcribe locally and write notes with your own tool.'],
        ['Will I wait long at busy times?', 'Cloud transcriptions wait in line, but paid meetings go ahead of free ones, and Pro goes ahead of Standard. When it’s busy, your meetings are transcribed first instead of waiting behind a long line of free ones.'],
        ['Can I cancel anytime?', 'Yes. Cancel under My subscription: you keep your plan until the end of the period, then go back to Free and aren’t charged again.'],
        ['Can I get a refund?', 'If it’s your first subscription on the website (monthly or yearly), email us within 7 days of paying for a full refund. See the Refund Policy for details.'],
        ['Do my recordings stay in the cloud?', 'No. Recordings go to our servers in Taiwan to be transcribed and are deleted afterwards; notes and questions send the transcript text.'],
        ['What’s the difference between subscribing on iPhone and on the website?', 'In the iPhone app you subscribe with your Apple Account at App Store prices (in Taiwan, Standard NT$349 a month or NT$3,490 a year, Pro NT$799 a month or NT$7,990 a year), and Apple handles the payment. Wherever you subscribe, the plan applies to the same account on iPhone, Mac and Windows.'],
        ['Will I get a receipt?', 'Yes. Paddle emails a receipt for every payment, and you can find them under Payments and receipts in My subscription.'],
        ['Can I get notes without subscribing?', 'Yes. The desktop app can write notes with your own Claude or ChatGPT subscription (through Claude Code or Codex) or an API key, or you can keep just the transcript.'],
      ],
    },
    enterprise: {
      h2: 'Need it for your whole company, with data staying inside?',
      text: 'The enterprise edition runs a Shiyin server on your company’s own machine: transcription and notes happen inside the company, and coworkers can share meetings.',
      cta: 'About the enterprise edition',
    },
  },
  ja: {
    title: '料金：拾音は無料、拾音クラウドは月 NT$299 から｜拾音 Shiyin',
    description: '拾音アプリ（Mac・Windows・iPhone）は無料です。拾音クラウドなら文字起こしと要約をクラウドで：Free は月 2 時間、Standard は月 15 時間で NT$299（初回のご契約は初月 NT$199）、Pro は月 42 時間で NT$699。7 日以内なら全額返金、いつでも解約できます。',
    navLabel: '料金',
    h1: '会議の頻度に合うプランを選ぶ',
    lead: '拾音アプリは無料です。拾音クラウドにログインすると、文字起こしと要約をクラウドに任せられます。AI の設定も、パソコンでモデルを動かす必要もなく、iPhone・Mac・Windows を同じアカウントで使えます。',
    billing: { label: '支払い周期', month: '月払い', year: '年払い', save: '10 か月分で 12 か月' },
    flag: 'おすすめ',
    hours: { q: '会議は月に何時間くらいですか？', options: [`${FREE_HOURS} 時間以内`, `${FREE_HOURS + 1}～${HOURS.standard} 時間`, `${HOURS.standard + 1}～${HOURS.pro} 時間`, `${HOURS.pro} 時間超`], you: 'ぴったり',
      free: '無料プランは 1 回 1 時間までです。1 時間を超える会議が多い場合は Standard をお選びください。',
      more: `デスクトップ版ならお使いのパソコン上で時間無制限・無料で文字起こしできます。クラウドは月 ${HOURS.pro} 時間までです。` },
    plans: {
      free: { fit: 'たまの会議に、まずはお試し', price: '無料', after: 'クレジットカード不要、ログインするだけ', cta: '無料で始める',
        points: ['月 2 時間、1 回 1 時間まで', '要約 月 10 回、小さいモデル', '共有 1 GB、リンクはパスワード付き', 'ログインできる端末 2 台'] },
      standard: { fit: '毎週の定例会議に',
        points: ['月 15 時間、1 回 2 時間まで', '混雑時は優先して文字起こし、Free より先に', '要約 月 200 回、大きいモデル', '共有 10 GB、公開リンク可', 'ログインできる端末 5 台'] },
      pro: { fit: '毎日の会議、長いインタビューやワークショップに',
        points: ['月 42 時間、1 回 4 時間まで', '混雑時は最優先、すべてのプランより先に', '要約は回数無制限、大きいモデル', '共有 50 GB、期限なし', 'ログインできる端末 10 台'] },
    },
    intro: '初回のご契約、初月',
    afterIntro: '2 か月目から月 NT${amount}',
    perMonth: '／月',
    perYear: '／年',
    yearAfter: '月あたり NT${monthly}',
    ctaIntro: '初月 NT${intro} で始める',
    ctaYear: '年払いで契約',
    unit: '会議 1 時間あたり約 NT${n}',
    assure: '7 日以内なら全額返金、解約はいつでも。カード番号は拾音に届きません。',
    redeem: 'コードをお持ちですか？ こちらで引き換え',
    every: {
      h2: '1 つのアカウントを、どの端末でも。',
      lead: 'どのプランにも、これが全部入っています。',
      items: [['同じアカウント', 'iPhone・Mac・Windows でログインし、利用枠を共有します。'], ['誰の発言か', '声を覚えて、次からは名前を自動で入れます。'], ['会議に質問', '答えには時刻付き。押すと元の発言を聞けます。'], ['書き出し', 'Markdown、PDF、Word。文字起こしは字幕ファイルにも。']],
    },
    compare: {
      h2: 'プランの比較',
      lead: '利用枠は毎月リセットされます。iPhone・Mac・Windows で同じアカウントにログインして使えます。',
      feature: '項目',
      groups: [
        ['クラウド文字起こし', [['毎月', '2 時間', '15 時間', '42 時間'], ['1 回の会議の上限', '1 時間', '2 時間', '4 時間'], ['同時に処理', '1 件', '2 件', '3 件'], ['混雑時の順番', '通常', '優先', '最優先']]],
        ['クラウド要約', [['毎月', '10 回', '200 回', '無制限'], ['モデル', '小さいモデル', '大きいモデル', '大きいモデル']]],
        ['共有', [['容量', '1 GB', '10 GB', '50 GB'], ['期限の上限', '7 日', '30 日', 'なし'], ['公開リンク（ログイン不要で閲覧）', false, true, true]]],
        ...(RECORDS ? [['クラウド記録', [['容量（端末間で同期、ウェブで閲覧）', false, '10 GB', '50 GB']]]] : []),
        ['端末', [['同時にログイン', '2 台', '5 台', '10 台']]],
      ],
    },
    guarantees: {
      h2: '安心して|お試しください',
      items: [
        ['7 日以内なら全額返金', 'ウェブで初めてご契約いただいた場合、お支払いから 7 日以内にメールをいただければ全額返金します。', 'refund'],
        ['いつでも解約', '「マイ・サブスクリプション」から解約でき、期間の終わりまでは今のプランのまま、その後の請求はありません。', null],
        ['安全なお支払い', 'Paddle が販売者として決済、領収書、税金を扱います。カード番号は拾音に届きません。', null],
      ],
      refund: '返金ポリシー',
    },
    app: {
      h2: 'まだ拾音をお持ちでない方へ',
      text: 'パソコン版は無料・オープンソースで、ログインしなくても使えます。文字起こしはパソコン上で行い、議事録はご自身の Claude、ChatGPT、Gemini で作れます。iPhone 版の文字起こしと議事録には拾音クラウドを使います。',
      cta: '拾音をダウンロード',
      iphone: 'iPhone 版を見る',
    },
    faq: {
      h2: 'よくある質問',
      items: [
        ['利用枠を使い切るとどうなりますか？', 'その月のクラウド文字起こしや要約は止まり、翌月にリセットされます。アップグレードすればすぐに枠が増えます。パソコンの拾音なら、ローカルでの文字起こしやご自身のツールでの要約はそのまま使えます。'],
        ['混雑しているときは長く待ちますか？', 'クラウドの文字起こしは順番に処理しますが、有料プランの会議は Free より先に、Pro は Standard より先に処理します。混雑時でも、ご契約の会議が無料の長い順番待ちの後ろに並ぶことはありません。'],
        ['いつでも解約できますか？', 'はい。「マイ・サブスクリプション」で解約すると、期間の終わりまでは今のプランのまま使え、その後は Free に戻り、請求はありません。'],
        ['返金できますか？', 'ウェブで初めてのご契約（月払い・年払いとも）なら、お支払いから 7 日以内にメールをいただければ全額返金します。詳しくは返金ポリシーをご覧ください。'],
        ['録音はクラウドに残りますか？', '残りません。録音は台湾にある私たちのサーバーで文字起こしし、終わると削除します。要約と質問には文字起こしのテキストを送ります。'],
        ['iPhone で購読するのとウェブで購読するのは何が違いますか？', 'iPhone の拾音では Apple アカウントで、App Store の価格（台湾では Standard 月 NT$349・年払い NT$3,490、Pro 月 NT$799・年払い NT$7,990）で購読し、お支払いは Apple が処理します。どこで購読しても、同じアカウントなら iPhone・Mac・Windows で適用されます。'],
        ['領収書はもらえますか？', 'はい。お支払いのたびに Paddle から領収書がメールで届き、「マイ・サブスクリプション」の「お支払いと領収書」でも確認できます。'],
        ['購読しなくても議事録は作れますか？', 'はい。パソコン版なら、ご自身の Claude や ChatGPT のサブスクリプション（Claude Code、Codex 経由）か API キーで議事録を作れます。文字起こしだけにすることもできます。'],
      ],
    },
    enterprise: {
      h2: '会社全体で使い、データを社外に出したくない場合は',
      text: '企業向けは自社のマシンに拾音サーバーを設置します。文字起こしと議事録を社内で行い、同僚と会議を共有できます。',
      cta: '企業向けの説明を見る',
    },
  },
};

const LOCALE = { zh: 'zh-TW', en: 'en-US', ja: 'ja-JP' };

// 額度畫成聲音：一根是一小時（會員頁的方案卡、用量也用這條，cloud.ts）
export const WAVE = [.42, .7, 1, .58, .84, .36, .66, .94, .5, .76, .4, .88, .62, 1, .48, .72, .34, .8, .56, .92];
export const planWave = (hours) => `<div class="plan-wave" aria-hidden="true">${Array.from({ length: hours }, (_, i) => `<i style="--h:${WAVE[i % WAVE.length]}"></i>`).join('')}</div>`;

/**
 * 方案頁的主體（不含頁首頁尾，主線用 layout 包起來）。
 * escape：pages.mjs 的跳脫；hrefs：這個語言的網址（download、iphone、enterprise、refund、signin、checkout、redeem；
 * 沒有產生雲端網頁時 signin、checkout、redeem 是 null，按鈕改到 iPhone 頁、不放兌換碼）；devices：三台裝置擺在一起的圖
 */
export function pricingBody(lang, { escape, hrefs, devices }) {
  const t = pricing[lang];
  const number = (n) => new Intl.NumberFormat(LOCALE[lang]).format(n);
  const money = (n) => `NT$${number(n)}`;
  const checkout = (id, interval) => `${hrefs.checkout}?plan=${id}&interval=${interval}`;
  // 沒有產生雲端網頁（本機的建置）：付費方案不放按鈕（官網的價格連到 App Store 會對不上），留看不見的佔位對齊
  const space = '<span class="plan-cta plan-cta-space" aria-hidden="true">&nbsp;</span>';
  const hours = { free: FREE_HOURS, ...HOURS };
  const card = (id) => {
    const p = t.plans[id];
    const price = PRICES[id];
    const top = `<div class="plan-head"><h3 class="plan-name">${title(id)}</h3>${id === FEATURED ? `<span class="plan-flag plan-rec">${t.flag}</span>` : ''}<span class="plan-flag plan-you">${t.hours.you}</span></div>
    <p class="plan-fit">${ph(p.fit)}</p>`;
    // 中日文的數字和單位中間換成不換行的空格（plans.css 只讓它在標點斷行）
    const points = `${planWave(hours[id])}
    <ul class="plan-points">${p.points.map((x) => `<li>${lang === 'en' ? x : ph(x.replace(/ /g, '&nbsp;'))}</li>`).join('')}</ul>`;
    if (!price) return `<article class="plan-card" data-plan="${id}">
    ${top}
    <div class="plan-price"><p class="plan-tag">&nbsp;</p><p class="plan-amount"><b>${p.price}</b></p><p class="plan-after">${ph(p.after)}</p></div>
    <a class="plan-cta" href="${escape(hrefs.signin ?? hrefs.iphone)}">${p.cta}</a>
    <p class="plan-unit"></p>
    ${points}
  </article>`;
    return `<article class="plan-card${id === FEATURED ? ' featured' : ''}" data-plan="${id}">
    ${top}
    <div class="plan-price" data-for="month"><p class="plan-tag">${t.intro}</p><p class="plan-amount"><b>${money(price.intro)}</b><s>${money(price.month)}</s></p><p class="plan-after">${fmt(t.afterIntro, { amount: number(price.month) })}</p></div>
    <div class="plan-price" data-for="year"><p class="plan-tag">${t.billing.save}</p><p class="plan-amount"><b>${money(price.year)}</b><small>${t.perYear}</small></p><p class="plan-after">${fmt(t.yearAfter, { monthly: number(Math.round(price.year / 12)) })}</p></div>
    ${hrefs.checkout ? `<a class="plan-cta" data-for="month" href="${escape(checkout(id, 'month'))}">${fmt(t.ctaIntro, { intro: number(price.intro) })}</a>
    <a class="plan-cta" data-for="year" href="${escape(checkout(id, 'year'))}">${t.ctaYear}</a>` : space}
    <p class="plan-unit" data-for="month">${fmt(t.unit, { n: perHour(id, 'month') })}</p>
    <p class="plan-unit" data-for="year">${fmt(t.unit, { n: perHour(id, 'year') })}</p>
    ${points}
  </article>`;
  };
  const table = compareTable(lang, { feature: t.compare.feature, groups: t.compare.groups,
    plans: PLANS.map((id) => [title(id), PRICES[id] ? `${money(PRICES[id].month)}${t.perMonth}` : t.plans.free.price]) });
  return `<section class="mast pr-mast">
  <h1 class="mast-big">${big(t.h1)}</h1>
  <p class="mast-lead">${ph(t.lead)}</p>
</section>

<section class="pr-plans plans-wrap" id="cloud">
  <div class="pr-pick">
    <fieldset class="pr-fit">
      <legend>${t.hours.q}</legend>
      <div class="seg pr-fit-options">
${['free', 'standard', 'pro', 'more'].map((value, i) => `        <input type="radio" name="hours" id="fit-${value}" value="${value}"><label for="fit-${value}">${t.hours.options[i]}</label>`).join('\n')}
      </div>
    </fieldset>
    <div class="billing" role="radiogroup" aria-label="${t.billing.label}">
      <div class="seg billing-switch">
        <input type="radio" name="billing" id="bill-month" value="month" checked><label for="bill-month">${t.billing.month}</label>
        <input type="radio" name="billing" id="bill-year" value="year"><label for="bill-year">${t.billing.year}<span class="billing-save">${t.billing.save}</span></label>
      </div>
    </div>
  </div>
  <p class="pr-fit-note" data-fit="free">${ph(t.hours.free)}</p>
  <p class="pr-fit-note" data-fit="more">${ph(t.hours.more)}</p>
  <div class="plan-grid">
  ${PLANS.map(card).join('\n  ')}
  </div>
  <p class="plan-assure">${ph(t.assure)}${hrefs.redeem ? `<span class="plan-redeem"><a href="${escape(hrefs.redeem)}">${t.redeem}</a></span>` : ''}</p>
</section>

<section class="pr-every">
  <h2>${big(t.every.h2)}</h2>
  <p class="under">${ph(t.every.lead)}</p>
  <div class="pr-devices wall-gold-1" aria-hidden="true">${devices}</div>
  <ul>${t.every.items.map(([name, text]) => `<li><h3>${name}</h3><p>${ph(text)}</p></li>`).join('')}</ul>
</section>

<section class="pr-compare" id="compare">
  <h2>${t.compare.h2}</h2>
  <p class="under">${ph(t.compare.lead)}</p>
  ${table}
</section>

<section class="pr-guarantees">
  <h2>${big(t.guarantees.h2)}</h2>
  <ul>${t.guarantees.items.map(([name, text, link]) => `<li><h3>${name}</h3><p>${ph(text)}</p>${link ? `<p><a href="${escape(hrefs[link])}">${t.guarantees.refund}</a></p>` : ''}</li>`).join('')}</ul>
</section>

${questions(t.faq.h2, t.faq.items)}

<section class="pr-ends">
  <div><h2>${t.app.h2}</h2><p>${ph(t.app.text)}</p><p class="pr-go"><a class="download" href="${escape(hrefs.download)}">${t.app.cta}</a><a href="${escape(hrefs.iphone)}">${t.app.iphone}</a></p></div>
  <div><h2>${ph(t.enterprise.h2)}</h2><p>${ph(t.enterprise.text)}</p><p class="pr-go"><a href="${escape(hrefs.enterprise)}">${t.enterprise.cta}</a></p></div>
</section>`;
}
