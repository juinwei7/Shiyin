// 首頁的版面（docs/website.md §29）：一台筆電（剛錄完、紀錄寫好了）→ 一條聲音（那一句、誰說的、五件事）→ 開會時的幾張圖 →
// 中英夾雜 → 用自己的整理工具 → 隱私 → 影片 → 還有這些 → 下載 → 常見問題。
// 文字在 home-text.mjs，共用的零件在 look.mjs；頁首、頁尾、下載的網址這些由 pages.mjs 帶進來

import { esc, ph, phrases, plain, big, time, PLAY, WIFI, first, gallery, half, mixedArt, toolsArt, keep, transcribing, also, questions } from './look.mjs';

// 一條聲音（§29.3）：同一條波形在中間，三段輪流換上面的字和下面的紀錄（home.ts 照捲動換、播）。沒有 script 時三段字直接排下來
// 波形和暫停寫在三段前面：用鍵盤一進來就按得到暫停，畫面上的位置由 home.css 排
function sound(t) {
  const row = ([text, at, who, say]) => `<li><button type="button" data-at="${at}"${who != null ? ` data-who="${who}"` : ''}${say ? ` data-say="${plain(say)}"` : ''}><span>${phrases(text)}</span><time>${time(at)}</time></button></li>`;
  const part = ({ h2, p }, strip, paper) => `<div class="snd-part">
<div class="snd-head"><h2>${big(h2)}</h2><p>${ph(p)}</p></div>
<!--stage--><div class="snd-strip">${strip}</div>
<div class="snd-paper">${paper}</div><!--/stage-->
</div>`;
  const { items } = t.topics;
  const band = ([name, at, , short, label = name], i) => `<button type="button" class="tp-${i + 1}" aria-label="${esc(name)}" data-topic="${i}" data-at="${at}" style="flex-grow:${((items[i + 1]?.[1] ?? t.length) - at).toFixed(0)}"><span>${esc(label)}</span><span>${esc(short)}</span></button>`;
  return `<section class="snd" id="how">
<div class="snd-scene">
<!--stage--><div class="snd-wave" data-length="${t.length}" data-seg="${JSON.stringify(t.seg)}" data-people="${esc(JSON.stringify(t.people))}"><canvas aria-hidden="true"></canvas><button type="button" class="snd-stop" data-play="${t.play}" aria-label="${t.pause}"><svg viewBox="0 0 16 16" fill="currentColor" aria-hidden="true"><path class="i-pause" d="M4.4 3h2.4v10H4.4zM9.2 3h2.4v10H9.2z"/><path class="i-play" d="M4.6 2.6v10.8L13.2 8z"/></svg></button></div><!--/stage-->
${part(t.find, '<p class="snd-say" aria-hidden="true"></p>', `<h3>${t.find.head}</h3><ul>${t.find.rows.map(row).join('')}</ul>`)}
${part(t.who, `<ul class="snd-people">${t.people.map((n, i) => `<li class="who-${i + 1}"><i></i>${esc(n)}</li>`).join('')}</ul>`,
    `<h3>${t.who.head}</h3><ul class="snd-lines">${t.who.rows.map(([text, at, who]) => `<li><button type="button" data-at="${at}" data-who="${who}"><time>${time(at)}</time><b class="who-${who + 1}">${esc(t.people[who])}</b><span>${phrases(text)}</span></button></li>`).join('')}</ul>`)}
${part(t.topics, `<div class="snd-bands">${items.map(band).join('')}</div>`,
    items.map(([name, , points], i) => `<div data-points="${i}"><h3>${esc(name)}</h3><ul>${points.map(row).join('')}</ul></div>`).join(''))}
</div>
</section>`;
}

// 隱私的圖：螢幕的右上角，網路關著、拾音還在轉錄
const macCorner = (a) => `<div class="corner-bar"><span class="cb-wifi">${WIFI}</span><span>${a.clock}</span></div>
${transcribing(a)}
<div class="corner-menu"><b>${a.wifi}</b><span class="switch"><i></i></span></div>`;

// 介紹影片：封面是一句話，按了才載入、播放（home.ts）；沒有 JavaScript 時是一般的播放器，那時才用得到影片的畫面當底
function film(t, { src, poster, label, seconds }) {
  return `<section class="film" id="video">
<div class="film-box">
<video controls preload="none" playsinline width="1920" height="1080" aria-label="${esc(label)}"><source src="${src}" type="video/mp4"></video>
<noscript><style>.film video { background: url(${poster}) center / cover; }</style></noscript>
<button type="button" class="film-cover wall-gold-2" hidden><span class="film-say">${big(t.say)}</span><span class="film-go">${PLAY}${t.play(seconds)}</span></button>
</div>
</section>`;
}

/** 首頁 <main> 裡的內容；p 是 pages.mjs 帶進來的：下載卡片、示範、連結這些 */
export function homeBody(t, p) {
  return `${first({
    big: p.slogan, h1: p.h1, h1Attrs: p.h1Alt, lead: `${ph(p.lead)} <span data-off="iphone">${ph(t.keep)}</span>`,
    go: `<a class="download" href="#download"${p.downloadAlt}>${t.download}</a>${p.others}`, send: p.send, small: p.small, smallAttrs: p.smallAlt,
  }, p.demo)}

${sound(t.sound)}

${gallery(t.gallery, t.art, p.docs)}

${half('half-mixed', t.mixed, p.docs('transcription'), mixedArt(t.mixed, t.sound.people))}

${half('half-tools', t.tools, p.docs('getting-started/summarizer'), toolsArt(t.tools), { flip: true })}

${keep(t.privacy, { art: macCorner(t.privacy.art), ...p.privacy })}

${film(t.film, p.video)}

${also(t.more, p.docs)}

<section class="get-it" id="download">
<h2>${big(t.get.h2)}</h2>
<p class="under">${ph(t.get.lead(p.downloads, p.github))}</p>
${p.platforms}
${p.send}
${p.install}
${p.star}
</section>

${questions(t.faq, p.faq)}${p.guides}`;
}
