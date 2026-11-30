// 企業版的分頁（website.md §18）：公司自己架的拾音伺服器。只寫私人伺服器專案已經做好的功能（公司版的 SR*），
// 不寫拾音雲端、價格、方案；還沒做的（密碼連結、只能看、Microsoft 365 登入）不寫。
// 這裡的 HTML 是自己寫的，會原樣輸出（同 content.mjs）；信箱、圖裡的字經過 escape。

// 內容改了就改這個日期（sitemap、結構化資料的 dateModified）
export const enterpriseUpdated = '2026-11-30';

export const enterprise = {
  zh: {
    title: '拾音企業版｜在公司自己的伺服器轉錄、整理會議',
    description: '在公司自己的主機架一台拾音伺服器：員工照常用 Mac、Windows 的拾音，錄音用公司的顯示卡轉錄，整理用公司選的模型，同事之間可以分享會議。公司詞彙表、Google Workspace 登入、管理後台和稽核紀錄，會議資料不出公司。',
    navLabel: '企業版',
    mailSubject: '拾音企業版洽詢',
    button: '寫信洽詢',
    hero: {
      h1: '讓整間公司用拾音，會議資料不出公司',
      lead: '在公司自己的主機架一台拾音伺服器。員工照常用 Mac、Windows 的拾音，錄音交給公司的顯示卡轉錄，整理用公司選的模型；同事之間可以分享會議，管理者在後台管帳號、看用量。',
      mail: (a) => `或直接寫信到 ${a}`,
    },
    features: [
      {
        id: 'data',
        h2: '錄音、逐字稿都留在公司',
        ps: [
          '伺服器裝在公司自己的 Linux 主機，用 NVIDIA 顯示卡轉錄、分辨說話者：中文、英文可以選 Breeze ASR 25 或 Qwen3-ASR，日文用 Whisper large-v3-turbo，有好幾張顯示卡會自動一起用。錄音轉完就刪，結果傳回員工的電腦後也刪。',
          '整理會議紀錄時，逐字稿送到公司選的模型：機房自架的（vLLM、Ollama…），或公司自己的 OpenAI、Claude、Gemini API。伺服器只轉送，不存內容、不寫進 log；聲紋只留在員工自己的電腦。',
        ],
      },
      {
        id: 'share',
        h2: '把會議分享給同事',
        ps: [
          '在拾音按「分享」，輸入同事的信箱或建立連結。同事可以匯入成自己的一份，或在瀏覽器登入後直接看會議紀錄、逐字稿、聽錄音，不用裝拾音。',
          '連結預設只有公司裡登入的人打得開，可以設期限、隨時停止分享；管理者看得到每一場被打開、下載的紀錄。分享預設關閉，由管理者打開；分享的會議加密存在伺服器，停止分享或到期就刪。',
        ],
      },
      {
        id: 'glossary',
        h2: '公司的詞，每個人的拾音都認得',
        ps: [
          '管理者在後台維護全公司共用的詞：產品名、客戶名、同事的名字、專有名詞，一次貼上很多個也可以。',
          '員工的拾音登入後自動帶入，轉錄、校正逐字稿、整理會議紀錄都會參考，不用每個人各自加。',
        ],
      },
      {
        id: 'signin',
        h2: '用公司帳號登入',
        ps: [
          '員工用公司的 Google Workspace 帳號登入，只有允許的網域進得來，第一次登入就自動建立帳號；也可以用帳號密碼，伺服器寄信讓員工自己設定密碼。',
          '在 Google 停用離職同事的帳號後，最遲 24 小時內伺服器也登不進去；管理者也可以直接停用某個人，或登出某一台電腦。',
        ],
      },
      {
        id: 'admin',
        h2: '一個後台管好全部',
        ps: [
          '網頁後台照工作分類：員工和邀請、用量報表（可以匯出 CSV）、顯示卡的負載、轉錄和整理的設定、稽核紀錄。第一次打開時，五個步驟帶你設定好。',
          '每人每天的用量上限、全公司每月的預算、異常用量的提醒、只讓公司網路和 VPN 連進來，都在後台設定。稽核紀錄不能刪改，有人直接動過資料庫也驗得出來。後台有中文、英文介面。',
        ],
      },
      {
        id: 'apps',
        h2: '員工照常用拾音',
        ps: [
          'Mac、Windows 的拾音都能登入公司的伺服器，用起來跟平常一樣：即時逐字稿、筆記、會議紀錄照舊，轉錄和整理改交給公司的伺服器，筆電不用自己跑這些模型，員工也不用自己的 API key。',
          '管理者在後台複製邀請連結傳給同事，點一下就用拾音打開登入頁；也可以在拾音的「設定 → 帳號」輸入公司的網址。沒登入時，拾音照舊在自己的電腦上做完全部。',
        ],
      },
    ],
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
        ['會議資料會送到拾音嗎？', '不會。伺服器裝在公司自己的主機，錄音、逐字稿、分享的會議都在那台主機上，拾音的開發者拿不到。會連到外面的只有公司自己設定的服務：下載模型（機房不能連外網時可以事先放進去）、Google 登入、寄信，和整理用的模型 API（機房自架的就不出公司）。'],
        ['管理者看得到會議內容嗎？', '看不到。後台只記誰、什麼時候、錄音多長、用了多少 token，不記錄音、逐字稿、提示詞、會議名稱。分享的會議加密存放，後台看得到誰分享給誰、多大、什麼時候到期，看不到標題和內容。'],
        ['整理用哪個模型？', '管理者在後台選一個，全公司共用：機房自架的 OpenAI 相容伺服器（例如 vLLM、Ollama、LM Studio），或 OpenAI、Anthropic（Claude）、Gemini 的 API。員工在拾音的整理工具選「公司」就好。'],
        ['跟免費下載的拾音有什麼不同？', '拾音本身免費、開源，一個人在自己的電腦上就能錄音、轉錄、整理。企業版多了一台全公司共用的伺服器：用公司的顯示卡轉錄、公司統一的整理模型、公司詞彙表、同事之間分享會議、管理後台和稽核紀錄。員工沒登入時，拾音跟平常一樣。'],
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
    },
    alt: {
      hero: '示意圖：公司裡的 Mac、Windows 電腦連到公司自己的拾音伺服器',
      data: '示意圖：錄音交給公司的顯示卡轉成逐字稿，錄音轉完就刪',
      share: '示意圖：分享會議給同事，連結只有公司裡登入的人打得開、30 天到期',
      glossary: '示意圖：公司詞彙表自動帶到每個人的拾音',
      signin: '示意圖：用 Google Workspace 或帳號密碼登入',
      admin: '示意圖：管理後台的用量頁',
      apps: '示意圖：Mac 和 Windows 的拾音都登入了公司的伺服器',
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
      lead: 'Run a Shiyin server on your company’s own machine. Employees keep using Shiyin on Mac and Windows; recordings are transcribed on your GPUs and summarized with the model your company picks. Colleagues can share meetings, and admins manage accounts and usage from a web console.',
      mail: (a) => `Or write to ${a}`,
    },
    features: [
      {
        id: 'data',
        h2: 'Recordings and transcripts stay in your company',
        ps: [
          'The server runs on your own Linux machine and transcribes on NVIDIA GPUs, telling speakers apart: Breeze ASR 25 or Qwen3-ASR for Chinese and English, Whisper large-v3-turbo for Japanese. Multiple GPUs are used automatically. Audio is deleted as soon as it’s transcribed, and results are deleted once they reach the employee’s computer.',
          'For meeting notes, transcripts go to the model your company picks: one you host yourself (vLLM, Ollama…) or your own OpenAI, Claude or Gemini API. The server only relays requests, storing and logging nothing. Voiceprints never leave employees’ computers.',
        ],
      },
      {
        id: 'share',
        h2: 'Share meetings with colleagues',
        ps: [
          'Click “Share” in Shiyin and enter a colleague’s email or create a link. They can import their own copy, or sign in from a browser to read the notes and transcript and play the recording, no app needed.',
          'By default, links open only for people signed in at your company. Set an expiry or stop sharing anytime; admins can see when each meeting was opened or downloaded. Sharing stays off until an admin turns it on, and shared meetings are stored encrypted and deleted when sharing stops or expires.',
        ],
      },
      {
        id: 'glossary',
        h2: 'Your company’s words, recognized by everyone',
        ps: [
          'Admins keep one glossary for the whole company: product names, clients, colleagues’ names, jargon. Paste in many at once.',
          'Every employee’s Shiyin picks it up after signing in and uses it for transcription, transcript correction and meeting notes. Nobody has to add the words themselves.',
        ],
      },
      {
        id: 'signin',
        h2: 'Sign in with company accounts',
        ps: [
          'Employees sign in with their Google Workspace account. Only your allowed domains get in, and accounts are created on first sign-in. Email and password sign-in works too: the server emails each employee a link to set their own password.',
          'Once you disable a departed colleague’s Google account, they lose access to the server within 24 hours. Admins can also disable a person or sign out a single computer.',
        ],
      },
      {
        id: 'admin',
        h2: 'One console for everything',
        ps: [
          'The web console is organized by task: people and invitations, usage reports (exportable as CSV), GPU load, transcription and summarizer settings, and the audit log. The first time you open it, five steps walk you through setup.',
          'Set per-person daily limits, a monthly company budget, alerts for unusual usage, and allow connections only from your office network or VPN. The audit log can’t be edited or deleted, and verification shows if anyone tampered with the database. The console is available in English and Chinese.',
        ],
      },
      {
        id: 'apps',
        h2: 'Employees keep using Shiyin',
        ps: [
          'Shiyin on Mac and Windows both sign in to your company server and work just like before: live transcripts, notes and meeting notes stay the same, while transcription and summaries run on the company server, so laptops don’t have to run those models and nobody needs their own API key.',
          'Admins copy an invitation link from the console and send it to colleagues; one click opens the sign-in page in Shiyin. Or enter the company address under Settings → Account. Without signing in, Shiyin does everything on the employee’s own computer as usual.',
        ],
      },
    ],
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
        ['Is any meeting data sent to Shiyin?', 'No. The server runs on your own machine, and recordings, transcripts and shared meetings stay there, out of reach of Shiyin’s developer. The only outside connections are services you set up yourself: model downloads (or place the models in advance if the machine is offline), Google sign-in, email, and the summarizer model’s API (a self-hosted model stays in-house).'],
        ['Can admins see meeting content?', 'No. The console records who, when, how long the recording was and how many tokens were used, never audio, transcripts, prompts or meeting titles. Shared meetings are stored encrypted: admins see who shared with whom, the size and the expiry date, but not the title or content.'],
        ['Which model writes the meeting notes?', 'An admin picks one for the whole company in the console: a self-hosted OpenAI-compatible server (such as vLLM, Ollama or LM Studio) or the OpenAI, Anthropic (Claude) or Gemini API. Employees just choose “Company” as their summarizer in Shiyin.'],
        ['How is this different from the free Shiyin?', 'Shiyin itself is free and open source: one person can record, transcribe and summarize on their own computer. The enterprise edition adds a server shared by the whole company: transcription on your GPUs, one company summarizer, a company glossary, meeting sharing between colleagues, and an admin console with audit log. Employees who don’t sign in use Shiyin as usual.'],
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
    },
    alt: {
      hero: 'Illustration: Macs and Windows PCs in a company connected to the company’s own Shiyin server',
      data: 'Illustration: a recording is transcribed on the company’s GPUs, and the audio is deleted afterwards',
      share: 'Illustration: a meeting shared with colleagues through a link only people signed in at the company can open, expiring in 30 days',
      glossary: 'Illustration: the company glossary reaching every employee’s Shiyin',
      signin: 'Illustration: signing in with Google Workspace or email and password',
      admin: 'Illustration: the usage page of the admin console',
      apps: 'Illustration: Shiyin on a Mac and on a Windows PC, both signed in to the company server',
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
      lead: '自社のマシンに拾音サーバーを設置します。社員はいつもどおり Mac や Windows の拾音を使い、録音は社内の GPU で文字起こしされ、会社が選んだモデルでまとめられます。同僚同士で会議を共有でき、管理者は管理画面でアカウントと利用量を管理できます。',
      mail: (a) => `または ${a} まで直接メールでどうぞ`,
    },
    features: [
      {
        id: 'data',
        h2: '録音も文字起こしも社内に',
        ps: [
          'サーバーは自社の Linux マシンで動き、NVIDIA の GPU で話者を分けながら文字起こしします。中国語・英語は Breeze ASR 25 か Qwen3-ASR、日本語は Whisper large-v3-turbo を使い、GPU が複数あれば自動ですべて使います。録音は文字起こしが終わると削除され、結果も社員の PC に届いたら削除されます。',
          '議事録をまとめるときは、文字起こしが会社の選んだモデルに送られます。社内で動かすモデル（vLLM、Ollama など）か、会社の OpenAI、Claude、Gemini の API です。サーバーは中継するだけで、内容を保存せず、ログにも残しません。声紋は社員の PC にだけ残ります。',
        ],
      },
      {
        id: 'share',
        h2: '会議を同僚と共有',
        ps: [
          '拾音で「Share」を押し、同僚のメールアドレスを入れるかリンクを作ります。受け取った人は自分の拾音に取り込むことも、ブラウザでサインインして議事録や文字起こしを読み、録音を聞くこともできます。拾音を入れていなくてもかまいません。',
          'リンクは初期設定では社内でサインインした人だけが開けます。期限を決めたり、いつでも共有を止めたりでき、管理者は会議ごとに開かれた・ダウンロードされた記録を確認できます。共有は管理者がオンにするまで使えず、共有した会議は暗号化して保存され、共有を止めるか期限が切れると削除されます。',
        ],
      },
      {
        id: 'glossary',
        h2: '社内の言葉を、全員の拾音が覚える',
        ps: [
          '会社全体の用語集を管理者が管理画面で管理します。製品名、顧客名、同僚の名前、専門用語など、まとめて貼り付けることもできます。',
          '社員の拾音はサインインすると自動で取り込み、文字起こし、文字起こしの校正、議事録のまとめに使います。一人ずつ登録する必要はありません。',
        ],
      },
      {
        id: 'signin',
        h2: '会社のアカウントでサインイン',
        ps: [
          '社員は会社の Google Workspace アカウントでサインインします。許可したドメインの人だけが入れて、初めてのサインインでアカウントが作られます。メールアドレスとパスワードでも使え、サーバーから届くメールで社員が自分でパスワードを設定します。',
          '退職した人の Google アカウントを停止すると、遅くとも 24 時間以内にサーバーにも入れなくなります。管理者が特定の人を停止したり、特定の PC だけサインアウトさせたりもできます。',
        ],
      },
      {
        id: 'admin',
        h2: 'ひとつの管理画面ですべて',
        ps: [
          '管理画面は作業ごとに分かれています。ユーザーと招待、利用量レポート（CSV で書き出し可）、GPU の負荷、文字起こしとまとめの設定、監査ログ。初めて開いたときは 5 つのステップで設定を案内します。',
          '一人あたりの 1 日の上限、会社全体の月の予算、異常な利用の通知、社内ネットワークや VPN からだけ接続できるようにする設定も管理画面でできます。監査ログは削除・変更できず、データベースを直接書き換えても検証で分かります。管理画面は英語と中国語です。',
        ],
      },
      {
        id: 'apps',
        h2: '社員はいつもどおり拾音を使うだけ',
        ps: [
          'Mac 版も Windows 版も会社のサーバーにサインインでき、使い方は変わりません。リアルタイムの文字起こし、メモ、議事録はそのままで、文字起こしとまとめを会社のサーバーが受け持つので、ノート PC でそのモデルを動かす必要も、自分の API キーも要りません。',
          '管理者が管理画面から招待リンクをコピーして同僚に送れば、クリックひとつで拾音にサインイン画面が開きます。拾音の 設定 → Account で会社のアドレスを入れることもできます。サインインしなければ、拾音はこれまでどおり自分の PC ですべて処理します。',
        ],
      },
    ],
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
        ['会議のデータが拾音に送られることはありますか？', 'ありません。サーバーは自社のマシンで動き、録音、文字起こし、共有した会議はそのマシンの中にあって、拾音の開発者は見られません。外部に接続するのは自社で設定したサービスだけです：モデルのダウンロード（インターネットにつながらない環境では事前に配置できます）、Google のサインイン、メール送信、まとめに使うモデルの API（社内で動かすモデルなら社外に出ません）。'],
        ['管理者は会議の内容を見られますか？', '見られません。管理画面に残るのは、誰が、いつ、どれくらいの長さの録音を、何トークン使ったかだけで、録音、文字起こし、プロンプト、会議名は記録しません。共有した会議は暗号化して保存され、管理者に見えるのは誰が誰に共有したか、サイズ、期限だけで、タイトルや内容は見えません。'],
        ['まとめにはどのモデルを使いますか？', '管理者が管理画面で、会社全体で使うモデルをひとつ選びます。社内で動かす OpenAI 互換のサーバー（vLLM、Ollama、LM Studio など）か、OpenAI、Anthropic（Claude）、Gemini の API です。社員は拾音のまとめツールで「Company」を選ぶだけです。'],
        ['無料の拾音とは何が違いますか？', '拾音そのものは無料のオープンソースで、ひとりでも自分の PC で録音、文字起こし、まとめができます。企業向けでは会社全体で使うサーバーが加わります：社内の GPU での文字起こし、会社共通のまとめモデル、社内の用語集、同僚同士の会議共有、管理画面と監査ログ。サインインしない社員はこれまでどおり使えます。'],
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
    },
    alt: {
      hero: 'イラスト：社内の Mac と Windows の PC が、自社の拾音サーバーにつながっている',
      data: 'イラスト：録音が社内の GPU で文字起こしされ、録音は終わると削除される',
      share: 'イラスト：社内でサインインした人だけが開ける、30 日で期限が切れるリンクで会議を同僚と共有する',
      glossary: 'イラスト：社内の用語集が社員それぞれの拾音に届く',
      signin: 'イラスト：Google Workspace かメールとパスワードでサインインする',
      admin: 'イラスト：管理画面の利用量のページ',
      apps: 'イラスト：Mac と Windows の拾音がどちらも会社のサーバーにサインインしている',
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
  // 第一段功能的圖放左邊，跟首屏（圖在右邊）錯開
  const features = t.features.map((f, i) => `<section class="split${i % 2 === 0 ? ' split-reverse' : ''}" id="${f.id}" data-reveal>
  <div class="split-text">
    <h2>${f.h2}</h2>
${f.ps.map((p) => `    <p>${p}</p>`).join('\n')}
  </div>
  <div class="split-media">${art(f.id)}</div>
</section>`).join('\n\n');

  return `<section class="split split-hero" data-reveal>
  <div class="split-text">
    <h1>${t.hero.h1}</h1>
    <p class="lead">${t.hero.lead}</p>
    <div class="actions">${button}</div>
    <small>${t.hero.mail(address)}</small>
  </div>
  <div class="split-media">${art('hero')}</div>
</section>

${features}

<section class="col part ent-steps" data-reveal>
  <h2>${t.steps.h2}</h2>
  <ol class="steps-list">
${t.steps.items.map(([h, p]) => `    <li><h3>${h}</h3><p>${p}</p></li>`).join('\n')}
  </ol>
</section>

<section class="col part faq" data-reveal>
  <h2>${t.faq.h2}</h2>
${t.faq.items.map(([q, a]) => `  <details><summary>${q}</summary><p>${a}</p></details>`).join('\n')}
</section>

<section class="col part ent-cta" data-reveal>
  <h2>${t.cta.h2}</h2>
  <p>${t.cta.p}</p>
  <div class="actions">${button}</div>
  <p class="ent-mail">${address}</p>
</section>`;
}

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

  // Mac、Windows：筆電和桌機的螢幕上是同一個拾音，角落打勾，下面寫已登入公司的伺服器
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
      + label(412, 282, 'Windows', { size: 16, anchor: 'middle' })
      + rect(px, 312, pill, 38, 19, C.tint) + check(px + 26, 331, 9, true)
      + label(px + 42, 336, escape(a.signedIn), { size: 15, weight: 700, style: C.accent }));
  },
};
