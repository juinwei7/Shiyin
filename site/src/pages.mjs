// 首頁、版本說明、404 的 HTML（docs/website.md §4）。深色模式跟著系統；只有首頁的示範用 script（§10）。

import { enterprise, enterpriseBody, enterpriseUpdated } from './enterprise.mjs';
import { legal, legalBody, legalUpdated } from './legal.mjs';
import { pricing, pricingBody, pricingUpdated } from './pricing.mjs';
import { useCasesSection } from './usecases.mjs';
import { content, LANGS, GITHUB, KOFI, CONTACT } from './content.mjs';
import { demoSection } from './demo-markup.mjs';
import { sceneHtml } from './scenes.mjs';
import { homeSchema, pageSchema, guideSchema, docSchema, windowsSchema, AUTHOR_SITE } from './seo.mjs';
import { GUIDES } from './guides.mjs';
import { CLOUD_PAGES, cloudText, cloudBody } from './cloud.mjs';
import { DOCS, DOCS_UI, DOC_LANGS, TOPICS, topicById, topicIcon, docPath, pagePath, pageContent, guideOrder, docsSidebar, docsSearchBig, docsPager, docsCrumbs, docsToc, anchorHeading, anchorArticle, searchIndex } from './docs.mjs';

export const ROUTES = {
  home: (lang) => `${content[lang].prefix}/`,
  changelog: (lang) => `${content[lang].prefix}/changelog/`,
  guides: (lang) => `${content[lang].prefix}/guides/`,
  // 有 Windows 版的 release 才產生（docs/website.md §16）
  windows: (lang) => `${content[lang].prefix}/windows/`,
  // 企業版（docs/website.md §18）
  enterprise: (lang) => `${content[lang].prefix}/enterprise/`,
  // 方案、隱私權政策、使用條款（§4.12）
  pricing: (lang) => `${content[lang].prefix}/pricing/`,
  privacy: (lang) => `${content[lang].prefix}/privacy/`,
  terms: (lang) => `${content[lang].prefix}/terms/`,
  // 退款政策（拾音雲端的付費方案，§4.12；Paddle 的審核要網站上有）
  refund: (lang) => `${content[lang].prefix}/refund/`,
};

// 每一頁都一樣的東西（build.mjs 設一次）：動畫和公告列的 script、最新的 Mac 版（頂部公告列，§4.12）
const SITE = { motion: null, latest: null };
export function setSite({ motion, latest }) {
  SITE.motion = motion;
  SITE.latest = latest;
}

// 頂部公告列（§4.12）：最新 Mac 版的副標，連到版本說明的那一版；日文版的 Release 說明是英文
function announceBar(lang) {
  const r = SITE.latest;
  const subtitle = r && (lang === 'zh' ? r.zh : r.en)?.subtitle;
  if (!subtitle) return '';
  const c = content[lang];
  return `<div class="announce" data-version="${escape(r.version)}">
  <a href="${ROUTES.changelog(lang)}#${r.tag}"${lang === 'ja' ? ' lang="en"' : ''}>${escape(c.announce.label(r.version, subtitle))}<span aria-hidden="true"> →</span></a>
  <button type="button" class="announce-close" aria-label="${c.announce.close}" hidden>×</button>
</div>
`;
}

// 指南（§14.2）：每一篇只有寫了的語言才有頁面
export const guidePath = (lang, slug) => `${content[lang].prefix}/guides/${slug}/`;
export const guideLangs = (guide) => LANGS.filter((l) => guide[l]);
export const guidePaths = (guide) => Object.fromEntries(guideLangs(guide).map((l) => [l, guidePath(l, guide.slug)]));
// 指南列表：有至少一篇的語言才有
export const guidesLangs = () => LANGS.filter((l) => GUIDES.some((g) => g[l]));

export function escape(text) {
  return String(text).replace(/[&<>"']/g, (c) => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;' })[c]);
}

const ICON = {
  globe: '<svg width="15" height="15" viewBox="0 0 16 16" fill="none" stroke="currentColor" stroke-width="1.3" aria-hidden="true"><circle cx="8" cy="8" r="6.5"/><path d="M1.5 8h13M8 1.5c1.8 1.9 2.7 4 2.7 6.5S9.8 12.6 8 14.5M8 1.5C6.2 3.4 5.3 5.5 5.3 8s.9 4.6 2.7 6.5"/></svg>',
  chevron: '<svg width="10" height="10" viewBox="0 0 10 10" fill="none" stroke="currentColor" stroke-width="1.5" aria-hidden="true"><path d="M2 3.5l3 3 3-3"/></svg>',
  check: '<svg width="12" height="12" viewBox="0 0 12 12" fill="none" stroke="currentColor" stroke-width="1.6" aria-hidden="true"><path d="M2.5 6.2l2.3 2.3 4.7-5"/></svg>',
  lock: '<svg width="20" height="20" viewBox="0 0 20 20" fill="none" stroke="currentColor" stroke-width="1.6" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true"><rect x="4" y="9" width="12" height="8.5" rx="2"/><path d="M6.8 9V6.6a3.2 3.2 0 0 1 6.4 0V9"/></svg>',
  send: '<svg width="20" height="20" viewBox="0 0 20 20" fill="none" stroke="currentColor" stroke-width="1.6" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true"><path d="M17 3 8.6 11.4M17 3l-5.2 14-3.2-5.6L3 8.2z"/></svg>',
  tick: '<svg width="16" height="16" viewBox="0 0 16 16" fill="none" stroke="currentColor" stroke-width="1.8" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true"><path d="M3.5 8.4l3 3 6-6.6"/></svg>',
  laptop: '<svg width="20" height="20" viewBox="0 0 20 20" fill="none" stroke="currentColor" stroke-width="1.5" stroke-linejoin="round" aria-hidden="true"><rect x="3.5" y="4" width="13" height="9" rx="1.5"/><path d="M1.5 16h17" stroke-linecap="round"/></svg>',
  desktop: '<svg width="20" height="20" viewBox="0 0 20 20" fill="none" stroke="currentColor" stroke-width="1.5" stroke-linejoin="round" aria-hidden="true"><rect x="2.5" y="3" width="15" height="10.5" rx="1.5"/><path d="M7.5 17h5M10 13.5V17" stroke-linecap="round"/></svg>',
  play: '<svg width="12" height="12" viewBox="0 0 12 12" fill="currentColor" aria-hidden="true"><path d="M3 1.8v8.4L10 6z"/></svg>',
  star: '<svg width="18" height="18" viewBox="0 0 16 16" fill="currentColor" aria-hidden="true"><path d="M8 .9l2.2 4.5 4.9.7-3.6 3.5.9 4.9L8 12.2l-4.4 2.3.9-4.9L.9 6.1l4.9-.7z"/></svg>',
  coffee: '<svg width="18" height="18" viewBox="0 0 16 16" fill="none" stroke="currentColor" stroke-width="1.4" stroke-linecap="round" aria-hidden="true"><path d="M2.5 6h9v3.5a3.5 3.5 0 0 1-3.5 3.5H6a3.5 3.5 0 0 1-3.5-3.5z"/><path d="M11.5 7h1a1.75 1.75 0 0 1 0 3.5h-1.2M5.5 1.5v2.2M8.5 1.5v2.2"/></svg>',
};

// 語言選單：跟 app 的語言選單一樣（地球、目前的語言、箭頭），目前的語言打勾。用 <details>，不需要 script
function languageMenu(lang, href) {
  const c = content[lang];
  const items = LANGS.map((l) => {
    const current = l === lang;
    return `<li><a href="${href(l)}" lang="${content[l].lang}" hreflang="${content[l].lang}"${current ? ' aria-current="page"' : ''}>${current ? ICON.check : ''}${content[l].label}</a></li>`;
  });
  return `<details class="lang">
    <summary aria-label="${c.nav.languages}：${c.label}">${ICON.globe}<span>${c.label}</span>${ICON.chevron}</summary>
    <ul>${items.join('')}</ul>
  </details>`;
}

// 共用的外框：head、頁首、頁尾。route 是 ROUTES 的鍵；404 頁沒有 route，不放 canonical，語言選單連到各語言首頁
// paths：沒有 route 的頁面（教學、比較，§14.2）各語言的網址，只列有這一頁的語言；沒有的語言，語言選單連到那個語言的首頁
// head：首頁的示範樣式、各頁的結構化資料；scripts：只有首頁用（示範）
// noindex：有各語言的網址（語言選單切到同一頁），但不給搜尋引擎（雲端的頁面，§20）
function layout({ lang, site, css, route, paths, title, description, body, head = '', scripts = '', ogType = 'website', windows = null, motion = null, noindex = false }) {
  const c = content[lang];
  const others = LANGS.filter((l) => l !== lang);
  const target = route || 'home';
  const href = (l) => (paths ? paths[l] ?? ROUTES.home(l) : ROUTES[target](l));
  const alternates = paths ? LANGS.filter((l) => paths[l]) : LANGS;
  const indexable = !noindex && Boolean(route || paths);
  const seo = indexable
    ? `<link rel="canonical" href="${site}${href(lang)}">
${alternates.map((l) => `<link rel="alternate" hreflang="${content[l].lang}" href="${site}${href(l)}">`).join('\n')}
<link rel="alternate" hreflang="x-default" href="${site}${href(alternates.includes('zh') ? 'zh' : alternates[0])}">
<meta property="og:type" content="${ogType}">
<meta property="og:site_name" content="拾音 Shiyin">
<meta property="og:title" content="${escape(title)}">
<meta property="og:description" content="${escape(description)}">
<meta property="og:url" content="${site}${href(lang)}">
<meta property="og:image" content="${site}/${c.og}">
<meta property="og:image:width" content="1200">
<meta property="og:image:height" content="630">
<meta property="og:image:alt" content="${escape(c.ogAlt)}">
<meta property="og:locale" content="${c.ogLocale}">
${alternates.filter((l) => l !== lang).map((l) => `<meta property="og:locale:alternate" content="${content[l].ogLocale}">`).join('\n')}
<meta name="twitter:card" content="summary_large_image">`
    : '<meta name="robots" content="noindex">';
  return `<!doctype html>
<html lang="${c.lang}">
<head>
<meta charset="utf-8">
<meta name="viewport" content="width=device-width, initial-scale=1">
<title>${escape(title)}</title>
<meta name="description" content="${escape(description)}">
${seo}
<meta name="theme-color" content="#FFFFFF" media="(prefers-color-scheme: light)">
<meta name="theme-color" content="#1C1C1E" media="(prefers-color-scheme: dark)">
<link rel="icon" href="/favicon.ico" sizes="48x48">
<link rel="icon" type="image/png" sizes="64x64" href="/favicon.png">
<link rel="apple-touch-icon" href="/apple-touch-icon.png">
<style>
${css}</style>
${head}</head>
<body>
${announceBar(lang)}<header class="site-head">
<div class="top">
  <a class="home" href="${ROUTES.home(lang)}"><img src="/favicon.png" alt="" width="26" height="26">${c.appName}</a>
  <nav aria-label="${c.nav.label}">
    <a class="sub" href="${ROUTES.home(lang)}#how">${c.nav.features}</a>
${guidesLangs().includes(lang) ? `    <a class="sub" href="${ROUTES.guides(lang)}">${c.guides.nav}</a>\n` : ''}    <a class="sub" href="${ROUTES.enterprise(lang)}">${enterprise[lang].navLabel}</a>
    <a class="sub" href="${ROUTES.pricing(lang)}">${pricing[lang].navLabel}</a>
    <a class="sub" href="${ROUTES.changelog(lang)}">${c.nav.changelog}</a>
  </nav>
  ${languageMenu(lang, href)}
  <a class="head-download" href="${route === 'windows' ? '' : ROUTES.home(lang)}#download">${c.head.download}</a>
</div>
</header>
<main>
${body}
</main>
${footer(lang, { windows, href, others })}
${scripts}${(motion ?? SITE.motion) ? `<script src="${motion ?? SITE.motion}"></script>\n` : ''}</body>
</html>
`;
}

// 頁尾（§4.12）：產品、資源、關於、語言四欄，最下面版權和個人開源專案的說明
function footer(lang, { windows, href, others }) {
  const c = content[lang], f = c.footerCols;
  const col = (title, links) => `<div><h2>${title}</h2><ul>${links.filter(Boolean).map((l) => `<li>${l}</li>`).join('')}</ul></div>`;
  const a = (url, text, extra = '') => `<a href="${url}"${extra}>${text}</a>`;
  return `<footer>
<div class="foot">
  <div class="foot-brand"><a class="home" href="${ROUTES.home(lang)}"><img src="/favicon.png" alt="" width="22" height="22">${c.appName}</a><p>${c.footer.tagline}</p></div>
  ${col(f.product, [a(`${ROUTES.home(lang)}#how`, c.nav.features), a(`${ROUTES.home(lang)}#download`, f.download), windows && a(ROUTES.windows(lang), f.windows), a(ROUTES.enterprise(lang), enterprise[lang].navLabel), a(ROUTES.pricing(lang), pricing[lang].navLabel), a(ROUTES.changelog(lang), c.nav.changelog)])}
  ${col(f.resources, [guidesLangs().includes(lang) && a(ROUTES.guides(lang), c.guides.nav), guidesLangs().includes(lang) && a(`${ROUTES.guides(lang)}#articles`, f.articles), a(GITHUB, 'GitHub'), a(`${GITHUB}/issues`, f.issues)])}
  ${col(f.about, [a(ROUTES.privacy(lang), legal[lang].nav.privacy), a(ROUTES.terms(lang), legal[lang].nav.terms), a(ROUTES.refund(lang), legal[lang].nav.refund), a(`${GITHUB}/blob/main/LICENSE`, f.license), a(KOFI, c.footer.sponsor), a(`mailto:${CONTACT}`, f.contact), a(AUTHOR_SITE, 'Wei Builds')])}
  ${col(f.language, [`<span aria-current="true">${c.label}</span>`, ...others.map((l) => a(href(l), content[l].label, ` lang="${content[l].lang}" hreflang="${content[l].lang}"`))])}
</div>
<p class="foot-copy">${f.copyright}</p>
</footer>`;
}

// 截圖：優先用 AVIF（960 寬和原尺寸），PNG 當備援。first 是第一屏那張，不延後載入
// win：Windows 版的截圖（docs/images/windows，1418×946，§16.1，只有深色）；size：尺寸不一樣的截圖（Windows 的心智圖）。
// Mac 的截圖 2400×1560，淺色、深色各一張，照訪客的系統選（docs/website.md §16.5）
function shot(lang, name, alt, { first = false, caption = '', win = false, size = null } = {}) {
  const dir = content[lang].images + (win ? '/windows' : '');
  const [width, height] = size ?? (win ? [1418, 946] : [2400, 1560]);
  const loading = first ? 'fetchpriority="high"' : 'loading="lazy" decoding="async"';
  const sizes = 'sizes="(max-width: 1000px) calc(100vw - 40px), 960px"';
  const dark = win ? '' : `
  <source media="(prefers-color-scheme: dark)" type="image/avif" srcset="${dir}/${name}-dark-960.avif 960w, ${dir}/${name}-dark.avif ${width}w" ${sizes}>`;
  return `<picture>${dark}
  <source type="image/avif" srcset="${dir}/${name}-960.avif 960w, ${dir}/${name}.avif ${width}w" ${sizes}>
  <img class="shot" src="${dir}/${name}.png" width="${width}" height="${height}" alt="${escape(alt)}" ${loading}>
</picture>${caption ? `\n<figcaption>${caption}</figcaption>` : ''}`;
}

// 第一次打開被擋時的示範（docs/website.md §6.1）：真的 macOS 26 畫面（警告、系統設定的「安全性」），
// 游標依序按「完成」「強制打開」，純 CSS 循環（不用 script），減少動態效果時兩張並排不動。框和游標的位置是圖上的百分比
function gatekeeperDemo(lang) {
  const g = content[lang].download.gatekeeper;
  if (!g) return '';
  const pic = (name, w, h, alt) => `<picture><source type="image/avif" srcset="/images/${name}.avif"><img src="/images/${name}.png" width="${w}" height="${h}" alt="${escape(alt)}" loading="lazy" decoding="async"></picture>`;
  const cursor = '<svg class="gk-cursor" viewBox="0 0 22 30" aria-hidden="true"><path d="M2 2v22l6-5.5 4 9 3.6-1.6-4-8.8H19z"/></svg>';
  return `<figure class="gk" aria-label="${escape(g.label)}">
  <div class="gk-stage">
    <div class="gk-frame gk-a">
      <div class="gk-pic gk-dialog">${pic('gatekeeper-dialog', 570, 518, g.alt1)}
        <span class="gk-ring" style="left:10%;top:78.4%;width:38.6%;height:10.8%"></span>
        <span class="gk-no" style="left:51.4%;top:78.4%;width:38.4%;height:10.8%"><b>${g.no}</b></span>
        ${cursor}
      </div>
      <p class="gk-cap"><span>1</span>${g.step1}</p>
    </div>
    <div class="gk-frame gk-b">
      <div class="gk-pic gk-settings">${pic('gatekeeper-settings', 1010, 330, g.alt2)}
        <span class="gk-ring" style="left:78.6%;top:53%;width:15.6%;height:16%"></span>
        ${cursor}
      </div>
      <p class="gk-cap"><span>2</span>${g.step2}</p>
    </div>
  </div>
  <figcaption><span>3</span>${g.step3}</figcaption>
</figure>
`;
}

// 介紹影片（docs/website.md §15）：不自動播放、不先下載，按了才載入。
// versions：各影片的雜湊（build.mjs 算），接在網址後面，換了影片瀏覽器才不會用快取裡的舊檔
export const videoPath = (lang) => `/videos/shiyin-promo-${content[lang].video.file}`;
function videoSection(lang, versions = {}) {
  const v = content[lang].video;
  const version = versions[v.file] ? `?v=${versions[v.file]}` : '';
  return `<section class="wide part video" id="video" data-reveal>
<h2>${v.h2}</h2>
<video controls preload="none" playsinline width="1920" height="1080" poster="${videoPath(lang)}.jpg" aria-label="${escape(v.name)}">
  <source src="${videoPath(lang)}.mp4${version}" type="video/mp4">
</video>
</section>`;
}

// GitHub 數據（docs/website.md §11、§12）：點星按鈕裡放星星數（讀不到就不放）；下載次數在數據列（§4.12）
const formatNumber = (lang, n) => new Intl.NumberFormat({ zh: 'zh-TW', en: 'en-US', ja: 'ja-JP' }[lang]).format(n);

// 贊助（§13）：連到 Ko-fi，不嵌入它的面板和 script（CSP 只允許自己的 script）
function coffeeButton(lang) {
  return `<a class="star coffee" href="${KOFI}">${ICON.coffee}${content[lang].download.coffee}</a>`;
}

function starButton(lang, stats) {
  const count = stats?.stars != null ? `<span class="count" data-count="${stats.stars}">${formatNumber(lang, stats.stars)}</span>` : '';
  return `<a class="star" href="${GITHUB}">${ICON.star}${content[lang].intro.star}${count}</a>`;
}

// 下載區的兩張平台卡片（docs/website.md §4.11）：Mac、Windows 各一顆下載按鈕，這一頁的平台放前面
function platformCards(lang, { mac, win, first }) {
  const c = content[lang];
  const d = c.windowsPage.download_;
  const macCard = `<div class="platform">
  <div class="platform-head">${ICON.laptop}<h3>${c.download.mac.h3}</h3><span>${mac.version}</span></div>
  <p>${c.download.rows[0][1]}</p>
  <p class="get"><a class="download" href="${escape(mac.dmg.url)}" title="${escape(mac.dmg.name)}">${c.download.mac.button}</a></p>
  <p class="platform-links">${first === 'mac' ? `<a href="${ROUTES.changelog(lang)}#${mac.tag}">${c.download.whatsNew}</a>` : `<a href="${ROUTES.home(lang)}#download">${c.download.mac.more}</a>`}</p>
</div>`;
  const winCard = win ? `<div class="platform">
  <div class="platform-head">${ICON.desktop}<h3>${c.download.windows.h3}</h3><span>${win.version}</span></div>
  <p>${d.rows[0][1]}</p>
  <p class="get"><a class="download" href="${escape(win.x64.url)}" title="${escape(win.x64.name)}">${c.download.windows.button}</a></p>
  <p class="platform-links"><a href="${escape(win.arm64.url)}" title="${escape(win.arm64.name)}">${d.arm}</a>${first === 'mac' ? `<a href="${ROUTES.windows(lang)}#download">${c.download.windows.more}</a>` : `<a href="${escape(win.url)}">${d.notes}</a>`}</p>
</div>` : '';
  return `<div class="platforms">
${first === 'mac' ? macCard + '\n' + winCard : winCard + '\n' + macCard}
</div>`;
}

// 常見問題：「有 Windows 版嗎」的答案看有沒有 Windows 版（§16.2）
export function faqItems(lang, win) {
  const f = content[lang].faq;
  return [...f.items, [f.windows.q, win ? f.windows.available(ROUTES.windows(lang)) : f.windows.dev]];
}

// SmartScreen 的示意圖（§16.3）：兩格，左邊標出「其他資訊」，右邊標出「仍要執行」。純 CSS，不用截圖（三種語言都能用）
function smartScreen(lang, win) {
  const t = content[lang].windowsPage.download_.smartscreen;
  const box = (expanded) => `<div class="ss-box${expanded ? ' expanded' : ''}" aria-hidden="true">
  <p class="ss-title">${t.title}</p>
  <p class="ss-body">${t.body}</p>
  ${expanded
    ? `<p class="ss-info">${t.app}${escape(win.x64.name)}<br>${t.publisher}</p>
  <p class="ss-buttons"><span class="ss-run mark">${t.run}</span><span>${t.dont}</span></p>`
    : `<p class="ss-more"><span class="mark">${t.more}</span></p>
  <p class="ss-buttons"><span>${t.dont}</span></p>`}
</div>`;
  return `<figure class="smartscreen">
<div class="ss-pair">${box(false)}<span class="ss-arrow" aria-hidden="true">→</span>${box(true)}</div>
<figcaption>${t.caption}</figcaption>
</figure>`;
}

// 電腦上左右交錯的一段（docs/website.md §4.6）：字在左、截圖在右，reverse 時對調；窄的時候字在上、截圖在下
// figure：截圖用 <figure>，其他內容（卡片、步驟）用 <div>；foot：兩欄下面跨整排的一段
function split({ text, media, reverse = false, id = '', figure = true, foot = '', band = false }) {
  const tag = figure ? 'figure' : 'div';
  return `<section class="split${reverse ? ' split-reverse' : ''}${band ? ' band' : ''}"${id ? ` id="${id}"` : ''} data-reveal>
<div class="split-text">
${text}
</div>
<${tag} class="split-media">
${media}
</${tag}>${foot ? `\n<div class="split-foot">\n${foot}\n</div>` : ''}
</section>`;
}

// 數據列（§4.12）：下載次數、GitHub 星星、會議語言、本機轉錄；數字捲到才從 0 跑上來
function statsRow(lang, stats) {
  const c = content[lang], s = c.stats;
  const cell = (n, label, count) => `<div><b${count != null ? ` data-count="${count}"` : ''}>${n}</b><span>${label}</span></div>`;
  return `<section class="numbers" aria-label="${s.label}" data-reveal>
${stats?.downloads > 0 ? cell(formatNumber(lang, stats.downloads), s.downloads, stats.downloads) : ''}
${stats?.stars != null ? cell(formatNumber(lang, stats.stars), s.stars, stats.stars) : ''}
${cell('5', s.languages)}
${cell('100%', s.local)}
</section>`;
}

// 功能總覽「還有這些」（§4.12）：一格一格的小卡，點了到指南那一頁；skip：這一頁沒有的（Windows 頁拿掉翻譯、錄音島、Windows 版）
function moreGrid(lang, { skip = [], band = false } = {}) {
  const c = content[lang], m = c.more;
  const items = m.items.filter(([id]) => !skip.includes(id)).map(([id, name, text, slug]) => {
    const href = slug ? docPath(lang, slug) : ROUTES.windows(lang);
    return `<a class="more-card" href="${href}">${MORE_ICON[id]}<h3>${name}</h3><p>${text}</p></a>`;
  });
  return `<section class="more-grid${band ? ' band' : ''}" data-reveal>
<p class="eyebrow">${c.eyebrow.more}</p>
<h2>${m.h2}</h2>
<p class="lead">${m.lead}</p>
<div class="more-cards">
${items.join('\n')}
</div>
</section>`;
}

const MORE_ICON = Object.fromEntries(Object.entries({
  speakers: '<circle cx="7.5" cy="7" r="2.6"/><path d="M2.5 16c.4-2.8 2.4-4.4 5-4.4s4.6 1.6 5 4.4"/><circle cx="14" cy="7.8" r="2"/><path d="M13.6 11.7c2 .1 3.5 1.4 3.9 3.6"/>',
  glossary: '<path d="M4 3.5h9.5a1.5 1.5 0 0 1 1.5 1.5v11.5H5.5A1.5 1.5 0 0 1 4 15z"/><path d="M4 15a1.5 1.5 0 0 1 1.5-1.5H15M7.5 7h4.5M7.5 10h3"/>',
  translate: '<path d="M3 4.5h7M6.5 3v1.5c0 3-1.5 5.5-3.5 6.8M5 8c.9 1.6 2.3 2.8 4 3.4"/><path d="M10.5 16.5l3-7.5 3 7.5M11.6 14h3.8"/>',
  ask: '<path d="M3.5 5a2 2 0 0 1 2-2h9a2 2 0 0 1 2 2v6.5a2 2 0 0 1-2 2H9l-3.5 3v-3a2 2 0 0 1-2-2z"/><path d="M8.5 7a1.6 1.6 0 1 1 2.2 1.5c-.5.2-.7.6-.7 1.1M10 11.3v.1"/>',
  export: '<path d="M10 12.5V3M6.5 6.5L10 3l3.5 3.5"/><path d="M4 11v4.5c0 .8.7 1.5 1.5 1.5h9c.8 0 1.5-.7 1.5-1.5V11"/>',
  share: '<circle cx="14.5" cy="5" r="2.2"/><circle cx="5.5" cy="10" r="2.2"/><circle cx="14.5" cy="15" r="2.2"/><path d="M7.5 9l5-2.8M7.5 11l5 2.8"/>',
  island: '<rect x="5" y="3" width="10" height="3.6" rx="1.8"/><circle cx="7.4" cy="4.8" r=".6" fill="currentColor"/><path d="M3 9.5h14v6a1.5 1.5 0 0 1-1.5 1.5h-11A1.5 1.5 0 0 1 3 15.5z"/>',
  mcp: '<path d="M7 6.5L3.5 10 7 13.5M13 6.5l3.5 3.5-3.5 3.5M11 4.5l-2 11"/>',
  windows: '<rect x="2.5" y="3" width="15" height="10.5" rx="1.5"/><path d="M7.5 17h5M10 13.5V17"/>',
}).map(([k, d]) => [k, `<svg width="22" height="22" viewBox="0 0 20 20" fill="none" stroke="currentColor" stroke-width="1.4" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true">${d}</svg>`]));

// 連到指南那一頁（§19）：日文還沒有功能頁，docPath 回傳英文的網址
const moreLink = (lang, sec) => `<p class="more-link"><a href="${docPath(lang, sec.docs)}"${lang === 'ja' ? ' hreflang="en"' : ''}>${sec.more} →</a></p>`;
// 功能段落（§4.10）：標題、一句話、三個重點、連到指南
const feature = (lang, sec, eyebrow = '') => `${eyebrow ? `<p class="eyebrow">${eyebrow}</p>\n` : ''}<h2>${sec.h2}</h2>
<p class="lead">${sec.short}</p>
<ul class="points">${sec.points.map((x) => `<li>${ICON.tick}${x}</li>`).join('')}</ul>
${moreLink(lang, sec)}`;

const paragraphs = (ps) => ps.map((p) => `<p>${p}</p>`).join('\n');
const list = (items) => `<ul>${items.map((i) => `<li>${i}</li>`).join('')}</ul>`;

// 版本說明是從 GitHub 讀來的，要跳脫；日文版用英文那一段，標上 lang
function releaseNotes(lang, release) {
  const c = content[lang];
  const notes = release[c.notesLang];
  const attr = c.notesLang === lang ? '' : ` lang="${content[c.notesLang].lang}"`;
  return {
    subtitle: notes.subtitle ? `<h3${attr}>${escape(notes.subtitle)}</h3>` : '',
    items: `<ul${attr}>${notes.items.map((i) => `<li>${escape(i)}</li>`).join('')}</ul>`,
  };
}

// 首頁最後連到各篇指南（§14.2），從首頁連過去，新頁面比較快被搜尋引擎找到
function guidesSection(lang) {
  const guides = GUIDES.filter((g) => g[lang]);
  if (!guides.length) return '';
  return `\n\n<section class="col part guides-home">
<h2>${content[lang].guides.home}</h2>
<ul>${guides.map((g) => `<li><a href="${guidePath(lang, g.slug)}">${g[lang].h1}</a></li>`).join('')}</ul>
</section>`;
}

// demo：示範的樣式和 script 網址（build.mjs 讀進來）；platform：用 Windows 的訪客提示（§16.2）的 script 網址
export function homePage({ lang, site, css, scenesCss, usecasesCss, releases, windows, demo, platform, stats, videos, motion }) {
  const c = content[lang];
  const latest = releases[0];
  const notesHref = `${ROUTES.changelog(lang)}#${latest.tag}`;
  const recent = releases.slice(0, 2).map((r) => `<div class="release">
  <h3><a href="${ROUTES.changelog(lang)}#${r.tag}">${r.version}</a><span>${escape(c.date(r.date))}</span></h3>
  ${releaseNotes(lang, r).items}
</div>`);

  // 有 Windows 版時（§16.2）：第一屏多一個連結；用 Windows 的訪客多一行提示（/platform.js 打開，預設藏起來）
  // 用 Windows 的訪客（platform.js）：按鈕、小字、「也有…」換成 Windows 的（§4.12）
  const w = c.windowsPage;
  const alt = (text, href) => windows ? ` data-alt-when="windows" data-alt-text="${escape(text)}"${href ? ` data-alt-href="${href}"` : ''}` : '';
  const alsoWindows = windows ? `<span class="also">・<a href="${ROUTES.windows(lang)}"${alt(w.alsoMac, '#download')}>${c.intro.alsoWindows}</a></span>` : '';
  const faq = faqItems(lang, windows);
  const body = `<div class="hero">
<section class="intro">
  <img src="/icon.png" alt="${c.intro.iconAlt}" width="96" height="96">
  <h1>${c.intro.h1}</h1>
  <p class="slogan">${c.slogan}</p>
  <p>${c.intro.lead}</p>
  <div class="actions">
    <a class="download" href="#download"${windows ? alt(w.download(windows.version), `${ROUTES.windows(lang)}#download`) : ''}>${c.intro.download(latest.version)}</a>
    ${starButton(lang, stats)}
  </div>
  <small><span${alt(w.small)}>${c.intro.small}</span>${alsoWindows}</small>
  <a class="watch" href="#video">${ICON.play}${c.video.link}</a>
</section>

${demoSection(lang, { fallback: shot(lang, 'summary', c.shots.summary, { first: true }) })}
</div>

${statsRow(lang, stats)}

${videoSection(lang, videos)}

${split({ id: 'how', figure: false, text: feature(lang, c.live, c.eyebrow.live), media: sceneHtml(lang, 'live', c.scene.live) })}

${split({ reverse: true, figure: false, band: true, text: feature(lang, c.transcribe, c.eyebrow.transcribe), media: sceneHtml(lang, 'transcribe', c.scene.transcribe) })}

${split({ figure: false, text: feature(lang, c.notes, c.eyebrow.notes), media: sceneHtml(lang, 'notes', c.scene.notes) })}

${split({ reverse: true, figure: false, band: true, text: feature(lang, c.organize, c.eyebrow.organize), media: sceneHtml(lang, 'organize', c.scene.organize) })}

${moreGrid(lang)}

${useCasesSection(lang)}

${split({ id: 'privacy', figure: false,
  text: `<p class="eyebrow">${c.eyebrow.privacy}</p>
<h2>${c.privacy.h2}</h2>
<p class="lead">${c.privacy.lead}</p>
${moreLink(lang, c.privacy)}
<p class="note">${c.privacy.enterpriseContact}</p>`,
  media: `<div class="privacy-cards">
  <div class="privacy-card local">${ICON.lock}<h3>${c.privacy.local.h3}</h3>${list(c.privacy.local.items)}</div>
  <div class="privacy-card sent">${ICON.send}<h3>${c.privacy.sent.h3}</h3>${list(c.privacy.sent.items)}</div>
</div>` })}

<section class="dl band" id="download" data-reveal>
<p class="eyebrow">${c.eyebrow.download}</p>
<h2>${c.download.h2}</h2>
${platformCards(lang, { mac: latest, win: windows, first: 'mac' })}
</section>

${split({ figure: false, band: true,
  text: `<h3 class="dl-h3">${c.download.mac.h3}</h3>
<dl class="req">
  <div><dt>${c.download.version}</dt><dd>${latest.version}<a href="${notesHref}">${c.download.whatsNew}</a></dd></div>
${c.download.rows.map(([k, v]) => `  <div><dt>${k}</dt><dd>${v}</dd></div>`).join('\n')}
</dl>`,
  media: `<p class="first">${c.download.firstOpen}</p>
<ol class="steps">
${c.download.steps.map((s) => `  <li>${s}</li>`).join('\n')}
</ol>
${gatekeeperDemo(lang)}<p class="note">${c.download.note}</p>`,
  foot: `<div class="star-ask">
  <p>${c.download.starAsk}</p>
  <div class="asks">
    ${starButton(lang, stats)}
    ${coffeeButton(lang)}
  </div>
</div>` })}

<div class="duo">
<section class="col part" data-reveal>
<h2>${c.updates.h2}</h2>
${recent.join('\n')}
<p><a href="${ROUTES.changelog(lang)}">${c.updates.all}</a></p>
</section>

<section class="col part faq" data-reveal>
<h2>${c.faq.h2}</h2>
${faq.map(([q, a]) => `<details><summary>${q}</summary><p>${a}</p></details>`).join('\n')}
</section>
</div>${guidesSection(lang)}`;

  return layout({
    lang, site, css: css + demo.css + scenesCss + usecasesCss, route: 'home', title: c.meta.title, description: c.meta.description, body, windows, motion,
    // 沒有 JavaScript 時藏起示範，改顯示 <noscript> 裡的截圖
    head: '<noscript><style>.demo { display: none; }</style></noscript>\n' + homeSchema({ lang, site, latest, faq }),
    scripts: `<script src="${demo.script}"></script>\n` + (windows ? `<script src="${platform}"></script>\n` : ''),
  });
}

// 方案頁（§4.12）：個人版免費、企業版寫信洽詢，不寫價格
export function pricingPage({ lang, site, css, pricingCss, windows }) {
  const t = pricing[lang];
  return layout({
    lang, site, css: css + pricingCss, route: 'pricing', title: t.title, description: t.description, windows,
    head: pageSchema({ lang, site, route: 'pricing', title: t.title, description: t.description, modified: pricingUpdated }),
    body: pricingBody(lang, { contact: CONTACT, escape, enterpriseHref: ROUTES.enterprise(lang), downloadHref: `${ROUTES.home(lang)}#download`, guidesHref: ROUTES.guides(lang),
      refundHref: ROUTES.refund(lang), termsHref: ROUTES.terms(lang), privacyHref: ROUTES.privacy(lang) }),
  });
}

// 隱私權政策、使用條款、退款政策（§4.12）：kind 是 privacy、terms 或 refund
export function legalPage({ lang, site, css, windows, kind }) {
  const t = legal[lang][kind];
  return layout({
    lang, site, css, route: kind, title: t.title, description: t.description, windows,
    head: pageSchema({ lang, site, route: kind, title: t.title, description: t.description, modified: legalUpdated }),
    body: `<div class="col legal-page">\n${legalBody(lang, kind, { contact: CONTACT, escape, links: { pricing: ROUTES.pricing(lang), refund: ROUTES.refund(lang), privacy: ROUTES.privacy(lang), terms: ROUTES.terms(lang) } })}\n</div>`,
  });
}

// 企業版的分頁（docs/website.md §18）：公司自己架伺服器、員工用拾音；寫信洽詢，不放價格
export function enterprisePage({ lang, site, css, windows, motion }) {
  const t = enterprise[lang];
  return layout({
    lang, site, css, route: 'enterprise', title: t.title, description: t.description, windows, motion,
    head: pageSchema({ lang, site, route: 'enterprise', title: t.title, description: t.description, modified: enterpriseUpdated }),
    body: enterpriseBody(lang, { contact: CONTACT, escape }),
  });
}

// Windows 版的頁面（docs/website.md §16.1）：有 Windows 版的 release 才產生
export function windowsPage({ lang, site, css, scenesCss, releases, windows: win, stats, motion, platform }) {
  const c = content[lang];
  const w = c.windowsPage;
  const d = w.download_;
  const notes = releaseNotes(lang, win);
  const alt = (text, href) => ` data-alt-when="mac" data-alt-text="${escape(text)}"${href ? ` data-alt-href="${href}"` : ''}`;
  const body = `<div class="hero">
<section class="intro">
  <img src="/icon.png" alt="${c.intro.iconAlt}" width="96" height="96">
  <h1>${w.h1}</h1>
  <p class="slogan">${c.slogan}</p>
  <p>${w.lead}</p>
  <div class="actions">
    <a class="download" href="#download"${alt(c.download.mac.button, `${ROUTES.home(lang)}#download`)}>${w.download(win.version)}</a>
    ${starButton(lang, stats)}
  </div>
  <small><span${alt(c.intro.small)}>${w.small}</span><span class="also">・<a href="${ROUTES.home(lang)}"${alt(c.intro.alsoWindows, '#download')}>${w.alsoMac}</a></span></small>
</section>

<figure class="wide">
${shot(lang, 'summary', w.shots.summary, { first: true, win: true })}
</figure>
</div>

${statsRow(lang, stats)}

${split({ id: 'how', figure: false, text: feature(lang, w.live, c.eyebrow.live), media: sceneHtml(lang, 'live', c.scene.live) })}

${split({ reverse: true, figure: false, band: true, text: feature(lang, w.transcribe, c.eyebrow.transcribe), media: sceneHtml(lang, 'transcribe', c.scene.transcribe, { windows: true }) })}

${split({ figure: false, text: feature(lang, c.notes, c.eyebrow.notes), media: sceneHtml(lang, 'notes', c.scene.notes) })}

${split({ reverse: true, figure: false, band: true, text: feature(lang, c.organize, c.eyebrow.organize), media: sceneHtml(lang, 'organize', c.scene.organize) })}

${moreGrid(lang, { skip: ['translate', 'island', 'windows'] })}

${split({ id: 'privacy', figure: false,
  text: `<p class="eyebrow">${c.eyebrow.privacy}</p>
<h2>${w.privacy.h2}</h2>
<p class="lead">${w.privacy.lead}</p>
${moreLink(lang, w.privacy)}
<p class="note">${c.privacy.enterpriseContact}</p>`,
  media: `<div class="privacy-cards">
  <div class="privacy-card local">${ICON.lock}<h3>${w.privacy.local}</h3>${list(c.privacy.local.items)}</div>
  <div class="privacy-card sent">${ICON.send}<h3>${c.privacy.sent.h3}</h3>${list(c.privacy.sent.items)}</div>
</div>` })}

<section class="dl band" id="download" data-reveal>
<p class="eyebrow">${c.eyebrow.download}</p>
<h2>${c.download.h2}</h2>
${platformCards(lang, { mac: releases[0], win, first: 'windows' })}
</section>

${split({ figure: false, band: true,
  text: `<h3 class="dl-h3">${c.download.windows.h3}</h3>
<dl class="req">
  <div><dt>${c.download.version}</dt><dd>${win.version}<a href="${escape(win.url)}">${d.notes}</a></dd></div>
${d.rows.map(([k, v]) => `  <div><dt>${k}</dt><dd>${v}</dd></div>`).join('\n')}
</dl>
<div class="perf">
<h3>${d.perf.h3}</h3>
${list(d.perf.items)}
</div>`,
  media: `<p class="first">${d.firstOpen}</p>
<ol class="steps">
${d.steps.map((step) => `  <li>${step}</li>`).join('\n')}
</ol>
${smartScreen(lang, win)}
<p class="note">${d.sac}</p>
<p class="note">${d.note}</p>`,
  foot: `<div class="star-ask">
  <p>${c.download.starAsk}</p>
  <div class="asks">
    ${starButton(lang, stats)}
    ${coffeeButton(lang)}
  </div>
</div>` })}

<div class="duo">
<section class="col part" data-reveal>
<h2>${w.updates.h2}</h2>
<div class="release">
  <h3><a href="${escape(win.url)}">${win.version}</a><span>${escape(c.date(win.date))}</span></h3>
  ${notes.items}
</div>
</section>

<section class="col part faq" data-reveal>
<h2>${c.faq.h2}</h2>
${w.faq.map(([q, a]) => `<details><summary>${q}</summary><p>${a}</p></details>`).join('\n')}
</section>
</div>`;
  return layout({
    lang, site, css: css + scenesCss, route: 'windows', title: w.title, description: w.description, body, windows: win, motion,
    scripts: platform ? `<script src="${platform}"></script>\n` : '',
    head: windowsSchema({ lang, site, win }),
  });
}

export function changelogPage({ lang, site, css, releases, windows }) {
  const c = content[lang];
  const articles = releases.map((r, i) => {
    const notes = releaseNotes(lang, r);
    const links = [
      i === 0 && r.dmg ? `<a href="${escape(r.dmg.url)}">${c.changelog.download}</a>` : '',
      `<a href="${escape(r.url)}">${c.changelog.release}</a>`,
    ].filter(Boolean);
    return `<article id="${r.tag}">
  <h2>${c.changelog.name} ${r.version}</h2>
  <p class="meta"><span>${escape(c.date(r.date))}</span>${links.join('')}</p>
  ${notes.subtitle}
  ${notes.items}
</article>`;
  });
  const body = `<div class="col page log">
<h1>${c.changelog.h1}</h1>
<p class="lead">${c.changelog.lead}</p>
<p class="follow">${c.changelog.follow}</p>
${articles.join('\n')}
</div>`;
  const title = c.meta.changelogTitle;
  const description = c.meta.changelogDescription;
  const head = pageSchema({ lang, site, route: 'changelog', title, description, modified: releases[0].date });
  return layout({ lang, site, css, route: 'changelog', title, description, body, head, windows });
}

export function notFoundPage({ lang, site, css, windows }) {
  const c = content[lang];
  const body = `<div class="missing">
<h1>${c.notFound.h1}</h1>
<p>${c.notFound.p}</p>
<p class="links"><a href="${ROUTES.home(lang)}">${c.notFound.home}</a><a href="${ROUTES.changelog(lang)}">${c.notFound.changelog}</a></p>
</div>`;
  return layout({ lang, site, css, title: c.meta.notFoundTitle, description: c.meta.description, body, windows });
}

// 拾音雲端的網頁（docs/website.md §20）：外框和文字在 cloud.mjs，畫面由 cloud.js 向 API 拿資料畫。不進選單、noindex、不在 sitemap
export function cloudPage({ lang, site, css, windows, kind, cloud }) {
  const t = cloudText[lang];
  const paths = Object.fromEntries(LANGS.map((l) => [l, content[l].prefix + CLOUD_PAGES[kind]]));
  return layout({
    lang, site, css: css + cloud.css, paths, noindex: true, windows,
    title: `${t.titles[kind]} · ${t.common.appName}`, description: t.common.description,
    body: cloudBody(lang, content[lang].prefix, kind, cloud.api),
    scripts: `<script src="${cloud.script}"></script>\n`,
  });
}

// 指南的頁面都用說明文件的版面（docs/website.md §19）：左邊有框線的面板（搜尋、照主題收合）、中間內容、右邊「這一頁」。
// docs：指南頁面才有的樣式（css）和搜尋的 script 網址（script）
const docsLayout = ({ lang, current, article, toc = '', search = true }) => `<div class="docs${toc ? ' has-toc' : ''}">
${docsSidebar(lang, current, { search })}
${article}
${toc}
</div>`;

const docsExtras = (lang, docs) => ({ css: docs.css, scripts: `${searchIndex(lang)}\n<script src="${docs.script}"></script>\n` });

// 教學文章（§14.2）：內容照舊，換成說明文件的版面；h2 補上錨點，右邊列出小標題
export function guidePage({ lang, site, css, guide, windows, docs }) {
  const c = content[lang];
  const g = guide[lang];
  const L = c.guides;
  const ui = DOCS_UI[lang];
  const { html, headings } = anchorArticle(lang, g.body.trim());
  const faq = g.faq ? `<section class="faq">
${anchorHeading(lang, 'faq', L.faq)}
${g.faq.map(([q, a]) => `<details><summary>${q}</summary><p>${a}</p></details>`).join('\n')}
</section>
` : '';
  const article = `<article class="guide doc">
${docsCrumbs(lang, [{ name: ui.articles }, { name: g.h1 }])}
<h1>${g.h1}</h1>
<p class="lead">${g.lead}</p>
<p class="updated"><time datetime="${guide.updated}">${L.updated(c.date(guide.updated))}</time></p>
${html}
${faq}<aside class="cta">
<h2>${L.cta.h2}</h2>
<p>${L.cta.p}</p>
<p class="get"><a class="download" href="${ROUTES.home(lang)}#download">${L.cta.button}</a><a href="${ROUTES.home(lang)}">${L.cta.more}</a></p>
</aside>
${docsPager(lang, guide.slug)}
</article>`;
  const toc = docsToc(lang, g.faq ? [...headings, { id: 'faq', text: L.faq }] : headings);
  const extras = docsExtras(lang, docs);
  return layout({
    lang, site, css: css + extras.css, paths: guidePaths(guide), title: g.title, description: g.description, ogType: 'article', windows,
    body: docsLayout({ lang, current: guide.slug, article, toc }), scripts: extras.scripts,
    head: guideSchema({ lang, site, guide, url: `${site}${guidePath(lang, guide.slug)}` }),
  });
}

// 主題的總覽（§19）：標題、一句話、每個小頁一張卡片；中文、英文
export function topicPage({ lang, site, css, topic, windows, docs }) {
  const t = topic[lang];
  const ui = DOCS_UI[lang];
  const cards = topic.pages.map((p) => {
    const c = pageContent(lang, topic, p);
    return `<li><a href="${pagePath(lang, topic.id, p.slug)}"><strong>${c.h1}</strong><span>${c.desc}</span></a></li>`;
  }).join('\n');
  const article = `<div class="guide doc docs-overview">
${docsCrumbs(lang, [{ name: t.name }])}
<h1 class="docs-title">${topicIcon(topic.icon)}${t.name}</h1>
<p class="lead">${t.lead}</p>
<ul class="docs-cards">
${cards}
</ul>
${docsPager(lang, topic.id)}
</div>`;
  const updated = topic.pages.map((p) => pageContent(lang, topic, p).updated).sort().at(-1);
  const url = `${site}${docPath(lang, topic.id)}`;
  const title = ui.pageTitle(t.name);
  const extras = docsExtras(lang, docs);
  return layout({
    lang, site, css: css + extras.css, paths: Object.fromEntries(DOC_LANGS.map((l) => [l, docPath(l, topic.id)])), title, description: t.lead, windows,
    body: docsLayout({ lang, current: topic.id, article }), scripts: extras.scripts,
    head: docSchema({ lang, site, url, type: 'CollectionPage', headline: t.name, description: t.lead, updated, crumbs: [{ name: t.name, url }] }),
  });
}

// 小頁（§19）：一頁講一件事；只有一段時沒有 h2，好幾段時每段一個 h2、右邊列出來
export function docPage({ lang, site, css, topic, page, windows, docs }) {
  const c = content[lang];
  const ui = DOCS_UI[lang];
  const d = pageContent(lang, topic, page);
  const figure = (s) => (s.shot ? `\n<figure class="doc-shot">\n${shot(lang, s.shot, c.shots[s.shot], { caption: s.shot === 'recording' ? c.shots.macCredit : '' })}\n</figure>` : '');
  const sections = d.sections.map((s) => (d.single ? `${s.body}${figure(s)}` : `<section>
${anchorHeading(lang, s.id, s.h2)}
${s.body}${figure(s)}
</section>`)).join('\n');
  const topicUrl = docPath(lang, topic.id);
  const article = `<article class="guide doc">
${docsCrumbs(lang, [{ name: topic[lang].name, href: topicUrl }, { name: d.h1 }])}
<h1>${d.h1}</h1>
<p class="lead">${d.desc}</p>
<p class="updated"><time datetime="${d.updated}">${ui.updated(c.date(d.updated))}</time></p>
${sections}
${docsPager(lang, `${topic.id}/${page.slug}`)}
</article>`;
  const url = `${site}${pagePath(lang, topic.id, page.slug)}`;
  const extras = docsExtras(lang, docs);
  return layout({
    lang, site, css: css + extras.css, paths: Object.fromEntries(DOC_LANGS.map((l) => [l, pagePath(l, topic.id, page.slug)])),
    title: ui.pageTitle(d.h1, topic[lang].name), description: d.desc, ogType: 'article', windows,
    body: docsLayout({ lang, current: `${topic.id}/${page.slug}`, article, toc: d.single ? '' : docsToc(lang, d.sections.map((s) => ({ id: s.id, text: s.h2 }))) }),
    scripts: extras.scripts,
    head: docSchema({ lang, site, url, headline: d.h1, description: d.desc, updated: d.updated, crumbs: [{ name: topic[lang].name, url: `${site}${topicUrl}` }, { name: d.h1, url }] }),
  });
}

// 指南的首頁（§19）：上面大的搜尋框，下面每個主題一張卡片（圖示、名稱、一句話、前幾個小頁）；日文的主題、小頁連到英文
export function guidesIndexPage({ lang, site, css, windows, docs }) {
  const ui = DOCS_UI[lang];
  const order = guideOrder(lang);
  const SHOWN = 4;
  const topicCard = (id, icon) => {
    const items = order.filter((i) => i.topic === id);
    if (!items.length) return '';
    const overview = items.find((i) => i.overview);
    const pages = items.filter((i) => !i.overview);
    const en = overview?.english ? ' hreflang="en"' : '';
    const lead = overview ? topicById(id)[overview.english ? 'en' : lang].lead : '';
    const name = overview ? `<a href="${overview.href}"${en}>${overview.label}</a>${overview.english ? `<span class="docs-tag">${ui.english}</span>` : ''}` : ui.articles;
    const more = overview && pages.length > SHOWN ? `<li class="more"><a href="${overview.href}"${en}>${ui.more(pages.length)} →</a></li>` : '';
    const list = (overview ? pages.slice(0, SHOWN) : pages).map((i) => `<li><a href="${i.href}"${i.english ? ' hreflang="en"' : ''}>${i.label}</a></li>`).join('');
    return `<section class="docs-topic-card" id="${id}">
<h2>${topicIcon(icon)}${name}</h2>
${lead ? `<p${overview.english ? ' lang="en"' : ''}>${lead}</p>` : ''}
<ul>${list}${more}</ul>
</section>`;
  };
  const cards = [...TOPICS.map((t) => topicCard(t.id, t.icon)), topicCard('articles', 'articles')].join('\n');
  const article = `<div class="guide doc docs-index">
<h1>${ui.h1}</h1>
<p class="lead">${ui.lead}</p>
${docsSearchBig(lang)}
<div class="docs-topic-cards">
${cards}
</div>
</div>`;
  const modified = [...GUIDES.filter((g) => g[lang]).map((g) => g.updated), ...(DOC_LANGS.includes(lang) ? DOCS.map((d) => d.updated) : [])].sort().at(-1);
  const paths = Object.fromEntries(guidesLangs().map((l) => [l, ROUTES.guides(l)]));
  const extras = docsExtras(lang, docs);
  return layout({
    lang, site, css: css + extras.css, paths, title: ui.title, description: ui.description, windows,
    body: docsLayout({ lang, current: null, article, search: false }), scripts: extras.scripts,
    head: pageSchema({ lang, site, url: `${site}${ROUTES.guides(lang)}`, type: 'CollectionPage', title: ui.title, description: ui.description, modified }),
  });
}
