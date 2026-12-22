// 首頁、版本說明、404 的 HTML（docs/website.md §4）。深色模式跟著系統；只有首頁的示範用 script（§10）。

import { enterprise, enterpriseBody, enterpriseUpdated } from './enterprise.mjs';
import { legal, legalBody, legalUpdated } from './legal.mjs';
import { pricing, pricingBody, pricingUpdated } from './pricing.mjs';
import { useCasesSection } from './usecases.mjs';
import { content, LANGS, GITHUB, CONTACT, monthOf, monthLabel } from './content.mjs';
import { demoSection } from './demo-markup.mjs';
import { sceneHtml } from './scenes.mjs';
import { homeSchema, pageSchema, guideSchema, docSchema, windowsSchema, iphoneSchema, AUTHOR_SITE } from './seo.mjs';
import { iphone, APP_STORE_ID, APP_STORE_URL } from './iphone.mjs';
import { GUIDES } from './guides.mjs';
import { CLOUD_PAGES, cloudText, cloudBody } from './cloud.mjs';
import { DOCS, DOCS_UI, DOC_LANGS, TOPICS, topicById, topicIcon, docPath, pagePath, pageContent, guideOrder, docsSidebar, docsSearchBig, docsPager, docsCrumbs, docsToc, anchorHeading, anchorArticle, searchIndex } from './docs.mjs';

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

// 每一頁都一樣的東西（build.mjs 設一次）：動畫和公告列的 script、最新的 Mac 版（頂部公告列，§4.12）、
// 公告列要不要換成 iPhone 版上架（§22.2）
// platform：照訪客的平台換按鈕、連結的 script（§22.2，每一頁都載入：頁首的「下載」也照訪客的平台）
const SITE = { motion: null, latest: null, iphoneAnnounce: false, platform: null, cloudApi: null };
// cloudApi：有產生拾音雲端的網頁時是 API 的網址，頁首放登入狀態（§25.3）
export function setSite({ motion, latest, iphoneAnnounce = false, platform = null, cloudApi = null }) {
  SITE.cloudApi = cloudApi;
  SITE.motion = motion;
  SITE.latest = latest;
  SITE.iphoneAnnounce = iphoneAnnounce;
  SITE.platform = platform;
}

// 頂部公告列（§4.12）：最新 Mac 版的副標，連到版本說明的那一版；日文版的 Release 說明是英文。
// iPhone 版上架那陣子（§22.2）換成 iPhone 版的公告，連到 iPhone 頁
function announceBar(lang) {
  if (SITE.iphoneAnnounce) return `<div class="announce" data-version="iphone">
  <a href="${ROUTES.iphone(lang)}">${escape(iphone[lang].announce)}<span aria-hidden="true"> →</span></a>
  <button type="button" class="announce-close" aria-label="${content[lang].announce.close}" hidden>×</button>
</div>
`;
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
  computer: '<svg width="17" height="17" viewBox="0 0 20 20" fill="none" stroke="currentColor" stroke-width="1.5" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true"><path d="M10 12.5V3.5M7 6.5l3-3 3 3"/><path d="M6 9H4.5A1.5 1.5 0 0 0 3 10.5v5A1.5 1.5 0 0 0 4.5 17h11a1.5 1.5 0 0 0 1.5-1.5v-5A1.5 1.5 0 0 0 15.5 9H14"/></svg>',
  laptop: '<svg width="20" height="20" viewBox="0 0 20 20" fill="none" stroke="currentColor" stroke-width="1.5" stroke-linejoin="round" aria-hidden="true"><rect x="3.5" y="4" width="13" height="9" rx="1.5"/><path d="M1.5 16h17" stroke-linecap="round"/></svg>',
  desktop: '<svg width="20" height="20" viewBox="0 0 20 20" fill="none" stroke="currentColor" stroke-width="1.5" stroke-linejoin="round" aria-hidden="true"><rect x="2.5" y="3" width="15" height="10.5" rx="1.5"/><path d="M7.5 17h5M10 13.5V17" stroke-linecap="round"/></svg>',
  phone: '<svg width="20" height="20" viewBox="0 0 20 20" fill="none" stroke="currentColor" stroke-width="1.5" stroke-linejoin="round" aria-hidden="true"><rect x="5.5" y="2" width="9" height="16" rx="2"/><path d="M8.8 15.3h2.4" stroke-linecap="round"/></svg>',
  play: '<svg width="12" height="12" viewBox="0 0 12 12" fill="currentColor" aria-hidden="true"><path d="M3 1.8v8.4L10 6z"/></svg>',
  star: '<svg width="18" height="18" viewBox="0 0 16 16" fill="currentColor" aria-hidden="true"><path d="M8 .9l2.2 4.5 4.9.7-3.6 3.5.9 4.9L8 12.2l-4.4 2.3.9-4.9L.9 6.1l4.9-.7z"/></svg>',
  person: '<svg width="18" height="18" viewBox="0 0 18 18" fill="none" stroke="currentColor" stroke-width="1.5" stroke-linecap="round" aria-hidden="true"><circle cx="9" cy="6.5" r="3"/><path d="M3.5 15.5c.8-2.7 2.9-4.2 5.5-4.2s4.7 1.5 5.5 4.2"/></svg>',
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

// 共用的外框：head、頁首、頁尾。route 是 ROUTES 的鍵；404 頁沒有 route，不放 canonical，語言選單連到各語言首頁
// paths：沒有 route 的頁面（教學、比較，§14.2）各語言的網址，只列有這一頁的語言；沒有的語言，語言選單連到那個語言的首頁
// head：首頁的示範樣式、各頁的結構化資料；scripts：只有首頁用（示範）
// noindex：有各語言的網址（語言選單切到同一頁），但不給搜尋引擎（雲端的頁面，§20）
// holdIndex：Google 收錄官網之前先不給收的頁面（指南的主題、小頁，法律頁，§14.6）：canonical、分享預覽照舊，只多一個 noindex
function layout({ lang, site, css, route, paths, title, description, body, head = '', scripts = '', ogType = 'website', windows = null, motion = null, noindex = false, holdIndex = false }) {
  const c = content[lang];
  const others = LANGS.filter((l) => l !== lang);
  const target = route || 'home';
  const href = (l) => (paths ? paths[l] ?? ROUTES.home(l) : ROUTES[target](l));
  const alternates = paths ? LANGS.filter((l) => paths[l]) : LANGS;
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
<meta name="theme-color" content="#FFFFFF" media="(prefers-color-scheme: light)">
<meta name="theme-color" content="#1C1C1E" media="(prefers-color-scheme: dark)">
<link rel="icon" href="/favicon.ico" sizes="48x48">
<link rel="icon" type="image/png" sizes="64x64" href="/favicon.png">
<link rel="apple-touch-icon" href="/apple-touch-icon.png">
<style>
${css}</style>
${head}</head>
<body>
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
<main id="main" tabindex="-1">
${body}
</main>
${footer(lang, { windows, href, others })}
${scripts}${SITE.platform ? `<script src="${SITE.platform}"></script>\n` : ''}${(motion ?? SITE.motion) ? `<script src="${motion ?? SITE.motion}"></script>\n` : ''}</body>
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


function starButton(lang, stats) {
  const count = stats?.stars != null ? `<span class="count" data-count="${stats.stars}">${formatNumber(lang, stats.stars)}</span>` : '';
  return `<a class="star" href="${GITHUB}">${ICON.star}${content[lang].intro.star}${count}</a>`;
}

// App Store 的徽章（§22.1）：Apple 官方的黑色徽章，不改圖；一個版面只放一個
const appStoreBadge = (lang) => `<a class="app-store" href="${content[lang].prefix}/download/iphone"><img src="/images/${iphone[lang].badge.file}" width="${iphone[lang].badge.width}" height="50" alt="${escape(iphone[lang].badgeAlt)}"></a>`;

// 下載區的平台卡片（docs/website.md §4.11、§22.2）：Mac、Windows、iPhone 各一顆下載按鈕，這一頁的平台放前面。
// iPhone 卡：iPhone 頁第一屏已經有徽章，這裡用文字按鈕；其他頁用徽章
function platformCards(lang, { mac, win, ios, first }) {
  const c = content[lang];
  const d = c.windowsPage.download_;
  const you = `<span class="platform-you" hidden>${c.platformYou}</span>`;
  const macCard = `<div class="platform" data-platform="mac">
  <div class="platform-head">${ICON.laptop}<h3>${c.download.mac.h3}</h3>${you}<span>${mac.version}</span></div>
  <p>${c.download.rows[0][1]}</p>
  <p class="get"><a class="download" href="${escape(mac.dmg.url)}" title="${escape(mac.dmg.name)}">${c.download.mac.button}</a></p>
  <p class="platform-links">${first === 'mac' ? `<a href="${ROUTES.changelog(lang)}#${mac.tag}">${c.download.whatsNew}</a>` : `<a href="${ROUTES.home(lang)}#download">${c.download.mac.more}</a>`}</p>
</div>`;
  const winCard = win ? `<div class="platform" data-platform="windows" data-arm="${escape(win.arm64.url)}" data-arm-title="${escape(win.arm64.name)}" data-x64-label="${escape(d.x64)}">
  <div class="platform-head">${ICON.desktop}<h3>${c.download.windows.h3}</h3>${you}<span>${win.version}</span></div>
  <p>${d.rows[0][1]}</p>
  <p class="get"><a class="download" href="${escape(win.x64.url)}" title="${escape(win.x64.name)}">${c.download.windows.button}</a></p>
  <p class="platform-links"><a class="arm-link" href="${escape(win.arm64.url)}" title="${escape(win.arm64.name)}">${d.arm}</a>${first !== 'windows' ? `<a href="${ROUTES.windows(lang)}#download">${c.download.windows.more}</a>` : `<a href="${escape(win.url)}">${d.notes}</a>`}</p>
</div>` : '';
  const ip = iphone[lang].download;
  const iosCard = ios ? `<div class="platform" data-platform="iphone">
  <div class="platform-head">${ICON.phone}<h3>${ip.h3}</h3>${you}<span>${escape(ios.version)}</span></div>
  <p>${ip.card}</p>
  <p class="get">${first === 'iphone' ? `<a class="download" href="${content[lang].prefix}/download/iphone">${ip.button}</a>` : appStoreBadge(lang)}</p>
  <p class="platform-links">${first === 'iphone' ? `<a href="${APP_STORE_URL}">${ip.notes}</a>` : `<a href="${ROUTES.iphone(lang)}">${ip.more}</a>`}</p>
</div>` : '';
  const order = { mac: [macCard, winCard, iosCard], windows: [winCard, macCard, iosCard], iphone: [iosCard, macCard, winCard] }[first];
  return `<div class="platforms">
${order.filter(Boolean).join('\n')}
</div>`;
}

// 首屏「也有…」那一行（§16.2、§22.2）：每個平台的訪客一個 <span>，platform.js 照 data-on、data-off 顯示；
// 判斷不出平台、沒有 JavaScript 時是這一頁（page）的那一個。iPhone 的訪客在電腦的頁面上看到 iPhone 版的介紹
function alsoLine(lang, { page, win }) {
  const ip = iphone[lang];
  const link = (route, text) => `<a href="${ROUTES[route](lang)}">${text}</a>`;
  const variants = {
    mac: win ? ip.also(link('windows', 'Windows'), link('iphone', 'iPhone')) : ip.alsoOne(link('iphone', 'iPhone')),
    ...(win ? { windows: ip.also(link('home', 'Mac'), link('iphone', 'iPhone')) } : {}),
    iphone: link('iphone', ip.download.more),
  };
  const others = Object.keys(variants).filter((k) => k !== page);
  return `<span class="also">・${Object.entries(variants).map(([k, html]) => k === page
    ? `<span data-off="${others.join(' ')}">${html}</span>`
    : `<span data-on="${k}" hidden>${html}</span>`).join('')}</span>`;
}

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

// 隱私：留在這台電腦、送到整理工具兩張卡，中間一條往外流的線（§26.6）
function privacyFlow(lang, { local, sent }) {
  const p = content[lang].privacy;
  return `<div class="privacy-cards flow">
  <div class="privacy-card local">${ICON.lock}<h3>${local}</h3>${list(p.local.items)}</div>
  <div class="flow-line"><span>${p.flow}</span><i aria-hidden="true"></i><i aria-hidden="true"></i><i aria-hidden="true"></i></div>
  <div class="privacy-card sent">${ICON.send}<h3>${sent}</h3>${list(p.sent.items)}</div>
</div>`;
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

// 首頁、Windows 頁的最近更新（§26.1）：每一版只列前幾條，太長的話手機上要捲好久；全部在版本說明
const RECENT_ITEMS = 3;
function recentNotes(lang, release, href) {
  const c = content[lang];
  const notes = release[c.notesLang];
  const attr = c.notesLang === lang ? '' : ` lang="${content[c.notesLang].lang}"`;
  const items = `<ul${attr}>${notes.items.slice(0, RECENT_ITEMS).map((i) => `<li>${escape(i)}</li>`).join('')}</ul>`;
  return notes.items.length > RECENT_ITEMS ? `${items}\n  <p class="release-more"><a href="${href}">${c.updates.more(notes.items.length)} →</a></p>` : items;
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
// 有「跟其他工具比一比」那篇的語言才放（§26.5）
function compareLink(lang) {
  const c = content[lang];
  const guide = GUIDES.find((g) => g.slug === 'meeting-notes-apps-compared');
  return c.compare && guide?.[lang] ? `\n<p class="note"><a href="${guidePath(lang, guide.slug)}">${c.compare} →</a></p>` : '';
}

export function homePage({ lang, site, css, scenesCss, usecasesCss, releases, windows, ios, demo, platform, stats, videos, motion }) {
  const c = content[lang];
  const latest = releases[0];
  const notesHref = `${ROUTES.changelog(lang)}#${latest.tag}`;
  const recent = releases.slice(0, 2).map((r) => `<div class="release">
  <h3><a href="${ROUTES.changelog(lang)}#${r.tag}">${r.version}</a><span>${escape(c.date(r.date))}</span></h3>
  ${recentNotes(lang, r, `${ROUTES.changelog(lang)}#${r.tag}`)}
</div>`);

  // 用 Windows、iPhone 的訪客（platform.js）：按鈕、小字、「也有…」換成那個平台的（§4.12、§22.2）
  const w = c.windowsPage, ip = iphone[lang];
  const altWin = (text, href) => windows ? altFor('windows', text, href) : '';
  const faq = faqItems(lang, windows);
  const body = `<div class="hero">
<section class="intro">
  <img src="/icon.png" alt="${c.intro.iconAlt}" width="96" height="96">
  <h1>${c.intro.h1}</h1>
  <p class="slogan">${c.slogan}</p>
  <p>${c.intro.lead}</p>
  <div class="actions">
    <a class="download" href="#download"${altWin(w.download(windows?.version), `${ROUTES.windows(lang)}#download`)}${altFor('iphone', ip.badgeAlt, `${c.prefix}/download/iphone`)}>${c.intro.download(latest.version)}</a>
    ${starButton(lang, stats)}
  </div>
  ${sendToComputer(lang, `${site}${ROUTES.home(lang)}#download`)}
  <small><span${altWin(w.small)}${altFor('iphone', ip.small)}>${c.intro.small}</span>${alsoLine(lang, { page: 'mac', win: windows })}</small>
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
<p class="note">${c.privacy.enterpriseContact}</p>
<p class="note">${ip.homeNote(`${ROUTES.iphone(lang)}#privacy`)}</p>${compareLink(lang)}`,
  media: privacyFlow(lang, { local: c.privacy.local.h3, sent: c.privacy.sent.h3 }) })}

<section class="dl band" id="download" data-reveal>
<p class="eyebrow">${c.eyebrow.download}</p>
<h2>${c.download.h2}</h2>
${platformCards(lang, { mac: latest, win: windows, ios, first: 'mac' })}
${sendToComputer(lang, `${site}${ROUTES.home(lang)}#download`)}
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
    head: '<noscript><style>.demo { display: none; } .scene-stage { width: auto; height: auto; } .sc-bar { flex-wrap: wrap; }</style></noscript>\n' + smartBanner + homeSchema({ lang, site, latest, faq }),
    scripts: `<script src="${demo.script}"></script>\n`,
  });
}

// 方案頁（§25.2）：拾音雲端的方案卡、比較、保證、常見問題，企業版在最下面一條；cloudPages：有產生雲端網頁時按鈕到登入、結帳，沒有時到 iPhone 頁
export function pricingPage({ lang, site, css, plansCss, pricingCss, windows, stats, cloudPages }) {
  const t = pricing[lang];
  const prefix = content[lang].prefix;
  return layout({
    lang, site, css: css + plansCss + pricingCss, route: 'pricing', title: t.title, description: t.description, windows,
    head: pageSchema({ lang, site, route: 'pricing', title: t.title, description: t.description, modified: pricingUpdated }),
    body: pricingBody(lang, { escape, stats, hrefs: {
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
    body: `<div class="col legal-page">\n${legalBody(lang, kind, { contact: CONTACT, escape, links: { pricing: ROUTES.pricing(lang), refund: ROUTES.refund(lang), privacy: ROUTES.privacy(lang), terms: ROUTES.terms(lang), cookies: ROUTES.cookies(lang) } })}\n</div>`,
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
export function windowsPage({ lang, site, css, scenesCss, releases, windows: win, ios, stats, motion, platform }) {
  const c = content[lang];
  const w = c.windowsPage;
  const d = w.download_;
  const ip = iphone[lang];
  const body = `<div class="hero">
<section class="intro">
  <img src="/icon.png" alt="${c.intro.iconAlt}" width="96" height="96">
  <h1>${w.h1}</h1>
  <p class="slogan">${c.slogan}</p>
  <p>${w.lead}</p>
  <div class="actions">
    <a class="download" href="#download"${altFor('mac', c.download.mac.button, `${ROUTES.home(lang)}#download`)}${altFor('iphone', ip.badgeAlt, `${c.prefix}/download/iphone`)}>${w.download(win.version)}</a>
    ${starButton(lang, stats)}
  </div>
  ${sendToComputer(lang, `${site}${ROUTES.windows(lang)}#download`)}
  <small><span${altFor('mac', c.intro.small)}${altFor('iphone', ip.small)}>${w.small}</span>${alsoLine(lang, { page: 'windows', win })}</small>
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
  media: privacyFlow(lang, { local: w.privacy.local, sent: c.privacy.sent.h3 }) })}

<section class="dl band" id="download" data-reveal>
<p class="eyebrow">${c.eyebrow.download}</p>
<h2>${c.download.h2}</h2>
${platformCards(lang, { mac: releases[0], win, ios, first: 'windows' })}
${sendToComputer(lang, `${site}${ROUTES.windows(lang)}#download`)}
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
  </div>
</div>` })}

<div class="duo">
<section class="col part" data-reveal>
<h2>${w.updates.h2}</h2>
<div class="release">
  <h3><a href="${escape(win.url)}">${win.version}</a><span>${escape(c.date(win.date))}</span></h3>
  ${recentNotes(lang, win, escape(win.url))}
</div>
</section>

<section class="col part faq" data-reveal>
<h2>${c.faq.h2}</h2>
${w.faq.map(([q, a]) => `<details><summary>${q}</summary><p>${a}</p></details>`).join('\n')}
</section>
</div>`;
  return layout({
    lang, site, css: css + scenesCss, route: 'windows', title: w.title, description: w.description, body, windows: win, motion,
    head: '<noscript><style>.scene-stage { width: auto; height: auto; } .sc-bar { flex-wrap: wrap; }</style></noscript>\n' + windowsSchema({ lang, site, win }),
  });
}

// iPhone 版的截圖（§22.1）：App Store 那一份模擬器截圖，660×1434，只有 AVIF 一種大小；不畫 iPhone 的外框（Apple 的行銷規定）
function phoneShot(lang, name, { first = false } = {}) {
  const dir = `${content[lang].images}/iphone`;
  return `<picture><source type="image/avif" srcset="${dir}/${name}.avif"><img class="phone-shot" src="${dir}/${name}.png" width="660" height="1434" alt="${escape(iphone[lang].shots[name])}" ${first ? 'fetchpriority="high"' : 'loading="lazy" decoding="async"'}></picture>`;
}

// iPhone 頁「還有這些」的單色小圖示
const IPHONE_ICON = Object.fromEntries(Object.entries({
  import: '<path d="M10 3v9.5M6.5 9L10 12.5 13.5 9"/><path d="M4 11v4.5c0 .8.7 1.5 1.5 1.5h9c.8 0 1.5-.7 1.5-1.5V11"/>',
  folders: '<path d="M2.8 5.2c0-.9.7-1.6 1.6-1.6h3.4l1.7 1.9h6.1c.9 0 1.6.7 1.6 1.6v7.5c0 .9-.7 1.6-1.6 1.6H4.4c-.9 0-1.6-.7-1.6-1.6z"/>',
  icloud: '<path d="M6 15.5h8.2a3.3 3.3 0 0 0 .4-6.6 4.6 4.6 0 0 0-8.9-.6A3.6 3.6 0 0 0 6 15.5z"/>',
  widgets: '<rect x="3" y="3" width="6" height="6" rx="1.5"/><rect x="11" y="3" width="6" height="6" rx="1.5"/><rect x="3" y="11" width="14" height="6" rx="1.5"/>',
  company: '<path d="M4 17V4.2c0-.4.3-.7.7-.7h6.6c.4 0 .7.3.7.7V17M12 8h3.3c.4 0 .7.3.7.7V17M2.8 17h14.4M6.5 6.5h2.5M6.5 9.5h2.5M6.5 12.5h2.5"/>',
  templates: '<path d="M5.5 2.8h6.2l3.3 3.3v10.6a.6.6 0 0 1-.6.6H5.5a.6.6 0 0 1-.6-.6V3.4a.6.6 0 0 1 .6-.6zM11.5 2.8v3.5H15M7.5 10h5M7.5 13h5"/>',
}).map(([k, d]) => [k, `<svg width="22" height="22" viewBox="0 0 20 20" fill="none" stroke="currentColor" stroke-width="1.4" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true">${d}</svg>`]));

// iPhone 版的功能段落：標題、一句話、三個重點（沒有各自的指南頁，只有錄音那段連到 iPhone 的使用說明）
const phoneFeature = (sec, eyebrow, more = '') => `<p class="eyebrow">${eyebrow}</p>
<h2>${sec.h2}</h2>
<p class="lead">${sec.short}</p>
<ul class="points">${sec.points.map((x) => `<li>${ICON.tick}${x}</li>`).join('')}</ul>${more}`;

// iPhone 版的頁面（docs/website.md §22.1）：ios 是 App Store 讀來的版本資料（§22.6）。沒有「最近更新」：App Store 的更新說明會寫到打賞，官網不放（§13）
export function iphonePage({ lang, site, css, releases, windows: win, ios, motion }) {
  const c = content[lang];
  const t = iphone[lang];
  const d = t.download;
  const link = (route, text) => `<a href="${ROUTES[route](lang)}">${text}</a>`;
  const also = win ? t.also(link('home', 'Mac'), link('windows', 'Windows')) : t.alsoOne(link('home', 'Mac'));
  const guide = `<p class="more-link"><a href="${docPath(lang, 'iphone')}"${lang === 'ja' ? ' hreflang="en"' : ''}>${t.guide} →</a></p>`;
  const body = `<div class="hero">
<section class="intro">
  <img src="/icon.png" alt="${c.intro.iconAlt}" width="96" height="96">
  <h1>${t.h1}</h1>
  <p class="slogan">${c.slogan}</p>
  <p>${t.lead}</p>
  <div class="actions">
    ${appStoreBadge(lang)}
  </div>
  <small><span>${t.small}</span><span class="also">・${also}</span></small>
</section>

<figure class="wide phone-hero">
<div class="phones">${phoneShot(lang, 'notes', { first: true })}${phoneShot(lang, 'ask', { first: true })}</div>
</figure>
</div>

${split({ id: 'how', text: phoneFeature(t.record, c.eyebrow.live, guide), media: phoneShot(lang, 'list') })}

${split({ reverse: true, band: true, text: phoneFeature(t.transcribe, c.eyebrow.transcribe), media: phoneShot(lang, 'transcript') })}

${split({ text: phoneFeature(t.notes, c.eyebrow.notes), media: phoneShot(lang, 'mindmap') })}

<section class="more-grid" data-reveal>
<p class="eyebrow">${c.eyebrow.more}</p>
<h2>${t.more.h2}</h2>
<div class="more-cards">
${t.more.items.map(([id, name, text]) => `<div class="more-card more-static">${IPHONE_ICON[id]}<h3>${name}</h3><p>${text}</p></div>`).join('\n')}
</div>
</section>

${split({ id: 'privacy', figure: false, band: true,
  text: `<p class="eyebrow">${c.eyebrow.privacy}</p>
<h2>${t.privacy.h2}</h2>
<p class="lead">${t.privacy.lead}</p>
<p class="more-link"><a href="${ROUTES.privacy(lang)}#iphone">${t.privacy.more} →</a></p>
<p class="note">${t.privacy.note}</p>`,
  media: `<div class="privacy-cards">
  <div class="privacy-card local">${ICON.lock}<h3>${t.privacy.local.h3}</h3>${list(t.privacy.local.items)}</div>
  <div class="privacy-card sent">${ICON.send}<h3>${t.privacy.sent.h3}</h3>${list(t.privacy.sent.items)}</div>
</div>` })}

<section class="phone-plans" data-reveal>
<p class="eyebrow">${t.plans.eyebrow}</p>
<h2>${t.plans.h2}</h2>
<p class="lead">${t.plans.lead}</p>
<div class="phone-plan-cards">
${t.plans.cards.map(([name, price, quota]) => `  <div class="phone-plan"><h3>${name}</h3><p class="phone-plan-price">${price}</p><p>${quota}</p></div>`).join('\n')}
</div>
${t.plans.note ? `<p class="note">${t.plans.note}</p>\n` : ''}<p class="more-link"><a href="${ROUTES.pricing(lang)}#cloud">${t.plans.more} →</a></p>
</section>

<section class="dl band" id="download" data-reveal>
<p class="eyebrow">${c.eyebrow.download}</p>
<h2>${c.download.h2}</h2>
${platformCards(lang, { mac: releases[0], win, ios, first: 'iphone' })}
</section>

${split({ figure: false, band: true,
  text: `<h3 class="dl-h3">${d.h3}</h3>
<dl class="req">
  <div><dt>${c.download.version}</dt><dd>${escape(ios.version)}<a href="${APP_STORE_URL}">${d.notes}</a></dd></div>
${d.rows(Math.round(ios.bytes / 1e6)).map(([k, v]) => `  <div><dt>${k}</dt><dd>${v}</dd></div>`).join('\n')}
</dl>`,
  media: `<p class="first">${d.firstOpen}</p>
<ol class="steps">
${d.steps.map((step) => `  <li>${step}</li>`).join('\n')}
</ol>
${guide}
<div class="qr"><img src="/images/iphone-qr.svg" width="164" height="164" alt="${escape(d.qrAlt)}" loading="lazy"><p>${d.qr}</p></div>
<p class="note">${d.note}</p>` })}

<section class="col part faq" data-reveal>
<h2>${c.faq.h2}</h2>
${t.faq.map(([q, a]) => `<details><summary>${q}</summary><p>${a}</p></details>`).join('\n')}
</section>`;
  return layout({
    lang, site, css, route: 'iphone', title: t.title, description: t.description, body, windows: win, motion,
    head: smartBanner + iphoneSchema({ lang, site, ios }),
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
    if (months.at(-1)?.month === month) months.at(-1).count += 1;
    else months.push({ month, tag: r.tag, count: 1 });
  }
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
  const body = `<div class="log-wrap">
<nav class="log-months" aria-label="${t.months}">
  <p>${t.months}</p>
  <ul>
${months.map((m) => `    <li><a href="#${m.tag}">${monthLabel(lang, m.month)}<span>${m.count}</span></a></li>`).join('\n')}
  </ul>
</nav>
<div class="col page log">
<h1>${t.h1}</h1>
<p class="lead">${t.lead}</p>
<p class="follow">${t.follow}</p>
<div class="log-tools">
  <input type="search" class="log-search" placeholder="${escape(t.search)}" aria-label="${escape(t.searchLabel)}" data-found="${escape(t.found)}" data-none="${escape(t.none)}" hidden>
  <a class="log-rss" href="${feedPath(lang)}">${t.rss}</a>
</div>
<p class="log-status" role="status"></p>
${articles.join('\n')}
<button type="button" class="log-older" data-label="${escape(t.older)}" hidden></button>
</div>
</div>`;
  const title = c.meta.changelogTitle;
  const description = c.meta.changelogDescription;
  const head = `<link rel="alternate" type="application/atom+xml" title="${escape(t.feedTitle)}" href="${feedPath(lang)}">\n` + pageSchema({ lang, site, route: 'changelog', title, description, modified: releases[0].date });
  const scripts = changelogScript ? `<script src="${changelogScript}"></script>\n` : '';
  return layout({ lang, site, css, route: 'changelog', title, description, body, head, scripts, windows });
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
    lang, site, css: css + extras.css, paths: Object.fromEntries(DOC_LANGS.map((l) => [l, docPath(l, topic.id)])), title, description: t.lead, windows, holdIndex: true,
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
    title: ui.pageTitle(d.h1, topic[lang].name), description: d.desc, ogType: 'article', windows, holdIndex: true,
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
