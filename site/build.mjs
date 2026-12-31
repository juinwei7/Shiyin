// 產生拾音官網到 site/dist/（docs/website.md §6）。只用 Node 內建功能，不用裝套件。
//
//   node site/build.mjs                       讀 GitHub Releases，產生網站
//   node site/build.mjs --releases <檔案>      改讀這份 JSON（跟 API 同樣格式），不連網路
//   node site/build.mjs --releases <檔案> --repo <檔案>   星星數也從檔案讀（repo API 的格式）
//   node site/build.mjs … --gift <檔案>        小精靈送的兌換碼也從檔案讀（雲端 /web/v1/redeem/check 的格式，docs/website.md §28）
//
// 環境變數：SITE_URL（預設 https://shiyin.weibuilds.com）、GITHUB_TOKEN（選填，避免 API 次數限制）、
// SHIYIN_API_URL（雲端的網頁呼叫的 API，預設 https://shiyin-api.weibuilds.com；staging、本機換掉，§20）、
// SHIYIN_CLOUD_PAGES=1（產生雲端的網頁；app 發版開放雲端之前，正式的官網不產生，§20）
// SHIYIN_DEVELOPER_ID=1（Mac 版換成 Apple 認證的簽章之後：安裝步驟剩兩步、不放被擋的示範，§6.2；content.mjs 的 NOTARIZED）
// SHIYIN_CLOUD_RECORDS=1（企業版分頁、指南放進雲端紀錄的內容；伺服器開放雲端紀錄之前，正式的官網不放，§21）

import { appendFile, cp, mkdir, readdir, readFile, rm, writeFile } from 'node:fs/promises';
import { createHash } from 'node:crypto';
import { stripTypeScriptTypes } from 'node:module';
import path from 'node:path';
import { fileURLToPath } from 'node:url';
import { parseArgs } from 'node:util';
import { loadAllReleases, loadStars, loadAppStore } from './src/releases.mjs';
import { ROUTES, homePage, changelogPage, notFoundPage, guidePage, guidesIndexPage, guidePath, guideLangs, guidesLangs, windowsPage, iphonePage, enterprisePage, docPage, topicPage, setSite, legalPage, pricingPage, cloudPage, changelogFeed, feedPath, HELD } from './src/pages.mjs';
import { CLOUD_PAGES, cloudHeaders } from './src/cloud.mjs';
import { pricingUpdated } from './src/pricing.mjs';
import { DOCS, DOC_LANGS, TOPICS, docPath, pagePath, pageContent, searchIndex } from './src/docs.mjs';
import { enterpriseUpdated } from './src/enterprise.mjs';
import { GUIDES } from './src/guides.mjs';
import { content, LANGS, DISCORD } from './src/content.mjs';
import { llmsTxt, INDEXNOW_KEY } from './src/seo.mjs';
import { APP_STORE_ID, APP_STORE_URL, APP_STORE_FALLBACK, IPHONE_ANNOUNCE_UNTIL } from './src/iphone.mjs';
import { loadGift } from './src/sprite.mjs';
import { themed } from './src/theme.mjs';

// 首頁、iPhone 頁和 Windows 頁的內容改了就改這兩個日期（sitemap 的 lastmod）
const PAGES_UPDATED = '2026-12-30';
const WINDOWS_PAGE_UPDATED = '2026-12-31';


const here = path.dirname(fileURLToPath(import.meta.url));
const repo = path.resolve(here, '..');
const { values: args } = parseArgs({ options: { releases: { type: 'string' }, repo: { type: 'string' }, gift: { type: 'string' }, out: { type: 'string' } } });
const out = path.resolve(args.out ?? path.join(here, 'dist'));
const site = (process.env.SITE_URL || 'https://shiyin.weibuilds.com').replace(/\/+$/, '');
const cloudApi = (process.env.SHIYIN_API_URL || 'https://shiyin-api.weibuilds.com').replace(/\/+$/, '');
const cloudPages = process.env.SHIYIN_CLOUD_PAGES === '1';
// 一份樣式：展開裡面的 theme(白, 黑)（docs/website.md §29、§29.1）；svh 換成變數，沒有 svh 的舊瀏覽器（Safari 15.3、Chrome 107 以前）用 vh，第一屏才不會垮掉
const SVH = ':root { --svh: 1vh; } @supports (height: 1svh) { :root { --svh: 1svh; } }\n';
const style = async (name) => themed(await readFile(path.join(here, `src/${name}.css`), 'utf8')).replace(/([\d.]+)svh/g, 'calc($1 * var(--svh))');
// Windows 版的截圖（docs/website.md §16.1）在 windows/ 底下，網頁上只用 summary；iPhone 版在 iphone/ 底下（§22.1）、iPhone Duo 在 duo/ 底下、iPad 在 ipad/ 底下。
// 每張多一張黑主題用的（-dark，§16.5、§22.1）
const SHOTS = [
  'summary', 'recording', 'transcript', 'mindmap', 'organize', 'windows/summary',
  ...['list', 'notes', 'transcript', 'ask', 'mindmap'].map((name) => `iphone/${name}`), 'duo/notes', 'ipad/notes',
].flatMap((name) => ['', 'en/'].flatMap((dir) => ['', '-dark'].map((look) => `docs/images/${dir}${name}${look}.png`)));

// 網站上每一張圖的雜湊（stampImages 用）
const IMAGE = /\.(?:avif|webp|png|jpe?g|svg)$/;
const imageVersions = new Map();

try {
  const { mac: releases, windows } = await loadAllReleases({ file: args.releases });
  // GitHub 數據（docs/website.md §11）：星星數、所有版本的 DMG（和 Windows 安裝檔）下載次數加總
  const stats = {
    stars: await loadStars({ file: args.repo, offline: Boolean(args.releases) }),
    downloads: [...releases, ...windows].reduce((sum, r) => sum + r.downloads, 0),
  };
  // iPhone 版在 App Store 的版本（docs/website.md §22.6）：讀不到、--releases 離線時用 iphone.mjs 的備用值
  const ios = await loadAppStore({ id: APP_STORE_ID, fallback: APP_STORE_FALLBACK, offline: Boolean(args.releases) });
  await checkImages();
  const css = SVH + await style('style');
  // 首頁的示範（docs/website.md §10）：樣式寫進首頁，script 另外放一個檔案（CSP 只允許自己網站的 script）
  const demoJs = await readFile(path.join(here, 'src/demo.js'));
  const demo = {
    css: await style('demo'),
    script: `/demo.js?v=${createHash('sha256').update(demoJs).digest('hex').slice(0, 10)}`,
  };

  await rm(out, { recursive: true, force: true });
  await cp(path.join(here, 'public'), out, { recursive: true });
  await rm(path.join(out, 'images/sources.sha256'));
  // 截圖的 PNG 只有一份，在 docs/images（README 也用這份），當 AVIF 的備援
  for (const file of SHOTS) await cp(path.join(repo, file), path.join(out, file.replace('docs/', '')));
  await cp(path.join(repo, 'docs/images/icon.png'), path.join(out, 'icon.png'));
  // 圖都放好了，記下每一張的雜湊給 stampImages
  for (const file of await readdir(path.join(out, 'images'), { recursive: true })) {
    if (IMAGE.test(file)) imageVersions.set(`/images/${file}`, createHash('sha256').update(await readFile(path.join(out, 'images', file))).digest('hex').slice(0, 10));
  }
  await writeFile(path.join(out, 'demo.js'), demoJs);
  // 用 Windows 的訪客提示（docs/website.md §16.2）：另一個小 script，跟示範分開
  const platformJs = await readFile(path.join(here, 'src/platform.js'));
  await writeFile(path.join(out, 'platform.js'), platformJs);
  const platform = `/platform.js?v=${createHash('sha256').update(platformJs).digest('hex').slice(0, 10)}`;
  // 頁首、公告列的互動（docs/website.md §4.12）：TypeScript 只拿掉型別就是瀏覽器跑得動的 JavaScript，不用裝 TypeScript
  const motionJs = stripTypeScriptTypes(await readFile(path.join(here, 'src/motion.ts'), 'utf8'));
  await writeFile(path.join(out, 'motion.js'), motionJs);
  const motion = `/motion.js?v=${createHash('sha256').update(motionJs).digest('hex').slice(0, 10)}`;

  // 版本說明的搜尋、收合（docs/website.md §26.2）
  const changelogJs = stripTypeScriptTypes(await readFile(path.join(here, 'src/changelog.ts'), 'utf8'));
  await writeFile(path.join(out, 'changelog.js'), changelogJs);
  const changelogScript = `/changelog.js?v=${createHash('sha256').update(changelogJs).digest('hex').slice(0, 10)}`;

  // 躲在右邊的小精靈（docs/website.md §28）：送的兌換碼現在還能兌才有這支 script，兌換頁要有產生雲端的網頁
  const { gift, note: giftNote } = cloudPages
    ? await loadGift({ api: cloudApi, site, file: args.gift, offline: Boolean(args.releases) })
    : { gift: null, note: '沒有產生雲端的網頁，不放' };
  let sprite = null;
  if (gift) {
    const spriteCss = await style('sprite');
    const spriteTs = await readFile(path.join(here, 'src/sprite.ts'), 'utf8');
    const spriteJs = `(() => {\nconst GIFT = ${JSON.stringify(gift)};\nconst STYLE = ${JSON.stringify(spriteCss)};\n${stripTypeScriptTypes(spriteTs)}})();\n`;
    await writeFile(path.join(out, 'sprite.js'), spriteJs);
    sprite = `/sprite.js?v=${createHash('sha256').update(spriteJs).digest('hex').slice(0, 10)}`;
  }

  // 介紹影片的雜湊（docs/website.md §15）：影片和封面的網址加 ?v=，換了之後瀏覽器不會用快取裡的舊檔
  const videos = {};
  for (const file of new Set(LANGS.map((lang) => content[lang].video.file))) {
    const base = path.join(here, `public/videos/shiyin-promo-${file}`);
    const mp4 = await readFile(`${base}.mp4`);
    videos[file] = createHash('sha256').update(mp4).update(await readFile(`${base}.jpg`)).digest('hex').slice(0, 10);
    // 換了影片忘了改字時擋下來：影片檔的實際長度、content.mjs 的 seconds、說明裡寫的秒數要一樣
    const actual = mp4Seconds(mp4);
    for (const lang of LANGS.filter((lang) => content[lang].video.file === file)) {
      const v = content[lang].video;
      if (Math.round(actual) !== v.seconds) throw new Error(`介紹影片 shiyin-promo-${file}.mp4 實際是 ${actual.toFixed(1)} 秒，content.mjs（${lang}）的 video.seconds 寫 ${v.seconds}`);
      if (!new RegExp(`(?<!\\d)${v.seconds}(?!\\d)`).test(v.description)) throw new Error(`介紹影片是 ${v.seconds} 秒，content.mjs（${lang}）的 video.description 沒有寫這個秒數`);
    }
  }
  const pricingCss = await style('pricing');
  // 方案卡（§25）：方案頁、個人頁的「方案」共用
  const plansCss = await style('plans');
  // 介紹頁共用的零件（docs/website.md §29.1）和首頁自己的
  const lookCss = await style('look');
  const lookJs = stripTypeScriptTypes(await readFile(path.join(here, 'src/look.ts'), 'utf8'));
  await writeFile(path.join(out, 'look.js'), lookJs);
  const lookScript = `/look.js?v=${createHash('sha256').update(lookJs).digest('hex').slice(0, 10)}`;
  const homeCss = await style('home');
  const homeJs = stripTypeScriptTypes(await readFile(path.join(here, 'src/home.ts'), 'utf8'));
  await writeFile(path.join(out, 'home.js'), homeJs);
  const homeScript = `/home.js?v=${createHash('sha256').update(homeJs).digest('hex').slice(0, 10)}`;
  const windowsCss = await style('windows');
  const iphoneCss = await style('iphone');
  const enterpriseCss = await style('enterprise');
  const page = { site, css, lookCss, lookScript, windowsCss, iphoneCss, enterpriseCss, homeCss, homeScript, plansCss, pricingCss, releases, windows: windows[0] ?? null, ios, stats, videos, motion };
  // 每一頁都有的：頁首和公告列的 script、平台判斷的 script、頂部公告列的最新版（docs/website.md §4.12）；iPhone 版上架那陣子公告列換成 iPhone 版（§22.2）
  setSite({ motion, latest: releases[0], iphoneAnnounce: new Date().toISOString().slice(0, 10) < IPHONE_ANNOUNCE_UNTIL, platform, cloudApi: cloudPages ? cloudApi : null, sprite });
  for (const lang of LANGS) {
    await write(ROUTES.home(lang) + 'index.html', await splitStage(homePage({ lang, ...page, demo, platform })));
    // Windows 版的頁面（docs/website.md §16）：有 Windows 版的 release 才產生
    if (page.windows) await write(ROUTES.windows(lang) + 'index.html', await splitStage(windowsPage({ lang, ...page, platform })));
    // iPhone 版的頁面（docs/website.md §22.1）
    await write(ROUTES.iphone(lang) + 'index.html', await splitStage(iphonePage({ lang, ...page })));
    await write(ROUTES.changelog(lang) + 'index.html', changelogPage({ lang, ...page, changelogScript }));
    await write(feedPath(lang), changelogFeed({ lang, site, releases }));
    // 企業版（docs/website.md §18）
    await write(ROUTES.enterprise(lang) + 'index.html', await splitStage(enterprisePage({ lang, ...page })));
    await write(ROUTES.pricing(lang) + 'index.html', pricingPage({ lang, ...page, cloudPages }));
    // 隱私權政策、使用條款（docs/website.md §4.12）
    for (const kind of ['privacy', 'terms', 'refund', 'cookies']) await write(ROUTES[kind](lang) + 'index.html', legalPage({ lang, ...page, kind }));
    await write(ROUTES.home(lang) + '404.html', notFoundPage({ lang, ...page }));
  }
  // 拾音雲端的網頁（docs/website.md §20）：外框、script（TypeScript 只拿掉型別）；CSP 加在 _headers 後面（要放行 API 的網址）。
  // app 發版開放雲端之前只在 staging（SHIYIN_CLOUD_PAGES=1）產生，正式的官網沒有這幾頁
  if (cloudPages) {
    const cloudJs = stripTypeScriptTypes(await readFile(path.join(here, 'src/cloud.ts'), 'utf8'));
    await writeFile(path.join(out, 'cloud.js'), cloudJs);
    const cloud = {
      api: cloudApi,
      css: plansCss + await style('cloud'),
      script: `/cloud.js?v=${createHash('sha256').update(cloudJs).digest('hex').slice(0, 10)}`,
    };
    for (const lang of LANGS) for (const kind of Object.keys(CLOUD_PAGES)) {
      await write(content[lang].prefix + CLOUD_PAGES[kind] + 'index.html', cloudPage({ lang, ...page, kind, cloud }));
    }
    // 全站的 CSP 多放行 API：頁首的登入狀態（§25.3）每一頁都可能問 /web/v1/session
    const headersFile = path.join(out, '_headers');
    const headers = await readFile(headersFile, 'utf8');
    const globalCsp = "media-src 'self'; base-uri 'none'";
    if (!headers.includes(globalCsp)) throw new Error('_headers 的全站 CSP 跟預期的不一樣，頁首的登入狀態放行不了 API');
    await writeFile(headersFile, headers.replace(globalCsp, `media-src 'self'; connect-src ${cloudApi}; base-uri 'none'`));
    await appendFile(headersFile, cloudHeaders(cloudApi, LANGS.map((l) => content[l].prefix)));
  }
  // 指南（docs/website.md §14.2、§19）：教學文章、主題的總覽、小頁、指南的首頁都用說明文件的版面；樣式另外一份，搜尋是另一個小 script
  const searchJs = stripTypeScriptTypes(await readFile(path.join(here, 'src/docs-search.ts'), 'utf8'));
  await writeFile(path.join(out, 'docs-search.js'), searchJs);
  const docs = {
    css: await style('docs'),
    script: `/docs-search.js?v=${createHash('sha256').update(searchJs).digest('hex').slice(0, 10)}`,
    index: {},
  };
  // 搜尋的索引：一種語言一個檔案（docs/website.md §30.1）
  for (const lang of guidesLangs()) {
    const index = searchIndex(lang);
    await writeFile(path.join(out, `docs-index-${lang}.js`), index);
    docs.index[lang] = `/docs-index-${lang}.js?v=${createHash('sha256').update(index).digest('hex').slice(0, 10)}`;
  }
  for (const guide of GUIDES) {
    for (const lang of guideLangs(guide)) await write(guidePath(lang, guide.slug) + 'index.html', guidePage({ lang, ...page, guide, docs }));
  }
  for (const topic of TOPICS) {
    for (const lang of DOC_LANGS) {
      await write(docPath(lang, topic.id) + 'index.html', topicPage({ lang, ...page, topic, docs }));
      for (const p of topic.pages) await write(pagePath(lang, topic.id, p.slug) + 'index.html', docPage({ lang, ...page, topic, page: p, docs }));
    }
  }
  for (const lang of guidesLangs()) await write(ROUTES.guides(lang) + 'index.html', guidesIndexPage({ lang, ...page, docs }));

  // /download 永遠轉到最新版的 DMG，給 README、社群貼文用
  const dmg = releases[0].dmg.url;
  // Windows 版（docs/website.md §7）：/download/windows 是 x64、/download/windows-arm64 是 ARM64，固定在 WINDOWS_INSTALLER 那一版；還沒有 Windows 版時不加
  const win = windows[0];
  // /discord 轉到 Discord 社群的邀請連結（頁尾、社群貼文用；換邀請碼只改 content.mjs 的 DISCORD）
  // /download/iphone 轉到 App Store（徽章、QR code、社群貼文用，§22.2）
  await write('/_redirects', LANGS.map((lang) => `${content[lang].prefix}/download ${dmg} 302\n`
    + (win ? `${content[lang].prefix}/download/windows ${win.x64.url} 302\n${content[lang].prefix}/download/windows-arm64 ${win.arm64.url} 302\n` : '')
    + `${content[lang].prefix}/download/iphone ${APP_STORE_URL} 302\n`).join('')
    + `/discord ${DISCORD} 302\n`);
  await write('/robots.txt', `User-agent: *\nAllow: /\nDisallow: /stage/\n\nSitemap: ${site}/sitemap.xml\n`);
  // staging（shiyin-staging.weibuilds.com）的內容跟正式的官網一樣：整站 noindex，不讓搜尋引擎收成第二份（docs/website.md §14.1）
  if (site !== 'https://shiyin.weibuilds.com') await appendFile(path.join(out, '_headers'), '\n/*\n  X-Robots-Tag: noindex\n');
  await write('/sitemap.xml', sitemap(releases[0].date, win?.date, ios.date));
  // llms.txt 的說明文件：英文的主題總覽和小頁
  const docLinks = TOPICS.flatMap((t) => [
    { name: t.en.name, path: docPath('en', t.id), description: t.en.lead },
    ...t.pages.map((p) => { const c = pageContent('en', t, p); return { name: `${t.en.name}: ${c.h1}`, path: pagePath('en', t.id, p.slug), description: c.desc }; }),
  ]);
  await write('/llms.txt', llmsTxt({ site, latest: releases[0], windows: win ?? null, ios, guides: GUIDES, docs: docLinks }));
  await write(`/${INDEXNOW_KEY}.txt`, INDEXNOW_KEY);

  console.log(`網站已產生：${path.relative(process.cwd(), out) || '.'}`);
  console.log(`網址 ${site}，共 ${releases.length} 個版本，最新 ${releases[0].version}（${releases[0].dmg.name}）`);
  if (win) console.log(`Windows 版：最新 ${win.version}，下載給 ${win.x64.name}、${win.arm64.name}`);
  console.log(`iPhone 版：App Store ${ios.version}（${ios.date.slice(0, 10)}）`);
  console.log(`GitHub：${stats.stars ?? '（讀不到）'} 顆星，已下載 ${stats.downloads} 次`);
  console.log(`小精靈：${giftNote}`);
} catch (e) {
  console.error(e.message);
  process.exit(1);
}

async function write(file, text) {
  const target = path.join(out, file);
  await mkdir(path.dirname(target), { recursive: true });
  await writeFile(target, file.endsWith('.html') ? stampImages(text) : text);
}

// 圖的網址加 ?v=<雜湊>（docs/website.md §6）：/images/ 在瀏覽器和 Cloudflare 都快取一天，圖換了、網址沒變的話，訪客看到的還是舊的。
// 加過的後面不是引號、括號或空白，不會再加一次
function stampImages(html) {
  return html.replace(/(?<=["'(\s,])\/images\/[\w./-]+\.(?:avif|webp|png|jpe?g|svg)(?=["')\s,])/g, (file) => {
    if (!imageVersions.has(file)) throw new Error(`網頁用到的圖不在 site/public、docs/images 裡：${file}`);
    return `${file}?v=${imageVersions.get(file)}`;
  });
}

// 示範的畫面（首屏示範、畫出來的會議）搬出網頁，由 /stage/<雜湊>.js 放回原位（docs/website.md §10.7）：
// 裡面是假的會議，佔首頁的字將近一半，搜尋引擎會當成這一頁的內容。robots.txt 不讓爬蟲抓 /stage/，訪客看到的畫面一樣
async function splitStage(html) {
  if (!html.includes('<!--stage-->')) return html;
  html = stampImages(html); // 切出去的那一段不經過 write
  const parts = [];
  const rest = html.replace(/<!--stage-->([\s\S]*?)<!--\/stage-->/g, (_, part) => `<div data-stage="${parts.push(part) - 1}"></div>`);
  if (!parts.length || rest.includes('<!--stage-->')) throw new Error('示範的畫面沒有切乾淨（<!--stage--> 的記號）');
  const js = `// 示範的畫面（site/build.mjs 的 splitStage）\n${JSON.stringify(parts)}.forEach((html, i) => { document.querySelector(\`[data-stage="\${i}"]\`).outerHTML = html; });\n`;
  const file = `/stage/${createHash('sha256').update(js).digest('hex').slice(0, 10)}.js`;
  await write(file, js);
  // 要在 demo.js、motion.js 前面執行
  const at = rest.indexOf('<script src=');
  if (at < 0) throw new Error('找不到頁尾的 script，示範的畫面放不回去');
  return `${rest.slice(0, at)}<script src="${file}"></script>\n${rest.slice(at)}`;
}

// mp4 的長度（秒，docs/website.md §15）：一層一層找 moov → mvhd，讀裡面的 timescale 和 duration
function mp4Seconds(buf) {
  const find = (type, start, end) => {
    for (let at = start; at + 8 <= end;) {
      let size = buf.readUInt32BE(at);
      const head = size === 1 ? 16 : 8;
      if (size === 1) size = Number(buf.readBigUInt64BE(at + 8));
      else if (size === 0) size = end - at;
      if (size < head) break;
      if (buf.toString('latin1', at + 4, at + 8) === type) return [at + head, Math.min(at + size, end)];
      at += size;
    }
    return null;
  };
  const moov = find('moov', 0, buf.length);
  const mvhd = moov && find('mvhd', ...moov);
  if (!mvhd) throw new Error('影片檔裡找不到 moov／mvhd，讀不到長度');
  // 開頭 1 位元組是版本：0 的建立、修改時間和長度各 4 位元組，1 的各 8 位元組
  const [at] = mvhd;
  return buf[at] === 1
    ? Number(buf.readBigUInt64BE(at + 24)) / buf.readUInt32BE(at + 20)
    : buf.readUInt32BE(at + 16) / buf.readUInt32BE(at + 12);
}

// 截圖換過卻沒重新產生 AVIF 時，網頁會顯示舊圖，所以直接讓建置失敗
async function checkImages() {
  const recorded = await readFile(path.join(here, 'public/images/sources.sha256'), 'utf8').catch(() => '');
  const sums = new Map(recorded.trim().split('\n').map((line) => line.split(/\s+/).reverse()));
  const stale = [];
  for (const file of SHOTS) {
    const sum = createHash('sha256').update(await readFile(path.join(repo, file))).digest('hex');
    if (sums.get(file) !== sum) stale.push(file);
  }
  if (stale.length) {
    throw new Error(`這些截圖換過了，官網的 AVIF 還是舊的：${stale.join('、')}\n請在 Mac 上執行 site/make-images.sh，連同 site/public 一起 commit`);
  }
}

// lastmod：首頁和版本說明跟著最新版變，指南用各篇的 updated（docs/website.md §14.1）
function sitemap(updated, windowsUpdated, iphoneUpdated) {
  // paths：各語言的網址（只列有的語言）
  const entries = (paths, lastmod) => {
    const langs = LANGS.filter((l) => paths[l]);
    const fallback = paths.zh ?? paths[langs[0]];
    return langs.map((lang) => `  <url>
    <loc>${site}${paths[lang]}</loc>
    <lastmod>${lastmod}</lastmod>
${langs.map((l) => `    <xhtml:link rel="alternate" hreflang="${content[l].lang}" href="${site}${paths[l]}"/>`).join('\n')}
    <xhtml:link rel="alternate" hreflang="x-default" href="${site}${fallback}"/>
  </url>`);
  };
  const all = (route, langs = LANGS) => Object.fromEntries(langs.filter((l) => !HELD[route]?.includes(l)).map((l) => [l, ROUTES[route](l)]));
  // 首頁、Windows、iPhone 頁：自己的內容改了或有新版，取晚的
  const later = (date, page = PAGES_UPDATED) => [date.slice(0, 10), page].sort().at(-1);
  const urls = [
    ...entries(all('home'), later(updated)),
    ...entries(all('changelog'), updated.slice(0, 10)),
    ...(windowsUpdated ? entries(all('windows'), later(windowsUpdated, WINDOWS_PAGE_UPDATED)) : []),
    ...entries(all('iphone'), later(iphoneUpdated)),
    ...entries(all('enterprise'), enterpriseUpdated),
    ...entries(all('pricing'), pricingUpdated),
    // 法律頁、指南的主題總覽和小頁先不放（noindex，§14.6）：Google 收錄官網之後再加回來
    ...(GUIDES.length ? entries(all('guides', guidesLangs()), [...GUIDES, ...DOCS].map((g) => g.updated).sort().at(-1)) : []),
    ...GUIDES.flatMap((g) => entries(Object.fromEntries(guideLangs(g).map((l) => [l, guidePath(l, g.slug)])), g.updated)),
  ];
  return `<?xml version="1.0" encoding="UTF-8"?>
<urlset xmlns="http://www.sitemaps.org/schemas/sitemap/0.9" xmlns:xhtml="http://www.w3.org/1999/xhtml">
${urls.join('\n')}
</urlset>
`;
}
