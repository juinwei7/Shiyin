// 給搜尋引擎和 AI 讀的資料（docs/website.md §14）：JSON-LD 結構化資料、/llms.txt。

import { content, LANGS, GITHUB, NOTARIZED } from './content.mjs';
import { ROUTES } from './pages.mjs';
import { iphone, APP_STORE_URL } from './iphone.mjs';
import { PRICES, HOURS, FREE_HOURS } from './pricing.mjs';
import { RECORDS } from './enterprise.mjs';

// IndexNow（docs/website.md §14.1）：金鑰是公開的，建置時放在根目錄，讓搜尋引擎確認網站是我們的
export const INDEXNOW_KEY = 'fb4f61486ebf3a373e2b3da60a37f158';

// 作者的網站（docs/website.md §14.1）：結構化資料和頁尾都連過去，讓搜尋引擎知道拾音是誰做的
export const AUTHOR_SITE = 'https://www.weibuilds.com/';
const AUTHOR = { '@type': 'Person', '@id': `${AUTHOR_SITE}#weiwei`, name: 'juinwei7', alternateName: 'weiwei', url: AUTHOR_SITE, sameAs: ['https://github.com/juinwei7'] };

// JSON-LD 是資料區塊，不會執行；把 < 換掉，內容裡的 </script> 才不會提前關掉標籤
export function jsonLd(data) {
  return `<script type="application/ld+json">${JSON.stringify(data).replace(/</g, '\\u003c')}</script>\n`;
}

const plain = (html) => String(html).replace(/<br\s*\/?>/g, ' ').replace(/<[^>]+>/g, '').replace(/\s+/g, ' ').trim();

/** 首頁：網站、app、常見問題（faq：頁面上的常見問題，有 Windows 版時答案不一樣，§16.2） */
export function homeSchema({ lang, site, latest, faq = content[lang].faq.items }) {
  const c = content[lang];
  const url = `${site}${ROUTES.home(lang)}`;
  return jsonLd({
    '@context': 'https://schema.org',
    '@graph': [
      {
        '@type': 'WebSite',
        '@id': `${site}/#website`,
        url: `${site}/`,
        name: '拾音 Shiyin',
        alternateName: ['Shiyin', '拾音'],
        inLanguage: LANGS.map((l) => content[l].lang),
        publisher: AUTHOR,
      },
      {
        '@type': 'SoftwareApplication',
        '@id': `${site}/#app`,
        name: c.seo.appName,
        alternateName: ['Shiyin', '拾音'],
        description: c.meta.description,
        url,
        image: `${site}/icon.png`,
        screenshot: `${site}${c.images}/summary.png`,
        applicationCategory: 'BusinessApplication',
        applicationSubCategory: c.seo.category,
        operatingSystem: 'macOS 26 or later (Apple Silicon)',
        softwareVersion: latest.version,
        datePublished: latest.date.slice(0, 10),
        downloadUrl: latest.dmg.url,
        installUrl: `${site}${c.prefix}/download`,
        releaseNotes: `${site}${ROUTES.changelog(lang)}`,
        softwareRequirements: 'macOS 26, Apple Silicon (M1 or later), 8 GB RAM',
        featureList: c.seo.features,
        inLanguage: ['zh-Hant', 'zh-Hans', 'en'],
        isAccessibleForFree: true,
        license: 'https://www.gnu.org/licenses/agpl-3.0.html',
        offers: { '@type': 'Offer', price: '0', priceCurrency: 'USD' },
        author: AUTHOR,
        codeRepository: GITHUB,
        sameAs: [GITHUB],
      },
      {
        '@type': 'VideoObject',
        '@id': `${url}#video`,
        name: c.video.name,
        description: c.video.description,
        thumbnailUrl: `${site}/videos/shiyin-promo-${c.video.file}.jpg`,
        contentUrl: `${site}/videos/shiyin-promo-${c.video.file}.mp4`,
        uploadDate: c.video.uploaded,
        duration: `PT${c.video.seconds}S`,
        inLanguage: c.video.file === 'zh' ? 'zh-Hant' : 'en',
        about: { '@id': `${site}/#app` },
      },
      {
        '@type': 'FAQPage',
        '@id': `${url}#faq`,
        inLanguage: c.lang,
        mainEntity: faq.map(([q, a]) => ({
          '@type': 'Question',
          name: plain(q),
          acceptedAnswer: { '@type': 'Answer', text: plain(a) },
        })),
      },
    ],
  });
}

/** Windows 版的頁面（docs/website.md §16.1）：Windows 版的 app、常見問題 */
export function windowsSchema({ lang, site, win }) {
  const c = content[lang];
  const w = c.windowsPage;
  const url = `${site}${ROUTES.windows(lang)}`;
  return jsonLd({
    '@context': 'https://schema.org',
    '@graph': [
      {
        '@type': 'SoftwareApplication',
        '@id': `${site}/#app-windows`,
        name: `${c.seo.appName} for Windows`,
        alternateName: ['Shiyin for Windows', '拾音 Windows 版'],
        description: w.description,
        url,
        image: `${site}/icon.png`,
        screenshot: `${site}${c.images}/windows/summary.png`,
        applicationCategory: 'BusinessApplication',
        applicationSubCategory: c.seo.category,
        operatingSystem: 'Windows 11 (x64, ARM64)',
        softwareVersion: win.version,
        datePublished: win.date.slice(0, 10),
        downloadUrl: win.x64.url,
        installUrl: `${site}${c.prefix}/download/windows`,
        softwareRequirements: 'Windows 11 (x64 or ARM64), 8 GB RAM; an NVIDIA or AMD graphics card is optional and is used for transcription',
        featureList: c.seo.features,
        inLanguage: ['zh-Hant', 'zh-Hans', 'en'],
        isAccessibleForFree: true,
        license: 'https://www.gnu.org/licenses/agpl-3.0.html',
        offers: { '@type': 'Offer', price: '0', priceCurrency: 'USD' },
        author: AUTHOR,
        codeRepository: GITHUB,
        sameAs: [GITHUB],
      },
      {
        '@type': 'FAQPage',
        '@id': `${url}#faq`,
        inLanguage: c.lang,
        mainEntity: w.faq.map(([q, a]) => ({ '@type': 'Question', name: plain(q), acceptedAnswer: { '@type': 'Answer', text: plain(a) } })),
      },
    ],
  });
}

/** iPhone 版的頁面（docs/website.md §22.1）：iPhone 版的 app、常見問題；ios 是 App Store 讀來的版本資料 */
export function iphoneSchema({ lang, site, ios }) {
  const c = content[lang];
  const t = iphone[lang];
  const url = `${site}${ROUTES.iphone(lang)}`;
  const os = String(ios.minimumOs).replace(/\.0$/, '');
  return jsonLd({
    '@context': 'https://schema.org',
    '@graph': [
      {
        '@type': 'MobileApplication',
        '@id': `${site}/#app-iphone`,
        name: `${c.seo.appName} for iPhone`,
        alternateName: ['Shiyin for iPhone', '拾音 iPhone 版'],
        description: t.description,
        url,
        image: `${site}/icon.png`,
        screenshot: `${site}${c.images}/iphone/notes.png`,
        applicationCategory: 'BusinessApplication',
        applicationSubCategory: c.seo.category,
        operatingSystem: `iOS ${os} or later`,
        softwareVersion: ios.version,
        datePublished: ios.date.slice(0, 10),
        downloadUrl: APP_STORE_URL,
        installUrl: `${site}${c.prefix}/download/iphone`,
        softwareRequirements: `iPhone or iPad with iOS ${os} or later. Transcription, speaker identification and notes run on Shiyin Cloud or a company's own Shiyin server`,
        inLanguage: ['zh-Hant', 'zh-Hans', 'en'],
        isAccessibleForFree: true,
        offers: { '@type': 'Offer', price: '0', priceCurrency: 'USD' },
        author: AUTHOR,
      },
      {
        '@type': 'FAQPage',
        '@id': `${url}#faq`,
        inLanguage: c.lang,
        mainEntity: t.faq.map(([q, a]) => ({ '@type': 'Question', name: plain(q), acceptedAnswer: { '@type': 'Answer', text: plain(a) } })),
      },
    ],
  });
}

const faqSchema = (lang, url, items) => ({
  '@type': 'FAQPage',
  '@id': `${url}#faq`,
  inLanguage: content[lang].lang,
  mainEntity: items.map(([q, a]) => ({ '@type': 'Question', name: plain(q), acceptedAnswer: { '@type': 'Answer', text: plain(a) } })),
});

/** 拾音雲端的三個方案（§30.3）：價格跟方案頁同一份（pricing.mjs），月繳、含稅；不寫首月優惠 */
export function cloudService({ lang, site }) {
  const url = `${site}${ROUTES.pricing(lang)}`;
  const offer = (name, price, hours) => ({
    '@type': 'Offer', name, price: String(price), priceCurrency: 'TWD', url,
    description: `${hours} hours of cloud transcription a month`,
    ...(price ? { priceSpecification: { '@type': 'UnitPriceSpecification', price: String(price), priceCurrency: 'TWD', valueAddedTaxIncluded: true, billingDuration: 'P1M', unitText: 'month' } } : {}),
  });
  return {
    '@type': 'Service',
    '@id': `${site}/#cloud`,
    name: lang === 'en' ? 'Shiyin Cloud' : lang === 'ja' ? '拾音クラウド' : '拾音雲端',
    alternateName: 'Shiyin Cloud',
    serviceType: 'Meeting transcription and meeting notes',
    provider: AUTHOR,
    url,
    offers: [offer('Free', 0, FREE_HOURS), offer('Standard', PRICES.standard.month, HOURS.standard), offer('Pro', PRICES.pro.month, HOURS.pro)],
  };
}

/** 一般頁面（方案、企業版、版本說明、指南列表、法律頁）：url 沒給時用 route 算。crumb：麵包屑上這一頁的名字；faq：頁面上的常見問題；more：其他要一起放的 */
export function pageSchema({ lang, site, route, url = `${site}${ROUTES[route](lang)}`, type = 'WebPage', title, description, modified, crumb = null, faq = null, more = [] }) {
  const page = {
    '@type': type,
    '@id': url,
    url,
    name: title,
    description,
    inLanguage: content[lang].lang,
    dateModified: modified.slice(0, 10),
    isPartOf: { '@id': `${site}/#website` },
    about: { '@id': `${site}/#app` },
  };
  const crumbs = crumb && {
    '@type': 'BreadcrumbList',
    itemListElement: [
      { '@type': 'ListItem', position: 1, name: content[lang].appName, item: `${site}${ROUTES.home(lang)}` },
      { '@type': 'ListItem', position: 2, name: plain(crumb), item: url },
    ],
  };
  return jsonLd({ '@context': 'https://schema.org', '@graph': [page, ...more, crumbs, faq && faqSchema(lang, url, faq)].filter(Boolean) });
}

/** 指南的一篇（§14.2）：文章、麵包屑、常見問題 */
export function guideSchema({ lang, site, guide, url }) {
  const c = content[lang];
  const g = guide[lang];
  const graph = [
    {
      '@type': 'Article',
      '@id': `${url}#article`,
      headline: plain(g.h1),
      description: plain(g.description),
      inLanguage: c.lang,
      datePublished: guide.published,
      dateModified: guide.updated,
      author: AUTHOR,
      publisher: AUTHOR,
      image: `${site}/${c.og}`,
      mainEntityOfPage: url,
      isPartOf: { '@id': `${site}/#website` },
      about: { '@id': `${site}/#app` },
    },
    {
      '@type': 'BreadcrumbList',
      itemListElement: [
        { '@type': 'ListItem', position: 1, name: c.appName, item: `${site}${ROUTES.home(lang)}` },
        { '@type': 'ListItem', position: 2, name: c.guides.nav, item: `${site}${ROUTES.guides(lang)}` },
        { '@type': 'ListItem', position: 3, name: plain(g.h1), item: url },
      ],
    },
  ];
  if (g.faq) {
    graph.push({
      '@type': 'FAQPage',
      '@id': `${url}#faq`,
      inLanguage: c.lang,
      mainEntity: g.faq.map(([q, a]) => ({ '@type': 'Question', name: plain(q), acceptedAnswer: { '@type': 'Answer', text: plain(a) } })),
    });
  }
  return jsonLd({ '@context': 'https://schema.org', '@graph': graph });
}

/** 指南的主題總覽、小頁（docs/website.md §19）：TechArticle（總覽是 CollectionPage）＋麵包屑；crumbs 是指南之後的每一層 */
export function docSchema({ lang, site, url, type = 'TechArticle', headline, description, updated, crumbs }) {
  const c = content[lang];
  const page = type === 'TechArticle'
    ? { '@type': 'TechArticle', '@id': `${url}#article`, headline: plain(headline), description: plain(description), inLanguage: c.lang, dateModified: updated, author: AUTHOR, publisher: AUTHOR, image: `${site}/${c.og}`, mainEntityOfPage: url, isPartOf: { '@id': `${site}/#website` }, about: { '@id': `${site}/#app` } }
    : { '@type': type, '@id': url, url, name: plain(headline), description: plain(description), inLanguage: c.lang, dateModified: updated, isPartOf: { '@id': `${site}/#website` }, about: { '@id': `${site}/#app` } };
  return jsonLd({
    '@context': 'https://schema.org',
    '@graph': [
      page,
      {
        '@type': 'BreadcrumbList',
        itemListElement: [
          { '@type': 'ListItem', position: 1, name: c.appName, item: `${site}${ROUTES.home(lang)}` },
          { '@type': 'ListItem', position: 2, name: c.guides.nav, item: `${site}${ROUTES.guides(lang)}` },
          ...crumbs.map((x, i) => ({ '@type': 'ListItem', position: i + 3, name: plain(x.name), item: x.url })),
        ],
      },
    ],
  });
}

/** /llms.txt（llmstxt.org）：英文為主，附繁中摘要。功能有變要跟著改（docs/website.md §14.1） */
export function llmsTxt({ site, latest, windows = null, ios = null, guides = [], docs = [] }) {
  // 指南裡功能、參考的頁面（§19）：英文那一頁
  // docs：指南的主題和小頁（英文），[{ name, path, description }]
  const docLinks = docs.map((d) => `- [${d.name}](${site}${d.path}): ${plain(d.description)}`);
  const guideLinks = guides.filter((g) => g.en).map((g) => `- [${g.en.h1}](${site}/en/guides/${g.slug}/): ${plain(g.en.description)}`);
  const guideLinksZh = guides.filter((g) => g.zh && !g.en).map((g) => `- [${g.zh.h1}](${site}/guides/${g.slug}/): ${plain(g.zh.description)}`);
  const date = latest.date.slice(0, 10);
  // Windows 版（docs/website.md §16.2）：有 release 才寫出版本和頁面，不然寫開發中
  const windowsLine = windows
    ? `Also available for Windows 11 (x64 and ARM64): Shiyin for Windows ${windows.version} (released ${windows.date.slice(0, 10)}), with the same main features (iCloud sync is only on Mac and iPhone); transcription uses an NVIDIA or AMD graphics card automatically when there is one. See ${site}/en/windows/.`
    : 'A Windows version is in development.';
  const windowsPage = windows ? `- [Shiyin for Windows](${site}/en/windows/): requirements, download and install steps for Windows 11\n- [Download the Windows installer (x64)](${site}/download/windows): Shiyin updates itself to the latest version after installation\n` : '';
  const windowsZh = windows ? `也有 Windows 版（Windows 11，x64 和 ARM）：${site}/windows/。` : 'Windows 版開發中。';
  const platforms = windows ? 'macOS and Windows' : 'macOS';
  // iPhone 版（docs/website.md §22.2）：轉錄、整理在伺服器做，跟電腦版分開寫
  const iphoneLine = ios
    ? `\n\nShiyin for iPhone ${ios.version} is on the App Store (iPhone and iPad, iOS 26 or later; free download): ${APP_STORE_URL}. It records on the iPhone, keeps recording with the screen locked and shows a live transcript on the device; final transcription, speaker identification and notes run on a server, either Shiyin Cloud (servers in Taiwan, with a free monthly allowance and paid subscriptions in the app) or a company's own Shiyin server. Cloud processing stays off until the user turns it on, and recordings are deleted from the server after transcription. See ${site}/en/iphone/.`
    : '';
  const iphonePage = ios ? `- [Shiyin for iPhone](${site}/en/iphone/): what the iPhone app does, where transcription runs, plans and download\n- [Download Shiyin for iPhone (App Store)](${site}/download/iphone)\n` : '';
  const iphoneZh = ios ? `也有 iPhone 版（App Store，iOS 26 以上）：錄音、即時逐字稿在 iPhone 上，正式轉錄和整理交給拾音雲端或公司的拾音伺服器，${site}/iphone/。` : '';
  return `# Shiyin (拾音)

> Shiyin is a free, open-source (AGPL-3.0) meeting-notes app for ${platforms}. It records in-person and online meetings (Zoom, Google Meet, Microsoft Teams) without a bot joining the call, shows a live transcript, transcribes the recording locally on your computer, identifies speakers, and writes meeting notes where every item has a timestamp that plays the original audio. By default recordings stay on your computer. There is also an iPhone app.

Latest version: ${latest.version} (released ${date}). Requires macOS 26 or later on Apple Silicon (M1 or later) and 8 GB of RAM. ${windowsLine} Made by an independent developer in Taiwan (${AUTHOR_SITE}).${iphoneLine}

## What makes it different

- Local transcription: on Mac and Windows, recordings are transcribed on your own computer and transcription works offline. Audio is uploaded only if you turn on a feature that does so, such as transcription on Shiyin Cloud or your company's Shiyin server, ${RECORDS ? 'storing meetings in the cloud, ' : ''}iCloud sync (encrypted on the device first) or sharing a meeting.
- No meeting bot: it records the microphone and the computer's audio directly, so the other side of Zoom, Meet or Teams is captured without a bot joining.
- Built for Taiwanese Mandarin mixed with English: Chinese and English meetings use Breeze ASR 25 (MediaTek Research), tuned for code-switching such as "deploy" or "Redis" inside Mandarin sentences. Japanese and Korean meetings use Whisper large-v3-turbo, and Cantonese meetings use Qwen3-ASR. English, Mandarin, Japanese and Korean are detected automatically; Cantonese is chosen by hand.
- Bring your own AI: notes are written by the Claude or ChatGPT subscription you already have (through Claude Code or Codex), by Antigravity with your Google account, or with an Anthropic, OpenAI, Gemini or OpenAI-compatible API key (Groq, OpenRouter). For a fully offline setup, point it at a local model in Ollama or LM Studio, and nothing leaves your computer at all. The summarizer receives text (the transcript, your notes and glossary, basic meeting details, and text from reference documents you add) plus any screenshots taken during the meeting, not the audio. You can also choose not to summarize and keep just the transcript.
- Notes you can check: a summary, decisions, action items and open questions, each with a timestamp. Names and terms the AI is unsure about are listed under "To confirm" instead of being guessed.
- Speaker identification with voiceprints: name a speaker once and Shiyin recognizes the voice in later meetings. Speakers can be merged or reassigned line by line.
- Ask your meetings: ask a question about one meeting or all meetings and get answers with timestamps.
- Works inside AI tools (MCP): a built-in local MCP server lets Claude Code, Codex and Claude Desktop read your meetings, added with one click in Settings. Ask "what were last week's action items?" there and the answer links back to the meeting and the timestamp. Read-only by default (editing can be allowed in Settings), and Shiyin doesn't need to be open.
- Keeps meetings organized: folders (drag meetings in, or file them automatically with rules) and people (every meeting with someone and the action items they own).
- Free on Mac and Windows: transcription on your own computer needs no account and has no usage limit. The only cost is your own AI subscription or API usage, if you use one.

## Pricing

- App (Mac, Windows, iPhone): free
- Shiyin Cloud is optional: it transcribes and writes notes on a server, for the iPhone app or for slower computers. One account works on every device.
  - Free: ${FREE_HOURS} hours of transcription and 10 sets of notes a month, up to 1 hour per meeting
  - Standard: NT$${PRICES.standard.month} a month or NT$${PRICES.standard.year} a year, ${HOURS.standard} hours a month, up to 2 hours per meeting
  - Pro: NT$${PRICES.pro.month} a month or NT$${PRICES.pro.year} a year, ${HOURS.pro} hours a month, up to 4 hours per meeting
- Companies can run their own Shiyin server: ${site}/en/enterprise/
- Details: ${site}/en/pricing/

## Limits

- Needs macOS 26 on Apple Silicon, or Windows 11; the iPhone and iPad app needs iOS 26 or iPadOS 26 and transcribes on a server. There is no Linux or Android version.
- Meeting languages: Chinese (Mandarin), English, Japanese, Cantonese and Korean (experimental). Taiwanese Hokkien is not supported.
- The interface is in English, Traditional Chinese and Simplified Chinese.
${NOTARIZED
    ? '- The Mac app is signed with an Apple Developer ID and notarized by Apple (6.0.0 and later), so it opens like any downloaded app. The Windows installer is not code-signed yet, so Windows SmartScreen asks for one extra step the first time; the Windows page shows it.'
    : '- macOS and Windows block the app the first time it is opened (it is not notarized by Apple, and Windows SmartScreen does not recognize it yet). The home page and the Windows page show the one extra step to open it.'}

## Pages

- [Home (Traditional Chinese)](${site}/): features, privacy, download, FAQ
- [Home (English)](${site}/en/)
- [Home (Japanese)](${site}/ja/)
- [Pricing](${site}/en/pricing/): the free app and the Shiyin Cloud plans
- [Shiyin Enterprise](${site}/en/enterprise/): a self-hosted Shiyin server for companies
- [Release notes](${site}/en/changelog/): what changed in each version
- [Download the latest DMG](${site}/download)
${windowsPage}${iphonePage}- [Source code on GitHub](${GITHUB})
- [README (English)](${GITHUB}/blob/main/.github/README.md)
${docLinks.length ? `\n## Documentation\n\n${docLinks.join('\n')}\n` : ''}${guideLinks.length || guideLinksZh.length ? `\n## Guides and comparisons\n\n${[...guideLinks, ...guideLinksZh].join('\n')}\n` : ''}
## 繁體中文摘要

拾音是 Mac 上免費、開源（AGPL-3.0）的會議記錄 app：錄現場或線上會議（Zoom、Google Meet、Teams，不用派機器人進會議），錄音中有即時逐字稿，錄完在 Mac 本機轉錄（可離線；錄音預設留在電腦上），分出說話者，再用你自己的 Claude、ChatGPT 訂閱、API，或本機的 Ollama、LM Studio（完全不連網）整理成會議紀錄（摘要、決議、待辦），每一條都附時間點，點了就聽到原話。中文轉錄用 Breeze ASR 25，針對台灣中文夾英文；也支援英文、日文、廣東話、韓文會議。需要 macOS 26 和 Apple Silicon，${windowsZh}${iphoneZh}
`;
}
