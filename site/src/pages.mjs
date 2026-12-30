// 首頁、版本說明、404 的 HTML（docs/website.md §4）。白、黑兩個主題跟著瀏覽器換（§29）；只有首頁的示範用 script（§10）。

import { enterprise, enterpriseUpdated } from './enterprise.mjs';
import { enterpriseBody, enterpriseFaq } from './enterprise-page.mjs';
import { legal, legalBody, legalUpdated } from './legal.mjs';
import { pricing, pricingBody, pricingUpdated } from './pricing.mjs';
import { content, LANGS, GITHUB, CONTACT, monthOf, monthLabel } from './content.mjs';
import { demoSection } from './demo-markup.mjs';
import { H } from './home-text.mjs';
import { homeBody } from './home.mjs';
import { windowsBody, smartScreen } from './windows.mjs';
import { iphoneBody } from './iphone-page.mjs';
import { laptop, install, requirements, ph, breaks } from './look.mjs';
import { homeSchema, pageSchema, guideSchema, docSchema, windowsSchema, iphoneSchema, cloudService, AUTHOR_SITE } from './seo.mjs';
import { iphone, APP_STORE_ID, APP_STORE_URL } from './iphone.mjs';
import { GUIDES } from './guides.mjs';
import { CLOUD_PAGES, cloudText, cloudBody } from './cloud.mjs';
import { DOCS, DOCS_UI, DOC_LANGS, TOPICS, topicById, docPath, pagePath, pageContent, guideOrder, docsSidebar, docsSearchBig, docsPager, docsCrumbs, docsToc, anchorHeading, anchorArticle } from './docs.mjs';

export const ROUTES = {
  home: (lang) => `${content[lang].prefix}/`,
  changelog: (lang) => `${content[lang].prefix}/changelog/`,
  guides: (lang) => `${content[lang].prefix}/guides/`,
  // 有 Windows 版的 release 才產生（docs/website.md §16）
  windows: (lang) => `${content[lang].prefix}/windows/`,
  // iPhone 版（docs/website.md §22）
  iphone: (lang) => `${content[lang].prefix}/iphone/`,
  // 企業版（docs/website.md §18）
  enterprise: (lang) => `${content[lang].prefix}/enterprise/`,
  // 方案、隱私權政策、使用條款（§4.12）
  pricing: (lang) => `${content[lang].prefix}/pricing/`,
  privacy: (lang) => `${content[lang].prefix}/privacy/`,
  terms: (lang) => `${content[lang].prefix}/terms/`,
  // 退款政策（拾音雲端的付費方案，§4.12；Paddle 的審核要網站上有）
  refund: (lang) => `${content[lang].prefix}/refund/`,
  cookies: (lang) => `${content[lang].prefix}/cookies/`,
};

// 每一頁都一樣的東西（build.mjs 設一次）：頁首和公告列的 script、最新的 Mac 版（頂部公告列，§4.12）、
// 公告列要不要換成 iPhone 版上架（§22.2）
// platform：照訪客的平台換按鈕、連結的 script（§22.2，每一頁都載入：頁首的「下載」也照訪客的平台）
// sprite：躲在右邊的小精靈的 script（§28），有碼可以送的時候才有；layout 的 sprite: true 是要放的頁面。
// 企業版、法律頁、拾音雲端的網頁不放；iPhone 的介紹頁和指南也不放（App Store 3.1.1：iPhone 版的頁面不給兌換碼）
const SITE = { motion: null, latest: null, iphoneAnnounce: false, platform: null, cloudApi: null, sprite: null };
// cloudApi：有產生拾音雲端的網頁時是 API 的網址，頁首放登入狀態（§25.3）
export function setSite({ motion, latest, iphoneAnnounce = false, platform = null, cloudApi = null, sprite = null }) {
  SITE.cloudApi = cloudApi;
  SITE.sprite = sprite;
  SITE.motion = motion;
  SITE.latest = latest;
  SITE.iphoneAnnounce = iphoneAnnounce;
  SITE.platform = platform;
}

// 頂部公告列（§4.12）：最新 Mac 版的副標，連到版本說明的那一版；日文版的 Release 說明是英文。
// iPhone 版上架那陣子（§22.2）換成 iPhone 版的公告，連到 iPhone 頁
function announceBar(lang) {
  if (SITE.iphoneAnnounce) return `<div class="announce" data-version="iphone">
  <a href="${ROUTES.iphone(lang)}"><span class="a-text">${escape(iphone[lang].announce)}</span></a>
  <button type="button" class="announce-close" aria-label="${content[lang].announce.close}" hidden>×</button>
</div>
`;
  const r = SITE.latest;
  const subtitle = r && (lang === 'zh' ? r.zh : r.en)?.subtitle;
  if (!subtitle) return '';
  const c = content[lang];
  return `<div class="announce" data-version="${escape(r.version)}">
  <a href="${ROUTES.changelog(lang)}#${r.tag}"${lang === 'ja' ? ' lang="en"' : ''}><span class="a-text">${escape(c.announce.label(r.version, subtitle))}</span></a>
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
  computer: '<svg width="17" height="17" viewBox="0 0 20 20" fill="none" stroke="currentColor" stroke-width="1.5" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true"><path d="M10 12.5V3.5M7 6.5l3-3 3 3"/><path d="M6 9H4.5A1.5 1.5 0 0 0 3 10.5v5A1.5 1.5 0 0 0 4.5 17h11a1.5 1.5 0 0 0 1.5-1.5v-5A1.5 1.5 0 0 0 15.5 9H14"/></svg>',
  laptop: '<svg width="20" height="20" viewBox="0 0 20 20" fill="none" stroke="currentColor" stroke-width="1.5" stroke-linejoin="round" aria-hidden="true"><rect x="3.5" y="4" width="13" height="9" rx="1.5"/><path d="M1.5 16h17" stroke-linecap="round"/></svg>',
  desktop: '<svg width="20" height="20" viewBox="0 0 20 20" fill="none" stroke="currentColor" stroke-width="1.5" stroke-linejoin="round" aria-hidden="true"><rect x="2.5" y="3" width="15" height="10.5" rx="1.5"/><path d="M7.5 17h5M10 13.5V17" stroke-linecap="round"/></svg>',
  phone: '<svg width="20" height="20" viewBox="0 0 20 20" fill="none" stroke="currentColor" stroke-width="1.5" stroke-linejoin="round" aria-hidden="true"><rect x="5.5" y="2" width="9" height="16" rx="2"/><path d="M8.8 15.3h2.4" stroke-linecap="round"/></svg>',
  person: '<svg width="18" height="18" viewBox="0 0 18 18" fill="none" stroke="currentColor" stroke-width="1.5" stroke-linecap="round" aria-hidden="true"><circle cx="9" cy="6.5" r="3"/><path d="M3.5 15.5c.8-2.7 2.9-4.2 5.5-4.2s4.7 1.5 5.5 4.2"/></svg>',
  star: '<svg width="15" height="15" viewBox="0 0 16 16" fill="currentColor" aria-hidden="true"><path d="M8 .9l2.2 4.5 4.9.7-3.6 3.5.9 4.9L8 12.2l-4.4 2.3.9-4.9L.9 6.1l4.9-.7z"/></svg>',
  menu: '<svg width="20" height="20" viewBox="0 0 20 20" fill="none" stroke="currentColor" stroke-width="1.6" stroke-linecap="round" aria-hidden="true"><path d="M3.5 6h13M3.5 10h13M3.5 14h13"/></svg>',
};

// 窄螢幕的選單（§22.2）：頁首的連結放不下時，☰ 打開一塊整寬的面板：上面三個平台、下面企業版、方案、指南、版本說明。
// 用 <details>，沒有 JavaScript 也能開關；motion.ts 讓它點外面、按 Esc、點了連結時收起
function mobileMenu(lang, { here, windows, guest }) {
  const c = content[lang];
  const cur = (key) => (here === key ? ' aria-current="page"' : '');
  const platform = (key, href, icon, name) => `<a href="${href}"${cur(key)}>${icon}<span>${name}</span></a>`;
  const links = [
    ['enterprise', ROUTES.enterprise(lang), enterprise[lang].navLabel],
    ['pricing', ROUTES.pricing(lang), pricing[lang].navLabel],
    guidesLangs().includes(lang) && ['guides', ROUTES.guides(lang), c.guides.nav],
    ['changelog', ROUTES.changelog(lang), c.nav.changelog],
  ].filter(Boolean);
  return `<details class="menu">
    <summary aria-label="${c.nav.menu}">${ICON.menu}</summary>
    <nav class="menu-panel" aria-label="${c.nav.menu}">
${SITE.cloudApi ? `      <a class="menu-account" href="${content[lang].prefix}/account/" hidden><span class="avatar" aria-hidden="true"></span><span class="menu-account-text"><b class="who"></b><span>${cloudText[lang].nav.account}</span></span></a>
` : ''}${guest ? `      <a class="menu-signin" href="${cloudSignin(lang)}"><span class="avatar guest" aria-hidden="true">${ICON.person}</span><span class="menu-account-text"><b>${cloudText[lang].nav.signin}</b><span>${cloudText[lang].nav.signinHint}</span></span></a>
` : ''}      <div class="menu-platforms">${platform('home', ROUTES.home(lang), ICON.laptop, 'Mac')}${windows ? platform('windows', ROUTES.windows(lang), ICON.desktop, 'Windows') : ''}${platform('iphone', ROUTES.iphone(lang), ICON.phone, 'iPhone')}</div>
      <ul class="menu-links">${links.map(([key, url, text]) => `<li><a href="${url}"${cur(key)}>${text}</a></li>`).join('')}</ul>
    </nav>
  </details>`;
}

// 拾音雲端的登入頁，登入完到「我的訂閱」
const cloudSignin = (lang) => `${content[lang].prefix}/signin/?return=${encodeURIComponent(`${content[lang].prefix}/account/`)}`;

// 頁首的登入狀態（§25.3）：先是「登入」（guest：登入頁自己不放）；登入過拾音雲端的瀏覽器 motion.js 去查，確認了換成頭像和名字，點了到「我的訂閱」
function headAccount(lang, { guest }) {
  return `${guest ? `<a class="head-signin" href="${cloudSignin(lang)}" aria-label="${cloudText[lang].nav.signin}">${ICON.person}<span>${cloudText[lang].nav.signin}</span></a>\n  ` : ''}<a class="head-account" href="${content[lang].prefix}/account/" data-api="${escape(SITE.cloudApi)}" data-label="${escape(`${cloudText[lang].nav.account}${lang === 'en' ? ': ' : '：'}{name}`)}" hidden><span class="avatar" aria-hidden="true"></span><span class="who"></span></a>`;
}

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

// 中文、日文照詞斷（word-break: keep-all）的頁面：長句子裡可以換行的位置整頁一起補（look.mjs 的 breaks）
const KEEP_ALL = new Set(['home', 'windows', 'iphone', 'pricing', 'enterprise', 'changelog']);

// 共用的外框：head、頁首、頁尾。route 是 ROUTES 的鍵；404 頁沒有 route，不放 canonical，語言選單連到各語言首頁
// paths：沒有 route 的頁面（教學、比較，§14.2）各語言的網址，只列有這一頁的語言；沒有的語言，語言選單連到那個語言的首頁
// head：首頁的示範樣式、各頁的結構化資料；scripts：只有首頁用（示範）
// noindex：有各語言的網址（語言選單切到同一頁），但不給搜尋引擎（雲端的頁面，§20）
// holdIndex：Google 收錄官網之前先不給收的頁面（指南的主題、小頁，法律頁，§14.6）：canonical、分享預覽照舊，只多一個 noindex
// 還沒有那個語言的內容、先不給搜尋引擎的頁面（docs/website.md §30.4）；build.mjs 的 sitemap 也看這份
export const HELD = { changelog: ['ja'], guides: ['ja'] };

function layout({ lang, site, css, route, paths, title, description, body, head = '', scripts = '', ogType = 'website', windows = null, motion = null, noindex = false, holdIndex = false, ownMain = false, sprite = false }) {
  const c = content[lang];
  const others = LANGS.filter((l) => l !== lang);
  const target = route || 'home';
  const href = (l) => (paths ? paths[l] ?? ROUTES.home(l) : ROUTES[target](l));
  // 先不給搜尋引擎的語言（§30.4）：那一頁 noindex，其他語言的 hreflang 不列它
  const held = HELD[route ?? (paths?.[lang] === ROUTES.guides(lang) ? 'guides' : '')] ?? [];
  holdIndex ||= held.includes(lang);
  const alternates = (paths ? LANGS.filter((l) => paths[l]) : LANGS).filter((l) => l === lang || !held.includes(l));
  const indexable = !noindex && Boolean(route || paths);
  // 頁首（§4.12、§22.2）：三個平台並排、目前這一頁的那一項底下一條線；指南的各頁沒有 route，看網址
  const here = route ?? (paths && Object.values(paths).some((p) => p.includes('/guides/')) ? 'guides' : null);
  // 登入頁（含 app 的登入）不放頁首的「登入」
  const guest = SITE.cloudApi && !(paths?.[lang] ?? '').startsWith(`${c.prefix}/signin/`);
  const navLink = (key, href, text) => `<a class="sub" href="${href}"${here === key ? ' aria-current="page"' : ''}>${text}</a>`;
  // 頁首的「下載」：Windows、iPhone 頁到這一頁的下載區；其他頁到首頁的，用 Windows、iPhone 的訪客到那個平台的（platform.js）
  const onPlatformPage = route === 'windows' || route === 'iphone';
  const headDownload = `<a class="head-download" href="${onPlatformPage ? '' : ROUTES.home(lang)}#download"${onPlatformPage ? ''
    : (windows ? altFor('windows', c.head.download, `${ROUTES.windows(lang)}#download`) : '') + altFor('iphone', c.head.download, `${ROUTES.iphone(lang)}#download`)}>${c.head.download}</a>`;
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
<meta name="twitter:card" content="summary_large_image">${holdIndex ? '\n<meta name="robots" content="noindex, follow">' : ''}`
    : '<meta name="robots" content="noindex">';
  return `<!doctype html>
<html lang="${c.lang}">
<head>
<meta charset="utf-8">
<meta name="viewport" content="width=device-width, initial-scale=1">
<title>${escape(title)}</title>
<meta name="description" content="${escape(description)}">
${seo}
<meta name="theme-color" media="(prefers-color-scheme: light)" content="#FFFFFF">
<meta name="theme-color" media="(prefers-color-scheme: dark)" content="#000000">
<link rel="icon" href="/favicon.ico" sizes="48x48">
<link rel="icon" type="image/png" sizes="64x64" href="/favicon.png">
<link rel="apple-touch-icon" href="/apple-touch-icon.png">
<style>
${css}</style>
${head}</head>
<body>
<!--email_off-->
<a class="skip" href="#main">${c.nav.skip}</a>
${announceBar(lang)}<header class="site-head">
<div class="top">
  <a class="home" href="${ROUTES.home(lang)}"><img src="/favicon.png" alt="" width="26" height="26">${c.appName}</a>
  <nav aria-label="${c.nav.label}">
    ${navLink('home', ROUTES.home(lang), 'Mac')}
${windows ? `    ${navLink('windows', ROUTES.windows(lang), 'Windows')}\n` : ''}    ${navLink('iphone', ROUTES.iphone(lang), 'iPhone')}
    <span class="nav-sep" aria-hidden="true"></span>
    ${navLink('enterprise', ROUTES.enterprise(lang), enterprise[lang].navLabel)}
    ${navLink('pricing', ROUTES.pricing(lang), pricing[lang].navLabel)}
${guidesLangs().includes(lang) ? `    ${navLink('guides', ROUTES.guides(lang), c.guides.nav)}\n` : ''}  </nav>
  ${languageMenu(lang, href)}
${SITE.cloudApi ? `  ${headAccount(lang, { guest })}
` : ''}  ${headDownload}
  ${mobileMenu(lang, { here, windows, guest })}
</div>
</header>
${ownMain ? body : `<main id="main" tabindex="-1">
${lang !== 'en' && KEEP_ALL.has(route) ? breaks(body, lang) : body}
</main>`}
${footer(lang, { windows, href, others })}
${scripts}${SITE.platform ? `<script src="${SITE.platform}"></script>\n` : ''}${(motion ?? SITE.motion) ? `<script src="${motion ?? SITE.motion}"></script>\n` : ''}${sprite && SITE.sprite ? `<script src="${SITE.sprite}"></script>\n` : ''}<!--/email_off-->
</body>
</html>
`;
}

// 頁尾（§4.12）：產品、資源、關於、語言四欄，最下面版權；品牌那一欄一句說明（「開源」只寫在 Mac、Windows 旁邊，§22）
function footer(lang, { windows, href, others }) {
  const c = content[lang], f = c.footerCols;
  const col = (title, links) => `<div><h2>${title}</h2><ul>${links.filter(Boolean).map((l) => `<li>${l}</li>`).join('')}</ul></div>`;
  const a = (url, text, extra = '') => `<a href="${url}"${extra}>${text}</a>`;
  return `<footer>
<div class="foot">
  <div class="foot-brand"><a class="home" href="${ROUTES.home(lang)}"><img src="/favicon.png" alt="" width="22" height="22">${c.appName}</a><p>${c.footer.tagline}</p></div>
  ${col(f.product, [a(`${ROUTES.home(lang)}#how`, c.nav.features), a(`${ROUTES.home(lang)}#download`, f.download), windows && a(ROUTES.windows(lang), f.windows), a(ROUTES.iphone(lang), iphone[lang].navLabel), a(ROUTES.enterprise(lang), enterprise[lang].navLabel), a(ROUTES.pricing(lang), pricing[lang].navLabel), a(ROUTES.changelog(lang), c.nav.changelog)])}
  ${col(f.resources, [guidesLangs().includes(lang) && a(ROUTES.guides(lang), c.guides.nav), guidesLangs().includes(lang) && a(`${ROUTES.guides(lang)}#articles`, f.articles), a(GITHUB, 'GitHub'), a('/discord', 'Discord'), a(`${GITHUB}/issues`, f.issues)])}
  ${col(f.about, [a(ROUTES.privacy(lang), legal[lang].nav.privacy), a(ROUTES.terms(lang), legal[lang].nav.terms), a(ROUTES.refund(lang), legal[lang].nav.refund), a(ROUTES.cookies(lang), legal[lang].nav.cookies), a(`${GITHUB}/blob/main/LICENSE`, f.license), a(`mailto:${CONTACT}`, f.contact), a(AUTHOR_SITE, 'Wei Builds')])}
  ${col(f.language, [`<span aria-current="true">${c.label}</span>`, ...others.map((l) => a(href(l), content[l].label, ` lang="${content[l].lang}" hreflang="${content[l].lang}"`))])}
</div>
<p class="foot-copy">${f.copyright}</p>
</footer>`;
}

// 截圖：優先用 AVIF（960 寬和原尺寸），PNG 當備援。first 是第一屏那張，不延後載入
// win：Windows 版的截圖（docs/images/windows，§16.1），網頁上只用 summary（1778×1064）；Mac 的 2400×1560。兩種都多一張黑主題用的（-dark，§16.5）
function shot(lang, name, alt, { first = false, caption = '', win = false, narrow = '', wide = '960px' } = {}) {
  const dir = content[lang].images + (win ? '/windows' : '');
  const [width, height] = win ? [1778, 1064] : [2400, 1560];
  const loading = first ? 'fetchpriority="high"' : 'loading="lazy" decoding="async"';
  // narrow：手機上裁切過的圖實際畫得比框寬，照畫出來的寬度挑檔案
  const sizes = `sizes="${narrow ? `(max-width: 700px) ${narrow}, ` : ''}(max-width: 1000px) calc(100vw - 40px), ${wide}"`;
  const avif = (file) => `type="image/avif" srcset="${dir}/${file}-960.avif 960w, ${dir}/${file}.avif ${width}w" ${sizes}`;
  return `<picture>
  <source media="(prefers-color-scheme: dark)" ${avif(`${name}-dark`)}>
  <source ${avif(name)}>
  <img class="shot" src="${dir}/${name}.png" width="${width}" height="${height}" alt="${escape(alt)}" ${loading}>
</picture>${caption ? `\n<figcaption>${caption}</figcaption>` : ''}`;
}

// 介紹影片（docs/website.md §15）：不自動播放、不先下載，按了才載入。
// versions：各影片（連同封面）的雜湊（build.mjs 算），接在網址後面，換了影片瀏覽器才不會用快取裡的舊檔、舊封面
export const videoPath = (lang) => `/videos/shiyin-promo-${content[lang].video.file}`;

// GitHub 數據（docs/website.md §11）：下載次數寫在下載區的那一句裡，星星數在點星的按鈕上
const formatNumber = (lang, n) => new Intl.NumberFormat({ zh: 'zh-TW', en: 'en-US', ja: 'ja-JP' }[lang]).format(n);

// 點星（§12）：第一屏下載的旁邊一顆，下載區的最後一句加一顆；星星數讀不到就不寫。只放在 Mac、Windows（開源的那兩個）的頁面
const starButton = (lang, stats) => `<a class="star-btn" href="${GITHUB}">${ICON.star}${H[lang].get.star[1]}${stats?.stars > 0 ? ` <span>${formatNumber(lang, stats.stars)}</span>` : ''}</a>`;
const starAsk = (lang, stats) => `<div class="star-ask"><p>${ph(H[lang].get.star[0])}</p>${starButton(lang, stats)}</div>`;

// App Store 的徽章（§22.1）：Apple 官方的黑色徽章，不改圖；一個版面只放一個
const appStoreBadge = (lang) => `<a class="app-store" href="${content[lang].prefix}/download/iphone"><img src="/images/${iphone[lang].badge.file}" width="${iphone[lang].badge.width}" height="50" alt="${escape(iphone[lang].badgeAlt)}"></a>`;

// 首屏的按鈕、小字照訪客的平台換的字（platform.js，§22.2）
const altFor = (platform, text, href) => ` data-alt-${platform}="${escape(text)}"${href ? ` data-alt-${platform}-href="${href}"` : ''}`;

// Safari 的智慧型 App 橫幅（§22.1）：用 iPhone 打開首頁、iPhone 頁時上面出現「打開／取得」
const smartBanner = `<meta name="apple-itunes-app" content="app-id=${APP_STORE_ID}">\n`;

// 常見問題：「有 Windows 版嗎」的答案看有沒有 Windows 版（§16.2）
// 有 Windows 版時一起寫 iPhone 版（§22.2）
export function faqItems(lang, win) {
  const f = content[lang].faq;
  return [...f.items, [f.windows.q, win ? iphone[lang].platformsFaq(ROUTES.windows(lang), ROUTES.iphone(lang)) : f.windows.dev]];
}

// 手機上看到的人把下載連結傳到電腦（§26.1）：motion.ts 開系統的分享面板或複製連結，沒有 JavaScript 時寄 email。
// 連到下載區、不直接給 DMG：傳到 Windows 電腦的人打開後照自己的平台換（platform.js）。CSS 只在手機、觸控裝置上顯示
function sendToComputer(lang, url) {
  const t = content[lang].share;
  const mail = `mailto:?subject=${encodeURIComponent(t.title)}&body=${encodeURIComponent(t.body + url)}`;
  return `<div class="send-link"><a class="send" href="${escape(mail)}" data-url="${escape(url)}" data-title="${escape(t.title)}" data-copied="${escape(t.copied)}">${ICON.computer}<span aria-live="polite">${t.button}</span></a></div>`;
}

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

// 下載（docs/website.md §29.8）：三台裝置並排，各自裝著真的畫面；first 是這一頁的平台，排第一。
// 訪客自己的平台由 platform.js 排到最前面，只有第一顆按鈕是黑的
function getDevices(lang, { mac, win, ios, first = 'mac' }) {
  const c = content[lang], d = c.windowsPage.download_, ip = iphone[lang].download, t = H[lang].get;
  const device = (id, name, need, get, links, picture, attrs = '') => `<div class="platform" data-platform="${id}"${attrs}>
  <div class="pf-dev" aria-hidden="true">${picture}</div>
  <h3>${name}<span class="platform-you" hidden>${c.platformYou}</span></h3>
  <p class="pf-need">${need.replace(/(Apple|iOS|macOS|Windows) (Silicon|\d+)/g, '$1&nbsp;$2')}</p>
  <p class="get">${get}</p>
  <p class="platform-links">${links}</p>
</div>`;
  const button = (dl, text) => `<a class="download" href="${escape(dl.url)}" title="${escape(dl.name)}">${text}</a>`;
  const news = (href, version) => `<a href="${escape(href)}">${t.whatsNew(version)}</a>`;
  const small = { narrow: '80vw', wide: '340px' };
  const devices = {
    mac: device('mac', c.download.mac.h3, c.download.rows[0][1], button(mac.dmg, c.download.mac.button),
      first === 'mac' ? news(`${ROUTES.changelog(lang)}#${mac.tag}`, mac.version) : `<a href="${ROUTES.home(lang)}">${c.download.mac.more}</a>`,
      laptop(`${shot(lang, 'summary', '', small)}<span class="isle"></span>`, { wall: 'wall-gold-1' })),
    windows: win && device('windows', c.download.windows.h3, d.rows[0][1], button(win.x64, c.download.windows.button),
      `<a class="arm-link" href="${escape(win.arm64.url)}" title="${escape(win.arm64.name)}">${d.arm}</a>${first === 'windows' ? news(win.url, win.version) : `<a href="${ROUTES.windows(lang)}">${c.download.windows.more}</a>`}`,
      laptop(shot(lang, 'summary', '', { ...small, win: true }), { windows: true, wall: 'wall-pearl' }), ` data-arm="${escape(win.arm64.url)}" data-arm-title="${escape(win.arm64.name)}" data-x64-label="${escape(d.x64)}"`),
    iphone: ios && device('iphone', ip.h3, ip.card, `<a class="download" href="${c.prefix}/download/iphone">${iphone[lang].badgeAlt}</a>`,
      first === 'iphone' ? news(APP_STORE_URL, ios.version) : `<a href="${ROUTES.iphone(lang)}">${ip.more}</a>`, phoneShot(lang, 'notes')),
  };
  return `<div class="platforms">\n${[devices[first], ...Object.keys(devices).filter((k) => k !== first).map((k) => devices[k])].filter(Boolean).join('\n')}\n</div>`;
}

// 三台裝置擺在一起（方案頁的「一個帳號」）：中間是 Mac，後面是 Windows 的筆電，前面是 iPhone
const deviceTrio = (lang, windows) => `${windows ? laptop(shot(lang, 'summary', '', { narrow: '90vw', wide: '620px', win: true }), { windows: true, wall: 'wall-pearl' }) : ''}${laptop(`${shot(lang, 'summary', '', { narrow: '90vw', wide: '760px' })}<span class="isle"></span>`, { wall: 'wall-gold-2' })}${phoneShot(lang, 'notes')}`;

// 首屏按鈕旁邊的兩個連結：另外兩個平台（platform.js 照訪客的平台換一組）；page 是這一頁的平台，判斷不出來時用它的那一組
function otherPlatforms(lang, win, page = 'mac') {
  const c = content[lang], ip = iphone[lang].download;
  const link = (href, text) => `<a href="${href}">${text}</a>`;
  const names = { mac: [page === 'mac' ? '#download' : ROUTES.home(lang), c.download.mac.h3], windows: [page === 'windows' ? '#download' : ROUTES.windows(lang), c.download.windows.h3], iphone: [ROUTES.iphone(lang), ip.h3] };
  const all = ['mac', ...(win ? ['windows'] : []), 'iphone'];
  const sets = Object.fromEntries(all.map((k) => [k, k === 'iphone' ? link(ROUTES.iphone(lang), ip.more) : all.filter((x) => x !== k).map((x) => link(...names[x])).join('')]));
  // 主要的按鈕只有首頁會照訪客的平台換；其他頁電腦上都是這一頁的平台，連結也一樣，只有 iPhone 的訪客另外一組
  const swap = page === 'mac' ? all : [page, 'iphone'];
  const others = swap.filter((k) => k !== page).join(' ');
  return swap.map((k) => `<span class="mast-also" ${k === page ? `data-off="${others}"` : `data-on="${k}" hidden`}>${sets[k]}</span>`).join('');
}

// 沒有 JavaScript 時：畫出來的會議畫面由 /stage/ 放進來，沒有就不留空的框；左右的段落（隱私、各一半的）剩字那一邊，排成一欄
const noArt = '.keep-art { display: none !important; } @media (min-width: 1101px) { .keep { grid-template-columns: minmax(0, 1fr) !important; padding-inline: var(--side) !important; } .keep > * { grid-column: 1 !important; margin-inline: 0 !important; } }';
const noStage = (more = '') => `<noscript><style>${more ? `${more}, ` : ''}.gal, .half:not(.half-box) .half-art { display: none; } .half:not(.half-box) { grid-template-columns: minmax(0, 1fr); padding-inline: var(--side); } .half:not(.half-box) .half-text { padding: 0; } ${noArt}</style></noscript>\n`;
// iPhone 頁只有隱私那一張是畫的，其他都是真的截圖
const noKeepArt = `<noscript><style>${noArt}</style></noscript>\n`;

// 首頁（docs/website.md §29）：版面和字在 home.mjs，這裡把下載、示範、連結這些帶進去
export function homePage({ lang, site, css, lookCss, lookScript, homeCss, homeScript, releases, windows, ios, demo, stats, videos, motion }) {
  const c = content[lang], t = H[lang], ip = iphone[lang], w = c.windowsPage;
  const latest = releases[0];
  const altWin = (text, href) => (windows ? altFor('windows', text, href) : '');
  const v = c.video, version = videos?.[v.file] ? `?v=${videos[v.file]}` : '';
  const faq = faqItems(lang, windows);
  const guides = GUIDES.filter((g) => g[lang]);
  const body = homeBody(t, {
    h1: c.intro.h1, h1Alt: altWin(w.h1) + altFor('iphone', ip.hero.h1), slogan: c.slogan, lead: c.intro.lead,
    downloadAlt: altWin(t.downloadWindows, `${ROUTES.windows(lang)}#download`) + altFor('iphone', ip.badgeAlt, `${c.prefix}/download/iphone`),
    others: starButton(lang, stats) + otherPlatforms(lang, windows),
    send: sendToComputer(lang, `${site}${ROUTES.home(lang)}#download`),
    small: c.intro.small, smallAlt: altWin(w.small) + altFor('iphone', ip.small),
    demo: demoSection(lang, { mac: t.mac, fallback: shot(lang, 'summary', c.shots.summary, { first: true }) }),
    docs: (slug) => (slug.startsWith('/') ? c.prefix + slug : docPath(lang, slug)),
    video: { src: `${videoPath(lang)}.mp4${version}`, poster: `${videoPath(lang)}.jpg${version}`, label: v.name, seconds: v.seconds },
    privacy: { more: `<a href="${docPath(lang, c.privacy.docs)}">${c.privacy.more}</a>`, notes: [t.privacy.chosen.mac, c.privacy.enterpriseContact, ip.homeNote(`${ROUTES.iphone(lang)}#privacy`)] },
    downloads: stats?.downloads > 0 ? formatNumber(lang, stats.downloads) : '', github: `<a href="${GITHUB}">GitHub</a>`,
    platforms: getDevices(lang, { mac: latest, win: windows, ios }), star: starAsk(lang, stats),
    install: install([
      [c.download.firstOpen.replace(/[：:]$/, ''), `<ol>${c.download.steps.map((x) => `<li>${x}</li>`).join('')}</ol>\n<p>${c.download.note}</p>`],
      [c.fold.requirements, requirements(c.download.rows.slice(0, -1))],
    ]),
    faq,
    guides: guides.length ? `\n\n<section class="read-on">\n<h2>${t.guides}</h2>\n<ul>${guides.map((g) => `<li><a href="${guidePath(lang, g.slug)}">${g[lang].h1}</a></li>`).join('')}</ul>\n</section>` : '',
  });
  return layout({
    lang, site, css: css + demo.css + lookCss + homeCss, route: 'home', title: c.meta.title, description: c.meta.description, body, windows, motion, sprite: true,
    // 桌布是第一屏最大的一張圖：跟頁面一起先載入（照主題和螢幕的倍率挑，跟 look.css 的 .wall-gold-1 一樣）。沒有 JavaScript 時筆電裡放截圖，示範會議的字由 /stage/ 放進來，沒有就不留空的框
    head: `${[['light', 'gold-1'], ['dark', 'gold-1-night']].flatMap(([scheme, file]) => [['max-resolution: 1dppx', `${file}-1200`], ['min-resolution: 1.01dppx', file]].map(([screen, name]) => `<link rel="preload" as="image" type="image/avif" href="/images/home/${name}.avif" media="(prefers-color-scheme: ${scheme}) and (${screen})" fetchpriority="high">\n`)).join('')}${noStage('.demo-frame, .demo-bar, .demo-cap')}` + smartBanner + homeSchema({ lang, site, latest, faq }),
    scripts: `<script src="${demo.script}"></script>\n<script src="${lookScript}"></script>\n<script src="${homeScript}"></script>\n`,
  });
}

// 方案頁（§25.2）：拾音雲端的方案卡、比較、保證、常見問題，企業版在最下面一條；cloudPages：有產生雲端網頁時按鈕到登入、結帳，沒有時到 iPhone 頁
export function pricingPage({ lang, site, css, lookCss, plansCss, pricingCss, windows, cloudPages }) {
  const t = pricing[lang];
  const prefix = content[lang].prefix;
  return layout({
    lang, site, css: css + lookCss + plansCss + pricingCss, route: 'pricing', title: t.title, description: t.description, windows, sprite: true,
    head: pageSchema({ lang, site, route: 'pricing', title: t.title, description: t.description, modified: pricingUpdated, crumb: t.navLabel, faq: t.faq.items, more: [cloudService({ lang, site })] }),
    body: pricingBody(lang, { escape, devices: deviceTrio(lang, windows), hrefs: {
      download: `${ROUTES.home(lang)}#download`, iphone: ROUTES.iphone(lang), enterprise: ROUTES.enterprise(lang), refund: ROUTES.refund(lang),
      signin: cloudPages ? cloudSignin(lang) : null,
      checkout: cloudPages ? `${prefix}/checkout/` : null,
      // 兌換碼（雲端 design §21.4）：app 的「升級方案…」打開這一頁，在這裡就能兌，app 不用改
      redeem: cloudPages ? `${prefix}/redeem/` : null,
    } }),
  });
}

// 隱私權政策、使用條款、退款政策、Cookie 政策（§4.12）：kind 是 privacy、terms、refund 或 cookies
export function legalPage({ lang, site, css, windows, kind }) {
  const t = legal[lang][kind];
  return layout({
    lang, site, css, route: kind, title: t.title, description: t.description, windows, holdIndex: true,
    head: pageSchema({ lang, site, route: kind, title: t.title, description: t.description, modified: legalUpdated }),
    body: `<div class="legal-page">\n${legalBody(lang, kind, { contact: CONTACT, escape, links: { pricing: ROUTES.pricing(lang), refund: ROUTES.refund(lang), privacy: ROUTES.privacy(lang), terms: ROUTES.terms(lang), cookies: ROUTES.cookies(lang) } })}\n</div>`,
  });
}

// 企業版的分頁（docs/website.md §18）：公司自己架伺服器、員工用拾音；寫信洽詢，不放價格
export function enterprisePage({ lang, site, css, lookCss, lookScript, enterpriseCss, windows, motion }) {
  const t = enterprise[lang];
  return layout({
    lang, site, css: css + lookCss + enterpriseCss, route: 'enterprise', title: t.title, description: t.description, windows, motion,
    scripts: `<script src="${lookScript}"></script>\n`,
    head: noStage('.first { display: block; } .first .mast { height: auto; padding-bottom: 0; } .first .mast-go { margin-right: 0; } .ent-stage') + pageSchema({ lang, site, route: 'enterprise', title: t.title, description: t.description, modified: enterpriseUpdated, crumb: enterprise[lang].navLabel, faq: enterpriseFaq(lang) }),
    body: enterpriseBody(lang, { contact: CONTACT, escape }),
  });
}

// Windows 版的頁面（docs/website.md §16.1、§29.9）：有 Windows 版的 release 才產生；版面在 windows.mjs
export function windowsPage({ lang, site, css, lookCss, lookScript, windowsCss, releases, windows: win, ios, stats, motion }) {
  const c = content[lang], w = c.windowsPage, d = w.download_, ip = iphone[lang], t = H[lang];
  const send = sendToComputer(lang, `${site}${ROUTES.windows(lang)}#download`);
  // 走到這一頁的人要的就是 Windows 版：用 Mac 看的人按鈕也不換，旁邊有「Mac 版」
  const body = windowsBody(lang, {
    mast: {
      big: c.slogan, h1: w.h1, lead: `${w.lead} <span data-off="iphone">${t.keep}</span>`,
      go: `<a class="download" href="#download"${altFor('iphone', ip.badgeAlt, `${c.prefix}/download/iphone`)}>${t.downloadWindows}</a>${starButton(lang, stats)}${otherPlatforms(lang, win, 'windows')}`,
      send, small: w.small, smallAttrs: altFor('iphone', ip.small),
    },
    send,
    shot: shot(lang, 'summary', w.shots.summary, { first: true, win: true, narrow: '120vw', wide: '860px' }),
    docs: (slug) => (slug.startsWith('/') ? c.prefix + slug : docPath(lang, slug)),
    privacy: { more: `<a href="${docPath(lang, w.privacy.docs)}">${w.privacy.more}</a>`, notes: [t.privacy.chosen.windows, c.privacy.enterpriseContact] },
    downloads: stats?.downloads > 0 ? formatNumber(lang, stats.downloads) : '', github: `<a href="${GITHUB}">GitHub</a>`,
    platforms: getDevices(lang, { mac: releases[0], win, ios, first: 'windows' }), star: starAsk(lang, stats),
    install: `${install([
      [d.firstOpen.replace(/[：:]$/, ''), `<ol>${d.steps.map((x) => `<li>${x}</li>`).join('')}</ol>`],
      [c.fold.requirements, requirements(d.rows.slice(0, -1))],
    ])}
${smartScreen(lang, d.smartscreen, win.x64.name)}
<p class="after-install">${d.sac}</p>
<p class="after-install">${d.note}</p>`,
    faq: w.faq,
  });
  return layout({
    lang, site, css: css + lookCss + windowsCss, route: 'windows', title: w.title, description: w.description, body, windows: win, motion, sprite: true,
    head: noStage() + windowsSchema({ lang, site, win }), scripts: `<script src="${lookScript}"></script>\n`,
  });
}

// iPhone 版的截圖（§22.1）：模擬器截圖，660×1434，只有 AVIF 一種大小，多一張黑主題用的（-dark）；不畫 iPhone 的外框（Apple 的行銷規定）
const phonePicture = (file, img) => `<picture><source media="(prefers-color-scheme: dark)" type="image/avif" srcset="${file}-dark.avif"><source type="image/avif" srcset="${file}.avif"><img src="${file}.png" ${img}></picture>`;
function phoneShot(lang, name, { first = false } = {}) {
  return phonePicture(`${content[lang].images}/iphone/${name}`, `class="phone-shot" width="660" height="1434" alt="${escape(iphone[lang].shots[name])}" ${first ? 'fetchpriority="high"' : 'loading="lazy" decoding="async"'}`);
}

// iPhone 版的頁面（docs/website.md §22.1、§29.10）：版面在 iphone-page.mjs；ios 是 App Store 讀來的版本資料（§22.6）。
// 沒有「最近更新」：App Store 的更新說明會寫到打賞，官網不放（§13）
export function iphonePage({ lang, site, css, lookCss, lookScript, iphoneCss, releases, windows: win, ios, motion }) {
  const c = content[lang], t = iphone[lang], d = t.download, h = H[lang];
  const link = (href, text) => `<a href="${href}">${text}</a>`;
  const body = iphoneBody(t, {
    mast: {
      big: c.slogan, h1: t.h1, lead: t.lead.split(/ ?<br>/)[0],
      go: `${appStoreBadge(lang)}<span class="mast-also">${link(ROUTES.home(lang), c.download.mac.h3)}${win ? link(ROUTES.windows(lang), c.download.windows.h3) : ''}</span>`, small: t.small,
    },
    shot: (name, first = false) => phoneShot(lang, name, { first }),
    guide: docPath(lang, 'iphone'),
    duo: phonePicture(`${c.images}/duo/notes`, `width="1426" height="1002" alt="${escape(t.duo.alt)}" loading="lazy" decoding="async"`),
    pad: phonePicture(`${c.images}/ipad/notes`, `width="1032" height="1376" alt="${escape(t.ipad.alt)}" loading="lazy" decoding="async"`),
    privacyMore: link(`${ROUTES.privacy(lang)}#iphone`, t.privacy.more),
    pricing: `${ROUTES.pricing(lang)}#cloud`,
    get: h.get.h2, platforms: getDevices(lang, { mac: releases[0], win, ios, first: 'iphone' }),
    install: install([
      [d.firstOpen.replace(/[：:]$/, ''), `<ol>${d.steps.map((x) => `<li>${x}</li>`).join('')}</ol>\n<p>${d.note}</p>`],
      [c.fold.requirements, requirements(d.rows(Math.round(ios.bytes / 1e6)))],
    ]),
    faqTitle: h.faq,
  });
  return layout({
    lang, site, css: css + lookCss + iphoneCss, route: 'iphone', title: t.title, description: t.description, body, windows: win, motion,
    head: noKeepArt + smartBanner + iphoneSchema({ lang, site, ios }), scripts: `<script src="${lookScript}"></script>\n`,
  });
}

// 版本說明（docs/website.md §26.2）：搜尋、只列最新 10 版由 changelog.ts 做，沒有 JavaScript 時全部版本都在
export const feedPath = (lang) => `${ROUTES.changelog(lang)}feed.xml`;

export function changelogPage({ lang, site, css, releases, windows, changelogScript }) {
  const c = content[lang];
  const t = c.changelog;
  // 依月份清單：每個月連到那個月最新的那一版
  const months = [];
  for (const r of releases) {
    const month = monthOf(r.date);
    if (months.at(-1)?.month !== month) months.push({ month, tag: r.tag });
  }
  const articles = releases.map((r, i) => {
    const notes = releaseNotes(lang, r);
    const links = [
      i === 0 && r.dmg ? `<a href="${escape(r.dmg.url)}">${c.changelog.download}</a>` : '',
      `<a href="${escape(r.url)}">${c.changelog.release}</a>`,
    ].filter(Boolean);
    return `<article id="${r.tag}">
  <header><h2><span>${c.changelog.name} </span>${r.version}</h2>
  <p class="meta"><span>${escape(c.date(r.date))}</span>${links.join('')}</p></header>
  <div>${notes.subtitle}
  ${notes.items}</div>
</article>`;
  });
  const body = `<div class="log">
<h1>${t.h1}</h1>
<p class="lead">${t.lead}</p>
<p class="follow">${t.follow}</p>
<div class="log-tools">
  <input type="search" class="log-search" placeholder="${escape(t.search)}" aria-label="${escape(t.searchLabel)}" data-found="${escape(t.found)}" data-none="${escape(t.none)}" hidden>
  <nav class="log-months" aria-label="${t.months}">${months.map((m) => `<a href="#${m.tag}">${monthLabel(lang, m.month)}</a>`).join('')}</nav>
  <a class="log-rss" href="${feedPath(lang)}">${t.rss}</a>
</div>
<p class="log-status" role="status"></p>
${articles.join('\n')}
<button type="button" class="log-older" data-label="${escape(t.older)}" hidden></button>
</div>`;
  const title = c.meta.changelogTitle;
  const description = c.meta.changelogDescription;
  const head = `<link rel="alternate" type="application/atom+xml" title="${escape(t.feedTitle)}" href="${feedPath(lang)}">\n` + pageSchema({ lang, site, route: 'changelog', title, description, modified: releases[0].date, crumb: t.h1 });
  const scripts = changelogScript ? `<script src="${changelogScript}"></script>\n` : '';
  return layout({ lang, site, css, route: 'changelog', title, description, body, head, scripts, windows, sprite: true });
}

// 版本說明的 Atom（docs/website.md §26.2）：訂閱閱讀器用；日文版放英文內容（同版本說明頁）
export function changelogFeed({ lang, site, releases }) {
  const c = content[lang];
  const page = `${site}${ROUTES.changelog(lang)}`;
  const entries = releases.map((r) => {
    const notes = releaseNotes(lang, r);
    return `  <entry>
    <title>${escape(`${c.changelog.name} ${r.version}`)}</title>
    <link rel="alternate" type="text/html" href="${page}#${r.tag}"/>
    <id>${page}#${r.tag}</id>
    <updated>${r.date}</updated>
    <content type="html">${escape(notes.subtitle + notes.items)}</content>
  </entry>`;
  });
  return `<?xml version="1.0" encoding="utf-8"?>
<feed xmlns="http://www.w3.org/2005/Atom" xml:lang="${c.lang}">
  <title>${escape(c.changelog.feedTitle)}</title>
  <link rel="self" type="application/atom+xml" href="${site}${feedPath(lang)}"/>
  <link rel="alternate" type="text/html" href="${page}"/>
  <id>${page}</id>
  <updated>${releases[0].date}</updated>
  <author><name>拾音 Shiyin</name></author>
${entries.join('\n')}
</feed>
`;
}

export function notFoundPage({ lang, site, css, windows }) {
  const c = content[lang];
  // 一條沒有聲音的波形，停在正中間
  const body = `<div class="missing">
<div class="no-sound" aria-hidden="true"></div>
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
    title: `${t.titles[kind]}${lang === 'en' ? ' | ' : '｜'}${t.common.appName}`, description: t.common.description,
    body: cloudBody(lang, content[lang].prefix, kind, cloud.api),
    scripts: `<script src="${cloud.script}"></script>\n`,
  });
}

// 指南的小頁、文章都用說明文件的版面（docs/website.md §19、§29.13）：左邊目錄（搜尋、照主題收合）、中間內容、右邊「這一頁」。
// docs：指南頁面才有的樣式（css）和搜尋的 script 網址（script）
// <main> 只包文章（§30.1）：目錄每一頁都一樣，放在外面，搜尋引擎才分得出哪些是這一頁的內容
const docsLayout = ({ lang, current, article, toc = '' }) => `<div class="docs${toc ? ' has-toc' : ''}">
${docsSidebar(lang, current)}
<main id="main" tabindex="-1">
${article}
</main>
${toc}
</div>`;

const docsExtras = (lang, docs) => ({ css: docs.css, scripts: `<script src="${docs.index[lang]}"></script>\n<script src="${docs.script}"></script>\n` });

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
<p class="updated">${L.author(AUTHOR_SITE)}<time datetime="${guide.updated}">${L.updated(c.date(guide.updated))}</time></p>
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
    lang, site, css: css + extras.css, paths: guidePaths(guide), title: g.title, description: g.description, ogType: 'article', windows, ownMain: true, sprite: true,
    body: docsLayout({ lang, current: guide.slug, article, toc }), scripts: extras.scripts,
    head: guideSchema({ lang, site, guide, url: `${site}${guidePath(lang, guide.slug)}` }),
  });
}

// 主題的總覽（§19）：標題、一句話、每個小頁一列；中文、英文
export function topicPage({ lang, site, css, topic, windows, docs }) {
  const t = topic[lang];
  const ui = DOCS_UI[lang];
  const rows = topic.pages.map((p) => {
    const c = pageContent(lang, topic, p);
    return `<li><a href="${pagePath(lang, topic.id, p.slug)}"><strong>${c.h1}</strong><span>${c.desc}</span></a></li>`;
  }).join('\n');
  const article = `<div class="guide doc docs-overview">
${docsCrumbs(lang, [{ name: t.name }])}
<h1>${t.name}</h1>
<p class="lead">${t.lead}</p>
<ul class="docs-list">
${rows}
</ul>
${docsPager(lang, topic.id)}
</div>`;
  const updated = topic.pages.map((p) => pageContent(lang, topic, p).updated).sort().at(-1);
  const url = `${site}${docPath(lang, topic.id)}`;
  const title = ui.pageTitle(t.name);
  const extras = docsExtras(lang, docs);
  return layout({
    lang, site, css: css + extras.css, paths: Object.fromEntries(DOC_LANGS.map((l) => [l, docPath(l, topic.id)])), title, description: t.lead, windows, holdIndex: true, ownMain: true, sprite: topic.id !== 'iphone',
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
    title: ui.pageTitle(d.h1, topic[lang].name), description: d.desc, ogType: 'article', windows, holdIndex: true, ownMain: true, sprite: topic.id !== 'iphone',
    body: docsLayout({ lang, current: `${topic.id}/${page.slug}`, article, toc: d.single ? '' : docsToc(lang, d.sections.map((s) => ({ id: s.id, text: s.h2 }))) }),
    scripts: extras.scripts,
    head: docSchema({ lang, site, url, headline: d.h1, description: d.desc, updated: d.updated, crumbs: [{ name: topic[lang].name, url: `${site}${topicUrl}` }, { name: d.h1, url }] }),
  });
}

// 指南的首頁（§19、§29.13）：上面大的搜尋框，下面一張攤開的目錄：每個主題一列，列出它的每一頁；日文的主題、小頁連到英文
export function guidesIndexPage({ lang, site, css, windows, docs }) {
  const ui = DOCS_UI[lang];
  const order = guideOrder(lang);
  const topicRow = (id) => {
    const items = order.filter((i) => i.topic === id);
    if (!items.length) return '';
    const overview = items.find((i) => i.overview);
    const en = overview?.english ? ' hreflang="en"' : '';
    const lead = overview ? topicById(id)[overview.english ? 'en' : lang].lead : '';
    const name = overview ? `<a href="${overview.href}"${en}>${overview.label}</a>${overview.english ? `<span class="docs-tag">${ui.english}</span>` : ''}` : ui.articles;
    return `<section id="${id}">
<div><h2>${name}</h2>${lead ? `<p${overview.english ? ' lang="en"' : ''}>${lead}</p>` : ''}</div>
<ul>${items.filter((i) => !i.overview).map((i) => `<li><a href="${i.href}"${i.english ? ' hreflang="en"' : ''}>${i.label}</a></li>`).join('')}</ul>
</section>`;
  };
  const body = `<div class="docs-home">
<h1>${ui.h1}</h1>
<p class="lead">${ph(ui.lead)}</p>
${docsSearchBig(lang)}
<div class="docs-contents">
${[...TOPICS.map((t) => t.id), 'articles'].map(topicRow).join('\n')}
</div>
</div>`;
  const modified = [...GUIDES.filter((g) => g[lang]).map((g) => g.updated), ...(DOC_LANGS.includes(lang) ? DOCS.map((d) => d.updated) : [])].sort().at(-1);
  const paths = Object.fromEntries(guidesLangs().map((l) => [l, ROUTES.guides(l)]));
  const extras = docsExtras(lang, docs);
  return layout({
    lang, site, css: css + extras.css, paths, title: ui.title, description: ui.description, windows, sprite: true,
    body, scripts: extras.scripts,
    head: pageSchema({ lang, site, url: `${site}${ROUTES.guides(lang)}`, type: 'CollectionPage', title: ui.title, description: ui.description, modified, crumb: ui.h1 }),
  });
}
