// Windows 版的頁面（docs/website.md §16、§29.9）：文字和版面。下載、需求、常見問題的字在 content.mjs 的 windowsPage；
// 跟首頁一樣的幾段（詞彙、整理工具、還有這些）直接用 home-text.mjs。Windows 版沒有即時翻譯和字幕視窗，這一頁不放

import { H } from './home-text.mjs';
import { esc, big, ph, first, laptop, gallery, half, mixedArt, toolsArt, keep, transcribing, also, questions } from './look.mjs';

const T = {
  zh: {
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
  const t = T[lang], h = H[lang];
  const tile = (art) => h.gallery.tiles.find((x) => x.art === art);
  // 心智圖：截圖是 Mac 的視窗，這裡只放裡面的圖
  const tiles = [tile('people'), { ...tile('mindmap'), wall: '', cls: 'map-only' }, tile('confirm'), tile('ask')];
  return `${first(p.mast, `<div class="lap-stage">${laptop(`<div class="desk">${p.shot}</div>${taskbar(t.desk)}`, { windows: true, wall: 'wall-pearl' })}</div>`)}

${race(t.speed, p.docs('reference/windows'))}

${half('half-tray', t.tray, p.docs('recording'), trayArt(t.tray, t.desk))}

${gallery({ ...h.gallery, lead: t.lead, tiles }, h.art, p.docs)}

${half('half-tools', h.tools, p.docs('getting-started/summarizer'), toolsArt(h.tools), { flip: true })}

${half('half-mixed', h.mixed, p.docs('transcription'), mixedArt(h.mixed, h.sound.people))}

${keep(h.privacy, { cls: 'keep-windows', flip: true, art: corner({ ...h.privacy.art, here: t.here }, t.desk), ...p.privacy })}

${also(h.more, p.docs)}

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
