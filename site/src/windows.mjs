// Windows 版的頁面（docs/website.md §16、§29.9）：文字和版面。下載、需求、常見問題的字在 content.mjs 的 windowsPage；
// 圖跟首頁用同一份（home-text.mjs），旁邊的字寫 Windows 自己的（own，§31）。Windows 版沒有即時翻譯和字幕視窗，這一頁不放

import { H } from './home-text.mjs';
import { esc, big, ph, first, laptop, gallery, half, mixedArt, toolsArt, keep, transcribing, also, questions } from './look.mjs';

const T = {
  zh: {
    // 跟首頁同一種圖，字寫 Windows 自己的（§31）：兩頁的內文不能一樣
    own: {
      gallery: { h2: '你負責講，拾音負責記。', tiles: {
        people: { b: '參與者名單不會多一個人。', p: 'Zoom、Meet、Teams 播出來的聲音，直接從 Windows 錄下來。' },
        mindmap: { b: '整場會議攤成一張圖。', p: '從中間往外看議題、決議和待辦，點哪一個，就播哪一段。' },
        confirm: { b: '沒聽清楚的，列出來問你。', p: '拿不定的人名和日期等你選，選完紀錄跟著改好。' },
        ask: { b: '忘了怎麼決定的，問就好。', p: '問一場或全部會議都行，答案後面是當時的原話和時間。' },
      } },
      tools: { h2: '整理交給|你在用的 AI。', p: ['登入 Codex 或 Claude Code，拾音就用你的帳號整理。', '有顯示卡的電腦，也可以裝 Ollama 或 LM Studio，整理也留在這台。'] },
      mixed: { h2: '講到一半換英文，|也跟得上。', p: ['錄音中先給你即時逐字稿，停止後再把整場重新轉一次，換成比較準的正式版。', '客戶、產品的名字先放進詞彙表，比較不會寫錯。'] },
      privacy: {
        h2: '網路關掉，|照樣轉錄。', lead: '逐字稿和誰說了哪一句，都是這台電腦自己算出來的。',
        local: ['留在這台電腦', '錄音、逐字稿、認得的聲音和每一場會議，都在你的 Windows 使用者資料夾裡。解除安裝也不會刪掉。'],
        sent: ['按了整理或提問才送', '逐字稿的文字、筆記、詞彙表、參考文件的文字、會議標題和日期，還有你截的圖。收到的只有你選的那個整理工具。'],
      },
      more: { h2: '在 Windows 上', items: [
        ['不用切視窗', '在其他程式裡按 Ctrl+Alt+Shift+R，|就開始或停止錄音。', 'reference/shortcuts'],
        ['拔耳機也接著錄', '錄的是 Windows 預設的輸出裝置，|換了就跟著換。', 'reference/windows-differences'],
        ['不用系統管理員', '裝在你自己的帳號底下，|幾秒就好。', 'reference/windows'],
        ['新版自己下載', '在背景下載好，|關掉再打開就換成新版。', 'reference/windows'],
        ['ARM 的電腦', 'Snapdragon 有自己的安裝檔，|轉錄用 CPU。', 'reference/windows'],
        ['跟 Mac 互通', '整場會議存成一個檔案，|到另一邊打開就能接著看。', 'organize/export'],
        ['API key 放得安全', '存在 Windows 的認證管理員，|不寫進設定檔。', 'reference/windows-differences'],
        ['掃描的文件也能讀', '參考文件是照片或掃描檔，|用 Windows 的文字辨識讀。', 'reference/windows-differences'],
        ['跟 Mac 版差在哪', '沒有即時翻譯、字幕視窗|和 iCloud 同步。', 'reference/windows-differences'],
      ] },
    },
    desk: { clock: '下午 2:21', date: '2026/10/19' },
    // 真的量過的數字（design-windows §8）：40 分鐘的會議，同一台桌機
    speed: {
      h2: '40 分鐘的會議，|8 分鐘轉完。', p: '有顯示卡就自動用上，沒有也能轉。',
      rows: [['這場會議', 40, '40 分鐘'], ['用 RTX 3060 轉錄', 8, '約 8 分鐘'], ['同一台，只用 CPU', 30, '約 30 分鐘']],
      cols: [
        ['NVIDIA', '顯示記憶體 4 GB 以上最好，驅動要 527 版以後。'],
        ['AMD、Intel', 'AMD 含內顯都直接用。Intel 會先比過一次，真的比較快才用。'],
        ['只用 CPU', '筆電可能比會議還久。等不及就改成「快速辨識」，快很多，沒那麼準。'],
      ],
      more: '哪一種電腦跑多快',
    },
    tray: {
      h2: '視窗關了，|還在錄。', p: ['拾音留在工作列右下角，錄音和轉錄都不會中斷。', '在圖示上按右鍵，可以暫停、停止，或設定幾點自動停。'], more: '錄音的細節',
      // 系統匣的選單（Program.cs 的 TrayMenu）：'-' 是分隔線，'~' 開頭是不能按的
      menu: ['~錄音中 12:47', '暫停', '暫停麥克風', '停止', '>定時停止', '-', '~目前沒有進行中的工作', '-', '打開拾音', '使用說明', '關於拾音', '設定', '結束拾音'],
    },
    lead: '錄音、確認、找答案，拾音在旁邊做。',
    here: '在這台電腦上轉錄',
    smart: ['先按「其他資訊」', '再按「仍要執行」'],
  },
  en: {
    own: {
      gallery: { h2: 'You talk. Shiyin writes it down.', tiles: {
        people: { b: 'Nobody extra on the guest list.', p: ' Whatever Zoom, Meet or Teams plays is recorded straight from Windows.' },
        mindmap: { b: 'One picture of the whole hour.', p: ' Topics, decisions and to-dos branch out from the middle. Click one to play that moment.' },
        confirm: { b: 'Unclear words come back as questions.', p: ' Choose the right name or date, and every mention in the notes is corrected.' },
        ask: { b: 'Forgot why you decided that?', p: ' Ask one meeting or all of them. Each answer quotes what was said, with the time.' },
      } },
      tools: { h2: 'Bring the AI |you’re signed in to.', p: ['Sign in to Codex or Claude Code, and Shiyin writes the notes with your account.', 'With a good graphics card, Ollama or LM Studio can write them right on this PC.'] },
      mixed: { h2: 'A draft while you talk, |a better one after.', p: ['Live text appears during the meeting. When you stop, Shiyin goes through the whole recording again with a more accurate model.', 'Put client and product names in the glossary first, and fewer of them come out wrong.'] },
      privacy: {
        h2: 'Turn off the Wi‑Fi. |It still transcribes.', lead: 'This PC works out the words, and who said them, by itself.',
        local: ['Kept on this PC', 'Audio, transcripts, known voices and every meeting sit in your Windows user folder. Uninstalling Shiyin doesn’t delete them.'],
        sent: ['Sent when you ask for notes or answers', 'Text from the transcript, your notes, the glossary and reference documents, plus the title, the date and your screenshots. It goes to the one AI you picked.'],
      },
      more: { h2: 'Made for Windows', items: [
        ['No switching windows', 'Press Ctrl+Alt+Shift+R in any app to start or stop recording.', 'reference/shortcuts'],
        ['Unplug your headset', 'Shiyin records the default output device, and follows when it changes.', 'reference/windows-differences'],
        ['No administrator needed', 'It installs in your own account in a few seconds.', 'reference/windows'],
        ['Updates by itself', 'New versions download in the background. Reopen Shiyin to switch.', 'reference/windows'],
        ['Windows on ARM', 'Snapdragon PCs have their own installer and transcribe on the CPU.', 'reference/windows'],
        ['Works with the Mac version', 'Save a whole meeting as one file and open it on the other side.', 'organize/export'],
        ['API keys stored safely', 'They’re kept in Windows Credential Manager, not in a settings file.', 'reference/windows-differences'],
        ['Scanned documents', 'Photos and scans you attach are read with Windows text recognition.', 'reference/windows-differences'],
        ['What the Mac version adds', 'Live translation, the caption window and iCloud sync.', 'reference/windows-differences'],
      ] },
    },
    desk: { clock: '2:21 PM', date: '10/19/2026' },
    speed: {
      h2: 'A 40-minute meeting, |transcribed in 8.', p: 'If you have a graphics card, Shiyin uses it. If you don’t, it still works.',
      rows: [['The meeting', 40, '40 minutes'], ['On an RTX 3060', 8, 'About 8 minutes'], ['Same PC, CPU only', 30, 'About 30 minutes']],
      cols: [
        ['NVIDIA', '4 GB of video memory or more is best, with driver version 527 or later.'],
        ['AMD and Intel', 'AMD graphics are used right away, integrated ones included. With Intel, Shiyin compares first and uses it only if it’s faster.'],
        ['CPU only', 'On a laptop it can take longer than the meeting. In a hurry, switch to Quick recognition: much faster, but less accurate.'],
      ],
      more: 'How fast each kind of PC is',
    },
    tray: {
      h2: 'Close the window. |It keeps recording.', p: ['Shiyin stays at the right end of the taskbar, so recording and transcription carry on.', 'Right-click the icon to pause, stop, or set a time to stop on its own.'], more: 'More about recording',
      menu: ['~Recording 12:47', 'Pause', 'Pause Microphone', 'Stop', '>Stop Timer', '-', '~Nothing in progress', '-', 'Open Shiyin', 'Guide', 'About Shiyin', 'Settings', 'Quit Shiyin'],
    },
    lead: 'Recording, checking, finding answers: Shiyin does it alongside.',
    here: 'Transcribing on this PC',
    smart: ['First click “More info”', 'Then click “Run anyway”'],
  },
  ja: {
    own: {
      gallery: { h2: '話している間に、記録が進む。', tiles: {
        people: { b: '参加者の一覧は、いつものまま。', p: 'Zoom、Meet、Teams から流れる音を、Windows からそのまま録ります。' },
        mindmap: { b: '1時間の会議を、1枚の図に。', p: '中央から議題、決定事項、ToDo へ。クリックした場面が再生されます。' },
        confirm: { b: 'あいまいな言葉は、あとで確認。', p: '人名や日付の候補から選ぶと、議事録の該当箇所が直ります。' },
        ask: { b: '決めた理由を忘れても、聞けば分かる。', p: '1つの会議でも、全部の会議でも。答えには発言と時刻が付きます。' },
      } },
      tools: { h2: '使い慣れた AI に、|そのまま任せる。', p: ['Codex か Claude Code にサインインすると、自分のアカウントで議事録を作ります。', 'グラフィックスカードがあれば、Ollama や LM Studio を使ってこの PC だけでまとめることもできます。'] },
      mixed: { h2: '話している間は速報、|終わったら清書。', p: ['会議中はその場で文字を表示し、停止したあと、より正確なモデルで全体をもう一度文字起こしします。', '取引先や製品の名前は、先に用語集へ。書き間違いが減ります。'] },
      privacy: {
        h2: 'Wi‑Fi を切っても、|文字起こしは続く。', lead: '何を話したか、誰が話したかは、この PC が自分で割り出します。',
        local: ['この PC に置くもの', '音声、文字起こし、覚えた声、これまでの会議は Windows のユーザーフォルダーの中。アンインストールしても消えません。'],
        sent: ['議事録や質問を頼んだときに送るもの', '文字起こし、メモ、用語集、参考資料のテキストと、会議名、日付、スクリーンショット。受け取るのは、自分で選んだ AI だけです。'],
      },
      more: { h2: 'Windows ならでは', items: [
        ['画面を切り替えない', 'ほかのアプリで Ctrl+Alt+Shift+R を押すと、録音を始めたり止めたりできます。', 'reference/shortcuts'],
        ['ヘッドセットを抜いても', '既定の出力デバイスの音を録り、切り替わればそのまま追いかけます。', 'reference/windows-differences'],
        ['管理者権限は不要', '自分のアカウントに、数秒で入ります。', 'reference/windows'],
        ['自動で更新', '新しい版は裏でダウンロード。開き直すと切り替わります。', 'reference/windows'],
        ['ARM の PC', 'Snapdragon には専用のインストーラー。文字起こしは CPU で行います。', 'reference/windows'],
        ['Mac 版とやり取り', '会議を丸ごと1つのファイルに保存し、もう一方で開けます。', 'organize/export'],
        ['API キーの保管', 'Windows の資格情報マネージャーに入れ、設定ファイルには書きません。', 'reference/windows-differences'],
        ['スキャンした資料', '添付した写真やスキャンは、Windows の文字認識で読み取ります。', 'reference/windows-differences'],
        ['Mac 版だけの機能', 'リアルタイム翻訳、字幕ウィンドウ、iCloud 同期です。', 'reference/windows-differences'],
      ] },
    },
    desk: { clock: '14:21', date: '2026/10/19' },
    speed: {
      h2: '40分の会議を、|8分で文字起こし。', p: 'グラフィックスカードがあれば自動で使います。なくても文字起こしできます。',
      rows: [['会議', 40, '40分'], ['RTX 3060 で', 8, '約8分'], ['同じ PC の CPU だけで', 30, '約30分']],
      cols: [
        ['NVIDIA', 'ビデオメモリは 4 GB 以上がおすすめ。ドライバーは 527 以降が必要です。'],
        ['AMD、Intel', 'AMD は内蔵グラフィックスも含めてそのまま使います。Intel は一度比べて、速いときだけ使います。'],
        ['CPU だけ', 'ノート PC では会議より長くかかることも。急ぐときは「Quick recognition」に。ずっと速くなりますが、精度は下がります。'],
      ],
      more: 'PC ごとの速さ',
    },
    tray: {
      h2: 'ウィンドウを閉じても、|録音は続く。', p: ['拾音はタスクバーの右端に残り、録音も文字起こしも止まりません。', 'アイコンを右クリックすると、一時停止、停止、止める時刻の設定ができます。'], more: '録音について詳しく',
      menu: ['~Recording 12:47', 'Pause', 'Pause Microphone', 'Stop', '>Stop Timer', '-', '~Nothing in progress', '-', 'Open Shiyin', 'Guide', 'About Shiyin', 'Settings', 'Quit Shiyin'],
    },
    lead: '録音も確認も検索も、拾音がそばで進めます。',
    here: 'Transcribing on this PC',
    smart: ['まず「詳細情報」', '次に「実行」'],
  },
};

// 工作列：大小照字級縮放（em），筆電裡、右下角的大圖都用這一份
const ICONS = {
  start: '<svg viewBox="0 0 20 20" aria-hidden="true"><path d="M2 2h7.4v7.4H2zM10.6 2H18v7.4h-7.4zM2 10.6h7.4V18H2zM10.6 10.6H18V18h-7.4z" fill="#3E7FC1"/></svg>',
  search: '<svg viewBox="0 0 20 20" fill="none" stroke="currentColor" stroke-width="1.7" stroke-linecap="round" aria-hidden="true"><circle cx="8.6" cy="8.6" r="5.6"/><path d="m13 13 4.4 4.4"/></svg>',
  up: '<svg viewBox="0 0 20 20" fill="none" stroke="currentColor" stroke-width="1.5" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true"><path d="m5 12.5 5-5 5 5"/></svg>',
  wifi: '<svg viewBox="0 0 20 20" fill="none" stroke="currentColor" stroke-width="1.5" stroke-linecap="round" aria-hidden="true"><path d="M2.4 8.2a11 11 0 0 1 15.2 0M5 11.2a7.2 7.2 0 0 1 10 0"/><circle cx="10" cy="14.8" r="1.4" fill="currentColor" stroke="none"/></svg>',
  // 沒有連線
  globe: '<svg viewBox="0 0 20 20" fill="none" stroke="currentColor" stroke-width="1.4" stroke-linecap="round" aria-hidden="true"><path d="M17 8.5A7.3 7.3 0 1 0 8.6 17M2.9 7.4h14M2.9 12.6h6M10 2.7c-2.3 2.2-3.2 4.6-3.2 7.3s.6 4.9 2 6.8M10 2.7c1.7 1.6 2.7 3.5 3.1 5.6"/><circle cx="14.4" cy="14.4" r="3.6"/><path d="m11.9 16.9 5-5"/></svg>',
  volume: '<svg viewBox="0 0 20 20" fill="none" stroke="currentColor" stroke-width="1.5" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true"><path d="M3 7.8v4.4h2.7l3.7 3.3v-11L5.7 7.8zM12.6 7.3a3.8 3.8 0 0 1 0 5.4M14.9 5a7.1 7.1 0 0 1 0 10"/></svg>',
};
const taskbar = (d, { apps = true, offline = false, tray = false } = {}) => `<div class="taskbar" aria-hidden="true">${apps ? `<span class="tk-mid">${ICONS.start}${ICONS.search}<span class="tk-app"><img src="/favicon.png" alt="" width="64" height="64"></span></span>` : ''}<span class="tk-right">${ICONS.up}${tray ? '<span class="tk-tray"><img src="/favicon.png" alt="" width="64" height="64"></span>' : ''}${offline ? ICONS.globe : ICONS.wifi}${ICONS.volume}<span class="tk-clock">${d.clock}<br>${d.date}</span></span></div>`;

// 轉錄要多久（§29.9）：三條聲音一樣的畫法，長度就是時間
function race(t, href) {
  let seed = 7;
  const random = () => (seed = (seed * 16807) % 2147483647) / 2147483647;
  const heights = Array.from({ length: 90 }, (_, i) => Math.round(10 + 46 * Math.abs(Math.sin(i * .55 + 1)) ** .7 * (.45 + .55 * random())));
  const MAX = 40, PITCH = 12;
  const strip = (minutes) => {
    const n = Math.round(minutes / MAX * 1000 / PITCH);
    return `<svg viewBox="0 0 ${n * PITCH} 64" style="--m:${minutes / MAX}" aria-hidden="true"><path d="${heights.slice(0, n).map((h, i) => `M${i * PITCH + 4} ${32 - h / 2}v${h}`).join('')}"/></svg>`;
  };
  return `<section class="race">
<h2>${big(t.h2)}</h2>
<p class="under">${ph(t.p)}</p>
<ul class="race-rows">${t.rows.map(([name, minutes, text], i) => `<li${i === 1 ? ' class="on"' : ''}><span>${name}</span><div>${strip(minutes)}<b>${text}</b></div></li>`).join('')}</ul>
<div class="race-cols">${t.cols.map(([name, text]) => `<div><h3>${name}</h3><p>${ph(text)}</p></div>`).join('')}</div>
<p class="race-more"><a href="${href}">${t.more}</a></p>
</section>`;
}

const trayArt = (t, desk) => `<div class="tray-menu"><ul>${t.menu.map((x) => (x === '-' ? '<li class="sep"></li>' : `<li${x[0] === '~' ? ' class="dim"' : x[0] === '>' ? ' class="sub"' : ''}>${esc(x.replace(/^[~>]/, ''))}</li>`)).join('')}</ul></div>
${taskbar(desk, { apps: false, tray: true })}`;

// 隱私的圖：螢幕的右下角，網路關著、拾音還在轉錄
const corner = (a, desk) => `${transcribing(a, { windows: true })}
<div class="corner-menu"><b>${a.wifi}</b><span class="switch"><i></i></span></div>
${taskbar(desk, { apps: false, offline: true })}`;

/** SmartScreen 擋下來的樣子（§16.3）：兩格簡化的視窗，標出要按的地方 */
export function smartScreen(lang, t, appName) {
  const box = (expanded) => `<div class="ss-box" aria-hidden="true">
  <p class="ss-title">${t.title}</p>
  <p class="ss-body">${t.body}</p>
  ${expanded
    ? `<p class="ss-info">${t.app}${esc(appName)}<br>${t.publisher}</p>
  <p class="ss-buttons"><span class="ss-run mark">${t.run}</span><span>${t.dont}</span></p>`
    : `<p class="ss-more"><span class="mark">${t.more}</span></p>
  <p class="ss-buttons"><span>${t.dont}</span></p>`}
</div>`;
  return `<figure class="smartscreen" aria-label="${esc(t.caption)}">
${T[lang].smart.map((text, i) => `<div>${box(i === 1)}<p class="ss-step">${text}</p></div>`).join('\n')}
</figure>`;
}

/** p：pages.mjs 帶進來的（首屏的按鈕、截圖、下載、常見問題、指南的連結） */
export function windowsBody(lang, p) {
  const t = T[lang], h = H[lang], o = t.own;
  const tile = (art) => ({ ...h.gallery.tiles.find((x) => x.art === art), ...o.gallery.tiles[art] });
  // 心智圖：截圖是 Mac 的視窗，這裡只放裡面的圖
  const tiles = [tile('people'), { ...tile('mindmap'), wall: '', cls: 'map-only' }, tile('confirm'), tile('ask')];
  return `${first(p.mast, `<div class="lap-stage">${laptop(`<div class="desk">${p.shot}</div>${taskbar(t.desk)}`, { windows: true, wall: 'wall-pearl' })}</div>`)}

${race(t.speed, p.docs('reference/windows'))}

${half('half-tray', t.tray, p.docs('recording'), trayArt(t.tray, t.desk))}

${gallery({ ...h.gallery, h2: o.gallery.h2, lead: t.lead, tiles }, h.art, p.docs)}

${half('half-tools', { ...h.tools, ...o.tools }, p.docs('getting-started/summarizer'), toolsArt(h.tools), { flip: true })}

${half('half-mixed', { ...h.mixed, ...o.mixed }, p.docs('transcription'), mixedArt(h.mixed, h.sound.people))}

${keep(o.privacy, { cls: 'keep-windows', flip: true, art: corner({ ...h.privacy.art, here: t.here }, t.desk), ...p.privacy })}

${also(o.more, p.docs)}

<section class="get-it" id="download">
<h2>${big(h.get.h2)}</h2>
<p class="under">${ph(h.get.lead(p.downloads, p.github))}</p>
${p.platforms}
${p.send}
${p.install}
${p.star}
</section>

${questions(h.faq, p.faq)}`;
}
