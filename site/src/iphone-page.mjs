// iPhone 版頁面的版面（docs/website.md §22、§29.10）；文字在 iphone.mjs，共用的零件在 look.mjs。
// 截圖不畫手機的外框（§22.1）：圓角、細線、陰影，放在桌布上。這一頁不放小精靈和兌換碼（App Store 3.1.1）

import { esc, big, ph, first, gallery, half, keep, also, questions } from './look.mjs';

// 鎖定畫面：上面是日期和時間，下面是錄音的即時動態（LiveActivity 的 LockScreenView）
const ICON = {
  pause: '<svg viewBox="0 0 16 16" fill="currentColor" aria-hidden="true"><rect x="3.4" y="2.4" width="3.3" height="11.2" rx="1"/><rect x="9.3" y="2.4" width="3.3" height="11.2" rx="1"/></svg>',
  mark: '<svg viewBox="0 0 16 16" fill="currentColor" aria-hidden="true"><path d="M4.2 1.8h7.6c.5 0 .9.4.9.9v11.1c0 .5-.6.8-1 .5L8 11.4l-3.7 2.9c-.4.3-1 0-1-.5V2.7c0-.5.4-.9.9-.9z"/></svg>',
  stop: '<svg viewBox="0 0 16 16" fill="currentColor" aria-hidden="true"><rect x="2.6" y="2.6" width="10.8" height="10.8" rx="2"/></svg>',
};
const lockScreen = (a) => `<p class="lock-clock" aria-hidden="true">${a.date}<b>${a.time}</b></p>
<div class="live-card"><p><i></i><b>${a.state}</b><span>${a.timer}</span></p><div>${[ICON.pause, ICON.mark, ICON.stop].map((icon, i) => `<span>${icon}${a.buttons[i]}</span>`).join('')}</div></div>`;

// 雲端處理的開關：真的可以按，下面那一句跟著換。跟 app 一樣預設關著
const cloudSwitch = (a) => `<label class="cloud-switch"><span><b>${a.name}</b><input type="checkbox" role="switch"><i></i></span><small class="cs-on">${ph(a.on)}</small><small class="cs-off">${ph(a.off)}</small></label>`;

/** p：pages.mjs 帶進來的（首屏的按鈕、截圖、下載、QR code、常見問題的連結） */
export function iphoneBody(t, p) {
  const g = t.gallery;
  const shotTile = ([name, b, text], i) => ({ art: 'phone', wall: ['gold-2', 'pearl', 'gold-3', 'pearl', 'gold-2'][i], b, p: text, html: p.shot(name) });
  return `${first(p.mast, `<div class="phone-stage wall-gold-1">${p.shot('list', true)}${p.shot('notes', true)}${p.shot('ask', true)}</div>`)}

${half('half-lock', t.lock, p.guide, lockScreen(t.lock.art), { flip: true, stage: false })}

${gallery({ ...g, tiles: g.tiles.map(shotTile) }, {}, () => '')}

${half('half-duo', { ...t.duo, more: '' }, '', p.duo, { flip: true, stage: false })}

${half('half-pad', { ...t.ipad, more: '' }, '', p.pad, { stage: false })}

${keep(t.privacy, { cls: 'keep-phone', flip: true, art: cloudSwitch(t.privacy.art), more: p.privacyMore, notes: [t.privacy.note] })}

<section class="tiers">
<h2>${big(t.plans.h2)}</h2>
<p class="under">${ph(t.plans.lead)}</p>
<ul>${t.plans.cards.map(([name, price, quota]) => `<li><h3>${name}</h3><b>${price}</b><p>${ph(quota)}</p></li>`).join('')}</ul>
${t.plans.note ? `<p class="tiers-note">${ph(t.plans.note)}</p>
` : ''}<p class="tiers-more"><a href="${p.pricing}">${t.plans.more}</a></p>
</section>

${also(t.more, () => '')}

<section class="get-it" id="download">
<h2>${big(p.get)}</h2>
${p.platforms}
<div class="scan"><img src="/images/iphone-qr.svg" width="164" height="164" alt="${esc(t.download.qrAlt)}" loading="lazy"><p>${ph(t.download.qr)}</p></div>
${p.install}
</section>

${questions(p.faqTitle, t.faq)}`;
}
