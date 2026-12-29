// 介紹頁共用的零件（docs/website.md §29.1）：首頁、Windows、iPhone、企業版、方案頁都用這一份，樣式在 look.css。
// 圖都是用 HTML 畫的：假的會議內容用 <!--stage--> 包起來，建置時搬出網頁，不給搜尋引擎（§10.7）

export const esc = (s) => String(s).replace(/[&<>"']/g, (c) => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;' })[c]);

// 斷行的地方：中文照詞斷（look.css 的 word-break: keep-all），「|」是詞和詞之間可以換行的位置，標點後面自己補（Safari 不一定會在那裡斷）。
// 這樣中文裡就只剩空格會斷，短的一段（標點和標點之間）裡中英夾雜的空格不斷，整段一起換行，不會斷成「不用自己的／API key」。
// most 是「短的」有幾個字寬：窄的地方（表格的一格）給小一點，不然整段比一格還寬，會斷在字的中間
const width = (s) => [...s].reduce((w, ch) => w + (ch.charCodeAt(0) > 0x2e7f ? 1 : .55), 0);
export const together = (s, most) => (/[\u3040-\u30ff]/.test(s) ? s : s.split(/(<[^>]*>)/).map((part, i) => (i % 2 ? part
  : part.replace(/[^、，。；：？！|]+/g, (x) => (/[\u4e00-\u9fff]/.test(x) && width(x) <= most ? x.trimEnd().replace(/(?!^) /g, '\u00A0') + x.slice(x.trimEnd().length) : x)))).join(''));
export const ph = (s, most = 15) => together(s, most).replace(/([、，。；？！：])(?=[^」』）|<])/g, '$1|').replaceAll('|', '<wbr>').replace(/(\d) (?=[月日])|([月]) (?=\d)/g, (m) => m.trim() + '\u00A0');
export const phrases = (s) => ph(esc(s));
// 數字和後面的單位、「以上」不分開；系統的名字和版號也是；標點前面只剩一個中文字時跟著前面的英文（「Google Meet 時，」）
const UNIT = /(\d) (?=(?:[秒分時天日月年個場回件台人次倍歲張份則種家支行字頁週つ以]|小時|か月|[GMKT]B\b))/g;
export const units = (s) => s.replace(UNIT, '$1\u00A0').replace(/((?:Windows|macOS|iOS) (?=\d))|([A-Za-z0-9] (?=[\u4e00-\u9fff][，。、；：？！]))/g, (m) => `${m.trimEnd()}\u00A0`);

// 日文：照文節換行。平假名後面接漢字、片假名、英數字的地方大多是下一個文節的開頭；お／ご、兩個動詞合成的（書き出し）、
// 後面只有一個漢字的（〜の中、まとめ役）不斷，英文後面的助詞（ChatGPT の）不跟英文分開。Chrome 自己會（word-break: auto-phrase），Safari 不會
const words = new Intl.Segmenter('ja', { granularity: 'word' });
const STEM = /[\u4e00-\u9fff][ぁ-ん]?[いきぎしちびみりえけげせねべめれ]$/, SECOND = /^[出込換替消付直取切戻継分当扱合返外立足上下続始終入起抜着越掛忘]/;
const TAIL = /^[中間前後方側役用別順毎上下内外時分回件人日月年目個台名本際度点先元等]$/;
const PARTICLE = /^(?:[のをにがはでともやへ]|から|まで|より|です|でも|など|だけ|では|には|とは)$/;
const starts = (a, b, before) => {
  if (/^[\s、。，！？：；・」』）】ー〜～…]/.test(b)) return false;
  if (a === 'を' || /[、。，！？：；・]$/.test(a)) return true;
  if (/^[「『（【]/.test(b)) return !/[\s「『（【]$/.test(a);
  if (!/[ぁ-ん]$/.test(a) || !/^[\u4e00-\u9fff々ァ-ヶA-Za-z0-9]/.test(b)) return false;
  return !(/^(?:お|ご|まとめ)$/.test(a) || TAIL.test(b) || (STEM.test(before.slice(-4)) && SECOND.test(b)));
};
export const bunsetsu = (text, mark) => {
  let out = '', a = '';
  for (const { segment: b } of words.segment(text)) {
    if (PARTICLE.test(b) && /[A-Za-z0-9)%+] $/.test(out)) out = `${out.slice(0, -1)}\u00A0`;
    out += a && starts(a, b, out) ? mark + b : b;
    a = b;
  }
  return out;
};

// 沒有經過 ph 的長句子（常見問題、安裝步驟、圖說…）：整頁做好之後，補上可以換行的位置：中文是標點後面、左括號前面，日文是文節。
// Safari 在 keep-all 時只在空格換行，不補會斷在詞的中間；示範的畫面、程式碼、已經有的不動
const INLINE = /^<(?:a|b|strong|em|code|span)\b/, CLOSED = /<\/(?:a|b|strong|em|code)>$/, ENDED = /[、，。；？！：][」』）]*<\/(?:a|b|strong|em|code)>$/;
const chinese = (s) => s.replace(/([、，。；？！：][」』）]*)(?=[^\s、，。；？！：」』）])/g, '$1<wbr>').replace(/([^\s（「『])(?=[（「『])/g, (m, c, i, whole) => (whole.slice(0, i + 1).endsWith('<wbr>') ? m : `${c}<wbr>`));
export const breaks = (html, lang) => html.replace(/<!--stage-->[\s\S]*?<!--\/stage-->|<(script|style|pre|code|svg|noscript)\b[\s\S]*?<\/\1>|<[^>]*>|[^<]+/g, (part, _, at) => {
  if (part[0] === '<') return part;
  const ahead = html.slice(Math.max(0, at - 14), at), next = html.slice(at + part.length, at + part.length + 17);
  const before = /^[（「『]/.test(part) ? CLOSED.test(ahead) : /^[^\s、，。；？！：」』）]/.test(part) && ENDED.test(ahead);
  // 大標題的標點自己一個 <span class="pu">，前面不能換行
  const after = INLINE.test(next) && next !== '<span class="pu">' && (/[、，。；？！：][」』）]*$/.test(part) || (lang === 'ja' && /[ぁ-ん]$/.test(part)));
  return `${before ? '<wbr>' : ''}${units(lang === 'ja' ? bunsetsu(part, '<wbr>') : chinese(part))}${after ? '<wbr>' : ''}`;
});
// 屬性裡用的：拿掉「|」
export const plain = (s) => esc(s.replaceAll('|', ''));

// 大標題的標點：全形標點左右的空白在大字上太鬆，包起來收窄（look.css 的 .pu）。後面補上可以換行的位置，不然 Safari 會把句號自己擠到下一行
export const big = (s) => ph(s.replace(/([，。、])(?!$)\|?/g, '<span class="pu">$1</span>|').replace(/([，。])$/, '<span class="pu">$1</span>'));

export const time = (s) => `${String(Math.floor(s / 60)).padStart(2, '0')}:${String(Math.floor(s % 60)).padStart(2, '0')}`;
// 頭像裡的字：英文名字用縮寫，中文、日文用第一個字
const initials = (name) => esc(/^[A-Za-z]+ [A-Za-z]/.test(name) ? name.split(' ').slice(0, 2).map((w) => w[0]).join('') : [...name][0]);
const face = (name, i) => `<i class="face f${i}">${initials(name)}</i>`;

export const PLAY = '<svg width="14" height="14" viewBox="0 0 14 14" fill="currentColor" aria-hidden="true"><path d="M3.2 1.7v10.6L12 7z"/></svg>';
const MIC = '<svg viewBox="0 0 16 16" fill="none" stroke="currentColor" stroke-width="1.3" stroke-linecap="round" aria-hidden="true"><rect x="5.9" y="1.6" width="4.2" height="8" rx="2.1"/><path d="M3.6 7.6a4.4 4.4 0 0 0 8.8 0M8 12v2.3"/></svg>';
const CAMERA = '<svg viewBox="0 0 16 16" fill="none" stroke="currentColor" stroke-width="1.3" stroke-linejoin="round" aria-hidden="true"><rect x="1.4" y="4" width="8.8" height="8" rx="1.8"/><path d="m10.2 7.2 4.2-2.4v6.4l-4.2-2.4"/></svg>';
export const WIFI = '<svg viewBox="0 0 20 16" aria-hidden="true"><path d="M10 13.6a1.4 1.4 0 1 0 0-2.8 1.4 1.4 0 0 0 0 2.8zM4.9 8.7a7.3 7.3 0 0 1 10.2 0M2 5.6a11.4 11.4 0 0 1 16 0" fill="none" stroke="currentColor" stroke-width="1.7" stroke-linecap="round"/></svg>';
const CHEVRON = { prev: 'M9 2 2 9l7 7', next: 'm2 2 7 7-7 7' };

/** 第一屏：大字是標語，標題（h1）縮在下面的說明裡（§14.3）。
 *  go：按鈕那一排；send：傳到電腦；small：按鈕下面的小字 */
export const mast = ({ big: slogan, h1, h1Attrs = '', lead, go, send = '', small = '', smallAttrs = '' }) => `<section class="mast">
  <p class="mast-big">${big(slogan).replace(/^([A-Z][^.]+\.) ([A-Z][^.]+\.)$/, '<span>$1</span> <span>$2</span>')}</p>
  <div class="mast-lead"><h1${h1Attrs}>${h1}</h1><p>${lead}</p></div>
  <div class="mast-go">${go}</div>
  ${send}${small ? `<small${smallAttrs}>${small}</small>` : ''}
</section>`;

/** 第一屏（§29.1）：電腦上左邊是字、右邊一塊桌布放真的畫面，貼到畫面的右邊；平板、手機照順序上下排 */
export const first = (text, art) => `<div class="first">
${mast(text)}
${art}
</div>`;

/** 畫出來的筆電：screen 是螢幕裡的東西。Mac 有瀏海（錄音島從那裡長出來），Windows 的沒有 */
export const laptop = (screen, { windows = false, wall = '' } = {}) => `<div class="mac${windows ? ' plain-lap' : ''}"><div class="lid"><div class="scr${wall ? ` ${wall}` : ''}">${screen}</div></div><div class="deck"></div></div>`;

const bars = (n, on) => `<em>${Array.from({ length: n }, (_, i) => `<i${i < on ? '' : ' class="o"'}></i>`).join('')}</em>`;

// 左右滑的幾張圖：每一張都是一塊真的畫面
export const ART = {
  // 錄音島打開的樣子，後面是別的 app 的會議視窗
  island: (a) => `<div class="call"><div class="call-slide" lang="${a.slideLang ?? 'en'}"><b>${a.slide[0]}</b>${a.slide.slice(1).map((x) => `<span>${x}</span>`).join('')}</div><div class="call-people">${a.people.map((n, i) => `<span class="v${i + 1}"><i>${initials(n)}</i><em>${n}</em></span>`).join('')}</div></div>
<div class="bezel"></div>
<div class="isl"><div class="isl-top"><i></i><span>${a.time}</span></div><div class="isl-level"><span>${a.mic}${bars(12, 9)}</span><span>${a.computer}${bars(12, 7)}</span></div><p>${phrases(a.line)}</p><div class="isl-go">${a.buttons.map((x) => `<span>${x}</span>`).join('')}</div></div>`,
  people: (a) => `<div class="roster"><b>${a.head}<span>${a.rows.length}</span></b><ul>${a.rows.map((n, i) => `<li>${face(n, i)}<span>${n}</span>${MIC}${CAMERA}</li>`).join('')}</ul></div>`,
  subtitle: (a) => `<div class="grid-call">${a.people.map((n, i) => `<span class="v${i + 1}${i ? '' : ' on'}"><i>${initials(n)}</i><em>${n}</em></span>`).join('')}</div>
<div class="caps"><p lang="${a.fromLang}">${esc(a.from)}</p><p lang="${a.toLang}">${phrases(a.to)}</p></div>`,
  confirm: (a) => `<fieldset class="ask"><legend><i>?</i>${a.label}</legend><b>${phrases(a.q)}</b><p>${a.a.map((x, i) => `<label><input type="radio" name="ask-due" class="ask-${i}"${i ? ' checked' : ''}><span>${phrases(x)}</span></label>`).join('')}</p></fieldset>
<div class="todo">${a.task}<p>${face(a.who, 1)}${a.who}${a.a.map((x, i) => `<em class="due-${i}">${phrases(x)}</em>`).join('')}</p></div>`,
  ask: (a) => `<div class="chat"><p class="chat-q">${a.q}</p><div class="chat-a"><p>${phrases(a.a)}</p><small>${a.from}</small><ul>${a.cites.map(([at, x]) => `<li><time>${at}</time><span>${phrases(x)}</span></li>`).join('')}</ul></div></div>`,
};
// 心智圖是真的截圖，不用搬出網頁。map：只放圖裡面的那一塊（Windows 頁：外框是 Mac 的視窗，不放）
const mindmap = ({ src, png, alt }) => `<picture><source media="(prefers-color-scheme: dark)" type="image/avif" srcset="${src.replace('.avif', '-dark.avif')}"><source type="image/avif" srcset="${src}"><img src="${png}" width="2400" height="1560" alt="${esc(alt)}" loading="lazy" decoding="async"></picture>`;

/** 左右滑的一排圖（§29.4）：電腦上右下角兩顆箭頭（look.ts），手機直接滑 */
export function gallery(t, art, href) {
  const arrow = (dir, text) => `<button type="button" data-go="${dir}" aria-label="${text}"><svg width="11" height="18" viewBox="0 0 11 18" fill="none" stroke="currentColor" stroke-width="2.2" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true"><path d="${CHEVRON[dir]}"/></svg></button>`;
  const picture = (x) => (x.html ? x.html : x.art === 'mindmap' ? mindmap(art.mindmap) : `<!--stage-->${ART[x.art](art[x.art])}<!--/stage-->`);
  return `<section class="gal"${t.id ? ` id="${t.id}"` : ''}>
<h2>${big(t.h2)}</h2>
${t.lead ? `<p class="gal-lead">${ph(t.lead)}</p>\n` : ''}<div class="gal-rail" role="group" aria-label="${t.label}"><ul>
${t.tiles.map((x) => `<li class="tile${x.wide ? ' tile-wide' : ''}"><figure>
<div class="pic pic-${x.art}${x.wall ? ` wall-${x.wall}` : ''}${x.cls ? ` ${x.cls}` : ''}">${picture(x)}</div>
<figcaption><b>${ph(x.b)}</b>${/[.?!]$/.test(x.b) ? ' ' : ''}${ph(x.p)}${x.slug ? `<a href="${href(x.slug)}" aria-label="${plain(x.b)}">${t.more}</a>` : ''}</figcaption>
</figure></li>`).join('\n')}
</ul></div>
<div class="gal-go" hidden>${arrow('prev', t.prev)}${arrow('next', t.next)}</div>
</section>`;
}

/** 左右各一半（§29.5）：字一邊、圖一邊，圖切到畫面的邊。flip：圖在左邊；stage：圖裡有假的會議內容 */
export const half = (cls, { h2, p, more }, href, art, { flip = false, stage = true, id = '', extra = '' } = {}) => `<section class="half${flip ? ' half-flip' : ''} ${cls}"${id ? ` id="${id}"` : ''}>
<div class="half-text"><h2>${big(h2)}</h2>${p.map((x) => `<p>${ph(x)}</p>`).join('')}${extra}${more ? `<p class="half-more"><a href="${href}">${more}</a></p>` : ''}</div>
<div class="half-art">${stage ? `<!--stage-->${art}<!--/stage-->` : art}</div>
</section>`;

// 逐字稿放大，專有名詞標出來；下面是詞彙表
export const mixedArt = (t, people) => `<div class="lines"><ul>${t.rows.map(([at, who, text]) => `<li><time>${at}</time><b class="who-${who + 1}">${people[who]}</b><p>${phrases(text).replace(/\[(.+?)\]/g, '<mark>$1</mark>')}</p></li>`).join('')}</ul>
<div class="terms"><b>${t.glossary[0]}</b><p>${t.glossary[1].map((x) => `<span>${x}</span>`).join('')}</p></div></div>`;

export const toolsArt = (t) => `<div class="pickers-card"><b>${t.head}</b><ul>${t.items.map(([n, d], i) => `<li${i ? '' : ' class="on"'}><i></i><span>${n}</span><small>${d}</small></li>`).join('')}</ul></div>`;

/** 隱私（§29.6）：一張大圖，旁邊是「什麼留著、什麼會送出去」。flip：電腦上圖在左邊（跟上下的段落錯開） */
export const keep = (t, { art, more, notes = [], cls = '', flip = false }) => `<section class="keep${flip ? ' keep-flip' : ''}${cls ? ` ${cls}` : ''}" id="privacy">
<h2>${big(t.h2)}</h2>
<p class="under">${ph(t.lead)}</p>
${art ? `<div class="keep-art wall-pearl"><!--stage-->${art}<!--/stage--></div>` : ''}
<div class="keep-cols"><div><h3>${t.local[0]}</h3><p>${ph(t.local[1])}</p></div><div><h3>${t.sent[0]}</h3><p>${ph(t.sent[1])}</p></div></div>
${more ? `<p class="keep-more">${more}</p>` : ''}
${notes.filter(Boolean).length ? `<div class="keep-notes">${notes.filter(Boolean).map((n) => `<p>${n}</p>`).join('')}</div>` : ''}
</section>`;

// 正在轉錄的視窗：上面是標題、進度，下面是已經轉好的幾句。windows：右上角是最小化、放大、關閉
export const transcribing = (a, { windows = false } = {}) => `<div class="corner-win${windows ? ' cw-windows' : ''}"><div class="cw-bar">${windows ? '<svg viewBox="0 0 90 12" fill="none" stroke="currentColor" stroke-width="1.1" aria-hidden="true"><path d="M2 6h9M40 1.5h9v9h-9zM79 1.5l9 9M88 1.5l-9 9"/></svg>' : '<i></i><i></i><i></i>'}</div><b>${a.title}</b><p>${a.status}<span class="cw-line"><i></i></span><small>${a.here}</small></p><ul>${a.lines.map(([at, x]) => `<li><time>${at}</time><span>${phrases(x)}</span></li>`).join('')}</ul></div>`;

/** 還有這些：三欄純文字，點了到指南那一頁（沒有那一頁的就不是連結） */
export const also = (t, href) => `<section class="also-has">
<h2>${big(t.h2)}</h2>
<ul>${t.items.map(([name, text, slug]) => `<li>${slug ? `<a href="${href(slug)}"><b>${name}</b><span>${ph(text)}</span></a>` : `<b>${name}</b><span>${ph(text)}</span>`}</li>`).join('')}</ul>
</section>`;

/** 常見問題：一條一條細線，點了打開 */
export const questions = (h2, items, id = '') => `<section class="ask-us"${id ? ` id="${id}"` : ''}>
<h2>${big(h2)}</h2>
<div>
${items.map(([q, a]) => `<details><summary><span>${units(together(q, 10))}</span></summary><p>${a}</p></details>`).join('\n')}
</div>
</section>`;

/** 下載下面的「第一次打開」「系統需求」：電腦上兩欄一直打開，手機上收著（look.ts）。parts：[標題, 內容的 HTML] */
export const install = (parts) => `<div class="install">
${parts.map(([title, html]) => `<details open><summary>${title}</summary>\n${html}</details>`).join('\n')}
</div>`;
export const requirements = (rows) => `<dl class="req">${rows.map(([k, x]) => `<div><dt>${k}</dt><dd>${x.replace(/(\d) (GB|MB)/g, '$1\u00A0$2')}</dd></div>`).join('')}</dl>`;

// 對照表裡的「有／沒有」：有寫字，沒有是一條線，報讀軟體念字
const YES = { zh: '有', en: 'Yes', ja: 'あり' }, NO = { zh: '沒有', en: 'No', ja: 'なし' };
/** 對照表（方案頁、企業版）：plans 是 [名稱, 價格]，groups 是 [分組的名稱, [[項目, 值…]]]，值可以是 true、false 或字。
 *  手機上每一列的項目自己一行、值在下面並排（look.css），所以把表格的角色寫明，報讀軟體才不會當成一般的字 */
export function compareTable(lang, { feature, plans, groups }) {
  const cell = (v) => (v === false ? `<td role="cell" class="cmp-no"><span aria-hidden="true">—</span><span class="only-read">${NO[lang]}</span></td>` : `<td role="cell">${v === true ? YES[lang] : ph(v, 7)}</td>`);
  return `<table class="cmp cmp-${plans.length}" role="table">
<thead role="rowgroup"><tr role="row"><th role="columnheader" scope="col"><span class="only-read">${feature}</span></th>${plans.map(([name, price]) => `<th role="columnheader" scope="col">${name}<small>${price}</small></th>`).join('')}</tr></thead>
<tbody role="rowgroup">
${groups.map(([name, rows]) => `${name ? `<tr role="row" class="cmp-group"><th role="rowheader" colspan="${plans.length + 1}" scope="colgroup">${name}</th></tr>\n` : ''}${rows.map(([label, ...values]) => `<tr role="row"><th role="rowheader" scope="row">${ph(label)}</th>${values.map(cell).join('')}</tr>`).join('\n')}`).join('\n')}
</tbody>
</table>`;
}
