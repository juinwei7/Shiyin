// 拾音雲端的網頁（docs/website.md §20）：外框是 build 產生的靜態頁，這裡向拾音雲端的 API（/web/v1）拿資料、畫畫面、送出動作。
// 登入狀態是 API 網域的 cookie（官網和 API 同一個 site，fetch 帶 credentials）。文字由頁面裡的 JSON 給；
// 使用者、會議的資料一律用 textContent 放，只有分享的會議紀錄是 API 轉好、escape 過的 HTML

type Json = any;
type Child = Node | string | number | null | undefined | false | Child[];

const root = document.getElementById('cloud') as HTMLElement;
const API = (root.dataset.api ?? '').replace(/\/+$/, '');
// 側欄的幾頁之間換頁不重新載入（下面的 navigate），PAGE 跟著換
let PAGE = root.dataset.page ?? '';
const PREFIX = root.dataset.prefix ?? '';
const LANG = root.dataset.lang ?? 'zh';
const T: Json = JSON.parse(document.getElementById('cloud-text')?.textContent ?? '{}');

// MARK: 小工具

// 範本填值。日期照語言寫之後結尾是「日」：後面接中文、日文時不要再空一格（「1 月 14 日到期」）；中文在那裡可以換行（零寬空格），
// 不然窄的手機上整段比一行長，逗號會跑到行首。數字和後面的單位不分開
function fmt(text: string, values: Record<string, string | number> = {}): string {
  return text.replace(/\{(\w+)\}([ \u00A0](?=[^\x00-\x7F]))?/g, (_: string, key: string, space = '') => {
    const value = String(values[key] ?? '');
    if (!space) return value;
    if (value.endsWith('日')) return LANG === 'zh' ? `${value}\u200B` : value;
    return value + (/^[\d,.]+$/.test(value) ? '\u00A0' : space);
  });
}

// 連結、轉址只用 https:、shiyin:（app）、blob:（自己產生的下載）和站內的路徑：API 給的網址就算被弄壞了，
// 也不會變成 javascript: 之類的（上線前資安 review）。本機開發（http 的頁面）才收 http:
function safeUrl(url: unknown): string | null {
  if (typeof url !== 'string' || !url) return null;
  if (url.startsWith('#') || (url.startsWith('/') && !url.startsWith('//') && !url.includes('\\'))) return url;
  try {
    const { protocol } = new URL(url);
    return protocol === 'https:' || protocol === 'shiyin:' || protocol === 'blob:' || (protocol === 'http:' && location.protocol === 'http:') ? url : null;
  } catch {
    return null;
  }
}

/** 轉到 API 給的網址；不安全的不轉，回 fallback */
function go(url: unknown, fallback = page('/account/')) {
  location.href = safeUrl(url) ?? fallback;
}

function h(tag: string, attrs: Record<string, any> = {}, ...children: Child[]): HTMLElement {
  const el = document.createElement(tag);
  for (const [key, value] of Object.entries(attrs)) {
    if (value == null || value === false) continue;
    if (key === 'class') el.className = value;
    else if (key.startsWith('on')) el.addEventListener(key.slice(2), value);
    else if (key === 'href' || key === 'src') {
      const safe = safeUrl(value);
      if (safe) el.setAttribute(key, safe);
    } else el.setAttribute(key, value === true ? '' : String(value));
  }
  append(el, children);
  return el;
}

function append(el: HTMLElement, children: Child[]) {
  for (const child of children) {
    if (child == null || child === false) continue;
    if (Array.isArray(child)) append(el, child);
    else if (child instanceof Node) el.append(child);
    else el.append(...breakable(String(child)));
  }
}

// 中文照詞斷（cloud.css 的 word-break: keep-all）：Safari 只在空格換行，標點後面、左括號前面要自己補上可以換行的位置
// （介紹頁的是 look.mjs 的 ph）。不用往回看的正規式：舊版 Safari 讀不懂，整支 script 會停掉
function breakable(text: string): Node[] {
  if (LANG !== 'zh') return [document.createTextNode(text)];
  const parts = (text.match(/[（「『]*[^、，。；？！：（「『]*[、，。；？！：」』）]*/g) ?? []).filter(Boolean);
  return parts.flatMap((part, i) => i ? [document.createElement('wbr'), document.createTextNode(part)] : [document.createTextNode(part)]);
}

function render(...children: Child[]) {
  root.replaceChildren();
  append(root, children);
}

// 文字裡的 {名字} 換成元素（例如條款的連結）
function rich(text: string, parts: Record<string, Node>): Node[] {
  return text.split(/(\{\w+\})/).filter(Boolean).flatMap((piece) => {
    const key = /^\{(\w+)\}$/.exec(piece)?.[1];
    return key && parts[key] ? parts[key] : breakable(piece);
  });
}

// 一行裡接好幾件事（日期、長度、資料夾…）：每一件自己不斷行，放不下時整件換到下一行。
// 英文第一件的第一個字大寫；使用者自己取的字（資料夾名稱、參與者）用 own() 包起來，照原樣
type Own = { own: string };
const own = (text: string | null | undefined): Own | null => text ? { own: text } : null;
function line(items: (string | Own | null | undefined | false)[]): Child[] {
  const list = (items.filter(Boolean) as (string | Own)[]).map((item, i) =>
    typeof item !== 'string' ? item.own : LANG === 'en' && i === 0 ? item[0].toUpperCase() + item.slice(1) : item);
  return list.flatMap((item, i) => i === list.length - 1 ? [h('span', { class: 'piece' }, item)]
    : [h('span', { class: 'piece' }, item + ({ en: ',', ja: '、' }[LANG] ?? '，')), LANG === 'en' ? ' ' : null]);
}
// 英文的單數、複數：文字表裡是兩個（['{n} hour', '{n} hours']），中文、日文只有一個
const plural = (texts: string | string[], n: number) => Array.isArray(texts) ? texts[n === 1 ? 0 : 1] : texts;
// 數字和後面的單位不分開（「20 天的」不會斷成「20｜天的」）
const bind = (text: string) => text.replace(/(\d) (?=[^\x00-\x7F])/g, '$1\u00a0');
// 瀏覽器分頁的標題（跟 pages.mjs 的 cloudPage 一樣）
const tabTitle = (title: string) => `${title}${LANG === 'en' ? ' | ' : '｜'}${T.common.appName}`;

const pad = (n: number) => String(n).padStart(2, '0');
// 日期照語言寫（2027 年 1 月 14 日）。只有日期、沒有時區的（會議的日期、兌換的到期日）照原本的那一天，不換時區
function localDate(value: string): Date {
  const plain = /^(\d{4})-(\d\d)-(\d\d)(?:[ T](\d\d):(\d\d))?$/.exec(value);
  return plain ? new Date(+plain[1], +plain[2] - 1, +plain[3], +(plain[4] ?? 0), +(plain[5] ?? 0)) : new Date(value);
}
function day(value: string | null | undefined): string {
  if (!value) return '';
  const d = localDate(value);
  if (Number.isNaN(d.getTime())) return value;
  const [y, m, n] = [d.getFullYear(), d.getMonth() + 1, d.getDate()];
  // 中文、英文的日期中間是不換行的空格：不會從中間斷開
  return (LANG === 'en' ? new Intl.DateTimeFormat('en-US', { dateStyle: 'medium' }).format(d) : LANG === 'ja' ? `${y}年${m}月${n}日` : `${y} 年 ${m} 月 ${n} 日`).replace(/ /g, '\u00a0');
}
// 會議的日期只有日期（app 送來的是 2026-12-22）：不要多寫一個 00:00
function dayTime(value: string | null | undefined): string {
  if (!value) return '';
  const d = localDate(value);
  if (/^\d{4}-\d\d-\d\d$/.test(value) || Number.isNaN(d.getTime())) return day(value);
  return `${day(value)}${LANG === 'en' ? ', ' : ' '}${pad(d.getHours())}:${pad(d.getMinutes())}`;
}
function clock(seconds: number): string {
  const s = Math.max(0, Math.floor(seconds));
  return s >= 3600 ? `${Math.floor(s / 3600)}:${pad(Math.floor((s % 3600) / 60))}:${pad(s % 60)}` : `${pad(Math.floor(s / 60))}:${pad(s % 60)}`;
}
// 會議多長：1 小時 12 分鐘（同匯出的會議紀錄）；一分鐘以內寫幾秒
function duration(seconds: number): string {
  const minutes = Math.round(seconds / 60);
  return minutes < 1 ? fmt(T.common.seconds, { s: Math.max(1, Math.round(seconds)) }) : minutes < 60 ? fmt(T.common.minutes, { m: minutes })
    : minutes % 60 ? fmt(T.common.hoursMinutes, { h: Math.floor(minutes / 60), m: minutes % 60 }) : fmt(T.common.hours, { h: minutes / 60 });
}
const number = (n: number, digits = 0) => new Intl.NumberFormat({ zh: 'zh-TW', en: 'en-US', ja: 'ja-JP' }[LANG] ?? 'en-US', { maximumFractionDigits: digits }).format(n);
const money = (n: number) => number(n);

const page = (path: string) => PREFIX + path;
const here = () => location.pathname + location.search + location.hash;

// 精簡模式（網址帶 ?embed=1，docs/website.md §20）：只做這一頁的事，不顯示整站的頁首頁尾、我的訂閱的選單。
// 這個分頁之後的頁面（去登入再回來）照舊是精簡的
const EMBED = (() => {
  try {
    if (new URLSearchParams(location.search).get('embed') === '1') sessionStorage.setItem('cloudEmbed', '1');
    return sessionStorage.getItem('cloudEmbed') === '1';
  } catch { return new URLSearchParams(location.search).get('embed') === '1'; }
})();
if (EMBED) document.documentElement.classList.add('cloud-embed');

// MARK: API

class ApiError extends Error {
  kind: string;
  status: number;
  detail: Json;
  constructor(kind: string, status: number, detail: Json) {
    super(kind);
    this.kind = kind;
    this.status = status;
    this.detail = detail;
  }
}

// 換頁（navigate）時加一：上一頁還在等的 API 回來之後停住，不要畫到新的一頁上。keep：側欄、頁首這類換頁也留著的
let generation = 0;
const hang = () => new Promise<Json>(() => {});

async function api(path: string, options: { method?: string; body?: Json; keep?: boolean } = {}): Promise<Json> {
  const gen = generation;
  const stale = () => !options.keep && gen !== generation;
  let response: Response;
  try {
    response = await fetch(API + '/web/v1' + path, {
      method: options.method ?? 'GET',
      credentials: 'include',
      headers: options.body === undefined ? {} : { 'Content-Type': 'application/json' },
      body: options.body === undefined ? undefined : JSON.stringify(options.body),
    });
  } catch {
    if (stale()) return hang();
    throw new ApiError('offline', 0, null);
  }
  const data = await response.json().catch(() => null);
  if (stale()) return hang();
  if (!response.ok) throw new ApiError(data?.error?.kind ?? (response.status === 429 ? 'busy' : 'error'), response.status, data?.error ?? null);
  return data;
}

const post = (path: string, body: Json = undefined) => api(path, { method: 'POST', body });

// 頁首的登入狀態（docs/website.md §25.3）：登入過的瀏覽器記名字，motion.js 看到才去問 API；登出、被登出時刪掉
function remember(user: Json) {
  const name = user?.name || user?.email || '';
  try { localStorage.setItem('shiyinCloud', JSON.stringify({ name })); } catch { /* 私密瀏覽、關掉儲存：頁首不顯示就好 */ }
  // 這一頁的頁首也馬上換上（motion.js 只在載入時看記號）
  for (const el of document.querySelectorAll<HTMLElement>('.head-account, .menu-account')) {
    const avatar = el.querySelector('.avatar');
    const who = el.querySelector('.who');
    if (avatar) avatar.textContent = initial(name);
    if (who) who.textContent = name;
    if (el.dataset.label) el.setAttribute('aria-label', el.dataset.label.replace('{name}', name));
    el.hidden = false;
  }
  for (const el of document.querySelectorAll<HTMLElement>('.head-signin, .menu-signin')) el.hidden = true;
}
function forget() {
  try { localStorage.removeItem('shiyinCloud'); } catch { /* 同上 */ }
  for (const el of document.querySelectorAll<HTMLElement>('.head-account, .menu-account')) el.hidden = true;
  for (const el of document.querySelectorAll<HTMLElement>('.head-signin, .menu-signin')) el.hidden = false;
}
// 這個瀏覽器記得的名字（沒登入過是空字串）
function remembered(): string {
  try { return JSON.parse(localStorage.getItem('shiyinCloud') ?? 'null')?.name ?? ''; } catch { return ''; }
}
// 頭像的字：名字的第一個字（英文大寫）
const initial = (name: string) => (Array.from((name || '?').trim())[0] ?? '?').toUpperCase();

function signIn() {
  forget();
  if (PAGE === 'redeem' && location.hash.length > 1) {
    let code = '';
    try { code = decodeURIComponent(location.hash.slice(1)); } catch { /* 壞掉的就不帶 */ }
    if (code) { location.href = redeemSignIn(code); return; }
  }
  location.href = page('/signin/') + '?return=' + encodeURIComponent(here());
}

// 每一頁都可能遇到的：連不上、太忙（打開得太頻繁、伺服器正在忙，429 busy）；其他的用 other
const common = (kind: string, other: string): string => kind === 'offline' ? T.common.offline : kind === 'busy' ? T.common.busy : other;

// 一般的錯誤：沒登入去登入；其他的說明（文字先找這一頁的，再找共用的）
function fail(error: unknown, texts: Json = {}) {
  const e = error instanceof ApiError ? error : new ApiError('error', 0, null);
  if (e.kind === 'signed_out') return signIn();
  const message = texts[e.kind] ?? common(e.kind, T.common.loadError);
  // 重試沒用的，改給能去的地方：網頁付款還沒開（R136.12）到 iPhone 版、已經在 iPhone 訂閱到我的訂閱、沒有這個方案到方案
  const elsewhere: Record<string, [string, string]> = {
    payments_unavailable: ['/iphone/', T.common.iphone], apple_subscription: ['/account/', T.redeem.account], plan_not_found: ['/account/plans/', T.account.seeAll],
    // 分享的連結失效、被停用了：再試也一樣，給收到連結的人看拾音是什麼
    ...(PAGE === 'share' || PAGE === 'sharedWithMe' ? { not_found: ['/', T.common.home], disabled: ['/', T.common.home] } satisfies Record<string, [string, string]> : {}),
  };
  const [path, label] = elsewhere[e.kind] ?? [];
  const box = stopped(message, path && label ? h('a', { class: 'btn', href: page(path) }, label)
    : h('button', { type: 'button', class: 'btn', onclick: () => location.reload() }, T.common.retry));
  // 側欄的頁面：錯誤只放右邊，側欄留著（還能換到別頁）
  if (SIDE_PAGES.includes(PAGE)) return renderAccount(PAGE, head(T[PAGE].h1), box);
  render(box);
}
// 停在這裡的一頁：一條沒有聲音的線（同 404）、怎麼了、一個按鈕；側欄的頁面沒有那條線
// 側欄的頁面上面已經有標題；其他的頁面這一句就是標題
const stopped = (message: string, action: Child) => h('div', { class: 'cloud-stop' }, SIDE_PAGES.includes(PAGE) ? null : h('div', { class: 'no-sound', 'aria-hidden': 'true' }),
  h('div', { role: 'alert' }, h(SIDE_PAGES.includes(PAGE) ? 'p' : 'h1', { class: 'cloud-notice bad' }, message)), h('p', {}, action));
const SIDE_PAGES = ['account', 'plans', 'devices', 'shares', 'records'];

// 沒成功的說明；登入過期了就去登入（回 null）
function reason(error: unknown, texts: Json): string | null {
  const e = error instanceof ApiError ? error : new ApiError('error', 0, null);
  if (e.kind !== 'signed_out') return texts[e.kind] ?? common(e.kind, T.common.error);
  signIn();
  return null;
}

// 按鈕送出時先關掉，失敗時開回來、說明
async function act(button: HTMLButtonElement, action: () => Promise<void>, texts: Json = {}) {
  button.disabled = true;
  try {
    await action();
  } catch (error) {
    button.disabled = false;
    const text = reason(error, texts);
    if (text) notice(text, true);
  }
}

// 按的東西做完就不在畫面上了：焦點放到標題，用鍵盤的人不會掉回網頁最上面
function toTitle() {
  const title = root.querySelector<HTMLElement>('h1');
  if (title) { title.tabIndex = -1; title.focus({ preventScroll: true }); }
}

// 會停掉東西的先問一次。自己畫的視窗：瀏覽器內建的 confirm() 樣子不能改，還會寫網址。<dialog> 把焦點關在裡面、後面的按不到；
// Esc、按外面、取消都是不做。按下去在視窗裡轉圈，做完才關；沒成功的原因也寫在視窗裡，可以再按一次
function ask(from: HTMLButtonElement, texts: Json, values: Json, action: () => Promise<void>, { errors = {}, kind = 'danger' }: { errors?: Json; kind?: string } = {}) {
  const title = fmt(texts.h, values), text = fmt(texts.p, values);
  // 引號裡的名字放不下時整個換到下一行，很長才在裡面換行
  const heading = (texts.h as string).split(/(「[^」]*」？?|“[^”]*”\??)/).filter(Boolean)
    .map((piece) => /^[「“]/.test(piece) ? h('span', { class: 'given' }, fmt(piece, values)) : fmt(piece, values));
  const problem = h('p', { class: 'cloud-ask-bad', role: 'alert', hidden: true });
  const no = button(texts.no ?? T.common.cancel, 'btn', () => box.close());
  const yes = button(texts.ok, `btn ${kind}`, async () => {
    busy(yes, texts.ok);
    no.disabled = true;
    problem.hidden = true;
    try {
      await action();
      box.close();
      // 按的那一顆已經不在了（那一列停掉了）
      if (!from.isConnected) toTitle();
    } catch (error) {
      const why = reason(error, errors);
      busy(yes, null);
      no.disabled = false;
      // 去登入了：按上一頁回來時瀏覽器會把這一頁原樣拿回來，不能留著一個轉圈的視窗
      if (!why) return box.close();
      // 送出中連按兩次 Esc，瀏覽器會硬把視窗關掉：說明改寫在頁面上
      if (!box.open) return notice(why, true);
      problem.replaceChildren(...breakable(why));
      problem.hidden = false;
      yes.focus();
    }
  });
  no.autofocus = true;
  const box = h('dialog', { class: 'cloud-ask', role: 'alertdialog', 'aria-labelledby': 'cloud-ask-h', 'aria-describedby': 'cloud-ask-p' },
    h('div', {}, h('h2', { id: 'cloud-ask-h' }, heading), h('p', { id: 'cloud-ask-p' }, text), problem, h('div', { class: 'cloud-ask-row' }, no, yes))) as HTMLDialogElement;
  // 2022 年以前的瀏覽器沒有 <dialog>
  if (!box.showModal) {
    if (confirm(`${title}\n${text}`)) act(from, action, errors);
    return;
  }
  // 連按兩下（系統最長算到 500 毫秒）的第二下會落在剛打開的視窗上：不要沒問就做、也不要一閃就關。鍵盤按的 detail 是 0，不受影響
  const opened = performance.now();
  box.addEventListener('click', (event) => { if (event.detail && performance.now() - opened < 500) { event.preventDefault(); event.stopImmediatePropagation(); } }, true);
  // 按在外面：要從外面按下、也在外面放開（在裡面選字拖到外面不算）
  let outside = false;
  box.addEventListener('pointerdown', (event) => { outside = event.target === box; });
  box.addEventListener('click', (event) => { if (outside && event.target === box && !no.disabled) box.close(); });
  box.addEventListener('cancel', (event) => { if (no.disabled) event.preventDefault(); });
  const shut = () => box.close();
  window.addEventListener('popstate', shut);
  box.addEventListener('close', () => {
    window.removeEventListener('popstate', shut);
    box.remove();
  });
  root.append(box);
  box.showModal();
}

// 這一頁的訊息：放在標題下面（沒有標題就放最上面）
function notice(text: string | null | undefined, bad = false) {
  root.querySelector('.cloud-notice.flash')?.remove();
  if (!text) return;
  const note = h('p', { class: `cloud-notice flash${bad ? ' bad' : ''}`, role: 'status' }, text);
  const header = root.querySelector('.cloud-head');
  if (header) header.after(note); else root.prepend(note);
  // 按鈕在頁面下面的時候也要看得到沒有成功
  if (bad) note.scrollIntoView({ block: 'nearest' });
}

// 頁面的標題（瀏覽器分頁的標題用 build 給的，分享的頁面另外換成會議的標題）
function head(title: string, lead?: string) {
  return h('header', { class: 'cloud-head' }, h('h1', {}, title), lead ? h('p', { class: 'lead' }, lead) : null);
}

// 檔案大小：1 MB 以下用 KB
const size = (bytes: number) => bytes < 1e6 ? `${number(Math.max(1, bytes / 1e3))} KB` : `${number(bytes / 1e6, 1)} MB`;
// 分享用了多少：上限用 GB，用的量不到 1 GB 時寫 MB、KB（用了 1.7 MB 寫成「0 GB」看起來像沒算到）；沒用是 0
const usedSize = (gb: number) => gb <= 0 ? '0' : gb < 1 ? size(gb * 1e9) : `${number(gb, 2)} GB`;

// 打勾（方案開通了）：寫死的字串，用 innerHTML 放（不經過使用者的資料）
function tick(): HTMLElement {
  const box = h('span', { class: 'icon', 'aria-hidden': 'true' });
  box.innerHTML = '<svg width="16" height="16" viewBox="0 0 16 16" fill="none" stroke="currentColor" stroke-width="1.7" stroke-linecap="round" stroke-linejoin="round"><path d="M3.5 8.4l3 3 6-6.6"/></svg>';
  return box;
}

// 這一頁已經知道的登入者（我的訂閱拿 /account 時帶到）；不知道的頁面側欄另外問 /session
let me: Json = null;
let fillSide: ((user: Json) => void) | null = null;
// 點側欄換頁之後，畫好的標題要拿到焦點（navigate 設、renderAccount 用掉）
let focusTitle = false;

// 信箱：放不下就從 @ 前面換行（前後各一塊），一塊自己還放不下才在「.」「-」「_」前面換，不要斷在字的中間
function mailText(mail: string): HTMLElement[] {
  const part = (s: string) => h('span', { class: 'mail-part' }, ...s.split(/(?=[.\-_+])/).flatMap((x, i) => (i ? [h('wbr', {}), x] : [x])));
  const at = mail.lastIndexOf('@');
  return at > 0 ? [part(mail.slice(0, at)), part(mail.slice(at))] : mail ? [part(mail)] : [];
}

// 個人頁的外框（docs/website.md §25.4）：寬的時候左邊側欄（帳號、選單、登出），窄的時候上面一列帳號＋可以左右滑的分頁
function accountSide(current: string) {
  const link = (key: string, path: string) => h('a', { href: page(path), 'data-key': key, 'aria-current': key === current ? 'page' : null }, T.nav[key]);
  const avatar = h('span', { class: 'avatar', 'aria-hidden': 'true' });
  const name = h('b', {});
  const email = h('span', {});
  const who = h('div', { class: 'acct-user' }, avatar, h('div', { class: 'acct-who' }, name, email));
  const show = (user: Json) => {
    const shown = user.name || user.email || '';
    avatar.textContent = initial(shown);
    name.textContent = shown;
    email.replaceChildren(...mailText(user.email && user.email !== shown ? user.email : ''));
    who.classList.toggle('unknown', !shown);
  };
  fillSide = (user) => { show(user); remember(user); };
  if (me) fillSide(me);
  else {
    // 先放這個瀏覽器記得的名字；我的訂閱自己會拿到帳號（fillSide），別的頁另外問
    show({ name: remembered() });
    if (current !== 'account') api('/session', { keep: true }).then((s) => { if (s.signedIn && s.user) { me = s.user; fillSide?.(s.user); } }).catch(() => {});
  }
  const signout = h('button', { type: 'button', class: 'acct-signout' }, T.nav.signout) as HTMLButtonElement;
  signout.addEventListener('click', () => act(signout, async () => {
    await api('/signout', { method: 'POST', keep: true });   // 換頁也要做完（側欄的按鈕一直都在）
    forget();
    location.href = page('/signin/');
  }));
  return h('aside', { class: 'acct-side' },
    who,
    h('nav', { class: 'acct-nav', 'aria-label': T.nav.label },
      link('account', '/account/'), link('plans', '/account/plans/'), link('devices', '/account/devices/'), link('shares', '/account/shares/'), link('records', '/account/records/')),
    signout);
}

// 個人頁的內容放進外框；精簡模式（?embed=1）只放內容。外框已經在了（換頁、重畫這一頁）就只換右邊，側欄留著
function renderAccount(current: string, ...children: Child[]) {
  root.classList.add('acct-page');
  if (EMBED) return render(h('div', { class: 'acct-main' }, ...children));   // 沒有側欄，排版照樣看這一欄多寬
  const shell = root.querySelector(':scope > .acct');
  const main = shell?.querySelector<HTMLElement>('.acct-main');
  if (!shell || !main) {
    render(h('div', { class: 'acct' }, accountSide(current), h('div', { class: 'acct-main' }, ...children)));
    return showCurrent();
  }
  markSide(current);
  main.replaceChildren();
  append(main, children);
  main.removeAttribute('aria-busy');
  // 點側欄換頁：焦點移到新的標題（念螢幕的人知道換頁了）
  if (focusTitle) {
    focusTitle = false;
    toTitle();
  }
}
function markSide(current: string) {
  for (const a of root.querySelectorAll<HTMLElement>('.acct-nav a')) {
    if (a.dataset.key === current) a.setAttribute('aria-current', 'page'); else a.removeAttribute('aria-current');
  }
  showCurrent();
}

// 手機的側欄是橫向捲動的一排分頁：目前這一頁捲到看得到的地方（不然最後幾個分頁停在畫面右邊外面）
function showCurrent() {
  const nav = root.querySelector<HTMLElement>('.acct-nav');
  const current = nav?.querySelector<HTMLElement>('a[aria-current="page"]');
  if (!nav || !current || nav.scrollWidth <= nav.clientWidth) return;
  const offset = current.getBoundingClientRect().left - nav.getBoundingClientRect().left;
  nav.scrollLeft += offset - (nav.clientWidth - current.offsetWidth) / 2;
}

const card = (title: string | null, ...children: Child[]) =>
  h('section', { class: `cloud-card${title ? '' : ' bare'}` }, title ? h('h2', {}, title) : null, ...children);

// 空的清單：一條沒有聲音的線（同 404）、一句話、要怎麼做
const empty = (title: string, hint?: string | null, ...more: Child[]) =>
  h('div', { class: 'empty' }, h('div', { class: 'no-sound', 'aria-hidden': 'true' }), h('strong', {}, title), hint ? h('span', {}, hint) : null, ...more);

// 空間用了多少（我的分享、雲端紀錄的最上面）：一句話和一條細線
function space(text: string, used: number, limit: number | null) {
  const percent = usedPercent(used, limit);
  const bar = h('span', {});
  bar.style.width = `${percent.toFixed(0)}%`;
  return h('div', { class: 'space' }, h('p', {}, text), limit == null || limit <= 0 ? null : h('div', { class: `meter${percent >= 100 ? ' full' : percent >= 80 ? ' near' : ''}` }, bar));
}

function button(text: string, cls = 'btn', onclick?: (b: HTMLButtonElement) => void) {
  const b = h('button', { type: 'button', class: cls }, text) as HTMLButtonElement;
  if (onclick) b.addEventListener('click', () => onclick(b));
  return b;
}

// MARK: 登入


/** 登入完回到哪裡：只接受這個網站裡的路徑。/\evil.com、//evil.com、夾了 tab 的這類會被瀏覽器當成別的網站，解析之後再比對來源 */
function sameSite(back: string | null): string | null {
  if (!back || !back.startsWith('/') || back.startsWith('//') || back.includes('\\')) return null;
  try {
    const url = new URL(back, location.origin);
    return url.origin === location.origin ? url.pathname + url.search + url.hash : null;
  } catch {
    return null;
  }
}
async function signinPage() {
  const query = new URLSearchParams(location.search);
  const hash = new URLSearchParams(location.hash.slice(1));
  // 復原的 token、錯誤的原因讀完就從網址拿掉（不留在瀏覽紀錄）
  if (location.hash) history.replaceState(null, '', location.pathname + location.search);
  const t = T.signin;
  const target = sameSite(query.get('return')) ?? page('/account/');
  const app = query.get('app') === '1' ? { state: query.get('state') ?? '', challenge: query.get('challenge') ?? '' } : null;
  let session: Json;
  try { session = await api('/session'); } catch (error) { return fail(error); }
  if (session.signedIn && session.user) remember(session.user);
  const restore = hash.get('restore');
  if (session.signedIn && !app && !restore && !hash.get('error')) return location.replace(target);

  if (restore) {
    const until = day(hash.get('until'));
    const yes = button(t.restore.button, 'btn primary wide', (b) => act(b, async () => {
      const result = await post('/restore', { token: restore });
      go(result.redirect);
    }, t.restore));
    // 刪除 60 天內不復原、只下載我的資料（同一個 token；回的是檔案，存成 JSON）
    const data = button(t.restore.data, 'btn wide', (b) => act(b, async () => {
      let response: Response;
      try {
        response = await fetch(API + '/web/v1/restore/data', {
          method: 'POST', credentials: 'include', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify({ token: restore }),
        });
      } catch {
        throw new ApiError('offline', 0, null);
      }
      if (!response.ok) {
        const error = (await response.json().catch(() => null))?.error;
        throw new ApiError(error?.kind ?? 'error', response.status, error ?? null);
      }
      const link = h('a', { href: URL.createObjectURL(await response.blob()), download: 'shiyin-cloud-data.json' }) as HTMLAnchorElement;
      document.body.append(link);
      link.click();
      link.remove();
      b.disabled = false;
      notice(fmt(t.restore.downloaded, { until }));
    }, t.restore));
    return render(h('div', { class: 'cloud-auth' }, appIcon(), head(t.restore.h1),
      h('p', { class: 'lead' }, fmt(t.restore.text, { email: hash.get('email') ?? '', until })),
      h('div', { class: 'stack' }, yes, data), h('p', { class: 'center' }, h('a', { href: page('/signin/') }, t.restore.no))));
  }

  const error = hash.get('error');
  const message = error === 'disabled' && hash.get('reason') ? fmt(t.errors.disabledReason, { reason: hash.get('reason') ?? '' }) : error ? t.errors[error] ?? t.errors.failed : null;
  // 信箱、密碼的表單（開發用、審核人員）：送到 api，app 的登入帶 state、challenge；回來的 redirect 換頁
  const emailForm = (path: string, withPassword: boolean, label: string, intro: string | null) => {
    const email = h('input', { type: 'email', name: 'email', required: true, autocomplete: 'username', placeholder: withPassword ? t.review.email : 'amy@example.com', 'aria-label': t.email }) as HTMLInputElement;
    const password = withPassword ? h('input', { type: 'password', name: 'password', required: true, autocomplete: 'current-password', placeholder: t.review.password, 'aria-label': t.review.password }) as HTMLInputElement : null;
    const submit = h('button', { type: 'submit', class: 'btn primary wide' }, label) as HTMLButtonElement;
    const form = h('form', { class: 'stack', novalidate: true }, intro ? h('p', { class: 'hint' }, intro) : null, email, password, submit);
    form.addEventListener('submit', (event) => {
      event.preventDefault();
      if (missing(email, password)) return;
      act(submit, async () => {
        const result = await post(path, { email: email.value, password: password?.value, return: app ? page('/') : target, state: app?.state, challenge: app?.challenge });
        go(result.redirect);
      }, t.errors);
    });
    return form;
  };
  // Google、Apple 的按鈕：整頁轉到 api（app 的登入帶 state、challenge，登入完 api 轉到這個語言的 /signin/app/）
  const providerUrl = (name: string) => app
    ? `${API}/web/v1/signin/${name}?state=${encodeURIComponent(app.state)}&challenge=${encodeURIComponent(app.challenge)}&return=${encodeURIComponent(page('/'))}`
    : `${API}/web/v1/signin/${name}?return=${encodeURIComponent(target)}`;
  const terms = h('p', { class: 'hint center' }, ...rich(t.terms, {
    terms: h('a', { href: page('/terms/'), target: '_blank', rel: 'noopener' }, t.termsLink),
    privacy: h('a', { href: page('/privacy/'), target: '_blank', rel: 'noopener' }, t.privacyLink),
  }));
  // 取消登入不是錯誤，不用紅字
  const parts: Child[] = [appIcon(), head(t.h1, t.lead), message ? h('p', { class: `cloud-notice${error === 'cancelled' ? '' : ' bad'}`, role: 'alert' }, message) : null];
  const signin = session.signin ?? {};
  // 審核人員登入（雲端 design §6.9）只在 app 的登入出現：審核人員從 iPhone app 進來；直接開官網登入的人看不到
  // （2026-12-17 使用者看到官網登入頁有「審核人員登入」問「這是啥」）
  const review = signin.review && !signin.dev && app != null;
  if (signin.dev) parts.push(emailForm('/signin/dev', false, t.devButton, t.dev));
  else {
    const buttons: Child[] = [];
    if (signin.google) buttons.push(h('a', { class: 'btn wide google', href: providerUrl('google') }, googleLogo(), t.google));
    if (signin.apple) buttons.push(h('a', { class: 'btn wide apple', href: providerUrl('apple') }, appleLogo(), t.apple));
    parts.push(buttons.length > 0 ? h('div', { class: 'stack providers' }, ...buttons) : review ? null : h('p', { class: 'cloud-notice bad' }, t.errors.unavailable));
  }
  parts.push(terms);
  // 審核人員（App Store 的審核）：設了才有，收在不顯眼的地方（雲端 design §6.9）
  if (review) parts.push(h('details', { class: 'review-signin' }, h('summary', {}, t.review.toggle), emailForm('/signin/review', true, t.review.button, null)));
  render(h('div', { class: 'cloud-auth' }, ...parts));
}

const appIcon = () => h('img', { class: 'auth-icon', src: '/icon.png', alt: '', width: 76, height: 76 });

// Google 的標誌（「使用 Google 帳戶繼續」的按鈕，照 Google 的規定用四個顏色、不改形狀）
function googleLogo(): HTMLElement {
  const box = h('span', { class: 'google-logo', 'aria-hidden': 'true' });
  box.innerHTML = '<svg viewBox="0 0 18 18" width="18" height="18"><path fill="#4285F4" d="M17.6 9.2c0-.6-.1-1.2-.2-1.7H9v3.3h4.8a4.1 4.1 0 0 1-1.8 2.7v2.2h2.9c1.7-1.6 2.7-3.9 2.7-6.5z"/><path fill="#34A853" d="M9 18c2.4 0 4.5-.8 6-2.2l-2.9-2.2c-.8.5-1.8.9-3.1.9-2.3 0-4.3-1.6-5-3.7H1v2.3A9 9 0 0 0 9 18z"/><path fill="#FBBC05" d="M4 10.7a5.4 5.4 0 0 1 0-3.4V5H1a9 9 0 0 0 0 8l3-2.3z"/><path fill="#EA4335" d="M9 3.6c1.3 0 2.5.5 3.4 1.3L15 2.3A9 9 0 0 0 1 5l3 2.3c.7-2.1 2.7-3.7 5-3.7z"/></svg>';
  return box;
}

// Apple 的標誌（「透過 Apple 繼續」的按鈕；Windows、Android 沒有  這個字，用 SVG）
function appleLogo(): Element {
  const svg = document.createElementNS('http://www.w3.org/2000/svg', 'svg');
  svg.setAttribute('viewBox', '0 0 17 20');
  svg.setAttribute('aria-hidden', 'true');
  svg.setAttribute('class', 'apple-logo');
  const path = document.createElementNS('http://www.w3.org/2000/svg', 'path');
  path.setAttribute('fill', 'currentColor');
  path.setAttribute('d', 'M14.2 10.6c0-2.6 2.1-3.8 2.2-3.9-1.2-1.8-3.1-2-3.7-2-1.6-.2-3.1.9-3.9.9-.8 0-2-.9-3.4-.9-1.7 0-3.3 1-4.2 2.6-1.8 3.1-.5 7.7 1.3 10.2.9 1.2 1.9 2.6 3.2 2.6 1.3-.1 1.8-.8 3.3-.8 1.6 0 2 .8 3.4.8 1.4 0 2.3-1.3 3.1-2.5 1-1.4 1.4-2.8 1.4-2.9 0 0-2.7-1-2.7-4.1zM11.6 3c.7-.9 1.2-2 1.1-3.1-1 0-2.2.7-2.9 1.5-.6.7-1.2 1.9-1 3 1.1.1 2.2-.6 2.8-1.4z');
  svg.append(path);
  return svg;
}

// app 登入完成（或失敗）：打開 shiyin://auth?…，讓 app 拿到結果
function signinAppPage() {
  const hash = new URLSearchParams(location.hash.slice(1));
  if (location.hash) history.replaceState(null, '', location.pathname);
  const t = T.signinApp;
  const url = hash.get('url');
  const error = hash.get('error');
  // 只開 api 給的登入結果（shiyin://auth?…）：別人做的 #url=shiyin://… 連結不會借官網的名義打開 app
  const target = url && url.startsWith('shiyin://auth?') ? url : null;
  if (!error && target) {
    render(h('div', { class: 'cloud-auth' }, appIcon(), head(t.h1), h('p', { class: 'lead' }, t.opening),
      h('a', { class: 'btn primary wide', href: target }, t.button), h('p', { class: 'hint center' }, t.hint)));
    location.href = target;
    return;
  }
  const message = error === 'disabled' && hash.get('reason') ? fmt(T.signin.errors.disabledReason, { reason: hash.get('reason') ?? '' })
    : t.errors[error ?? ''] ?? T.signin.errors[error ?? ''] ?? T.signin.errors.failed;
  render(h('div', { class: 'cloud-auth' }, appIcon(), head(t.failed), h('p', { class: 'cloud-notice bad', role: 'alert' }, message),
    target ? h('a', { class: 'btn wide', href: target }, t.back) : null));
}

// MARK: 我的訂閱

// 用了多少：數字放大，上限、單位小一點。usedText：用的量自己帶單位時（分享的空間）；自己帶 KB、MB 的就不再接單位（上限照樣是 GB）
function usageText(used: number, limit: number | null, unit: string, usedText?: string): Child[] {
  const t = T.account;
  if (limit === 0 && usedText != null) return [h('b', {}, usedText.replace(/ GB$/, '')), / GB$/.test(usedText) ? ` ${unit}` : ''];
  const own = usedText != null && /[KM]B$/.test(usedText);
  const shown = own ? usedText : usedText != null ? usedText.replace(/ GB$/, '') : number(used, 2);
  const text = (limit == null ? t.unlimitedOf : t.of).replace('{limit}', number(limit ?? 0, 1));
  return rich((limit == null && own ? text.replace(/ ?\{unit\}/, '') : text).replace('{unit}', unit), { used: h('b', {}, shown) });
}

/** 用到上限的幾成；上限 0 還有用量（降級之後）算滿的，不限是 0 */
const usedPercent = (used: number, limit: number | null) => limit == null ? 0 : limit > 0 ? Math.min(100, (used / limit) * 100) : used > 0 ? 100 : 0;

// 到 80% 先提醒（§25.1），不是最高的方案給「升級」
function usageWarn(percent: number, upgrade: boolean): Child {
  const t = T.account;
  return percent < 80 ? null : h('p', { class: `usage-warn${percent >= 100 ? ' full' : ''}` }, percent >= 100 ? t.usedUp : t.nearLimit,
    upgrade ? [' ', h('a', { href: page('/account/plans/') }, t.upgradeShort)] : null);
}

function usageRow(label: string, used: number, limit: number | null, unit: string, usedText?: string, upgrade = false) {
  const percent = limit === 0 ? 0 : usedPercent(used, limit);
  const bar = h('span', {});
  bar.style.width = `${percent.toFixed(0)}%`;
  return h('div', { class: 'usage' }, h('p', { class: 'usage-name' }, label), h('p', { class: 'usage-amount' }, usageText(used, limit, unit, usedText)),
    limit == null || limit === 0 ? null : h('div', { class: `meter${percent >= 100 ? ' full' : percent >= 80 ? ' near' : ''}` }, bar), usageWarn(percent, upgrade));
}

// 這個月轉錄了多少：一條聲波，用掉的是深色、停在金色那一根（不限的整條都是深色）
function usageWave(used: number, limit: number | null, upgrade: boolean) {
  const BARS = 71;
  const percent = usedPercent(used, limit);
  const filled = limit == null ? BARS : Math.max(used > 0 ? 1 : 0, Math.round(percent / 100 * BARS));
  // 手機上只畫單數的那幾根（cloud.css）：金色的停在單數
  const now = limit == null || filled === 0 ? -1 : Math.floor((filled - 1) / 2) * 2;
  return h('div', { class: 'acct-sound' },
    h('div', { class: 'acct-sound-text' }, h('p', { class: 'usage-name' }, T.account.transcribe), h('p', { class: 'usage-amount' }, usageText(used, limit, T.account.min)), usageWarn(percent, upgrade)),
    h('div', { class: 'acct-wave', 'aria-hidden': 'true' }, ...Array.from({ length: BARS }, (_, i) => h('i', { class: i === now ? 'now' : limit == null || i < now ? 'on' : null, style: `--h:${T.plans.wave[i % T.plans.wave.length]}` }))));
}

// changed：剛按了取消、繼續訂閱。付款公司的通知還沒到，問到的還是舊的，先照按的結果畫
async function accountPage(changed?: 'canceled' | 'resumed') {
  const t = T.account;
  // 方案表跟著一起問（免費方案的升級卡、是不是最高的方案）；方案表拿不到就不放升級
  const [account, plansResult] = await Promise.allSettled([api('/account'), api('/plans')]);
  if (account.status === 'rejected') {
    fail(account.reason);
    // 取消、繼續已經成功了，只是這一頁沒讀到：先說結果
    if (changed) notice(t.notices[changed]);
    return;
  }
  const data = account.value;
  me = data.user;
  remember(data.user);
  fillSide?.(data.user);
  const query = new URLSearchParams(location.search);
  const flash = query.get('paid') ? t.notices.paid : t.notices[query.get('notice') ?? ''];
  // 訊息只出現一次：網址拿掉參數，換頁再回來、上一頁不會又出現
  if (query.has('paid') || query.has('notice')) history.replaceState(null, '', location.pathname + location.hash);
  const limits = data.plan.limits;
  const sub = data.subscription;
  if (sub && changed === 'canceled') { sub.cancelAt ??= sub.periodEnd; sub.scheduledPlan = null; }
  if (sub && changed === 'resumed') sub.cancelAt = null;
  const apple = sub?.managedBy === 'app_store';
  const paddle = !apple && sub?.source === 'paddle';
  const manual = !apple && sub?.source === 'manual';
  // 兌換碼兌來的會員（雲端 design §21.4）：到期回免費方案，按鈕給「訂閱方案」
  const redeemed = !apple && sub?.source === 'redeem';
  const free = !sub || (!apple && !paddle && !manual && !redeemed);
  const plans: Json = plansResult.status === 'fulfilled' ? plansResult.value : null;
  const paidPlans = (plans?.plans ?? []).filter((p: Json) => p.prices?.length);
  const top = paidPlans.length ? paidPlans[paidPlans.length - 1].id === data.plan.id : data.plan.id === 'pro';
  const canUpgrade = !top && !apple;

  // 方案總覽：目前的方案、狀態、主要的按鈕
  const next = sub?.scheduledPlan ? fmt(t.next, { plan: sub.scheduledPlan.name }) : '';
  const status = apple || paddle
    ? (sub.cancelAt ? fmt(t.canceled, { date: day(sub.cancelAt) }) : paddle && sub.status === 'past_due' ? t.pastDue : fmt(t.renews, { date: day(sub.periodEnd) })) + next
    : manual ? fmt(t.manual, { date: day(sub.periodEnd) })
    : redeemed ? fmt(t.redeemed, { date: day(sub.periodEnd) })
    : fmt(t.resetsOn, { date: day(data.periodEnd) });
  // 狀態下面再一行：兌換碼的名稱（「聖誕快樂，送你 Standard 15 天」），或在 iPhone 訂閱的說明
  const more = apple ? t.appStore : redeemed ? sub.redeem?.title?.[LANG] ?? sub.redeem?.title?.zh : null;
  // 到期就回免費方案的（兌換的、拾音給的、取消的）：最後一期沒有「重算」。跨月的兌換，API 給的這一期會比到期日還晚；
  // 扣款失敗時這一期停在付過錢的那一期，日期已經過了，也不寫
  const ends = redeemed || manual ? sub.periodEnd : sub?.cancelAt;
  const until = new Date(data.periodEnd);
  const resets = !free && until > new Date() && !(ends && until >= new Date(ends));
  const billing = (cls: string) => button(t.billing, cls, (b) => act(b, async () => {
    const result = await post('/billing');
    go(result.url);
  }, T.checkout.errors));
  const pastDue = paddle && sub.status === 'past_due' && !sub.cancelAt && sub.billing;
  const heroAction = pastDue ? billing('btn primary') : apple
    ? (sub.manageUrl ? h('a', { class: 'btn', href: sub.manageUrl, target: '_blank', rel: 'noopener' }, t.manageApple) : null)
    : h('a', { class: `btn${free || redeemed ? ' primary' : ''}`, href: page('/account/plans/') }, free ? t.upgradePlan : redeemed ? t.subscribe : t.change);
  // 說明比較長的（付款失敗、在 iPhone 訂閱的）：手機上按鈕放在說明下面
  const hero = h('section', { class: `acct-hero${apple || pastDue ? ' long' : ''}` },
    h('div', { class: 'acct-hero-top' }, h('div', {}, h('p', { class: 'acct-plan' }, data.plan.name),
      h('p', { class: 'acct-status' }, status), more ? h('p', { class: 'acct-status' }, more) : null), heroAction),
    usageWave(data.usage.transcribeMinutes, limits.transcribeMinutes, canUpgrade));

  // 其他的用量：寬的時候並排
  // shareGB 四捨五入到 10 MB：用精確的位元組數（舊的 api 沒有就退回 shareGB）
  const shareGB = data.usage.shareBytes != null ? data.usage.shareBytes / 1e9 : data.usage.shareGB;
  const usage = h('section', { class: 'acct-usage' }, h('h2', {}, t.usageH),
    h('div', { class: 'usage-grid' },
      usageRow(t.summaries, data.usage.summaries, limits.summaries, t.times, undefined, canUpgrade),
      usageRow(t.share, shareGB, limits.shareGB, t.gb, usedSize(shareGB), canUpgrade),
      // 雲端紀錄：方案沒有（上限 0）而且雲端上沒有東西時不列
      limits.recordsGB === 0 && !data.usage.recordsBytes ? null
        : usageRow(t.records, (data.usage.recordsBytes ?? 0) / 1e9, limits.recordsGB ?? null, t.gb, usedSize((data.usage.recordsBytes ?? 0) / 1e9), canUpgrade)),
    data.usage.recordsExpiresAt
      ? h('p', { class: 'cloud-notice bad' }, fmt(plural(t.recordsExpire, data.usage.recordsCount ?? 0), { count: data.usage.recordsCount ?? 0, date: day(data.usage.recordsExpiresAt) })) : null,
    // 免費方案的重算日期寫在上面的總覽卡
    resets ? h('p', { class: 'hint' }, fmt(t.resetsOn, { date: day(data.periodEnd) })) : null);

  // 免費方案：下一個方案的好處和首月價，按鈕直接到結帳（§25.4）
  let upsell: HTMLElement | null = null;
  const target = free ? (paidPlans.find((p: Json) => p.id === 'standard') ?? paidPlans[0]) : null;
  if (target) {
    const month = target.prices.find((x: Json) => x.interval === 'month') ?? target.prices.find((x: Json) => x.interval === 'year');
    const yearly = month.interval === 'year';
    const intro = month.introAmount != null;
    upsell = h('section', { class: 'acct-upsell' }, h('div', {},
      h('div', {}, h('h2', {}, fmt(t.upsellH, { plan: target.name })), h('p', { class: 'muted' }, T.plans.fit[target.id] ?? ''), planPoints(target.limits)),
      h('div', { class: 'acct-upsell-buy' },
        intro ? h('p', { class: 'plan-tag' }, T.plans.intro) : null,
        h('p', { class: 'plan-amount' }, h('b', {}, `NT$${money(intro ? month.introAmount : month.amount)}`), intro ? h('s', {}, `NT$${money(month.amount)}`) : h('small', {}, yearly ? T.plans.perYearShort : T.plans.perMonthShort)),
        intro ? h('p', { class: 'plan-after' }, fmt(T.plans.afterIntro, { amount: money(month.amount) })) : null,
        h('a', { class: 'btn primary wide', href: page('/checkout/') + `?plan=${encodeURIComponent(target.id)}&interval=${month.interval}` },
          intro ? fmt(T.plans.ctaIntro, { intro: money(month.introAmount) }) : yearly ? T.plans.ctaYear : T.plans.ctaMonth),
        h('a', { class: 'acct-more', href: page('/account/plans/') }, t.seeAll))));
  }

  // 訂閱和付款：官網訂閱的才有
  let subscription: HTMLElement | null = null;
  if (paddle) {
    // 做完重畫這一頁，回到最上面看得到說明
    const change = async (what: 'cancel' | 'resume', done: 'canceled' | 'resumed') => {
      await post(`/subscription/${what}`);
      history.replaceState(null, '', page(`/account/?notice=${done}`));
      await accountPage(done);
      window.scrollTo(0, 0);
      toTitle();
    };
    const toggle = sub.cancelAt
      ? button(t.resume, 'btn', (b) => act(b, () => change('resume', 'resumed'), T.checkout.errors))
      : button(t.cancelSub, 'btn ghost danger', (b) => ask(b, t.cancelAsk, { date: day(sub.periodEnd) }, () => change('cancel', 'canceled'), { errors: T.checkout.errors }));
    subscription = card(t.subscription, h('div', { class: 'row' }, sub.billing && !pastDue ? billing('btn') : null, pastDue ? h('a', { class: 'btn', href: page('/account/plans/') }, t.change) : null, toggle));
  }

  const who = card(t.who, h('dl', { class: 'fields' },
    h('dt', {}, t.name), h('dd', {}, data.user.name),
    h('dt', {}, t.email), h('dd', {}, ...mailText(data.user.email), h('div', { class: 'hint' }, t.emailHint))),
    h('div', { class: 'row' }, h('a', { class: 'btn', href: `${API}/web/v1/account/data` }, t.data),
      h('a', { class: 'btn ghost danger', href: page('/account/delete/') }, t.delete)));
  // 通知信（雲端 design §19.5）：只管額度提醒，歡迎信沒有開關。Free 不寄額度提醒，api 不回 mail，就不放這張卡（帳號那張佔整列）
  let mail: HTMLElement | null = null;
  if (data.mail) {
    const quota = h('input', { type: 'checkbox', role: 'switch', class: 'switch' }) as HTMLInputElement;
    quota.checked = !!data.mail.quota;
    // 存好了寫在開關旁邊（最上面的訊息在這裡看不到），兩秒後收起來
    const saved = h('span', { class: 'switch-saved', role: 'status' });
    let hide = 0;
    quota.addEventListener('change', async () => {
      quota.disabled = true;
      saved.textContent = '';
      try {
        await post('/account/mail', { quota: quota.checked });
        saved.textContent = t.mailSaved;
        clearTimeout(hide);
        hide = setTimeout(() => { saved.textContent = ''; }, 2400);
      } catch (error) {
        quota.checked = !quota.checked;
        const e = error instanceof ApiError ? error : new ApiError('error', 0, null);
        if (e.kind === 'signed_out') return signIn();
        notice(common(e.kind, T.common.error), true);
      } finally {
        quota.disabled = false;
      }
    });
    mail = card(t.mail, h('label', { class: 'switch-row' }, h('span', {}, t.mailQuota), saved, quota), h('p', { class: 'hint' }, t.mailHint));
  }
  // 兌換碼：送出就到兌換頁（碼放在 # 後面），在那裡看能拿到什麼、領取
  const redeemGo = h('button', { type: 'submit', class: 'btn' }, t.redeemButton) as HTMLButtonElement;
  const code = codeInput(redeemGo, t.redeemH);
  const entry = h('form', { class: 'redeem-entry', novalidate: true }, code, redeemGo);
  entry.addEventListener('submit', (event) => {
    event.preventDefault();
    if (code.value.trim()) location.href = page('/redeem/') + '#' + encodeURIComponent(code.value.trim());
  });
  const redeem = card(t.redeemH, h('p', { class: 'hint' }, t.redeemHint), entry);
  renderAccount('account', head(t.h1), hero, usage, upsell, subscription, h('div', { class: 'acct-two' }, mail, who), redeem);
  if (flash) notice(flash);
}

// MARK: 退訂（信裡的連結由 api 轉到這裡，u、t 在 # 後面；按了「不再收到」才 POST 關掉，郵件安全掃描自己打開連結不會退訂。
// 不用登入；連結不對時 api 加 #error=invalid，雲端 design §19.5）

function unsubscribedPage() {
  const t = T.unsubscribed;
  const hash = new URLSearchParams(location.hash.slice(1));
  const back = h('a', { class: 'btn wide', href: page('/account/') }, t.account);
  const show = (...children: Child[]) => render(h('div', { class: 'cloud-auth' }, appIcon(), ...children));
  const invalid = () => show(head(T.titles.unsubscribed), h('p', { class: 'cloud-notice bad', role: 'alert' }, t.invalid), back);
  if (hash.get('error') === 'invalid') return invalid();
  const user = hash.get('u'), token = hash.get('t');
  if (!user || !token) return show(head(T.titles.unsubscribed, t.manage), back);
  const confirm = button(t.confirm, 'btn primary wide', (b) => act(b, async () => {
    try {
      await post(`/mail/unsubscribe?u=${encodeURIComponent(user)}&t=${encodeURIComponent(token)}`);
    } catch (error) {
      if (error instanceof ApiError && error.status === 400) return invalid();
      throw error;
    }
    history.replaceState(null, '', location.pathname);   // 網址列不留 token
    show(head(t.h1, `${t.lead}${LANG === 'en' ? ' ' : ''}${t.again}`), back);
  }));
  show(head(t.confirmH1, t.confirmLead), confirm);
}

// MARK: 兌換碼（雲端 design §21.4）：碼放在 # 後面（不進伺服器、Cloudflare 的紀錄）。沒登入先看得到能拿到什麼，
// 「登入後領取」走登入頁、登入完回到這一頁再按領取；領到之後跟付款完成同一個動畫，再給開始用的兩步。
// 查詢、領取都在原地轉圈（不整頁換成「載入中」），錯誤寫在輸入框、按鈕下面

function redeemPage() {
  let code = '';
  try { code = decodeURIComponent(location.hash.slice(1)).trim(); } catch { /* 壞掉的 %：當成沒帶碼 */ }
  // 登入前放進這個分頁的碼（登入的網址不帶碼，不進伺服器的紀錄）：拿出來放回 #，只在瀏覽器裡
  if (!code) {
    try { code = sessionStorage.getItem(REDEEM_KEY) ?? ''; sessionStorage.removeItem(REDEEM_KEY); } catch { /* 記不住就重打 */ }
    if (code) history.replaceState(null, '', location.pathname + location.search + '#' + encodeURIComponent(code));
  }
  if (!code) return redeemForm();
  return redeemOffer(code);
}
const REDEEM_KEY = 'shiyinRedeem';

/** 去登入、回到兌換頁：碼先放進這個分頁的 sessionStorage，登入的網址只帶 /redeem/（記不住時才把碼放在 # 後面） */
function redeemSignIn(code: string): string {
  try { sessionStorage.setItem(REDEEM_KEY, code); return page('/signin/') + '?return=' + encodeURIComponent(page('/redeem/')); }
  catch { return page('/signin/') + '?return=' + encodeURIComponent(page('/redeem/') + '#' + encodeURIComponent(code)); }
}

// 錯誤的說明：not_started、has_redeemed 帶日期；不是兌換碼的錯誤（斷線、伺服器）用共用的
function redeemProblem(kind: string, at?: string | null): string {
  const t = T.redeem.errors;
  return t[kind] ? fmt(t[kind], { date: day(at) }) : common(kind, T.common.error);
}

// 按鈕在等伺服器：原地轉圈、換字（不變淡），text 是 null 時換回原本的字
function busy(b: HTMLButtonElement, text: string | null) {
  if (text != null) {
    if (b.dataset.label == null) b.dataset.label = b.textContent ?? '';
    b.disabled = true;
    b.setAttribute('aria-busy', 'true');
    b.replaceChildren(h('span', { class: 'btn-spin', 'aria-hidden': 'true' }), text);
  } else {
    b.disabled = false;
    b.removeAttribute('aria-busy');
    b.textContent = b.dataset.label ?? '';
    delete b.dataset.label;
  }
}

// 打錯的時候輸入框左右晃一下（減少動態效果時不晃，cloud.css）
function shake(el: HTMLElement) {
  el.classList.remove('shake');
  void el.offsetWidth;
  el.classList.add('shake');
  el.addEventListener('animationend', () => el.classList.remove('shake'), { once: true });
}

// 沒填就送出：那一格紅框、晃一下、焦點移過去（表單都寫 novalidate，不跳瀏覽器的提示泡泡）
function missing(...inputs: (HTMLInputElement | null)[]): boolean {
  const first = inputs.find((x) => x && !x.value);
  if (!first) return false;
  first.setAttribute('aria-invalid', 'true');
  first.addEventListener('input', () => first.removeAttribute('aria-invalid'), { once: true });
  shake(first);
  first.focus();
  return true;
}

/** 兌換碼的輸入框：等寬、大寫顯示（伺服器會正規化，送出的照打的），空的時候 submit 不能按 */
function codeInput(submit: HTMLButtonElement, label: string, value = ''): HTMLInputElement {
  const input = h('input', { type: 'text', class: 'code-field', name: 'code', maxlength: '40', value, autocomplete: 'off', autocapitalize: 'characters',
    autocorrect: 'off', spellcheck: 'false', enterkeyhint: 'go', placeholder: T.redeem.placeholder, 'aria-label': label }) as HTMLInputElement;
  const sync = () => { if (!submit.hasAttribute('aria-busy')) submit.disabled = !input.value.trim(); };
  input.addEventListener('input', sync);
  sync();
  return input;
}

function redeemForm(value = '', problem: string | null = null) {
  const t = T.redeem;
  const submit = h('button', { type: 'submit', class: 'btn primary wide' }, t.check) as HTMLButtonElement;
  const input = codeInput(submit, t.code, value);
  const error = h('p', { class: 'redeem-error', id: 'redeem-error', role: 'alert', hidden: true });
  input.setAttribute('aria-describedby', 'redeem-error');
  const showError = (text: string | null) => {
    error.replaceChildren(...breakable(text ?? ''));
    error.hidden = !text;
    if (text) input.setAttribute('aria-invalid', 'true'); else input.removeAttribute('aria-invalid');
  };
  input.addEventListener('input', () => showError(null));
  const form = h('form', { class: 'redeem-form', novalidate: true }, input, error, submit);
  form.addEventListener('submit', async (event) => {
    event.preventDefault();
    const next = input.value.trim();
    if (!next || submit.hasAttribute('aria-busy')) return;
    busy(submit, t.checking);
    input.readOnly = true;
    const result = await loadOffer(next);
    input.readOnly = false;
    busy(submit, null);
    if ('problem' in result) {
      showError(result.problem);
      shake(input);
      input.focus();
      input.select();
      return;
    }
    history.replaceState(null, '', location.pathname + location.search + '#' + encodeURIComponent(next));
    showOffer(next, result.offer, result.email);
  });
  render(h('div', { class: 'redeem' }, head(t.h1, t.lead), form));
  if (problem) showError(problem);
  input.focus();
  if (problem) input.select();
}

// 查碼；登入了一起問是哪個帳號（領取的按鈕下面寫「用 … 領取」，領到之後的步驟也用）
type RedeemLoaded = { offer: Json; email: string | null } | { problem: string };
async function loadOffer(code: string): Promise<RedeemLoaded> {
  try {
    const [offer, session] = await Promise.all([post('/redeem/check', { code }), api('/session').catch(() => null)]);
    return { offer, email: offer.signedIn ? session?.user?.email ?? null : null };
  } catch (error) {
    return { problem: redeemProblem(error instanceof ApiError ? error.kind : 'error') };
  }
}

// 從連結打開：先畫骨架（很快就回來的話骨架不會出現，cloud.css 晚一點才淡入），查不到就回到輸入框、說為什麼
async function redeemOffer(code: string) {
  render(h('div', { class: 'redeem redeem-skeleton', role: 'status', 'aria-label': T.common.loading },
    h('div', { class: 'sk sk-title' }),
    ticket('', h('div', { class: 'sk sk-line' }), h('div', { class: 'sk sk-row' }), h('p', { class: 'ticket-stub' }, h('span', { class: 'sk sk-stub' }))),
    h('div', { class: 'sk sk-button' })));
  const result = await loadOffer(code);
  if ('problem' in result) return redeemForm(code, result.problem);
  showOffer(code, result.offer, result.email);
}

/** 這個碼對這個人沒用了（領到了，或伺服器說的這幾種）：記在瀏覽器，官網右邊的小精靈送的是這個碼的話就不再出來（sprite.ts，docs/website.md §28） */
const CODE_USELESS = new Set(['already', 'has_plan', 'new_only']);
function codeDone(code: string) {
  try { localStorage.setItem('shiyin-code-' + code.toUpperCase().replace(/[^A-Z0-9]/g, ''), '1'); } catch { /* 記不住：小精靈照樣出來 */ }
}

// 一張票：桌布上的白紙，撕線下面是兌換碼（whole：領到了，沒有下面那一截）；外面那層只管影子（紙有缺口，影子不能直接加在上面）
const ticket = (cls: string, ...children: Child[]) =>
  h('div', { class: 'redeem-wall' }, h('div', { class: 'ticket-lift' }, h('section', { class: `ticket ${cls}`.trim() }, ...children)));

// 能拿到什麼：一項一行大字，下面一行灰字寫多久（會員的天數、到哪天；加額度的有效期間）
function redeemRewards(rewards: Json[]): HTMLElement {
  const t = T.redeem;
  const keep = (text: string) => LANG === 'en' ? text : text.replace(/ /g, '\u00a0');
  return h('ul', { class: 'rewards' }, ...rewards.map((r: Json) => {
    const plan = r.kind === 'plan';
    const main = plan ? fmt(t.plan, { plan: r.plan?.name ?? r.plan?.id ?? '' }) : fmt(plural(t.grants[r.key] ?? r.key, r.amount ?? 0), { n: number(r.amount ?? 0, 1) });
    const sub = plan ? (r.until ? fmt(t.until, { date: day(r.until) }) : fmt(plural(t.days, r.days ?? 0), { n: number(r.days ?? 0) }))
      : r.until ? fmt(t.grantUntil, { date: day(r.until) }) : r.days ? fmt(plural(t.grantDays, r.days), { n: number(r.days) }) : '';
    return h('li', { class: plan ? 'plan' : null }, h('b', {}, plan ? main : keep(main)), sub ? h('span', {}, sub) : null);
  }));
}

function showOffer(code: string, offer: Json, email: string | null) {
  const t = T.redeem;
  const title = bind(offer.title?.[LANG] ?? offer.title?.zh ?? t.h1);
  const meta = line([offer.remaining != null ? fmt(t.remaining, { n: number(offer.remaining) }) : null, offer.endsAt ? fmt(t.endsAt, { date: dayTime(offer.endsAt) }) : null]);
  // 換一個碼：回到空的輸入框
  const another = () => { history.replaceState(null, '', location.pathname + location.search); redeemForm(); };
  const stub = h('p', { class: 'ticket-stub' }, h('code', { 'aria-label': `${t.code} ${code.toUpperCase()}` }, code.toUpperCase()),
    h('button', { type: 'button', class: 'link', onclick: another }, t.change));
  const kind = offer.ok ? null : offer.problem?.kind;
  if (CODE_USELESS.has(kind)) codeDone(code);
  // 領不到的時候獎勵淡一點；已經領過的照常（那些已經是你的了）
  const view = h('div', { class: 'redeem' }, head(title),
    ticket(kind && kind !== 'already' ? 'unavailable' : '', h('h2', {}, t.youGet), redeemRewards(offer.rewards ?? []), stub),
    meta.length ? h('p', { class: 'redeem-meta' }, meta) : null);
  if (kind) {
    // 自己的狀態（領過了、已經有方案、兌換的還沒到期）和還沒開始是說明，灰底；其他（結束、滿了、用過了、資格不符）紅字
    const mine = kind === 'already' || kind === 'has_redeemed' || kind === 'has_plan';
    const info = mine || kind === 'not_started';
    view.append(h('p', { class: `cloud-notice${info ? '' : ' bad'}`, role: info ? 'status' : 'alert' }, redeemProblem(kind, offer.problem?.at)),
      h('div', { class: 'stack' }, mine ? h('a', { class: 'btn wide', href: page('/account/') }, t.account)
        : h('button', { type: 'button', class: 'btn wide', onclick: another }, t.another)));
  } else if (!offer.signedIn) {
    // 按下去才把碼放進 sessionStorage（只是看過、沒去登入的話，之後打開兌換頁不會又帶出這個碼）
    const signin = h('a', { class: 'btn primary wide', href: page('/signin/') + '?return=' + encodeURIComponent(page('/redeem/')) }, t.signin);
    signin.addEventListener('click', (event) => { event.preventDefault(); location.href = redeemSignIn(code); });
    view.append(h('div', { class: 'stack' }, signin),
      h('p', { class: 'hint center' }, t.signinHint));
  } else {
    const claim = h('button', { type: 'button', class: 'btn primary wide' }, t.claim) as HTMLButtonElement;
    const error = h('p', { class: 'redeem-error', role: 'alert', hidden: true });
    claim.addEventListener('click', async () => {
      error.hidden = true;
      busy(claim, t.claiming);
      let done: Json;
      try {
        done = await post('/redeem', { code });
      } catch (e) {
        const kind = e instanceof ApiError ? e.kind : 'error';
        if (kind === 'signed_out') { location.href = redeemSignIn(code); return; }
        busy(claim, null);
        if (CODE_USELESS.has(kind)) codeDone(code);
        // 兌換時才發現的（名額剛好滿了、另一個分頁兌過了）：再按也一樣，按鈕關著；斷線、試太多次可以再按
        if (T.redeem.errors[kind] && kind !== 'busy') claim.disabled = true;
        error.replaceChildren(...breakable(redeemProblem(kind, e instanceof ApiError ? e.detail?.at : null)));
        error.hidden = false;
        return;
      }
      codeDone(code);
      redeemDone(done, email);
    });
    // 領到哪個帳號：用錯帳號的話先換
    const swap = h('button', { type: 'button', class: 'link' }, t.switchAccount) as HTMLButtonElement;
    swap.addEventListener('click', () => act(swap, async () => {
      await api('/signout', { method: 'POST', keep: true });
      forget();
      location.href = redeemSignIn(code);
    }));
    view.append(h('div', { class: 'stack' }, claim, error), email ? h('p', { class: 'redeem-who' }, fmt(t.signedInAs, { email }), ' ', swap) : null);
  }
  render(view);
}

// 領到了：跟付款完成同一個樣子（聲波長出來、字依序浮上來），再給開始用的兩步
function redeemDone(done: Json, email: string | null) {
  const t = T.redeem;
  const td = T.checkout.done;
  history.replaceState(null, '', location.pathname + location.search);   // 網址列不留碼
  const plan = (done.rewards ?? []).find((r: Json) => r.kind === 'plan');
  const lead = plan && done.planEnd ? fmt(t.donePlan, { plan: plan.plan?.name ?? '', date: day(done.planEnd) }) : t.doneGrant;
  const title = h('h1', { tabindex: '-1' }, t.done);
  render(h('div', { class: 'co-done redeem-done' },
    doneMark(), title, h('p', { class: 'lead', role: 'status' }, lead),
    ticket('whole', h('h2', {}, t.youHave), redeemRewards(done.rewards ?? [])),
    h('section', { class: 'co-done-card' }, h('h2', {}, td.nextH),
      h('ol', {}, h('li', {}, email ? fmt(t.step1, { email }) : t.step1NoEmail), h('li', {}, td.step2))),
    h('div', { class: 'co-done-actions' }, h('a', { class: 'btn primary', href: page('/account/') }, td.toAccount),
      h('a', { class: 'btn', href: page('/') + '#download' }, td.getApp))));
  window.scrollTo(0, 0);
  title.focus({ preventScroll: true });
}

async function devicesPage() {
  const t = T.devices;
  let data: Json;
  try { data = await api('/devices'); } catch (error) { return fail(error); }
  // iPhone、iPad 登入時名字就是「iPhone」「iPad」，不用再寫一次平台；不認得的平台（other）也不寫
  const platform = (p: string) => ({ mac: 'Mac', windows: 'Windows' } as Json)[p];
  const list = data.devices.length === 0
    ? empty(t.empty, t.emptyHint)
    : h('ul', { class: 'items' }, ...data.devices.map((d: Json) => h('li', {},
      h('div', { class: 'main' }, h('strong', {}, d.name), h('span', {}, line([platform(d.platform), d.appVersion ? fmt(t.version, { version: d.appVersion }) : null,
        fmt(t.last, { date: dayTime(d.lastSeenAt) }), fmt(t.since, { date: day(d.createdAt) })]))),
      button(t.revoke, 'btn small', (b) => ask(b, t.revokeAsk, { name: d.name }, async () => {
        await post(`/devices/${encodeURIComponent(d.id)}/revoke`);
        await devicesPage();
        notice(t.revoked);
      }, { kind: 'primary' })))));
  const everywhere = button(t.webButton, 'btn', (b) => act(b, async () => { await api('/signout-all', { method: 'POST', keep: true }); forget(); location.href = page('/signin/'); }));
  renderAccount('devices', head(t.h1, t.lead), card(null, list), card(t.web, h('p', { class: 'muted' }, t.webText), h('p', {}, everywhere)));
}

async function sharesPage() {
  const t = T.shares;
  let data: Json;
  try { data = await api('/shares'); } catch (error) { return fail(error); }
  const used = usedSize(data.space.usedBytes / 1e9);
  const spaceText = data.space.limitGB == null ? fmt(t.spaceUnlimited, { used }) : fmt(t.space, { used, limit: number(data.space.limitGB, 2) });
  const list = data.shares.length === 0
    ? empty(t.empty, t.emptyHint)
    : h('ul', { class: 'items' }, ...data.shares.map((s: Json) => {
      const title = s.title || T.common.untitled;
      const badges = [s.uploading && t.uploading, s.updating && t.updating, s.disabled ? t.disabled : s.expired && t.expired, s.viewOnly && t.viewOnly]
        .filter(Boolean).map((b: string) => h('span', { class: 'badge plain' }, b));
      const times = (texts: string | string[], n: number) => n > 0 ? fmt(plural(texts, n), { n: number(n) }) : null;
      const about = line([fmt(t.shared, { date: day(s.createdAt) }), s.expiresAt ? fmt(t.expires, { date: day(s.expiresAt) }) : t.noExpiry,
        times(t.people, s.people), t.links[s.linkAccess ?? 'none'] ?? s.linkAccess, size(s.bytes)]);
      const opened = [times(t.views, s.views), times(t.downloads, s.downloads), times(t.imports, s.imports), times(t.plays, s.plays), s.lastOpenedAt ? fmt(t.lastOpened, { date: dayTime(s.lastOpenedAt) }) : null];
      return h('li', {},
        h('div', { class: 'main' }, h('strong', {}, title, ' ', ...badges), h('span', {}, about), s.uploading ? null : h('span', {}, line(opened.some(Boolean) ? opened : [t.notOpened]))),
        h('div', { class: 'row' },
          s.viewable ? h('a', { class: 'btn small', href: page('/shares/') + '#' + encodeURIComponent(s.id) }, t.open) : null,
          button(t.stop, 'btn small ghost danger', (b) => ask(b, t.stopAsk, { title }, async () => {
            await post(`/shares/${encodeURIComponent(s.id)}/stop`);
            await sharesPage();
            notice(t.stopped);
          }))));
    }));
  renderAccount('shares', head(t.h1, t.lead), space(spaceText, data.space.usedBytes / 1e9, data.space.limitGB), card(null, list));
}

// 方案卡的四項重點（方案頁 pricing.mjs 的寫法一樣）：轉錄和一場最長、整理、分享、裝置
function planPoints(limits: Json) {
  const t = T.plans.points;
  const length = (min: number | null) => min == null ? t.anyLength : min >= 60 && min % 60 === 0 ? fmt(plural(t.hours, min / 60), { n: number(min / 60) }) : fmt(plural(t.minutes, min), { n: number(min) });
  const model = limits.summaryModel === 'large' ? t.large : t.small;
  const share = limits.shareGB == null ? t.shareUnlimited
    : fmt(!limits.publicLinks ? t.sharePassword : limits.shareMaxDays == null ? t.shareForever : t.sharePublic, { n: number(limits.shareGB, 1) });
  const items = [
    limits.transcribeMinutes == null ? fmt(t.transcribeUnlimited, { max: length(limits.maxMeetingMinutes) })
      : fmt(t.transcribe, { hours: length(limits.transcribeMinutes), max: length(limits.maxMeetingMinutes) }),
    limits.summaries == null ? fmt(t.summariesUnlimited, { model }) : fmt(t.summaries, { n: number(limits.summaries), model }),
    share,
    limits.devices == null ? t.devicesUnlimited : fmt(t.devices, { n: number(limits.devices) }),
  ];
  // 中日文的數字和單位中間換成不換行的空格（plans.css 只讓它在標點斷行）
  const keep = (text: string) => LANG === 'en' ? text : text.replace(/ /g, '\u00a0');
  return h('ul', { class: 'plan-points' }, ...items.map((text) => h('li', {}, keep(text))));
}

// 額度畫成聲音，一根是一小時（同方案頁）；不限的不畫
const planWave = (hours: number | null) => h('div', { class: 'plan-wave', 'aria-hidden': 'true' },
  ...Array.from({ length: hours ?? 0 }, (_, i) => h('i', { style: `--h:${T.plans.wave[i % T.plans.wave.length]}` })));

// 一張方案卡（docs/website.md §25.2，樣子在 plans.css）：current 是目前的方案、interval 是它的週期（知道的話另一個週期可以換）；
// apple 在 iPhone 訂閱的不放按鈕；paid 已經有官網訂閱的按鈕是「換成…」
function planCard(p: Json, ctx: { current: string | null; interval: string | null; apple: boolean; paid: boolean }) {
  const t = T.plans;
  const month = p.prices.find((x: Json) => x.interval === 'month');
  const year = p.prices.find((x: Json) => x.interval === 'year');
  const current = ctx.current === p.id;
  const featured = !current && p.id === 'standard' && (!ctx.current || ctx.current === 'free');
  const checkout = (interval: string) => page('/checkout/') + `?plan=${encodeURIComponent(p.id)}&interval=${interval}`;
  const nbsp = ' ';
  // 沒有按鈕的卡（已經付費時的 Free、在 iPhone 訂閱的）放一個看不見的，下面的重點才跟其他卡對齊
  const space = () => h('span', { class: 'plan-cta plan-cta-space', 'aria-hidden': 'true' }, nbsp);
  const hours = p.limits.transcribeMinutes ? p.limits.transcribeMinutes / 60 : null;
  const unit = (amount: number, months: number) => hours ? fmt(t.unit, { n: money(Math.round(amount / months / hours)) }) : '';
  const parts: Child[] = [
    h('div', { class: 'plan-head' }, h('h2', { class: 'plan-name' }, p.name), featured ? h('span', { class: 'plan-flag' }, t.flag) : null),
    h('p', { class: 'plan-fit' }, t.fit[p.id] ?? ''),
  ];
  if (!month) {
    parts.push(h('div', { class: 'plan-price' }, h('p', { class: 'plan-tag' }, nbsp), h('p', { class: 'plan-amount' }, h('b', {}, t.free)), h('p', { class: 'plan-after' }, t.freeAfter)));
    parts.push(current ? h('span', { class: 'plan-cta', 'aria-disabled': 'true' }, t.current) : space());
    parts.push(h('p', { class: 'plan-unit' }));
  } else {
    const intro = month.introAmount != null;
    parts.push(intro
      ? h('div', { class: 'plan-price', 'data-for': 'month' }, h('p', { class: 'plan-tag' }, t.intro),
        h('p', { class: 'plan-amount' }, h('b', {}, `NT$${money(month.introAmount)}`), h('s', {}, `NT$${money(month.amount)}`)),
        h('p', { class: 'plan-after' }, fmt(t.afterIntro, { amount: money(month.amount) })))
      : h('div', { class: 'plan-price', 'data-for': 'month' }, h('p', { class: 'plan-tag' }, nbsp),
        h('p', { class: 'plan-amount' }, h('b', {}, `NT$${money(month.amount)}`), h('small', {}, t.perMonthShort)),
        h('p', { class: 'plan-after' }, year ? fmt(t.perYear, { amount: money(year.amount) }) : '')));
    if (year) parts.push(h('div', { class: 'plan-price', 'data-for': 'year' }, h('p', { class: 'plan-tag' }, year.amount <= month.amount * 10 ? t.save : nbsp),
      h('p', { class: 'plan-amount' }, h('b', {}, `NT$${money(year.amount)}`), h('small', {}, t.perYearShort)),
      h('p', { class: 'plan-after' }, fmt(t.yearAfter, { monthly: money(Math.round(year.amount / 12)) }))));
    const here = (value: string) => h('span', { class: 'plan-cta', 'data-for': value, 'aria-disabled': 'true' }, t.current);
    if (current && !ctx.apple && ctx.interval) {
      // 目前的週期按不下去，另一個週期可以換（同一個方案，結帳頁是換方案的確認）
      parts.push(ctx.interval === 'month' ? here('month') : h('a', { class: 'plan-cta', 'data-for': 'month', href: checkout('month') }, t.ctaSwitchMonth));
      if (year) parts.push(ctx.interval === 'year' ? here('year') : h('a', { class: 'plan-cta', 'data-for': 'year', href: checkout('year') }, t.ctaSwitchYear));
    } else if (current) parts.push(h('span', { class: 'plan-cta', 'aria-disabled': 'true' }, t.current));
    else if (!ctx.apple) {
      const change = fmt(t.ctaChange, { plan: p.name });
      parts.push(h('a', { class: 'plan-cta', 'data-for': 'month', href: checkout('month') }, ctx.paid ? change : intro ? fmt(t.ctaIntro, { intro: money(month.introAmount) }) : t.ctaMonth));
      if (year) parts.push(h('a', { class: 'plan-cta', 'data-for': 'year', href: checkout('year') }, ctx.paid ? change : t.ctaYear));
    } else parts.push(space());
    parts.push(h('p', { class: 'plan-unit', 'data-for': 'month' }, unit(month.amount, 1)));
    if (year) parts.push(h('p', { class: 'plan-unit', 'data-for': 'year' }, unit(year.amount, 12)));
  }
  parts.push(planWave(hours), planPoints(p.limits));
  return h('article', { class: `plan-card${featured ? ' featured' : ''}${current && p.id !== 'free' ? ' current' : ''}`, 'data-plan': p.id }, ...parts);
}

// 月繳／年繳的切換（同方案頁，radio＋CSS 的 :has）
function billingSwitch(start = 'month') {
  const t = T.plans;
  const radio = (value: string, text: Child) => [
    h('input', { type: 'radio', name: 'billing', id: `bill-${value}`, value, checked: value === start ? true : null }),
    h('label', { for: `bill-${value}` }, text),
  ];
  return h('div', { class: 'billing', role: 'radiogroup', 'aria-label': t.billing },
    h('div', { class: 'seg billing-switch' }, radio('month', t.monthly), radio('year', [t.yearly, h('span', { class: 'billing-save' }, t.save)])));
}

async function plansPage() {
  const t = T.plans;
  // 方案表和自己的訂閱一起問：在 iPhone 用 Apple 訂閱的換方案要在 iPhone 上（官網的結帳會被擋）；已經有官網訂閱的按鈕是「換成…」
  const [plans, account] = await Promise.allSettled([api('/plans'), api('/account')]);
  if (plans.status === 'rejected') return fail(plans.reason);
  const data = plans.value;
  const sub: Json = data.current && account.status === 'fulfilled' ? account.value.subscription : null;
  if (account.status === 'fulfilled') { me = account.value.user; remember(account.value.user); }
  const apple = sub?.managedBy === 'app_store' ? sub : null;
  const paid = !apple && sub?.source === 'paddle';
  // 訂閱的週期（舊的 api 沒有就是 null）：年繳的人一打開就看年繳
  const interval = sub?.interval === 'year' || sub?.interval === 'month' ? sub.interval : null;
  const body: Child[] = [head(t.h1, t.lead),
    // 兌換來的會員（雲端 design §21.4）：每個方案都買得到，訂了之後換成訂的那個
    data.redeemed ? h('p', { class: 'cloud-notice' }, fmt(t.redeemedNote, { plan: data.redeemed.plan ?? '', date: day(data.redeemed.until) })) : null,
    apple ? h('p', { class: 'cloud-notice' }, T.checkout.errors.apple_subscription, ' ',
      apple.manageUrl ? h('a', { href: apple.manageUrl, target: '_blank', rel: 'noopener' }, T.account.manageApple) : null) : null,
    h('div', { class: 'plans-wrap' }, billingSwitch(interval ?? 'month'),
      h('div', { class: 'plan-grid' }, ...data.plans.map((p: Json) => planCard(p, { current: data.current, interval, apple: !!apple, paid }))),
      h('p', { class: 'plan-assure' }, t.assure),
      h('p', { class: 'plan-redeem' }, h('a', { href: page('/redeem/') }, t.redeem)),
      h('p', { class: 'plan-redeem' }, h('a', { href: page('/pricing/') + '#compare' }, t.compareAll)))];
  if (data.current || data.redeemed) return renderAccount('plans', ...body);
  root.classList.add('acct-page');
  render(...body);
}

async function deletePage() {
  const t = T.remove;
  let data: Json;
  try { data = await api('/account'); } catch (error) { return fail(error); }
  me = data.user;
  const check = h('input', { type: 'checkbox' }) as HTMLInputElement;
  // 在 iPhone 用 Apple 訂閱、還會自動續訂：拾音取消不了，先說清楚；要明確勾了「知道了」才刪（雲端 design §10.6.7、CD36）
  const ack = h('input', { type: 'checkbox' }) as HTMLInputElement;
  const appleCard = (sub: Json) => card(t.appleH, h('p', {}, fmt(t.appleText, { date: day(sub?.periodEnd) })),
    sub?.manageUrl ? h('p', {}, h('a', { class: 'btn', href: sub.manageUrl, target: '_blank', rel: 'noopener' }, t.manageApple)) : null,
    h('label', { class: 'check' }, ack, h('span', {}, t.appleAck)));
  const sub = data.subscription;
  let apple = sub?.managedBy === 'app_store' && !sub.cancelAt ? appleCard(sub) : null;
  const remove = button(t.button, 'btn danger', (b) => {
    if (!check.checked) return check.focus();
    if (apple && !ack.checked) return ack.focus();
    act(b, async () => {
      try {
        await post('/account/delete', { confirm: true, acknowledgeAppleBilling: apple ? true : undefined });
      } catch (error) {
        // 這一頁打開之後才知道有 Apple 的訂閱（剛買、通知剛到）：把說明放上來，等使用者勾
        if (error instanceof ApiError && error.kind === 'apple_subscription' && !apple) {
          apple = appleCard({ periodEnd: error.detail?.periodEnd, manageUrl: error.detail?.manageUrl });
          root.querySelector('.cloud-card')?.before(apple);
          b.disabled = false;
          return;
        }
        throw error;
      }
      forget();
      render(h('div', { class: 'cloud-auth' }, appIcon(), head(t.doneH1), h('p', { class: 'lead' }, t.done)));
    });
  });
  renderAccount('account', head(t.h1), apple, card(t.before, h('ul', { class: 'facts-list' }, ...t.facts.map((text: string) => h('li', {}, text))),
    h('label', { class: 'check' }, check, h('span', {}, fmt(t.confirm, { email: data.user.email }))), h('p', {}, remove)));
}

// MARK: 結帳

function loadPaddle(): Promise<Json> {
  return new Promise((resolve, reject) => {
    const w = window as Json;
    if (w.Paddle) return resolve(w.Paddle);
    const script = document.createElement('script');
    script.src = 'https://cdn.paddle.com/paddle/v2/paddle.js';
    script.onload = () => resolve(w.Paddle);
    script.onerror = () => reject(new ApiError('payments_unavailable', 0, null));
    document.head.append(script);
  });
}

async function checkoutPage() {
  const t = T.checkout;
  const query = new URLSearchParams(location.search);
  const plan = query.get('plan') ?? '';
  const interval = query.get('interval') === 'year' ? 'year' : 'month';
  // 方案表只拿來寫年繳的原價（月繳 × 12），拿不到就不寫
  const [got, plansGot] = await Promise.allSettled([api(`/checkout?plan=${encodeURIComponent(plan)}&interval=${interval}`), api('/plans')]);
  if (got.status === 'rejected') return fail(got.reason, t.errors);
  const data: Json = got.value;
  const per = data.price ? (data.price.interval === 'year' ? t.year : t.month) : '';
  const back = h('a', { class: 'btn ghost', href: page('/account/plans/') }, t.back);
  if (data.mode === 'current') return location.replace(page('/account/'));
  if (data.mode === 'change') {
    const text = data.upgrade ? fmt(t.upgrade, { amount: money(data.price.amount), interval: per }) : fmt(t.downgrade, { date: day(data.periodEnd) });
    const go = button(t.confirm, 'btn primary', (b) => act(b, async () => {
      const result = await post('/checkout/change', { price: data.price.id });
      location.href = page(`/account/?notice=${result.result === 'changed' ? 'changed' : 'scheduled'}`);
    }, t.errors));
    return renderAccount('plans', head(t.changeH1), card(fmt(t.changeTo, { from: data.from.name, to: data.to.name }), h('p', {}, text), planPoints(data.to.limits), h('div', { class: 'row' }, go, back)));
  }

  // 新訂閱（docs/website.md §25.5）：左邊摘要、右邊嵌 Paddle 的表單。金額照官網的寫法用含稅的：先寫原價（月繳是定價，
  // 年繳是月繳 × 12），再寫優惠（首月優惠、年繳優惠是差額）；Paddle 載入後今天付用它算的總額，稅金另外一行「其中稅金」
  // （Paddle 的小計、折扣是未稅的，直接放會兜不起來）。
  // 月繳／年繳切換不重新載入：另一個週期的資料先抓好，切的時候換網址（replaceState，上一頁還是回方案）、換摘要，Paddle 的表單關掉重開
  root.classList.add('co-page');
  const monthly = plansGot.status === 'fulfilled'
    ? plansGot.value.plans?.find((p: Json) => p.id === data.plan.id)?.prices?.find((x: Json) => x.interval === 'month')?.amount : null;
  const checkoutUrl = (value: string) => page('/checkout/') + `?plan=${encodeURIComponent(plan)}&interval=${value}`;
  const options: Record<string, Promise<Json>> = { [interval]: Promise.resolve(data) };
  const load = (value: string) => (options[value] ??= api(`/checkout?plan=${encodeURIComponent(plan)}&interval=${value}`));
  let current: Json = data;   // 摘要、表單現在是哪個週期的
  let shown = interval;
  let show = (_total: number, _tax: number | null) => {};
  const frame = h('div', { class: 'co-frame' }, h('p', { class: 'cloud-loading' }, t.loadingPay));

  const summaryFor = (d: Json, value: string) => {
    const amount = d.price.amount;
    const list = value === 'year' && typeof monthly === 'number' && monthly * 12 > amount ? monthly * 12 : amount;
    const cell = () => h('dd', {});
    const lines = { subtotal: cell(), discount: cell(), tax: cell(), total: cell() };
    const discountRow = h('div', { class: 'co-discount' }, h('dt', {}, value === 'year' ? t.yearDiscount : t.introDiscount), lines.discount);
    const taxRow = h('div', { class: 'co-tax' }, h('dt', {}, t.tax), lines.tax);
    show = (total: number, tax: number | null) => {
      lines.subtotal.textContent = `NT$${money(list)}`;
      lines.discount.textContent = `−NT$${money(list - total)}`;
      discountRow.hidden = !(list - total > 0);
      lines.tax.textContent = tax == null ? '' : `NT$${number(tax, 2)}`;
      taxRow.hidden = !(tax != null && tax > 0);
      lines.total.textContent = `NT$${money(total)}`;
    };
    show(d.intro ? d.intro.amount : amount, null);
    const today = new Date();
    const months = value === 'year' ? 12 : 1;
    const lastDay = new Date(today.getFullYear(), today.getMonth() + months + 1, 0).getDate();
    const renewal = new Date(today.getFullYear(), today.getMonth() + months, Math.min(today.getDate(), lastDay));
    const switchTo = (v: string) => h('a', {
      href: checkoutUrl(v), 'aria-current': v === value ? 'page' : null,
      onclick: (event: MouseEvent) => {
        if (event.metaKey || event.ctrlKey || event.shiftKey || event.altKey) return;
        event.preventDefault();
        toggle(v);
      },
    }, v === 'month' ? T.plans.monthly : T.plans.yearly, v === 'year' ? h('span', { class: 'billing-save' }, t.saveShort) : null);
    return h('aside', { class: 'co-summary' },
      h('p', { class: 'acct-label' }, t.summary),
      h('h2', { class: 'co-plan' }, d.plan.name),
      h('p', { class: 'muted' }, T.plans.fit[d.plan.id] ?? ''),
      h('nav', { class: 'seg co-switch', 'aria-label': T.plans.billing }, switchTo('month'), switchTo('year')),
      planPoints(d.plan.limits),
      h('dl', { class: 'co-lines' }, h('div', {}, h('dt', {}, list > amount ? t.yearList : t.subtotal), lines.subtotal), discountRow, h('div', { class: 'co-total' }, h('dt', {}, t.total), lines.total), taxRow),
      h('p', { class: 'co-next' }, fmt(value === 'year' ? t.nextYear : t.nextMonth, { amount: money(amount), date: day(renewal.toISOString()) })));
  };
  let summary = summaryFor(data, interval);
  const legal = h('p', { class: 'co-legal' }, ...rich(t.legal, {
    terms: h('a', { href: page('/terms/') }, t.terms), privacy: h('a', { href: page('/privacy/') }, t.privacy), refund: h('a', { href: page('/refund/') }, t.refund),
  }));
  // 付款那一欄：表單下面是保證（退款、取消、卡號）和條款，靠近付款按鈕
  render(h('div', { class: 'co' }, h('a', { class: 'co-back', href: page('/account/plans/') }, t.back),
    h('div', { class: 'co-grid' }, summary,
      h('section', { class: 'co-pay' }, h('h1', {}, t.payH), frame, h('p', { class: 'co-assure' }, T.plans.assure), legal))));

  let paddle: Json = null;
  const toNumber = (n: unknown) => typeof n === 'number' && Number.isFinite(n) ? n : typeof n === 'string' && n !== '' && Number.isFinite(Number(n)) ? Number(n) : null;
  // 深淺色照打開表單的那一刻。開著的時候瀏覽器換了主題，表單不會跟著換（重開會清掉填到一半的卡號），所以框留著當時的底色，字才看得到
  const settings = () => {
    const dark = matchMedia('(prefers-color-scheme: dark)').matches;
    frame.style.backgroundColor = dark ? '#000' : '#fff';
    return {
      displayMode: 'inline', frameTarget: 'co-frame', frameInitialHeight: 450,
      // color-scheme 跟 Paddle 的頁面一樣（light）：不一樣時瀏覽器會在框裡鋪一層不透明的白底，黑主題看起來像白色的方塊
      frameStyle: 'width: 100%; min-width: 286px; background-color: transparent; border: none; color-scheme: light;',
      variant: 'one-page', theme: dark ? 'dark' : 'light',
      // Paddle 的繁體中文是 zh-TW（不認得 zh-Hant，會整個變英文）
      // 不給 successUrl：付款完成不跳走，在這一頁換成完成的畫面（celebrate）
      locale: { zh: 'zh-TW', en: 'en', ja: 'ja' }[LANG] ?? 'en', allowLogout: false, showAddDiscounts: false,
    };
  };
  // 首次訂閱的優惠：折扣只有 api 建的交易帶得上（雲端 design §10.1）；切走再切回來用同一筆
  const transactions: Record<string, Promise<string>> = {};
  let opening = 0;
  const open = async (d: Json) => {
    const mine = ++opening;
    if (mine > 1) paddle.Checkout.close();
    frame.style.backgroundColor = '';
    frame.replaceChildren(h('p', { class: 'cloud-loading' }, t.loadingPay));
    try {
      if (!d.intro) paddle.Checkout.open({ items: d.paddle.items, customer: d.paddle.customer, customData: d.paddle.customData, settings: settings() });
      else {
        // 存的是請求本身：還沒回來就切走再切回來也不會建第二筆；失敗就刪掉，下次重建
        const id = d.price.id;
        transactions[id] ??= post('/checkout/transaction', { price: id }).then((r: Json) => r.transactionId).catch((error: unknown) => { delete transactions[id]; throw error; });
        const transactionId = await transactions[id];
        if (mine !== opening) return;   // 等交易的時候又切了週期
        paddle.Checkout.open({ transactionId, customer: d.paddle.customer?.email ? { email: d.paddle.customer.email } : undefined, settings: settings() });
      }
    } catch (error) {
      if (mine !== opening) return;
      const e = error instanceof ApiError ? error : new ApiError('error', 0, null);
      if (e.kind === 'signed_out') return signIn();
      frame.style.backgroundColor = '';
      frame.replaceChildren(h('p', { class: 'cloud-notice bad', role: 'alert' }, t.errors[e.kind] ?? common(e.kind, T.common.error)),
        e.kind === 'payments_unavailable' ? h('p', {}, h('a', { class: 'btn', href: page('/iphone/') }, T.common.iphone)) : null);
    }
  };

  async function toggle(value: string) {
    if (value === shown) return;
    shown = value;
    history.replaceState(null, '', checkoutUrl(value));
    let d: Json;
    try { d = await load(value); } catch { delete options[value]; location.href = checkoutUrl(value); return; }   // 拿不到：整頁載入，照一般的錯誤處理
    if (value !== shown) return;   // 等的時候又切回去了
    if (d.mode !== 'pay') { location.href = checkoutUrl(value); return; }
    current = d;
    const next = summaryFor(d, value);
    summary.replaceWith(next);
    summary = next;
    if (paddle) open(d);   // Paddle 還沒載入好：載入好之後開 current
  }

  // 付款完成（docs/website.md §25.5）：同一頁換成完成的畫面：聲波長出來、收據寄到哪；等 API 收到 Paddle 的通知、
  // 方案真的開通了才說「已經開通」、列出現在有的額度（通知通常幾秒內到，最多等 30 秒），再給開始用的兩步
  let celebrated = false;
  const celebrate = async (d: Json) => {
    if (celebrated) return;
    celebrated = true;
    const td = t.done;
    paddle?.Checkout.close();
    const email = d.paddle?.customer?.email;
    const status = h('p', { class: 'co-done-status', role: 'status' }, h('span', { class: 'co-spin', 'aria-hidden': 'true' }), h('span', {}, td.activating));
    const have = h('section', { class: 'co-done-card co-done-have', hidden: true }, h('h2', {}, td.youHave), planPoints(d.plan.limits));
    const title = h('h1', { tabindex: '-1' }, fmt(td.h1, { plan: d.plan.name }));
    render(h('div', { class: 'co-done' },
      doneMark(), title,
      h('p', { class: 'lead' }, email ? fmt(td.receipt, { email }) : td.receiptNoEmail),
      status, have,
      h('section', { class: 'co-done-card' }, h('h2', {}, td.nextH), h('ol', {}, h('li', {}, td.step1), h('li', {}, td.step2))),
      h('div', { class: 'co-done-actions' }, h('a', { class: 'btn primary', href: page('/account/') }, td.toAccount), h('a', { class: 'btn', href: page('/') + '#download' }, td.getApp)),
      h('p', { class: 'co-done-assure' }, td.assure)));
    window.scrollTo(0, 0);
    title.focus({ preventScroll: true });
    for (let i = 0; i < 20; i++) {
      try {
        const account = await api('/account');
        if (account.plan?.id === d.plan.id) {
          remember(account.user);
          status.classList.add('ok');
          status.replaceChildren(tick(), h('span', {}, td.activated));
          have.hidden = false;
          return;
        }
      } catch { /* 下一輪再問 */ }
      await new Promise((resolve) => setTimeout(resolve, 1500));
    }
    status.replaceChildren(h('span', {}, td.slow));
  };

  try { paddle = await loadPaddle(); } catch (error) { return fail(error, t.errors); }
  if (data.paddle.sandbox) paddle.Environment.set('sandbox');
  paddle.Initialize({
    token: data.paddle.token,
    eventCallback: (event: Json) => {
      if ((event?.name === 'checkout.loaded' || event?.name === 'checkout.updated') && event.data?.totals) {
        frame.querySelector('.cloud-loading')?.remove();
        // 摘要寫的是新台幣：Paddle 換成別的幣別時照舊用 API 的金額
        if (event.data.currency_code && event.data.currency_code !== 'TWD') return;
        const totals = event.data.totals;
        const total = toNumber(totals.total);
        if (total != null) show(total, toNumber(totals.tax));
      }
      if (event?.name === 'checkout.completed') celebrate(current);
    },
  });
  await open(current);
  load(interval === 'year' ? 'month' : 'year').catch(() => { delete options[interval === 'year' ? 'month' : 'year']; });   // 先抓好另一個週期，切的時候不用等
}

// 完成的記號：圖示的那幾根聲波從一條線長出來，中間那一根金色的最後到（cloud.css 的 .done-wave；減少動態效果時直接顯示）
function doneMark(): HTMLElement {
  return h('div', { class: 'done-wave', 'aria-hidden': 'true' }, ...[.34, .62, .44, .8, 1, .7, .9, .5, .28].map((height, i) => h('i', { style: `--h:${height};--i:${Math.abs(i - 4)}` })));
}

// MARK: 分享的網頁版

// 錄音的播放器：自己畫（Safari 內建的是半透明的灰條，停在頁首下面時會透出後面的逐字稿）。沒按播放之前不下載錄音；
// seconds 是會議多長（錄音還沒下載時先用這個），moved 在播放位置改變時呼叫。回傳元件和「從這裡開始播」
const PLAY = '<svg viewBox="0 0 16 16" width="16" height="16" fill="currentColor" aria-hidden="true"><path d="M4.6 2.9v10.2a.7.7 0 0 0 1.07.6l8.1-5.1a.7.7 0 0 0 0-1.2l-8.1-5.1a.7.7 0 0 0-1.07.6z"/></svg>';
const PAUSE = '<svg viewBox="0 0 16 16" width="16" height="16" fill="currentColor" aria-hidden="true"><rect x="3.6" y="2.6" width="3.1" height="10.8" rx=".9"/><rect x="9.3" y="2.6" width="3.1" height="10.8" rx=".9"/></svg>';
const SPEEDS = [1, 1.25, 1.5, 2];
function player(src: string, seconds: number, moved: (at: number) => void): { view: HTMLElement; playFrom: (at: number) => void } {
  const t = T.player;
  const audio = h('audio', { preload: 'none', src }) as HTMLAudioElement;
  const go = h('button', { type: 'button', class: 'player-go' });
  const now = h('span', { class: 'player-time', 'aria-hidden': 'true' });
  const total = h('span', { class: 'player-time', 'aria-hidden': 'true' });
  const bar = h('input', { type: 'range', min: 0, step: 'any', value: 0, 'aria-label': t.position }) as HTMLInputElement;
  const speed = h('button', { type: 'button', class: 'player-speed' });
  const failed = h('span', { class: 'player-failed', role: 'status' });
  const view = h('div', { class: 'player' }, h('div', { class: 'player-bar', role: 'group', 'aria-label': t.label }, audio, go, now, bar, failed, total, speed));
  let length = seconds > 0 ? seconds : 0;
  let wanted: number | null = null;   // 錄音的長度還沒讀到就選好的位置：讀到了再跳過去
  let dragging = false;
  const show = (at: number) => {
    now.textContent = clock(at);
    total.textContent = length > 0 ? clock(Math.round(length)) : '';
    bar.max = String(Math.max(1, length));
    bar.value = String(at);
    bar.disabled = length <= 0;
    bar.setAttribute('aria-valuetext', clock(at));
    bar.style.setProperty('--p', `${length > 0 ? Math.min(100, at / length * 100) : 0}%`);
  };
  const paint = () => {
    go.innerHTML = audio.paused ? PLAY : PAUSE;
    go.setAttribute('aria-label', audio.paused ? t.play : t.pause);
  };
  const seek = (at: number) => {
    if (audio.readyState > 0) audio.currentTime = at; else wanted = at;
    show(at);
    moved(at);
  };
  const play = () => {
    if (view.classList.contains('bad')) { view.classList.remove('bad'); failed.textContent = ''; wanted ??= Number(bar.value); audio.load(); }
    audio.play().catch(() => { /* 讀不到錄音由 error 事件說 */ });
  };
  go.addEventListener('click', () => { if (audio.paused) play(); else audio.pause(); });
  bar.addEventListener('input', () => { dragging = true; show(Number(bar.value)); });
  // 放開才跳過去。拖出去又拖回原本的位置時瀏覽器不送 change（值沒變），所以手指、滑鼠放開也算
  const drop = () => { if (dragging) { dragging = false; seek(Number(bar.value)); } };
  for (const kind of ['change', 'pointerup', 'pointercancel']) bar.addEventListener(kind, drop);
  // 方向鍵一次 5 秒
  bar.addEventListener('keydown', (event) => {
    const move = ({ ArrowLeft: -5, ArrowDown: -5, ArrowRight: 5, ArrowUp: 5 } as Record<string, number>)[event.key];
    if (!move) return;
    event.preventDefault();
    seek(Math.min(length, Math.max(0, Number(bar.value) + move)));
  });
  const rate = (n: number) => {
    audio.defaultPlaybackRate = audio.playbackRate = n;   // load() 會把速度換回 defaultPlaybackRate
    speed.textContent = `${n}×`;
    speed.setAttribute('aria-label', fmt(t.speed, { n }));
  };
  speed.addEventListener('click', () => rate(SPEEDS[(SPEEDS.indexOf(audio.playbackRate) + 1) % SPEEDS.length]));
  for (const kind of ['play', 'pause', 'ended']) audio.addEventListener(kind, paint);
  // 等錄音下載：播放鈕轉圈
  audio.addEventListener('waiting', () => go.setAttribute('aria-busy', 'true'));
  for (const kind of ['playing', 'pause', 'error']) audio.addEventListener(kind, () => go.removeAttribute('aria-busy'));
  audio.addEventListener('loadedmetadata', () => {
    if (Number.isFinite(audio.duration) && audio.duration > 0) length = audio.duration;
    if (wanted != null) { audio.currentTime = wanted; wanted = null; }
    if (!dragging) show(audio.currentTime);
  });
  audio.addEventListener('timeupdate', () => {
    if (dragging || wanted != null) return;
    show(audio.currentTime);
    moved(audio.currentTime);
  });
  audio.addEventListener('error', () => {
    audio.pause();
    view.classList.add('bad');
    failed.textContent = t.failed;
    paint();
  });
  rate(1);
  paint();
  show(0);
  return { view, playFrom: (at) => { seek(at); play(); } };
}

// 一場會議的內容（分享的網頁版、雲端紀錄共用）：錄音、會議紀錄、逐字稿（點時間跳播）、參考文件的檔名
function meetingBody(view: Json, audioSrc: string | null, t: Json): Child[] {
  const parts: Child[] = [];
  // 播到哪一句，那一句的時間變深、旁邊一條金色
  const rows: HTMLElement[] = [];
  let current = -1;
  const recording = audioSrc ? player(audioSrc, view.durationSeconds ?? 0, (at) => {
    let index = -1;
    for (let i = 0; i < view.segments.length && view.segments[i].start <= at + .05; i++) index = i;
    if (index === current) return;
    rows[current]?.classList.remove('now');
    rows[index]?.classList.add('now');
    current = index;
  }) : null;
  if (recording) parts.push(recording.view);
  if (view.notesHtml) {
    const notes = h('section', { class: 'cloud-card share-notes' });
    notes.innerHTML = view.notesHtml;   // API 轉好、escape 過（只有標題、清單、表格、粗體）
    // 匯出的格式第一行是「日期 標題」，跟頁面的大標題重複：拿掉；接著的日期、與會者是一小段灰字
    if (notes.firstElementChild?.tagName === 'H2') {
      notes.firstElementChild.remove();
      const facts = notes.firstElementChild;
      if (facts?.tagName === 'UL') {
        facts.className = 'facts';
        const date = String(view.meetingDate ?? '').slice(0, 10);
        if (date && facts.firstElementChild?.textContent?.includes(date)) facts.firstElementChild.remove();
        if (!facts.firstElementChild) facts.remove();
      }
    }
    // 表格（待辦）：期限、時間不斷成兩行。手機上一列變成一段：最長的那一欄（事項）自己一行，其他的接在下面，沒填的不寫（cloud.css）
    for (const table of notes.querySelectorAll('table')) {
      const heads = [...table.querySelectorAll('th')].map((x) => x.textContent ?? '');
      const lines = [...table.querySelectorAll('tbody tr')].map((x) => [...x.children] as HTMLElement[]);
      const long = heads.map((_, i) => lines.reduce((sum, line) => sum + (line[i]?.textContent ?? '').length, 0));
      for (const line of lines) line.forEach((cell, i) => {
        const text = cell.textContent ?? '';
        if (long[i] === Math.max(...long)) cell.className = 'what';
        else if (/^[—–-]?$/.test(text)) cell.className = 'none';
        else if (/^[\d:/-]+$/.test(text)) { cell.className = 'number'; cell.dataset.label = heads[i]; }
      });
    }
    parts.push(notes);
  }
  // 說話者照出現的順序輪流上色（同 app）
  const names: string[] = [];
  const color = (name: string) => `who${(names.includes(name) ? names.indexOf(name) : names.push(name) - 1) % 4 + 1}`;
  if (view.segments.length > 0) {
    rows.push(...view.segments.map((s: Json, index: number) => h('li', { id: `seg-${index}` },
      recording ? button(clock(s.start), 'time', () => recording.playFrom(s.start)) : h('span', { class: 'time' }, clock(s.start)),
      h('div', {}, s.speaker ? h('span', { class: `speaker ${color(s.speaker)}` }, s.speaker) : null, s.text))));
    parts.push(card(t.transcript, h('ol', { class: 'transcript' }, ...rows)));
  }
  if (view.documents.length > 0) parts.push(card(t.documents, h('ul', { class: 'docs-names' }, ...view.documents.map((d: string) => h('li', {}, d)))));
  return parts;
}

function shareView(data: Json, link: string | null) {
  const t = T.share;
  const view = data.view;
  const meta = line([dayTime(view?.meetingDate), view?.durationSeconds > 0 ? duration(view.durationSeconds) : null, fmt(t.sharedBy, { name: data.owner })]);
  document.title = tabTitle(data.title || T.common.untitled);
  const parts: Child[] = [h('header', { class: 'share-head' }, h('h1', {}, data.title || T.common.untitled), h('p', { class: 'muted' }, meta))];
  if (data.viewOnly) parts.push(h('p', { class: 'cloud-notice' }, t.viewOnly));
  else {
    const copy = link ? button(t.copy, 'btn', async (b) => {
      await navigator.clipboard?.writeText(link);
      b.textContent = t.copied;
    }) : null;
    parts.push(h('div', { class: 'row' },
      data.open ? h('a', { class: 'btn primary', href: data.open }, t.open) : null,
      data.package ? h('a', { class: 'btn', href: data.package }, t.download) : null, copy));
    parts.push(h('p', { class: 'hint' }, t.note, ' ', h('a', { href: page('/') + '#download', target: '_blank', rel: 'noopener' }, t.getApp)));
  }
  if (!view) {
    parts.push(card(null, h('p', {}, data.viewOnly ? t.cannotShowViewOnly : t.cannotShow)));
    return render(...parts);
  }
  parts.push(...meetingBody(view, data.audio, t));
  render(...parts);
}

async function sharePage() {
  const t = T.share;
  const token = decodeURIComponent(location.hash.slice(1));
  if (!token) return fail(new ApiError('not_found', 404, null), t.errors);
  const link = `${API}/s/${encodeURIComponent(token)}`;
  try {
    shareView(await api(`/s/${encodeURIComponent(token)}`), link);
  } catch (error) {
    if (error instanceof ApiError && error.kind === 'password') return passwordForm(token, false);
    fail(error, t.errors);
  }
}

function passwordForm(token: string, wrong: boolean) {
  const t = T.share.password;
  const input = h('input', { type: 'password', autocomplete: 'off', maxlength: 64, required: true, 'aria-label': t.label }) as HTMLInputElement;
  const submit = h('button', { type: 'submit', class: 'btn primary wide' }, t.button) as HTMLButtonElement;
  const form = h('form', { class: 'stack', novalidate: true }, input, submit);
  form.addEventListener('submit', (event) => {
    event.preventDefault();
    if (missing(input)) return;
    act(submit, async () => {
      try {
        await post(`/s/${encodeURIComponent(token)}/unlock`, { password: input.value });
      } catch (error) {
        if (error instanceof ApiError && error.kind === 'wrong_password') return passwordForm(token, true);
        throw error;
      }
      await sharePage();
    }, T.share.errors);
  });
  render(h('div', { class: 'cloud-auth' }, appIcon(), head(t.h1, t.lead), wrong ? h('p', { class: 'cloud-notice bad', role: 'alert' }, t.wrong) : null, form));
  input.focus();
}

async function sharedWithMePage() {
  const t = T.share;
  const id = decodeURIComponent(location.hash.slice(1));
  if (!id) return fail(new ApiError('not_found', 404, null), t.errors);
  try {
    shareView(await api(`/shares/${encodeURIComponent(id)}/view`), null);
  } catch (error) {
    if (error instanceof ApiError && error.kind === 'not_shared') {
      const out = button(t.switchAccount, 'btn', (b) => act(b, async () => { await api('/signout', { method: 'POST', keep: true }); forget(); signIn(); }));
      return render(stopped(fmt(t.errors.not_shared, { email: error.detail?.email ?? '' }), out));
    }
    fail(error, t.errors);
  }
}

// MARK: 雲端紀錄（我的會議；只看不改）

// 網址的 # 後面：空的是列表；「<id>」是一場會議，「<id>/<第幾段>」捲到搜尋到的那一句
function recordsHash() {
  let hash = '';
  try { hash = decodeURIComponent(location.hash.slice(1)); } catch { hash = ''; }   // 壞掉的 %（手打的網址）：當成沒有
  const [id, segment] = hash.split('/');
  return { id: id ?? '', segment: segment != null && /^\d+$/.test(segment) ? Number(segment) : null };
}

// 列表的篩選留在記憶體：看完一場回來還在
const recordsFilter = { q: '', folder: '', trash: false };
let recordsRequest = 0;

async function recordsPage() {
  const { id, segment } = recordsHash();
  if (id) return recordView(id, segment);
  const t = T.records;
  document.title = tabTitle(T.titles.records);   // 從一場會議按上一頁回來
  const request = ++recordsRequest;
  const query = new URLSearchParams();
  if (recordsFilter.q) query.set('q', recordsFilter.q);
  if (recordsFilter.folder) query.set('folder', recordsFilter.folder);
  if (recordsFilter.trash) query.set('trash', '1');
  let data: Json;
  try { data = await api(`/records?${query}`.replace(/\?$/, '')); } catch (error) { return request === recordsRequest ? fail(error, recordsFilter.q ? { ...t.errors, busy: t.searchBusy } : t.errors) : undefined; }
  if (request !== recordsRequest || recordsHash().id) return;   // 這期間又打了字、或點進一場了

  const usage = data.usage;
  const used = usedSize(usage.usedBytes / 1e9);
  const usageLine = fmt(plural(usage.limitBytes == null ? t.usageUnlimited : usage.limitBytes === 0 ? t.usageNone : t.usage, usage.count),
    { count: usage.count, used, limit: number((usage.limitBytes ?? 0) / 1e9, 2) });
  const plans = h('a', { class: 'btn', href: page('/account/plans/') }, t.seePlans);

  // 方案沒有、雲端上也沒有東西：只說這個方案沒有
  if (usage.limitBytes === 0 && usage.count === 0) {
    return renderAccount('records', head(t.h1, t.lead),
      card(null, empty(t.emptyNoPlan, t.emptyNoPlanHint, plans)));
  }

  const search = h('input', { type: 'search', class: 'records-search', placeholder: t.search, 'aria-label': t.search, maxlength: 100, value: recordsFilter.q }) as HTMLInputElement;
  let timer = 0;
  search.addEventListener('input', () => {
    clearTimeout(timer);
    timer = window.setTimeout(() => {
      if (PAGE !== 'records' || !search.isConnected) return;   // 這期間換到別頁了
      recordsFilter.q = search.value.trim();
      recordsPage();
    }, 350);
  });
  const folders = h('select', { 'aria-label': t.allFolders },
    h('option', { value: '' }, t.allFolders),
    ...data.folders.map((f: Json) => h('option', { value: f.id, selected: f.id === recordsFilter.folder || null }, f.name)),
    h('option', { value: 'trash', selected: recordsFilter.trash || null }, t.trash)) as HTMLSelectElement;
  folders.addEventListener('change', () => {
    recordsFilter.trash = folders.value === 'trash';
    recordsFilter.folder = recordsFilter.trash ? '' : folders.value;
    recordsPage();
  });
  const folderName = new Map<string, string>(data.folders.map((f: Json) => [f.id, f.name]));
  const where: Record<string, string> = { title: t.inTitle, notes: t.inNotes, transcript: t.inTranscript };

  // 照日期分組（meetingDate 是「2026-11-30 14:00」：前 10 個字是日期）
  const groups: [string, Json[]][] = [];
  for (const r of data.records) {
    const date = String(r.meetingDate ?? '').slice(0, 10);
    if (groups.length === 0 || groups[groups.length - 1][0] !== date) groups.push([date, []]);
    groups[groups.length - 1][1].push(r);
  }
  // 找到的字標起來（伺服器是整句比對、不分大小寫，這裡一樣）
  const found = recordsFilter.q.replace(/[.*+?^${}()|[\]\\]/g, '\\$&');
  const marked = (text: string): Child[] => found ? text.split(new RegExp(`(${found})`, 'gi')).map((piece, i) => i % 2 ? h('mark', {}, piece) : piece) : [text];
  const row = (r: Json) => {
    const time = String(r.meetingDate ?? '').slice(11, 16);
    const info = line([time, r.durationSeconds > 0 ? duration(r.durationSeconds) : null, own(folderName.get(r.folderId)), r.audio ? null : t.noAudio]);
    const link = '#' + encodeURIComponent(r.id);
    const matches = (r.matches ?? []).map((m: Json) => h('a', { class: 'match', href: `${link}/${m.index}` },
      h('span', { class: 'time' }, clock(m.start)), h('span', { class: 'said' }, m.speaker ? h('b', {}, m.speaker) : null, marked(m.text))));
    const matched = recordsFilter.q && r.matchedIn?.length > 0 && matches.length === 0
      ? h('span', {}, fmt(t.matched, { where: r.matchedIn.map((k: string) => where[k] ?? k).join(LANG === 'en' ? ', ' : '、') })) : null;
    return h('li', {}, h('div', { class: 'main' }, h('a', { class: 'record-title', href: link }, r.title ? marked(r.title) : T.common.untitled), h('span', {}, info), matched, ...matches));
  };
  // partial：會議太多，伺服器一次搜尋的時間用完了，只找了比較新的那些
  const list = data.records.length === 0
    ? empty(recordsFilter.q ? t.emptySearch : recordsFilter.trash ? t.emptyTrash : t.empty,
      data.partial ? t.partial : !recordsFilter.q && !recordsFilter.trash && !recordsFilter.folder ? t.emptyHint : null)
    : groups.map(([date, items]) => h('section', { class: 'record-day' }, h('h2', {}, day(date)), h('ul', { class: 'items records' }, ...items.map(row))));
  const more = data.total > data.records.length ? fmt(t.shown, { shown: data.records.length, total: data.total }) : data.partial && data.records.length > 0 ? t.partial : null;

  renderAccount('records', head(t.h1, t.lead),
    usage.expiresAt ? h('p', { class: 'cloud-notice bad' }, fmt(t.expires, { date: day(usage.expiresAt) }), ' ', h('a', { href: page('/account/plans/') }, t.seePlans)) : null,
    space(usageLine, usage.usedBytes, usage.limitBytes), h('div', { class: 'records-filter' }, search, folders), card(null, list, more ? h('p', { class: 'hint' }, more) : null));
  // 重畫之後游標留在搜尋框（邊打邊找）
  if (recordsFilter.q) { search.focus(); search.setSelectionRange(search.value.length, search.value.length); }
}

async function recordView(id: string, segment: number | null) {
  const t = T.records;
  const request = ++recordsRequest;
  let data: Json;
  try { data = await api(`/records/${encodeURIComponent(id)}`); } catch (error) {
    if (request !== recordsRequest) return;
    return fail(error, t.errors);
  }
  if (request !== recordsRequest) return;
  const title = data.title || T.common.untitled;
  document.title = tabTitle(title);
  const updated = data.updatedBy ? fmt(t.updated, { date: dayTime(data.updatedAt), device: data.updatedBy }) : fmt(t.updatedNoDevice, { date: dayTime(data.updatedAt) });
  // 參與者：紀錄裡有寫就不重複
  const meta = line([dayTime(data.meetingDate), data.durationSeconds > 0 ? duration(data.durationSeconds) : null, own(data.folder), data.view?.notesHtml ? null : own(data.view?.participants)]);
  const parts: Child[] = [
    h('p', { class: 'back' }, h('a', { href: '#' }, t.back)),
    h('header', { class: 'share-head' }, h('h1', {}, title, data.trashed ? [' ', h('span', { class: 'badge plain' }, t.trashed)] : null), h('p', { class: 'muted' }, meta), h('p', { class: 'hint' }, updated)),
  ];
  if (!data.view) parts.push(card(null, h('p', {}, t.cannotShow)));
  else parts.push(...meetingBody({ ...data.view, meetingDate: data.meetingDate, durationSeconds: data.durationSeconds }, data.audio, t));
  renderAccount('records', ...parts);
  // 從搜尋結果點進來：捲到那一句
  const target = segment != null ? document.getElementById(`seg-${segment}`) : null;
  if (target) { target.classList.add('hit'); target.scrollIntoView({ block: 'center' }); } else window.scrollTo(0, 0);
}

const pages: Record<string, () => unknown> = {
  signin: signinPage, signinApp: signinAppPage, account: accountPage, devices: devicesPage, shares: sharesPage, records: recordsPage, plans: plansPage,
  delete: deletePage, checkout: checkoutPage, share: sharePage, sharedWithMe: sharedWithMePage, unsubscribed: unsubscribedPage, redeem: redeemPage,
};
// 登入過的瀏覽器：側欄和標題先出來，資料到了才換右邊（不然整頁先是一行「讀取中」再跳出來）
if (SIDE_PAGES.includes(PAGE) && !EMBED && remembered() && location.hash.length < 2) {
  renderAccount(PAGE, head(T[PAGE].h1, T[PAGE].lead), h('p', { class: 'cloud-loading' }, T.common.loading));
}
pages[PAGE]?.();

// MARK: 個人頁之間換頁（docs/website.md §25.4）
// 側欄的五頁（還有內容裡連到這幾頁的連結）不重新載入整頁：換網址（pushState）、側欄先換選取、右邊變淡，資料到了只換右邊。
// 頁首、側欄、登入者都留著；上一頁、下一頁照樣用。別的頁（結帳、刪除帳號…）照舊整頁載入
const spaKind = (url: URL) => {
  if (url.origin !== location.origin || !url.pathname.startsWith(PREFIX + '/')) return undefined;
  return SIDE_PAGES.find((kind) => CLOUD_PATHS[kind] === url.pathname.slice(PREFIX.length));
};
const CLOUD_PATHS: Record<string, string> = { account: '/account/', plans: '/account/plans/', devices: '/account/devices/', shares: '/account/shares/', records: '/account/records/' };
let shownPath = location.pathname;
// 現在畫的是哪個 #：popstate、hashchange 誰先來誰畫，另一個看到一樣就不畫（瀏覽器不一定兩個都送）
let shownHash = location.hash;

function navigate(url: URL, push: boolean): boolean {
  const kind = spaKind(url);
  const shell = root.querySelector(':scope > .acct');
  if (!kind || !shell || EMBED) return false;
  generation++;
  if (push) history.pushState(null, '', url.pathname + url.search + url.hash);
  // 從別頁回到雲端紀錄：跟整頁載入一樣，搜尋、資料夾重新開始
  if (kind === 'records' && PAGE !== 'records') Object.assign(recordsFilter, { q: '', folder: '', trash: false });
  PAGE = kind;
  shownPath = url.pathname;
  shownHash = url.hash;
  document.title = tabTitle(T.titles[kind]);
  // 語言選單、頁尾的語言連到同一頁的別的語言
  for (const a of document.querySelectorAll<HTMLAnchorElement>('a[hreflang]')) {
    const other = /^\/(en|ja)(?=\/)/.exec(new URL(a.href).pathname)?.[0] ?? '';
    if (a.closest('.lang, .foot')) a.setAttribute('href', other + url.pathname.slice(PREFIX.length));
  }
  markSide(kind);
  shell.querySelector('.acct-main')?.setAttribute('aria-busy', 'true');
  if (push) { window.scrollTo(0, 0); focusTitle = true; }
  pages[kind]();
  return true;
}

root.addEventListener('click', (event) => {
  if (event.defaultPrevented || event.button !== 0 || event.metaKey || event.ctrlKey || event.shiftKey || event.altKey) return;
  const a = (event.target as Element).closest?.('a[href]') as HTMLAnchorElement | null;
  if (!a || a.target || a.hasAttribute('download')) return;
  const url = new URL(a.href);
  if (url.pathname === location.pathname && url.hash) return;   // 同一頁的 #（雲端紀錄點進一場）
  // 點目前這一頁：重新整理右邊，不多一筆歷史
  const same = url.pathname + url.search === location.pathname + location.search && !location.hash;
  if (navigate(url, !same)) event.preventDefault();
});
window.addEventListener('popstate', () => {
  const url = new URL(location.href);
  if (url.pathname === shownPath) return showHash();   // 只換了 #（雲端紀錄的一場）
  if (!navigate(url, false)) location.reload();
});

// 頁首的帳號：沒有記號（剛登入完直接轉回結帳頁、從信件點進分享）時問一次，登入了就換上頭像；
// 我的訂閱這類頁面自己會 remember()，登入頁不用
let marked = true;
try { marked = localStorage.getItem('shiyinCloud') != null; } catch { /* 記不住：照樣問，只換這一頁 */ marked = false; }
if (!marked && PAGE !== 'signin' && PAGE !== 'signinApp') {
  api('/session', { keep: true }).then((s: Json) => { if (s?.signedIn && s.user) remember(s.user); }).catch(() => { /* 頁首維持「登入」 */ });
}
// 雲端紀錄：列表和一場會議是同一頁，用 # 切換
function showHash() {
  if (location.hash === shownHash) return;
  shownHash = location.hash;
  if (PAGE === 'records') recordsPage();
}
window.addEventListener('hashchange', showHash);
// 兌換碼：只換了 # 後面的碼（從帳號頁、別的連結跳過來）也要重新查
window.addEventListener('hashchange', () => { if (PAGE === 'redeem') redeemPage(); });
