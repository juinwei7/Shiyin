// 企業版頁面的版面（docs/website.md §18、§29.12）；文字在 enterprise.mjs，共用的零件在 look.mjs。
// 圖都是用 HTML 畫的：管理後台的樣子、用詞照真的後台，公司、人、數字是示範的（<!--stage--> 建置時搬出網頁）

import { esc, big, ph, first, gallery, half, keep, also, questions, compareTable } from './look.mjs';
import { enterprise, RECORDS } from './enterprise.mjs';

const initial = (name) => esc(/^[A-Za-z]/.test(name) ? name.split(' ').map((w) => w[0]).slice(0, 2).join('') : [...name][0]);
const bar = (percent) => `<span class="adm-bar"><i style="width:${percent}%"></i></span>`;

// 管理後台的首頁：左邊的選單、四個數字、正在做的工作
const admin = (t) => `<div class="browser"><div class="br-bar"><i></i><i></i><i></i><span>${t.url}</span></div>
<div class="adm"><div class="adm-side"><p><img src="/favicon.png" alt="" width="28" height="28"><b>${t.name}</b><small>${t.company}</small></p>${t.nav.map(([group, items], g) => `${group ? `<small>${group}</small>` : ''}<ul>${items.map((x, i) => `<li${g || i ? '' : ' class="on"'}>${x}</li>`).join('')}</ul>`).join('')}</div>
<div class="adm-main"><b class="adm-h">${t.h}</b><p class="adm-meta">${t.meta.map((x) => `<span>${x}</span>`).join('')}</p>
<ul class="adm-stats">${t.stats.map(([name, n, unit, note]) => `<li><span>${name}</span><b>${n}<small>${unit}</small></b><span>${note}</span></li>`).join('')}</ul>
<div class="adm-jobs"><b>${t.jobs}</b><table><thead><tr>${t.cols.map((x) => `<th>${x}</th>`).join('')}</tr></thead><tbody>${t.rows.map(([who, state, percent, length, lang, at]) => `<tr><td>${who}</td><td>${percent ? `${bar(percent)}${state} ${percent}%` : `<em>${state}</em>`}</td><td>${length}</td><td>${lang}</td><td>${at}</td></tr>`).join('')}</tbody></table></div></div></div></div>`;

// 一場錄音在伺服器上走一遍：收到、轉錄、送回、刪掉
const life = (rows) => `<ol class="life">${rows.map(([at, what, note]) => `<li><time>${at}</time><b>${what}</b><span>${note}</span></li>`).join('')}</ol>`;

const shareCard = (a) => `<div class="card-a share-a"><b>${a.title}</b><dl>${a.fields.map(([k, v]) => `<div><dt>${k}</dt><dd>${Array.isArray(v) ? v.map((n, i) => `<span class="who-chip"><i class="face f${i + 1}">${initial(n)}</i>${n}</span>`).join('') : `<span class="pick-chip">${v}</span>`}</dd></div>`).join('')}</dl><p><span class="stop-chip">${a.stop}</span></p></div>
<div class="card-a log-a"><b>${a.log}</b><ul>${a.rows.map(([who, what, at], i) => `<li><i class="face f${i + 1}">${initial(who)}</i><span>${who}<small>${what}</small></span><time>${at}</time></li>`).join('')}</ul></div>`;

// 代號是一整塊（inline-grid），瀏覽器會讓後面的標點自己換到下一行的開頭：把標點跟代號包在一起不斷行
const maskText = (text) => text.map((x, i) => {
  const next = text[i + 1], mark = /^[，、。,.]/;
  if (!Array.isArray(x)) return ph(esc(Array.isArray(text[i - 1]) ? x.replace(mark, '') : x));
  const stop = typeof next === 'string' ? next.match(mark)?.[0] ?? '' : '';
  return `<span class="nb"><mark><span>${x[0]}</span><span>${x[1]}</span></mark>${stop}</span>`;
}).join('');
// 遮蔽：兩顆切換，看員工看到的和模型收到的
const maskArt = (a) => `<div class="card-a mask-a"><div class="seg" role="radiogroup" aria-label="${a.label}">${a.views.map((x, i) => `<input type="radio" name="mask" id="mask-${i}"${i ? ' checked' : ''}><label for="mask-${i}">${x}</label>`).join('')}</div>
<p>${maskText(a.text)}</p></div>`;

const TILE = {
  usage: (a) => `<div class="tile-win"><p class="tw-head"><b>${a.h}</b><span>${a.month}</span><em>${a.csv}</em></p><ul class="tw-total">${a.total.map(([k, n, u]) => `<li><span>${k}</span><b>${n}<small>${u}</small></b></li>`).join('')}</ul><ul class="tw-people">${a.people.map(([who, n]) => `<li><span>${who}</span><i><u style="width:${Math.round(n / a.people[0][1] * 100)}%"></u></i><b>${n} ${a.unit}</b></li>`).join('')}</ul></div>`,
  signin: (a) => `<div class="tile-card sign-a"><img src="/favicon.png" alt="" width="44" height="44"><b>${a.h}</b><span class="sg-google"><svg viewBox="0 0 18 18" aria-hidden="true"><path fill="#4285F4" d="M17.6 9.2c0-.6-.1-1.2-.2-1.7H9v3.3h4.8a4.1 4.1 0 0 1-1.8 2.7v2.2h2.9c1.7-1.6 2.7-3.9 2.7-6.5z"/><path fill="#34A853" d="M9 18c2.4 0 4.5-.8 6-2.2l-2.9-2.2c-.8.5-1.8.9-3.1.9-2.3 0-4.3-1.6-5-3.7H1v2.3A9 9 0 0 0 9 18z"/><path fill="#FBBC05" d="M4 10.7a5.4 5.4 0 0 1 0-3.4V5H1a9 9 0 0 0 0 8l3-2.3z"/><path fill="#EA4335" d="M9 3.6c1.3 0 2.5.5 3.4 1.3L15 2.3A9 9 0 0 0 1 5l3 2.3c.7-2.1 2.7-3.7 5-3.7z"/></svg>${a.google}</span><small>${a.or}</small><span class="sg-field">${a.email}</span><span class="sg-field">${a.password}</span><span class="sg-go">${a.go}</span></div>`,
  glossary: (a) => `<div class="tile-card gloss-a"><p><b>${a.h}</b><span>${a.count}</span></p><div>${a.terms.map((x) => `<span>${x}</span>`).join('')}</div><em>${a.add}</em></div>`,
  policy: (a) => `<div class="tile-card rule-a"><b>${a.h}</b><dl>${a.rows.map(([k, n, u]) => `<div><dt>${k}</dt><dd><span>${n}</span>${u}</dd></div>`).join('')}<div><dt>${a.mark}</dt><dd><span class="switch on"><i></i></span></dd></div></dl><em>${a.save}</em></div>`,
  watermark: (a) => `<div class="paper-a"><b>${a.title}</b><small>${a.meta}</small>${a.parts.map((x, i) => `<strong>${x}</strong>${[92, 78, 86].slice(0, 3 - (i % 2)).map((w) => `<i style="width:${w - i * 5}%"></i>`).join('')}`).join('')}<span class="wm">${Array.from({ length: 3 }, () => `<span>${a.mark}</span>`).join('')}</span></div>`,
  audit: (a) => `<div class="tile-card audit-a"><b>${a.h}</b><ul>${a.rows.map(([at, what, who]) => `<li><time>${at}</time><span>${what}<small>${who}</small></span></li>`).join('')}</ul></div>`,
  records: (a) => `<div class="tile-card audit-a"><b>${a.h}</b><ul>${a.rows.map(([who, n, size]) => `<li><span>${who}<small>${n}</small></span><time>${size}</time></li>`).join('')}</ul></div>`,
};
const TILES = [['usage', 'gold-3', true], ['signin', 'pearl'], ['glossary', ''], ['policy', 'gold-2'], ['watermark', ''], ['audit', 'pearl'], ...(RECORDS ? [['records', 'gold-2']] : [])];

// 員工電腦上「帳號」那一頁：登入公司的伺服器以後
const accountCard = (a) => `<div class="card-a acct-a"><p><span class="co-logo">L</span><b>${a.name}</b><small>${a.who}<br>${a.mail}</small></p><dl>${a.rows.map(([k, v]) => `<div><dt>${k}</dt><dd>${v}</dd></div>`).join('')}</dl></div>`;

const terminal = `<div class="term" lang="en"><div class="br-bar"><i></i><i></i><i></i></div><pre><b>$</b> docker load -i shiyin-server-1.5.0-cuda-amd64.tar.gz
<span>Loaded image: shiyin-server:1.5.0-cuda</span>
<b>$</b> docker compose up -d
<span>[+] Running 2/2</span>
<span class="tm-net"> ✔ Network shiyin-server_shiyin             Created
</span><span> ✔ <s>Container </s>shiyin-server-shiyin-server-1  Started</span>
<b>$</b> <i></i></pre></div>`;

/** 常見問題：還沒開放的先不放（§21）；結構化資料也用這一份（§30.3） */
export const enterpriseFaq = (lang) => enterprise[lang].faq.items.filter(([, , flag]) => RECORDS || !flag);

/** 主體。contact：洽詢的信箱（組成 mailto，主旨照語言帶好）；escape：pages.mjs 的跳脫 */
export function enterpriseBody(lang, { contact, escape }) {
  const t = enterprise[lang];
  const mailto = escape(`mailto:${contact}?subject=${encodeURIComponent(t.mailSubject)}`);
  const address = `<a href="${escape(`mailto:${contact}`)}">${escape(contact)}</a>`;
  const button = `<a class="download" href="${mailto}">${t.button}</a>`;
  // 細節在指南的 account 那一頁（docs/website.md §19）；日文還沒有功能頁，連到英文
  const docs = lang === 'zh' ? '/guides/account/' : '/en/guides/account/';
  const stage = (html) => `<!--stage-->${html}<!--/stage-->`;
  const c = t.compare, o = t.office;
  return `${first({ big: t.hero.big, h1: t.hero.h1, lead: ph(t.hero.lead), go: `${button}<span class="mast-also"><a href="#compare">${t.hero.compare}</a></span>`, small: t.hero.mail(address) },
    `<div class="ent-stage wall-gold-1">${stage(admin(t.console))}</div>`)}

${keep(t.keep, { cls: 'keep-life', flip: true, art: life(t.keep.log), more: `<a href="${docs}"${lang === 'ja' ? ' hreflang="en"' : ''}>${t.keep.more}</a>` })}

${half('half-share', { ...t.share, more: '' }, '', shareCard(t.share.art), { id: 'share' })}

${half('half-mask', { ...t.mask, more: '' }, '', maskArt(t.mask.art), { flip: true, id: 'security' })}

${gallery({ ...o, id: 'admin', tiles: TILES.map(([id, wall, wide]) => ({ art: id, wall, wide, b: o.tiles[id][0], p: o.tiles[id][1], html: stage(TILE[id](o.art[id])) })) }, {}, () => '')}

${half('half-staff', { ...t.staff, more: '' }, '', accountCard(t.staff.art), { id: 'apps' })}

${half('half-box', { ...t.box, more: '' }, '', terminal, { flip: true, stage: false, id: 'deploy' })}

${also(t.license, () => '')}

<section class="ent-steps">
<h2>${big(t.steps.h2)}</h2>
<ol>${t.steps.items.map(([h, p]) => `<li><h3>${h}</h3><p>${ph(p)}</p></li>`).join('')}</ol>
</section>

<section class="versus" id="compare">
<h2>${big(c.h2)}</h2>
<p class="under">${ph(c.lead)}</p>
${compareTable(lang, { feature: c.head, plans: c.plans.map((name, i) => [name, c.price[i]]), groups: [['', c.rows]] })}
</section>

${questions(t.faq.h2, enterpriseFaq(lang))}

<section class="ent-end">
<h2>${big(t.cta.h2)}</h2>
<p class="under">${ph(t.cta.p)}</p>
<p>${button}</p>
<small>${address}</small>
</section>`;
}
