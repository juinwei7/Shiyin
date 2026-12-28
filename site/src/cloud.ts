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

function fmt(text: string, values: Record<string, string | number> = {}): string {
  return text.replace(/\{(\w+)\}/g, (_: string, key: string) => String(values[key] ?? ''));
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
    else el.append(child instanceof Node ? child : String(child));
  }
}

function render(...children: Child[]) {
  root.replaceChildren();
  append(root, children);
}

// 文字裡的 {名字} 換成元素（例如條款的連結）
function rich(text: string, parts: Record<string, Node>): Node[] {
  return text.split(/(\{\w+\})/).filter(Boolean).map((piece) => {
    const key = /^\{(\w+)\}$/.exec(piece)?.[1];
    return key && parts[key] ? parts[key] : document.createTextNode(piece);
  });
}

const pad = (n: number) => String(n).padStart(2, '0');
function day(iso: string | null | undefined): string {
  if (!iso) return '';
  const d = new Date(iso);
  return `${d.getFullYear()}-${pad(d.getMonth() + 1)}-${pad(d.getDate())}`;
}
function dayTime(iso: string | null | undefined): string {
  if (!iso) return '';
  const d = new Date(iso);
  return `${day(iso)} ${pad(d.getHours())}:${pad(d.getMinutes())}`;
}
function clock(seconds: number): string {
  const s = Math.max(0, Math.floor(seconds));
  return s >= 3600 ? `${Math.floor(s / 3600)}:${pad(Math.floor((s % 3600) / 60))}:${pad(s % 60)}` : `${pad(Math.floor(s / 60))}:${pad(s % 60)}`;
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
  if (!response.ok) throw new ApiError(data?.error?.kind ?? 'error', response.status, data?.error ?? null);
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

// 一般的錯誤：沒登入去登入；其他的說明（文字先找這一頁的，再找共用的）
function fail(error: unknown, texts: Json = {}) {
  const e = error instanceof ApiError ? error : new ApiError('error', 0, null);
  if (e.kind === 'signed_out') return signIn();
  const message = texts[e.kind] ?? (e.kind === 'offline' ? T.common.offline : T.common.error);
  const box = h('div', { class: 'cloud-card' }, h('p', { class: 'cloud-notice bad', role: 'alert' }, message),
    // 網頁付款還沒開（R136.12）：重試沒用，改給 iPhone 版的頁面
    h('p', {}, e.kind === 'payments_unavailable' ? h('a', { class: 'btn', href: page('/iphone/') }, T.common.iphone)
      : h('button', { type: 'button', class: 'btn', onclick: () => location.reload() }, T.common.retry)));
  // 側欄的頁面：錯誤只放右邊，側欄留著（還能換到別頁）
  if (SIDE_PAGES.includes(PAGE)) return renderAccount(PAGE, box);
  render(box);
}
const SIDE_PAGES = ['account', 'plans', 'devices', 'shares', 'records'];

// 按鈕送出時先關掉，失敗時開回來、說明
async function act(button: HTMLButtonElement, action: () => Promise<void>, texts: Json = {}) {
  button.disabled = true;
  try {
    await action();
  } catch (error) {
    button.disabled = false;
    const e = error instanceof ApiError ? error : new ApiError('error', 0, null);
    if (e.kind === 'signed_out') return signIn();
    notice(texts[e.kind] ?? (e.kind === 'offline' ? T.common.offline : T.common.error), true);
  }
}

// 這一頁的訊息：放在標題下面（沒有標題就放最上面）
function notice(text: string | null | undefined, bad = false) {
  root.querySelector('.cloud-notice.flash')?.remove();
  if (!text) return;
  const note = h('p', { class: `cloud-notice flash${bad ? ' bad' : ''}`, role: 'status' }, text);
  const header = root.querySelector('.cloud-head');
  if (header) header.after(note); else root.prepend(note);
}

// 頁面的標題（瀏覽器分頁的標題用 build 給的，分享的頁面另外換成會議的標題）
function head(title: string, lead?: string) {
  return h('header', { class: 'cloud-head' }, h('h1', {}, title), lead ? h('p', { class: 'lead' }, lead) : null);
}

// 檔案大小：1 MB 以下用 KB
const size = (bytes: number) => bytes < 1e6 ? `${number(Math.max(1, bytes / 1e3))} KB` : `${number(bytes / 1e6, 1)} MB`;
// 分享用了多少：上限用 GB，用的量不到 1 GB 時寫 MB、KB（用了 1.7 MB 寫成「0 GB」看起來像沒算到）；沒用是 0
const usedSize = (gb: number) => gb <= 0 ? '0' : gb < 1 ? size(gb * 1e9) : `${number(gb, 2)} GB`;

// 個人頁的外框（docs/website.md §25.4）：寬的時候左邊側欄（帳號、選單、登出），窄的時候上面一列帳號＋可以左右滑的分頁
const ICONS: Record<string, string> = {
  account: '<circle cx="10" cy="7" r="3.2"/><path d="M3.8 16.5c.9-3 3.3-4.5 6.2-4.5s5.3 1.5 6.2 4.5"/>',
  plans: '<path d="M10 3l7 3.5-7 3.5-7-3.5z"/><path d="M3 10l7 3.5 7-3.5"/><path d="M3 13.5l7 3.5 7-3.5"/>',
  devices: '<rect x="3.5" y="4.5" width="13" height="8.5" rx="1.5"/><path d="M2 15.5h16"/>',
  shares: '<path d="M8.5 11.5a3 3 0 0 0 4.2 0l2.6-2.6a3 3 0 0 0-4.2-4.2l-.9.9"/><path d="M11.5 8.5a3 3 0 0 0-4.2 0l-2.6 2.6a3 3 0 0 0 4.2 4.2l.9-.9"/>',
  records: '<path d="M6 16.5h8.5a3.5 3.5 0 0 0 .4-7A5 5 0 0 0 5.2 8.6 4 4 0 0 0 6 16.5z"/>',
  signout: '<path d="M8 4.5H5.5A1.5 1.5 0 0 0 4 6v8a1.5 1.5 0 0 0 1.5 1.5H8"/><path d="M12 13.5L15.5 10 12 6.5"/><path d="M15.5 10H8"/>',
  tick: '<path d="M3.5 8.4l3 3 6-6.6"/>',
  lock: '<rect x="4.5" y="9" width="11" height="8" rx="1.8"/><path d="M7 9V6.5a3 3 0 0 1 6 0V9"/>',
  // 兌換碼：禮物、能拿到的會員、分鐘、整理
  gift: '<rect x="3" y="7" width="14" height="3.8" rx="1"/><path d="M4.6 10.8v5.7h10.8v-5.7"/><path d="M10 7v9.5"/><path d="M10 7C9 4.6 6.2 3.8 6.2 5.7 6.2 7 8.6 7 10 7zM10 7c1-2.4 3.8-3.2 3.8-1.3C13.8 7 11.4 7 10 7z"/>',
  star: '<path d="M10 3.2l2.05 4.3 4.7.6-3.45 3.25.88 4.65L10 13.75 5.82 16l.88-4.65L3.25 8.1l4.7-.6z"/>',
  clock: '<circle cx="10" cy="10" r="6.8"/><path d="M10 6.4V10l2.5 1.6"/>',
  notes: '<rect x="4.5" y="3" width="11" height="14" rx="2"/><path d="M7.5 7h5M7.5 10h5M7.5 13h3"/>',
};
// 圖示是寫死的字串，用 innerHTML 放（不經過使用者的資料）
function icon(name: string, size = 18): HTMLElement {
  const box = h('span', { class: `icon icon-${name}`, 'aria-hidden': 'true' });
  const view = name === 'tick' ? '0 0 16 16' : '0 0 20 20';
  box.innerHTML = `<svg width="${size}" height="${size}" viewBox="${view}" fill="none" stroke="currentColor" stroke-width="1.7" stroke-linecap="round" stroke-linejoin="round">${ICONS[name]}</svg>`;
  return box;
}

// 這一頁已經知道的登入者（我的訂閱拿 /account 時帶到）；不知道的頁面側欄另外問 /session
let me: Json = null;
// 點側欄換頁之後，畫好的標題要拿到焦點（navigate 設、renderAccount 用掉）
let focusTitle = false;

function accountSide(current: string) {
  const link = (key: string, path: string) => h('a', { href: page(path), 'data-key': key, 'aria-current': key === current ? 'page' : null }, icon(key), h('span', {}, T.nav[key]));
  const avatar = h('span', { class: 'avatar', 'aria-hidden': 'true' }, '·');
  const name = h('b', {});
  const email = h('span', {});
  const fill = (user: Json) => {
    const shown = user.name || user.email || '';
    avatar.textContent = initial(shown);
    name.textContent = shown;
    email.textContent = user.email && user.email !== shown ? user.email : '';
    remember(user);
  };
  if (me) fill(me);
  else api('/session', { keep: true }).then((s) => { if (s.signedIn && s.user) { me = s.user; fill(s.user); } }).catch(() => {});
  const signout = h('button', { type: 'button', class: 'acct-signout' }, icon('signout'), h('span', {}, T.nav.signout)) as HTMLButtonElement;
  signout.addEventListener('click', () => act(signout, async () => {
    await api('/signout', { method: 'POST', keep: true });   // 換頁也要做完（側欄的按鈕一直都在）
    forget();
    location.href = page('/signin/');
  }));
  return h('aside', { class: 'acct-side' },
    h('div', { class: 'acct-user' }, avatar, h('div', { class: 'acct-who' }, name, email)),
    h('nav', { class: 'acct-nav', 'aria-label': T.nav.label },
      link('account', '/account/'), link('plans', '/account/plans/'), link('devices', '/account/devices/'), link('shares', '/account/shares/'), link('records', '/account/records/')),
    signout);
}

// 個人頁的內容放進外框；精簡模式（?embed=1）只放內容。外框已經在了（換頁、重畫這一頁）就只換右邊，側欄留著
function renderAccount(current: string, ...children: Child[]) {
  root.classList.add('acct-page');
  if (EMBED) return render(...children);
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
    const title = main.querySelector<HTMLElement>('h1');
    if (title) { title.tabIndex = -1; title.focus({ preventScroll: true }); }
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
  h('section', { class: 'cloud-card' }, title ? h('h2', {}, title) : null, ...children);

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
    const until = hash.get('until') ?? '';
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
    return render(h('div', { class: 'cloud-auth' }, head(t.restore.h1),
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
    const form = h('form', { class: 'stack' }, intro ? h('p', { class: 'hint' }, intro) : null, email, password, submit);
    form.addEventListener('submit', (event) => {
      event.preventDefault();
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
  const parts: Child[] = [head(t.h1, t.lead), message ? h('p', { class: `cloud-notice${error === 'cancelled' ? '' : ' bad'}`, role: 'alert' }, message) : null];
  const signin = session.signin ?? {};
  // 審核人員登入（雲端 design §6.9）只在 app 的登入出現：審核人員從 iPhone app 進來；直接開官網登入的人看不到
  // （2026-12-17 使用者看到官網登入頁有「審核人員登入」問「這是啥」）
  const review = signin.review && !signin.dev && app != null;
  if (signin.dev) parts.push(emailForm('/signin/dev', false, t.devButton, t.dev));
  else {
    const buttons: Child[] = [];
    if (signin.google) buttons.push(h('a', { class: 'btn primary wide google', href: providerUrl('google') }, t.google));
    if (signin.apple) buttons.push(h('a', { class: 'btn wide apple', href: providerUrl('apple') }, appleLogo(), t.apple));
    parts.push(buttons.length > 0 ? h('div', { class: 'stack providers' }, ...buttons) : review ? null : h('p', { class: 'cloud-notice bad' }, t.errors.unavailable));
  }
  parts.push(terms);
  // 審核人員（App Store 的審核）：設了才有，收在不顯眼的地方（雲端 design §6.9）
  if (review) parts.push(h('details', { class: 'review-signin' }, h('summary', {}, t.review.toggle), emailForm('/signin/review', true, t.review.button, null)));
  render(h('div', { class: 'cloud-auth' }, ...parts));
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
    render(h('div', { class: 'cloud-auth' }, head(t.h1), h('p', { class: 'lead' }, t.opening),
      h('a', { class: 'btn primary wide', href: target }, t.button), h('p', { class: 'hint center' }, t.hint)));
    location.href = target;
    return;
  }
  const message = error === 'disabled' && hash.get('reason') ? fmt(T.signin.errors.disabledReason, { reason: hash.get('reason') ?? '' })
    : t.errors[error ?? ''] ?? T.signin.errors[error ?? ''] ?? T.signin.errors.failed;
  render(h('div', { class: 'cloud-auth' }, head(t.failed), h('p', { class: 'cloud-notice bad', role: 'alert' }, message),
    target ? h('a', { class: 'btn wide', href: target }, t.back) : null));
}

// MARK: 我的訂閱

// usedText：用的量自己帶單位時（分享的空間）；upgrade：不是最高的方案，快用完時給「升級」
function usageRow(label: string, used: number, limit: number | null, unit: string, usedText?: string, upgrade = false) {
  const t = T.account;
  // 自己帶 KB、MB 的就不再接單位（上限照樣是 GB）
  const own = usedText != null && /[KM]B$/.test(usedText);
  const shown = own ? usedText : usedText != null ? usedText.replace(/ GB$/, '') : number(used, 2);
  const text = (limit == null ? fmt(t.unlimitedOf, { used: shown, unit: own ? '' : unit }) : fmt(t.of, { used: shown, limit: number(limit, 1), unit }))
    .replace(/\s{2,}/g, ' ').replace(' （', '（');
  const row = h('div', { class: 'usage' }, h('div', { class: 'usage-top' }, h('span', {}, label), h('b', {}, text.trim())));
  if (limit != null) {
    // 上限 0 還有用量（降級之後）：滿的
    const percent = limit > 0 ? Math.min(100, (used / limit) * 100) : used > 0 ? 100 : 0;
    const bar = h('span', {});
    bar.style.width = `${percent.toFixed(0)}%`;
    row.append(h('div', { class: `meter${percent >= 100 ? ' full' : percent >= 80 ? ' near' : ''}` }, bar));
    // 到 80% 先提醒（§25.1），不是最高的方案給「升級」
    if (percent >= 80) row.append(h('p', { class: `usage-warn${percent >= 100 ? ' full' : ''}` }, percent >= 100 ? t.usedUp : t.nearLimit,
      upgrade ? [' · ', h('a', { href: page('/account/plans/') }, t.upgradeShort)] : null));
  }
  return row;
}

async function accountPage() {
  const t = T.account;
  // 方案表跟著一起問（免費方案的升級卡、是不是最高的方案）；方案表拿不到就不放升級
  const [account, plansResult] = await Promise.allSettled([api('/account'), api('/plans')]);
  if (account.status === 'rejected') return fail(account.reason);
  const data = account.value;
  me = data.user;
  remember(data.user);
  const query = new URLSearchParams(location.search);
  const flash = query.get('paid') ? t.notices.paid : t.notices[query.get('notice') ?? ''];
  // 訊息只出現一次：網址拿掉參數，換頁再回來、上一頁不會又出現
  if (query.has('paid') || query.has('notice')) history.replaceState(null, '', location.pathname + location.hash);
  const limits = data.plan.limits;
  const sub = data.subscription;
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
    : redeemed ? fmt(t.redeemed, { title: sub.redeem?.title?.[LANG] ?? sub.redeem?.title?.zh ?? '', date: day(sub.periodEnd) }).replace('（）', '').replace(' ()', '')
    : fmt(t.resetsOn, { date: day(data.periodEnd) });
  const heroAction = apple
    ? (sub.manageUrl ? h('a', { class: 'btn', href: sub.manageUrl, target: '_blank', rel: 'noopener' }, t.manageApple) : null)
    : h('a', { class: `btn${free || redeemed ? ' primary' : ''}`, href: page('/account/plans/') }, free ? t.upgradePlan : redeemed ? t.subscribe : t.change);
  const hero = h('section', { class: 'acct-hero' },
    h('div', { class: 'acct-hero-main' }, h('p', { class: 'acct-label' }, t.currentPlan), h('p', { class: 'acct-plan' }, data.plan.name),
      h('p', { class: 'muted' }, status), apple ? h('p', { class: 'hint' }, t.appStore) : null),
    heroAction);

  // 用量：寬的時候兩欄的小卡
  // shareGB 四捨五入到 10 MB：用精確的位元組數（舊的 api 沒有就退回 shareGB）
  const shareGB = data.usage.shareBytes != null ? data.usage.shareBytes / 1e9 : data.usage.shareGB;
  const usage = h('section', { class: 'acct-usage' }, h('h2', {}, t.usageH),
    h('div', { class: 'usage-grid' },
      usageRow(t.transcribe, data.usage.transcribeMinutes, limits.transcribeMinutes, t.min, undefined, canUpgrade),
      usageRow(t.summaries, data.usage.summaries, limits.summaries, t.times, undefined, canUpgrade),
      usageRow(t.share, shareGB, limits.shareGB, t.gb, usedSize(shareGB), canUpgrade),
      // 雲端紀錄：方案沒有（上限 0）而且雲端上沒有東西時不列
      limits.recordsGB === 0 && !data.usage.recordsBytes ? null
        : usageRow(t.records, (data.usage.recordsBytes ?? 0) / 1e9, limits.recordsGB ?? null, t.gb, usedSize((data.usage.recordsBytes ?? 0) / 1e9), canUpgrade)),
    data.usage.recordsExpiresAt
      ? h('p', { class: 'cloud-notice bad' }, fmt(t.recordsExpire, { count: data.usage.recordsCount ?? 0, date: day(data.usage.recordsExpiresAt) })) : null,
    // 免費方案的重算日期寫在上面的總覽卡
    free ? null : h('p', { class: 'hint' }, fmt(t.resets, { plan: data.plan.name, date: day(data.periodEnd) })));

  // 免費方案：下一個方案的好處和首月價，按鈕直接到結帳（§25.4）
  let upsell: HTMLElement | null = null;
  const target = free ? (paidPlans.find((p: Json) => p.id === 'standard') ?? paidPlans[0]) : null;
  if (target) {
    const month = target.prices.find((x: Json) => x.interval === 'month') ?? target.prices.find((x: Json) => x.interval === 'year');
    const yearly = month.interval === 'year';
    const intro = month.introAmount != null;
    upsell = h('section', { class: 'acct-upsell' },
      h('div', {}, h('h2', {}, fmt(t.upsellH, { plan: target.name })), h('p', { class: 'muted' }, T.plans.fit[target.id] ?? ''), planPoints(target.limits)),
      h('div', { class: 'acct-upsell-buy' },
        intro ? h('p', { class: 'plan-tag' }, T.plans.intro) : null,
        h('p', { class: 'plan-amount' }, h('b', {}, `NT$${money(intro ? month.introAmount : month.amount)}`), intro ? h('s', {}, `NT$${money(month.amount)}`) : h('small', {}, yearly ? T.plans.perYearShort : T.plans.perMonthShort)),
        intro ? h('p', { class: 'plan-after' }, fmt(T.plans.afterIntro, { amount: money(month.amount) })) : null,
        h('a', { class: 'btn primary wide', href: page('/checkout/') + `?plan=${encodeURIComponent(target.id)}&interval=${month.interval}` },
          intro ? fmt(T.plans.ctaIntro, { intro: money(month.introAmount) }) : yearly ? T.plans.ctaYear : T.plans.ctaMonth),
        h('a', { class: 'acct-more', href: page('/account/plans/') }, t.seeAll + ' →')));
  }

  // 訂閱和付款：官網訂閱的才有
  let subscription: HTMLElement | null = null;
  if (paddle) {
    const billing = sub.billing ? button(t.billing, 'btn', (b) => act(b, async () => {
      const result = await post('/billing');
      go(result.url);
    }, T.checkout.errors)) : null;
    const toggle = sub.cancelAt
      ? button(t.resume, 'btn', (b) => act(b, async () => { await post('/subscription/resume'); location.href = page('/account/?notice=resumed'); }, T.checkout.errors))
      : button(t.cancelSub, 'btn ghost danger', (b) => {
        if (!confirm(t.cancelConfirm)) return;
        act(b, async () => { await post('/subscription/cancel'); location.href = page('/account/?notice=canceled'); }, T.checkout.errors);
      });
    subscription = card(t.subscription, h('p', {}, status), h('div', { class: 'row' }, billing, h('a', { class: 'btn', href: page('/account/plans/') }, t.change), toggle));
  }

  const who = card(t.who, h('dl', { class: 'fields' },
    h('dt', {}, t.name), h('dd', {}, data.user.name),
    h('dt', {}, t.email), h('dd', {}, data.user.email, h('div', { class: 'hint' }, t.emailHint))),
    h('div', { class: 'row' }, h('a', { class: 'btn', href: `${API}/web/v1/account/data` }, t.data),
      h('a', { class: 'btn ghost danger', href: page('/account/delete/') }, t.delete)));
  // 通知信（雲端 design §19.5）：只管額度提醒，歡迎信沒有開關。Free 不寄額度提醒，api 不回 mail，就不放這張卡（帳號那張佔整列）
  let mail: HTMLElement | null = null;
  if (data.mail) {
    const quota = h('input', { type: 'checkbox' }) as HTMLInputElement;
    quota.checked = !!data.mail.quota;
    quota.addEventListener('change', async () => {
      quota.disabled = true;
      try {
        await post('/account/mail', { quota: quota.checked });
        notice(t.mailSaved);
      } catch (error) {
        quota.checked = !quota.checked;
        const e = error instanceof ApiError ? error : new ApiError('error', 0, null);
        if (e.kind === 'signed_out') return signIn();
        notice(e.kind === 'offline' ? T.common.offline : T.common.error, true);
      } finally {
        quota.disabled = false;
      }
    });
    mail = card(t.mail, h('label', { class: 'check' }, quota, ' ', t.mailQuota), h('p', { class: 'hint' }, t.mailHint));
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
  const back = h('p', {}, h('a', { class: 'btn', href: page('/account/') }, t.account));
  const invalid = () => render(head(T.titles.unsubscribed), card(null, h('p', { class: 'cloud-notice bad', role: 'alert' }, t.invalid), back));
  if (hash.get('error') === 'invalid') return invalid();
  const user = hash.get('u'), token = hash.get('t');
  if (!user || !token) return render(head(T.titles.unsubscribed), card(null, h('p', {}, t.manage), back));
  const confirm = button(t.confirm, 'btn primary', (b) => act(b, async () => {
    try {
      await post(`/mail/unsubscribe?u=${encodeURIComponent(user)}&t=${encodeURIComponent(token)}`);
    } catch (error) {
      if (error instanceof ApiError && error.status === 400) return invalid();
      throw error;
    }
    history.replaceState(null, '', location.pathname);   // 網址列不留 token
    render(head(t.h1, t.lead), card(null, h('p', {}, t.again), back));
  }));
  render(head(t.confirmH1, t.confirmLead), card(null, h('div', { class: 'row' }, confirm)));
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
  return t[kind] ? fmt(t[kind], { date: day(at) }) : kind === 'offline' ? T.common.offline : T.common.error;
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

/** 兌換碼的輸入框：等寬、大寫顯示（伺服器會正規化，送出的照打的），空的時候 submit 不能按 */
function codeInput(submit: HTMLButtonElement, label: string, value = ''): HTMLInputElement {
  const input = h('input', { type: 'text', class: 'code-field', name: 'code', maxlength: '40', value, autocomplete: 'off', autocapitalize: 'characters',
    autocorrect: 'off', spellcheck: 'false', enterkeyhint: 'go', placeholder: T.redeem.placeholder, 'aria-label': label }) as HTMLInputElement;
  const sync = () => { if (!submit.hasAttribute('aria-busy')) submit.disabled = !input.value.trim(); };
  input.addEventListener('input', sync);
  sync();
  return input;
}

function redeemBadge() {
  return h('div', { class: 'redeem-badge', 'aria-hidden': 'true' }, icon('gift', 28));
}

function redeemForm(value = '', problem: string | null = null) {
  const t = T.redeem;
  const submit = h('button', { type: 'submit', class: 'btn primary wide' }, t.check) as HTMLButtonElement;
  const input = codeInput(submit, t.code, value);
  const error = h('p', { class: 'redeem-error', id: 'redeem-error', role: 'alert', hidden: true });
  input.setAttribute('aria-describedby', 'redeem-error');
  const showError = (text: string | null) => {
    error.textContent = text ?? '';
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
  render(h('div', { class: 'redeem' }, redeemBadge(), head(t.h1, t.lead), form));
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
    h('div', { class: 'redeem-badge' }), h('div', { class: 'sk sk-title' }), h('div', { class: 'sk sk-ticket' }),
    h('section', { class: 'cloud-card' }, h('div', { class: 'sk sk-line' }), h('div', { class: 'sk sk-row' }), h('div', { class: 'sk sk-row' })),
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

// 能拿到什麼：每一項一個圖示，下面一行灰字寫多久（會員的天數、到哪天；加額度的有效期間）
const REWARD_ICONS: Record<string, string> = { plan: 'star', transcribeMinutes: 'clock', summaries: 'notes', recordsGB: 'records', shareGB: 'shares', devices: 'devices' };
function redeemRewards(rewards: Json[]): HTMLElement {
  const t = T.redeem;
  const keep = (text: string) => LANG === 'en' ? text : text.replace(/ /g, '\u00a0');
  return h('ul', { class: 'rewards' }, ...rewards.map((r: Json) => {
    const plan = r.kind === 'plan';
    const main = plan ? fmt(t.plan, { plan: r.plan?.name ?? r.plan?.id ?? '' }) : fmt(t.grants[r.key] ?? r.key, { n: number(r.amount ?? 0, 1) });
    const sub = plan ? (r.until ? fmt(t.until, { date: r.until }) : fmt(t.days, { n: number(r.days ?? 0) }))
      : r.until ? fmt(t.grantUntil, { date: r.until }) : r.days ? fmt(t.grantDays, { n: number(r.days) }) : '';
    return h('li', {}, h('span', { class: 'reward-icon' }, icon(REWARD_ICONS[plan ? 'plan' : r.key] ?? 'tick', 18)),
      h('span', { class: 'reward-text' }, h('b', {}, keep(main)), sub ? h('span', {}, sub) : null));
  }));
}

function showOffer(code: string, offer: Json, email: string | null) {
  const t = T.redeem;
  const title = offer.title?.[LANG] ?? offer.title?.zh ?? t.h1;
  const meta = [offer.remaining != null ? fmt(t.remaining, { n: number(offer.remaining) }) : null, offer.endsAt ? fmt(t.endsAt, { date: dayTime(offer.endsAt) }) : null]
    .filter(Boolean).join(' · ');
  // 換一個碼：回到空的輸入框
  const another = () => { history.replaceState(null, '', location.pathname + location.search); redeemForm(); };
  const ticket = h('p', { class: 'redeem-ticket' }, h('span', {}, t.code), h('code', {}, code.toUpperCase()),
    h('button', { type: 'button', class: 'redeem-change', onclick: another }, t.change));
  const kind = offer.ok ? null : offer.problem?.kind;
  if (CODE_USELESS.has(kind)) codeDone(code);
  // 領不到的時候獎勵淡一點；已經領過的照常（那些已經是你的了）
  const view = h('div', { class: 'redeem' }, redeemBadge(), h('header', { class: 'cloud-head' }, h('h1', {}, title), ticket),
    h('section', { class: `cloud-card redeem-card${kind && kind !== 'already' ? ' unavailable' : ''}` },
      h('h2', {}, t.youGet), redeemRewards(offer.rewards ?? []), meta ? h('p', { class: 'redeem-meta' }, meta) : null));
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
        error.textContent = redeemProblem(kind, e instanceof ApiError ? e.detail?.at : null);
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
    view.append(h('div', { class: 'stack' }, claim, error), email ? h('p', { class: 'redeem-who' }, fmt(t.signedInAs, { email }), ' · ', swap) : null);
  }
  render(view);
}

// 領到了：跟付款完成同一個樣子（圈圈、勾、散開的小點，字依序浮上來），再給開始用的兩步
function redeemDone(done: Json, email: string | null) {
  const t = T.redeem;
  const td = T.checkout.done;
  history.replaceState(null, '', location.pathname + location.search);   // 網址列不留碼
  const plan = (done.rewards ?? []).find((r: Json) => r.kind === 'plan');
  const lead = plan && done.planEnd ? fmt(t.donePlan, { plan: plan.plan?.name ?? '', date: day(done.planEnd) }) : t.doneGrant;
  const title = h('h1', { tabindex: '-1' }, t.done);
  render(h('div', { class: 'co-done redeem-done' },
    doneMark(), title, h('p', { class: 'lead', role: 'status' }, lead),
    h('section', { class: 'co-done-card' }, h('h2', {}, t.youHave), redeemRewards(done.rewards ?? [])),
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
  const platform = (p: string) => ({ mac: 'Mac', windows: 'Windows' } as Json)[p] ?? p;
  const list = data.devices.length === 0
    ? h('div', { class: 'empty' }, h('strong', {}, t.empty), h('span', {}, t.emptyHint))
    : h('ul', { class: 'items' }, ...data.devices.map((d: Json) => h('li', {},
      h('div', { class: 'main' }, h('strong', {}, d.name), h('span', {}, fmt(t.line, {
        platform: platform(d.platform), version: d.appVersion ? fmt(t.version, { version: d.appVersion }) : '',
        last: dayTime(d.lastSeenAt), created: day(d.createdAt),
      }))),
      button(t.revoke, 'btn small', (b) => {
        if (!confirm(fmt(t.revokeConfirm, { name: d.name }))) return;
        act(b, async () => { await post(`/devices/${encodeURIComponent(d.id)}/revoke`); await devicesPage(); notice(t.revoked); });
      }))));
  const everywhere = button(t.webButton, 'btn', (b) => act(b, async () => { await api('/signout-all', { method: 'POST', keep: true }); forget(); location.href = page('/signin/'); }));
  renderAccount('devices', head(t.h1, t.lead), card(null, list), card(t.web, h('p', { class: 'muted' }, t.webText), h('p', {}, everywhere)));
}

async function sharesPage() {
  const t = T.shares;
  let data: Json;
  try { data = await api('/shares'); } catch (error) { return fail(error); }
  const used = usedSize(data.space.usedBytes / 1e9);
  const space = data.space.limitGB == null ? fmt(t.spaceUnlimited, { used }) : fmt(t.space, { used, limit: number(data.space.limitGB, 2) });
  const list = data.shares.length === 0
    ? h('div', { class: 'empty' }, h('strong', {}, t.empty), h('span', {}, t.emptyHint))
    : h('ul', { class: 'items' }, ...data.shares.map((s: Json) => {
      const title = s.title || T.common.untitled;
      const badges = [s.uploading && t.uploading, s.updating && t.updating, s.disabled ? t.disabled : s.expired && t.expired, s.viewOnly && t.viewOnly]
        .filter(Boolean).map((b: string) => h('span', { class: 'badge plain' }, b));
      const line1 = fmt(t.line1, {
        created: day(s.createdAt), expiry: s.expiresAt ? fmt(t.expires, { date: day(s.expiresAt) }) : t.noExpiry,
        people: s.people, link: t.links[s.linkAccess ?? 'none'] ?? s.linkAccess, size: size(s.bytes),
      });
      const line2 = fmt(t.line2, s) + (s.lastOpenedAt ? fmt(t.lastOpened, { date: dayTime(s.lastOpenedAt) }) : '');
      return h('li', {},
        h('div', { class: 'main' }, h('strong', {}, title, ' ', ...badges), h('span', {}, line1), h('span', {}, line2)),
        h('div', { class: 'row' },
          s.viewable ? h('a', { class: 'btn small', href: page('/shares/') + '#' + encodeURIComponent(s.id) }, t.open) : null,
          button(t.stop, 'btn small ghost danger', (b) => {
            if (!confirm(fmt(t.stopConfirm, { title }))) return;
            act(b, async () => { await post(`/shares/${encodeURIComponent(s.id)}/stop`); await sharesPage(); notice(t.stopped); });
          })));
    }));
  renderAccount('shares', head(t.h1, t.lead), card(null, h('p', { class: 'hint' }, space), list));
}

// 方案卡的四項重點（方案頁 pricing.mjs 的寫法一樣）：轉錄和一場最長、整理、分享、裝置
function planPoints(limits: Json) {
  const t = T.plans.points;
  const length = (min: number | null) => min == null ? t.anyLength : min >= 60 && min % 60 === 0 ? fmt(t.hours, { n: number(min / 60) }) : fmt(t.minutes, { n: number(min) });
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
  return h('ul', { class: 'plan-points' }, ...items.map((text) => h('li', {}, icon('tick', 16), keep(text))));
}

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
    current ? h('span', { class: 'plan-flag' }, icon('tick', 13), t.current) : featured ? h('span', { class: 'plan-flag' }, t.flag) : null,
    current ? h('span', { class: 'plan-check', 'aria-hidden': 'true' }, icon('tick', 15)) : null,
    h('h3', { class: 'plan-name' }, p.name),
    h('p', { class: 'plan-fit' }, t.fit[p.id] ?? ''),
  ];
  if (!month) {
    parts.push(h('div', { class: 'plan-price' }, h('p', { class: 'plan-tag' }, nbsp), h('p', { class: 'plan-amount' }, h('b', {}, t.free)), h('p', { class: 'plan-after' }, t.freeAfter)));
    parts.push(current ? h('span', { class: 'plan-cta', 'aria-disabled': 'true' }, icon('tick', 16), t.current) : space());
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
    const here = (value: string) => h('span', { class: 'plan-cta', 'data-for': value, 'aria-disabled': 'true' }, icon('tick', 16), t.current);
    if (current && !ctx.apple && ctx.interval) {
      // 目前的週期按不下去，另一個週期可以換（同一個方案，結帳頁是換方案的確認）
      parts.push(ctx.interval === 'month' ? here('month') : h('a', { class: 'plan-cta', 'data-for': 'month', href: checkout('month') }, t.ctaSwitchMonth));
      if (year) parts.push(ctx.interval === 'year' ? here('year') : h('a', { class: 'plan-cta', 'data-for': 'year', href: checkout('year') }, t.ctaSwitchYear));
    } else if (current) parts.push(h('span', { class: 'plan-cta', 'aria-disabled': 'true' }, icon('tick', 16), t.current));
    else if (!ctx.apple) {
      const change = fmt(t.ctaChange, { plan: p.name });
      parts.push(h('a', { class: 'plan-cta', 'data-for': 'month', href: checkout('month') }, ctx.paid ? change : intro ? fmt(t.ctaIntro, { intro: money(month.introAmount) }) : t.ctaMonth));
      if (year) parts.push(h('a', { class: 'plan-cta', 'data-for': 'year', href: checkout('year') }, ctx.paid ? change : t.ctaYear));
    } else parts.push(space());
    parts.push(h('p', { class: 'plan-unit', 'data-for': 'month' }, unit(month.amount, 1)));
    if (year) parts.push(h('p', { class: 'plan-unit', 'data-for': 'year' }, unit(year.amount, 12)));
  }
  parts.push(planPoints(p.limits));
  return h('article', { class: `plan-card${featured ? ' featured' : ''}${current ? ' current' : ''}` }, ...parts);
}

// 月繳／年繳的切換（同方案頁，radio＋CSS 的 :has）
function billingSwitch(start = 'month') {
  const t = T.plans;
  const radio = (value: string, text: Child) => [
    h('input', { type: 'radio', name: 'billing', id: `bill-${value}`, value, checked: value === start ? true : null }),
    h('label', { for: `bill-${value}` }, text),
  ];
  return h('div', { class: 'billing', role: 'radiogroup', 'aria-label': t.billing },
    h('div', { class: 'billing-switch' }, radio('month', t.monthly), radio('year', [t.yearly, h('span', { class: 'billing-save' }, t.save)])));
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
      h('p', { class: 'plan-redeem' }, h('a', { href: page('/redeem/') }, t.redeem + ' →')),
      h('p', { class: 'center acct-compare' }, h('a', { href: page('/pricing/') + '#compare' }, t.compareAll + ' →')))];
  if (data.current || data.redeemed) return renderAccount('plans', ...body);
  root.classList.add('acct-page');
  render(...body);
}

async function deletePage() {
  const t = T.remove;
  let data: Json;
  try { data = await api('/account'); } catch (error) { return fail(error); }
  const check = h('input', { type: 'checkbox' }) as HTMLInputElement;
  // 在 iPhone 用 Apple 訂閱、還會自動續訂：拾音取消不了，先說清楚；要明確勾了「知道了」才刪（雲端 design §10.6.7、CD36）
  const ack = h('input', { type: 'checkbox' }) as HTMLInputElement;
  const appleCard = (sub: Json) => card(t.appleH, h('p', {}, fmt(t.appleText, { date: day(sub?.periodEnd) })),
    sub?.manageUrl ? h('p', {}, h('a', { class: 'btn', href: sub.manageUrl, target: '_blank', rel: 'noopener' }, t.manageApple)) : null,
    h('label', { class: 'check' }, ack, ' ', t.appleAck));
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
      render(h('div', { class: 'cloud-auth' }, head(t.doneH1), h('p', { class: 'lead' }, t.done)));
    });
  });
  renderAccount('account', head(t.h1), apple, card(t.before, h('p', {}, t.text),
    h('label', { class: 'check' }, check, ' ', fmt(t.confirm, { email: data.user.email })), h('p', {}, remove)));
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
    return renderAccount('plans', head(t.changeH1), card(`${data.from.name} → ${data.to.name}`, h('p', {}, text), planPoints(data.to.limits), h('div', { class: 'row' }, go, back)));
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
      h('nav', { class: 'co-switch', 'aria-label': T.plans.billing }, switchTo('month'), switchTo('year')),
      planPoints(d.plan.limits),
      h('dl', { class: 'co-lines' }, h('div', {}, h('dt', {}, list > amount ? t.yearList : t.subtotal), lines.subtotal), discountRow, h('div', { class: 'co-total' }, h('dt', {}, t.total), lines.total), taxRow),
      h('p', { class: 'co-next' }, fmt(value === 'year' ? t.nextYear : t.nextMonth, { amount: money(amount), date: day(renewal.toISOString()) })));
  };
  let summary = summaryFor(data, interval);
  const legal = h('p', { class: 'co-legal' }, ...rich(t.legal, {
    terms: h('a', { href: page('/terms/') }, t.terms), privacy: h('a', { href: page('/privacy/') }, t.privacy), refund: h('a', { href: page('/refund/') }, t.refund),
  }));
  // 付款那一欄：表單下面是保證（退款、取消、卡號）和條款，靠近付款按鈕
  render(h('div', { class: 'co' }, h('a', { class: 'co-back', href: page('/account/plans/') }, '← ' + t.back),
    h('div', { class: 'co-grid' }, summary,
      h('section', { class: 'co-pay' }, h('h1', {}, t.payH), frame, h('p', { class: 'co-assure' }, icon('lock'), h('span', {}, T.plans.assure)), legal))));

  let paddle: Json = null;
  const toNumber = (n: unknown) => typeof n === 'number' && Number.isFinite(n) ? n : typeof n === 'string' && n !== '' && Number.isFinite(Number(n)) ? Number(n) : null;
  const settings = {
    displayMode: 'inline', frameTarget: 'co-frame', frameInitialHeight: 450,
    // color-scheme 跟 Paddle 的頁面一樣（light）：不一樣時瀏覽器會在框裡鋪一層不透明的白底，深色模式看起來像白色的方塊
    frameStyle: 'width: 100%; min-width: 286px; background-color: transparent; border: none; color-scheme: light;',
    variant: 'one-page', theme: matchMedia('(prefers-color-scheme: dark)').matches ? 'dark' : 'light',
    // Paddle 的繁體中文是 zh-TW（不認得 zh-Hant，會整個變英文）
    // 不給 successUrl：付款完成不跳走，在這一頁換成完成的畫面（celebrate）
    locale: { zh: 'zh-TW', en: 'en', ja: 'ja' }[LANG] ?? 'en', allowLogout: false, showAddDiscounts: false,
  };
  // 首次訂閱的優惠：折扣只有 api 建的交易帶得上（雲端 design §10.1）；切走再切回來用同一筆
  const transactions: Record<string, Promise<string>> = {};
  let opening = 0;
  const open = async (d: Json) => {
    const mine = ++opening;
    if (mine > 1) paddle.Checkout.close();
    frame.replaceChildren(h('p', { class: 'cloud-loading' }, t.loadingPay));
    try {
      if (!d.intro) paddle.Checkout.open({ items: d.paddle.items, customer: d.paddle.customer, customData: d.paddle.customData, settings });
      else {
        // 存的是請求本身：還沒回來就切走再切回來也不會建第二筆；失敗就刪掉，下次重建
        const id = d.price.id;
        transactions[id] ??= post('/checkout/transaction', { price: id }).then((r: Json) => r.transactionId).catch((error: unknown) => { delete transactions[id]; throw error; });
        const transactionId = await transactions[id];
        if (mine !== opening) return;   // 等交易的時候又切了週期
        paddle.Checkout.open({ transactionId, customer: d.paddle.customer?.email ? { email: d.paddle.customer.email } : undefined, settings });
      }
    } catch (error) {
      if (mine !== opening) return;
      const e = error instanceof ApiError ? error : new ApiError('error', 0, null);
      if (e.kind === 'signed_out') return signIn();
      frame.replaceChildren(h('p', { class: 'cloud-notice bad', role: 'alert' }, t.errors[e.kind] ?? (e.kind === 'offline' ? T.common.offline : T.common.error)),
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

  // 付款完成（docs/website.md §25.5）：同一頁換成完成的畫面：勾勾的動畫、收據寄到哪；等 API 收到 Paddle 的通知、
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
          status.replaceChildren(icon('tick', 16), h('span', {}, td.activated));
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

// 付款完成的勾勾：圈圈彈出、勾畫出來、周圍散開一圈小點（cloud.css 的 .co-done-mark；減少動態效果時直接顯示）
function doneMark(): HTMLElement {
  const box = h('div', { class: 'co-done-mark', 'aria-hidden': 'true' });
  // 寫死的 SVG，不經過使用者的資料
  box.innerHTML = '<svg viewBox="0 0 96 96" width="96" height="96"><circle class="co-done-ring" cx="48" cy="48" r="44"/><path class="co-done-check" d="M29 49.5l12.5 12.5L67 36"/></svg>'
    + Array.from({ length: 10 }, (_, i) => `<i style="--a:${i * 36}deg"></i>`).join('');
  return box;
}

// MARK: 分享的網頁版

// 一場會議的內容（分享的網頁版、雲端紀錄共用）：錄音、會議紀錄、逐字稿（點時間跳播）、參考文件的檔名
function meetingBody(view: Json, audioSrc: string | null, t: Json): Child[] {
  const parts: Child[] = [];
  let audio: HTMLAudioElement | null = null;
  if (audioSrc) {
    audio = h('audio', { class: 'share-audio', controls: true, preload: 'none', src: audioSrc }) as HTMLAudioElement;
    parts.push(audio);
  }
  if (view.notesHtml) {
    const notes = h('section', { class: 'cloud-card share-notes' });
    notes.innerHTML = view.notesHtml;   // API 轉好、escape 過（只有標題、清單、表格、粗體）
    parts.push(notes);
  }
  if (view.segments.length > 0) {
    parts.push(card(t.transcript, h('ol', { class: 'transcript' }, ...view.segments.map((s: Json, index: number) => h('li', { id: `seg-${index}` },
      audio ? button(clock(s.start), 'time', () => { audio!.currentTime = s.start; audio!.play(); }) : h('span', { class: 'time' }, clock(s.start)),
      h('div', {}, s.speaker ? h('span', { class: 'speaker' }, s.speaker) : null, s.text))))));
  }
  if (view.documents.length > 0) parts.push(card(t.documents, h('ul', {}, ...view.documents.map((d: string) => h('li', {}, d)))));
  return parts;
}

function shareView(data: Json, link: string | null) {
  const t = T.share;
  const view = data.view;
  const meta = [view?.meetingDate, view?.durationSeconds > 0 ? clock(view.durationSeconds) : null, fmt(t.sharedBy, { name: data.owner })].filter(Boolean).join(' · ');
  document.title = `${data.title || T.common.untitled} · ${T.common.appName}`;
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
  const form = h('form', { class: 'stack' }, input, submit);
  form.addEventListener('submit', (event) => {
    event.preventDefault();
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
  render(h('div', { class: 'cloud-auth' }, head(t.h1, t.lead), wrong ? h('p', { class: 'cloud-notice bad', role: 'alert' }, t.wrong) : null, form));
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
      return render(card(null, h('p', { class: 'cloud-notice bad' }, fmt(t.errors.not_shared, { email: error.detail?.email ?? '' })), h('p', {}, out)));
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
  const request = ++recordsRequest;
  const query = new URLSearchParams();
  if (recordsFilter.q) query.set('q', recordsFilter.q);
  if (recordsFilter.folder) query.set('folder', recordsFilter.folder);
  if (recordsFilter.trash) query.set('trash', '1');
  let data: Json;
  try { data = await api('/records' + (query.size > 0 ? `?${query}` : '')); } catch (error) { return request === recordsRequest ? fail(error, t.errors) : undefined; }
  if (request !== recordsRequest || recordsHash().id) return;   // 這期間又打了字、或點進一場了

  const usage = data.usage;
  const used = usedSize(usage.usedBytes / 1e9);
  const usageText = usage.limitBytes == null ? fmt(t.usageUnlimited, { count: usage.count, used })
    : usage.limitBytes === 0 ? fmt(t.usageNone, { count: usage.count, used })
      : fmt(t.usage, { count: usage.count, used, limit: number(usage.limitBytes / 1e9, 2) });
  const plans = h('a', { class: 'btn small', href: page('/account/plans/') }, t.seePlans);

  // 方案沒有、雲端上也沒有東西：只說這個方案沒有
  if (usage.limitBytes === 0 && usage.count === 0) {
    return renderAccount('records', head(t.h1, t.lead),
      card(null, h('div', { class: 'empty' }, h('strong', {}, t.emptyNoPlan), h('span', {}, t.emptyNoPlanHint), h('p', {}, plans))));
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
  const row = (r: Json) => {
    const time = String(r.meetingDate ?? '').slice(11, 16);
    const info = [time, r.durationSeconds > 0 ? clock(r.durationSeconds) : null, r.folderId ? folderName.get(r.folderId) : null, r.audio ? null : t.noAudio]
      .filter(Boolean).join(' · ');
    const link = '#' + encodeURIComponent(r.id);
    const matches = (r.matches ?? []).map((m: Json) => h('a', { class: 'match', href: `${link}/${m.index}` },
      h('span', { class: 'time' }, clock(m.start)), h('span', { class: 'said' }, m.speaker ? h('b', {}, m.speaker) : null, m.text)));
    const matched = recordsFilter.q && r.matchedIn?.length > 0 && matches.length === 0
      ? h('span', {}, fmt(t.matched, { where: r.matchedIn.map((k: string) => where[k] ?? k).join('、') })) : null;
    return h('li', {}, h('div', { class: 'main' }, h('a', { class: 'record-title', href: link }, r.title || T.common.untitled), h('span', {}, info), matched, ...matches));
  };
  const list = data.records.length === 0
    ? h('div', { class: 'empty' }, h('strong', {}, recordsFilter.q ? t.emptySearch : recordsFilter.trash ? t.emptyTrash : t.empty),
      !recordsFilter.q && !recordsFilter.trash && !recordsFilter.folder ? h('span', {}, t.emptyHint) : null)
    : groups.map(([date, items]) => h('section', { class: 'record-day' }, h('h2', {}, date), h('ul', { class: 'items records' }, ...items.map(row))));
  const more = data.total > data.records.length ? h('p', { class: 'hint' }, fmt(t.shown, { shown: data.records.length, total: data.total })) : null;

  renderAccount('records', head(t.h1, t.lead),
    usage.expiresAt ? h('p', { class: 'cloud-notice bad' }, fmt(t.expires, { date: day(usage.expiresAt) }), ' ', plans) : null,
    card(null, h('p', { class: 'hint' }, usageText), h('div', { class: 'records-filter' }, search, folders), list, more));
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
  document.title = `${title} · ${T.common.appName}`;
  const updated = data.updatedBy ? fmt(t.updated, { date: dayTime(data.updatedAt), device: data.updatedBy }) : fmt(t.updatedNoDevice, { date: dayTime(data.updatedAt) });
  const meta = [data.meetingDate, data.durationSeconds > 0 ? clock(data.durationSeconds) : null, data.folder, data.view?.participants, updated].filter(Boolean).join(' · ');
  const parts: Child[] = [
    h('p', {}, h('a', { href: '#' }, '← ' + t.back)),
    h('header', { class: 'share-head' }, h('h1', {}, title, data.trashed ? [' ', h('span', { class: 'badge plain' }, t.trashed)] : null), h('p', { class: 'muted' }, meta)),
  ];
  if (!data.view) parts.push(card(null, h('p', {}, t.cannotShow)));
  else parts.push(...meetingBody(data.view, data.audio, t));
  renderAccount('records', ...parts);
  // 從搜尋結果點進來：捲到那一句
  const target = segment != null ? document.getElementById(`seg-${segment}`) : null;
  if (target) { target.classList.add('hit'); target.scrollIntoView({ block: 'center' }); } else window.scrollTo(0, 0);
}

const pages: Record<string, () => unknown> = {
  signin: signinPage, signinApp: signinAppPage, account: accountPage, devices: devicesPage, shares: sharesPage, records: recordsPage, plans: plansPage,
  delete: deletePage, checkout: checkoutPage, share: sharePage, sharedWithMe: sharedWithMePage, unsubscribed: unsubscribedPage, redeem: redeemPage,
};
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
  document.title = `${T.titles[kind]} · ${T.common.appName}`;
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
