// 拾音雲端的網頁（docs/website.md §20）：外框是 build 產生的靜態頁，這裡向拾音雲端的 API（/web/v1）拿資料、畫畫面、送出動作。
// 登入狀態是 API 網域的 cookie（官網和 API 同一個 site，fetch 帶 credentials）。文字由頁面裡的 JSON 給；
// 使用者、會議的資料一律用 textContent 放，只有分享的會議紀錄是 API 轉好、escape 過的 HTML

type Json = any;
type Child = Node | string | number | null | undefined | false | Child[];

const root = document.getElementById('cloud') as HTMLElement;
const API = (root.dataset.api ?? '').replace(/\/+$/, '');
const PAGE = root.dataset.page ?? '';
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

async function api(path: string, options: { method?: string; body?: Json } = {}): Promise<Json> {
  let response: Response;
  try {
    response = await fetch(API + '/web/v1' + path, {
      method: options.method ?? 'GET',
      credentials: 'include',
      headers: options.body === undefined ? {} : { 'Content-Type': 'application/json' },
      body: options.body === undefined ? undefined : JSON.stringify(options.body),
    });
  } catch {
    throw new ApiError('offline', 0, null);
  }
  const data = await response.json().catch(() => null);
  if (!response.ok) throw new ApiError(data?.error?.kind ?? 'error', response.status, data?.error ?? null);
  return data;
}

const post = (path: string, body: Json = undefined) => api(path, { method: 'POST', body });

function signIn() {
  location.href = page('/signin/') + '?return=' + encodeURIComponent(here());
}

// 一般的錯誤：沒登入去登入；其他的說明（文字先找這一頁的，再找共用的）
function fail(error: unknown, texts: Json = {}) {
  const e = error instanceof ApiError ? error : new ApiError('error', 0, null);
  if (e.kind === 'signed_out') return signIn();
  const message = texts[e.kind] ?? (e.kind === 'offline' ? T.common.offline : T.common.error);
  render(h('div', { class: 'cloud-card' }, h('p', { class: 'cloud-notice bad', role: 'alert' }, message),
    // 網頁付款還沒開（R136.12）：重試沒用，改給 iPhone 版的頁面
    h('p', {}, e.kind === 'payments_unavailable' ? h('a', { class: 'btn', href: page('/iphone/') }, T.common.iphone)
      : h('button', { type: 'button', class: 'btn', onclick: () => location.reload() }, T.common.retry))));
}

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

// 我的訂閱的幾頁上面的選單
function accountNav(current: string) {
  if (EMBED) return null;
  const link = (key: string, path: string) => h('a', { href: page(path), 'aria-current': key === current ? 'page' : null }, T.nav[key]);
  const signout = h('button', { type: 'button', class: 'link' }, T.nav.signout) as HTMLButtonElement;
  signout.addEventListener('click', () => act(signout, async () => {
    await post('/signout');
    location.href = page('/signin/');
  }));
  return h('nav', { class: 'cloud-nav' }, link('account', '/account/'), link('devices', '/account/devices/'), link('shares', '/account/shares/'),
    link('records', '/account/records/'), link('plans', '/account/plans/'), h('span', { class: 'spacer' }), signout);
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
  if (signin.dev) parts.push(emailForm('/signin/dev', false, t.devButton, t.dev));
  else {
    const buttons: Child[] = [];
    if (signin.google) buttons.push(h('a', { class: 'btn primary wide google', href: providerUrl('google') }, t.google));
    if (signin.apple) buttons.push(h('a', { class: 'btn wide apple', href: providerUrl('apple') }, appleLogo(), t.apple));
    parts.push(buttons.length > 0 ? h('div', { class: 'stack providers' }, ...buttons) : signin.review ? null : h('p', { class: 'cloud-notice bad' }, t.errors.unavailable));
  }
  parts.push(terms);
  // 審核人員（App Store 的審核）：設了才有，收在不顯眼的地方（雲端 design §6.9）
  if (signin.review && !signin.dev) parts.push(h('details', { class: 'review-signin' }, h('summary', {}, t.review.toggle), emailForm('/signin/review', true, t.review.button, null)));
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

// usedText：用的量自己帶單位時（分享的空間）
function usageRow(label: string, used: number, limit: number | null, unit: string, usedText?: string) {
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
    row.append(h('div', { class: `meter${percent >= 100 ? ' full' : ''}` }, bar));
  }
  return row;
}

async function accountPage() {
  const t = T.account;
  let data: Json;
  try { data = await api('/account'); } catch (error) { return fail(error); }
  const query = new URLSearchParams(location.search);
  const flash = query.get('paid') ? t.notices.paid : t.notices[query.get('notice') ?? ''];
  const limits = data.plan.limits;
  // shareGB 四捨五入到 10 MB：用精確的位元組數（舊的 api 沒有就退回 shareGB）
  const shareGB = data.usage.shareBytes != null ? data.usage.shareBytes / 1e9 : data.usage.shareGB;
  const usage = card(t.usage,
    h('p', { class: 'plan-name' }, h('span', { class: 'badge' }, data.plan.name)),
    usageRow(t.transcribe, data.usage.transcribeMinutes, limits.transcribeMinutes, t.min),
    usageRow(t.summaries, data.usage.summaries, limits.summaries, t.times),
    usageRow(t.share, shareGB, limits.shareGB, t.gb, usedSize(shareGB)),
    // 雲端紀錄：方案沒有（上限 0）而且雲端上沒有東西時不列；等著到期時寫哪一天清掉
    limits.recordsGB === 0 && !data.usage.recordsBytes ? null
      : usageRow(t.records, (data.usage.recordsBytes ?? 0) / 1e9, limits.recordsGB ?? null, t.gb, usedSize((data.usage.recordsBytes ?? 0) / 1e9)),
    data.usage.recordsExpiresAt
      ? h('p', { class: 'cloud-notice bad' }, fmt(t.recordsExpire, { count: data.usage.recordsCount ?? 0, date: day(data.usage.recordsExpiresAt) })) : null,
    h('p', { class: 'hint' }, fmt(t.resets, { plan: data.plan.name, date: day(data.periodEnd) })));

  const sub = data.subscription;
  let subscription: HTMLElement;
  if (sub?.managedBy === 'app_store') {
    // 在 iPhone 用 Apple 訂閱的：官網不能換、取消、看收據，只說要去哪裡管理（雲端 design §10.6.7）
    const state = sub.cancelAt ? fmt(t.canceled, { date: day(sub.cancelAt) }) : fmt(t.renews, { date: day(sub.periodEnd) });
    const next = sub.scheduledPlan ? fmt(t.next, { plan: sub.scheduledPlan.name }) : '';
    subscription = card(t.subscription, h('p', {}, state + next), h('p', { class: 'hint' }, t.appStore),
      sub.manageUrl ? h('p', {}, h('a', { class: 'btn', href: sub.manageUrl, target: '_blank', rel: 'noopener' }, t.manageApple)) : null);
  } else if (!sub || sub.source !== 'paddle') {
    const text = sub?.source === 'manual' ? fmt(t.manual, { date: day(sub.periodEnd) }) : t.free;
    subscription = card(t.subscription, h('p', { class: 'muted' }, text), h('p', {}, h('a', { class: 'btn primary', href: page('/account/plans/') }, t.seePlans)));
  } else {
    const state = sub.cancelAt ? fmt(t.canceled, { date: day(sub.cancelAt) }) : sub.status === 'past_due' ? t.pastDue : fmt(t.renews, { date: day(sub.periodEnd) });
    const next = sub.scheduledPlan ? fmt(t.next, { plan: sub.scheduledPlan.name }) : '';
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
    subscription = card(t.subscription, h('p', {}, state + next),
      h('div', { class: 'row' }, billing, h('a', { class: 'btn', href: page('/account/plans/') }, t.change), toggle));
  }

  const who = card(t.who, h('dl', { class: 'fields' },
    h('dt', {}, t.name), h('dd', {}, data.user.name),
    h('dt', {}, t.email), h('dd', {}, data.user.email, h('div', { class: 'hint' }, t.emailHint))),
    h('div', { class: 'row' }, h('a', { class: 'btn', href: `${API}/web/v1/account/data` }, t.data),
      h('a', { class: 'btn ghost danger', href: page('/account/delete/') }, t.delete)));
  // 通知信（雲端 design §19.5）：只管額度提醒，歡迎信沒有開關；舊的 api 沒有 mail 就不放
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
  render(accountNav('account'), head(t.h1, t.lead), usage, subscription, mail, who);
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
  const everywhere = button(t.webButton, 'btn', (b) => act(b, async () => { await post('/signout-all'); location.href = page('/signin/'); }));
  render(accountNav('devices'), head(t.h1, t.lead), card(null, list), card(t.web, h('p', { class: 'muted' }, t.webText), h('p', {}, everywhere)));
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
  render(accountNav('shares'), head(t.h1, t.lead), card(null, h('p', { class: 'hint' }, space), list));
}

function limitItems(limits: Json) {
  const t = T.plans.limits;
  const item = (key: string, value: number | null) => h('li', {}, value == null ? t[key + 'Unlimited'] : fmt(t[key], { n: number(value, 1) }));
  return h('ul', { class: 'limits' },
    item('transcribe', limits.transcribeMinutes), item('maxMeeting', limits.maxMeetingMinutes), item('summaries', limits.summaries),
    h('li', {}, limits.summaryModel === 'large' ? t.large : t.small), item('share', limits.shareGB),
    // 雲端紀錄：0 是這個方案沒有；舊的 api 沒有這個鍵就不列
    limits.recordsGB === undefined ? null : limits.recordsGB === 0 ? h('li', {}, t.recordsNone) : item('records', limits.recordsGB),
    item('devices', limits.devices));
}

async function plansPage() {
  const t = T.plans;
  let data: Json;
  try { data = await api('/plans'); } catch (error) { return fail(error); }
  // 在 iPhone 用 Apple 訂閱的：換方案要在 iPhone 上（官網的結帳會被擋）
  let apple: Json = null;
  if (data.current) {
    try { apple = (await api('/account')).subscription; } catch { apple = null; }
    if (apple?.managedBy !== 'app_store') apple = null;
  }
  const cards = data.plans.map((p: Json) => {
    const month = p.prices.find((x: Json) => x.interval === 'month');
    const year = p.prices.find((x: Json) => x.interval === 'year');
    const checkout = (interval: string) => page('/checkout/') + `?plan=${encodeURIComponent(p.id)}&interval=${interval}`;
    const actions = data.current === p.id ? h('span', { class: 'badge' }, t.current)
      : apple ? null
      : month ? h('div', { class: 'row' }, h('a', { class: 'btn primary small', href: checkout('month') }, t.monthly),
        year ? h('a', { class: 'btn small', href: checkout('year') }, t.yearly) : null) : null;
    return h('section', { class: `cloud-card plan${data.current === p.id ? ' current' : ''}` },
      h('h2', {}, p.name),
      h('p', { class: 'price' }, month ? fmt(t.perMonth, { amount: money(month.amount) }) : t.free),
      // 首次訂閱的優惠（沒登入、還沒訂過的才有）
      month?.introAmount != null ? h('p', { class: 'hint intro-price' }, fmt(t.introMonth, { intro: money(month.introAmount), amount: money(month.amount) })) : null,
      year ? h('p', { class: 'hint' }, fmt(t.perYear, { amount: money(year.amount) })) : null,
      limitItems(p.limits), actions);
  });
  render(data.current ? accountNav('plans') : null, head(t.h1, t.lead),
    apple ? h('p', { class: 'cloud-notice' }, T.checkout.errors.apple_subscription, ' ',
      apple.manageUrl ? h('a', { href: apple.manageUrl, target: '_blank', rel: 'noopener' }, T.account.manageApple) : null) : null,
    h('div', { class: 'plans' }, ...cards));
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
      render(h('div', { class: 'cloud-auth' }, head(t.doneH1), h('p', { class: 'lead' }, t.done)));
    });
  });
  render(accountNav('account'), head(t.h1), apple, card(t.before, h('p', {}, t.text),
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
  let data: Json;
  try { data = await api(`/checkout?plan=${encodeURIComponent(plan)}&interval=${interval}`); } catch (error) { return fail(error, t.errors); }
  const per = data.price ? (data.price.interval === 'year' ? t.year : t.month) : '';
  const back = h('a', { class: 'btn ghost', href: page('/account/plans/') }, t.back);
  if (data.mode === 'current') return location.replace(page('/account/'));
  if (data.mode === 'change') {
    const text = data.upgrade ? fmt(t.upgrade, { amount: money(data.price.amount), interval: per }) : fmt(t.downgrade, { date: day(data.periodEnd) });
    const go = button(t.confirm, 'btn primary', (b) => act(b, async () => {
      const result = await post('/checkout/change', { price: data.price.id });
      location.href = page(`/account/?notice=${result.result === 'changed' ? 'changed' : 'scheduled'}`);
    }, t.errors));
    return render(accountNav('plans'), head(t.changeH1), card(`${data.from.name} → ${data.to.name}`, h('p', {}, text), h('div', { class: 'row' }, go, back)));
  }
  let paddle: Json;
  try { paddle = await loadPaddle(); } catch (error) { return fail(error, t.errors); }
  if (data.paddle.sandbox) paddle.Environment.set('sandbox');
  paddle.Initialize({ token: data.paddle.token });
  const settings = { displayMode: 'overlay', locale: { zh: 'zh-Hant', en: 'en', ja: 'ja' }[LANG] ?? 'en', successUrl: location.origin + page('/account/?paid=1') };
  // 首次訂閱的優惠：折扣只有 api 建的交易帶得上（design §10.1），同一頁只建一次
  let transactionId: string | null = null;
  const open = async () => {
    if (!data.intro) return paddle.Checkout.open({ items: data.paddle.items, customer: data.paddle.customer, customData: data.paddle.customData, settings });
    transactionId ??= (await post('/checkout/transaction', { price: data.price.id })).transactionId;
    paddle.Checkout.open({ transactionId, customer: data.paddle.customer.email ? { email: data.paddle.customer.email } : undefined, settings });
  };
  const price = data.intro
    ? fmt(t.introPrice, { intro: money(data.intro.amount), amount: money(data.price.amount) })
    : fmt(t.price, { amount: money(data.price.amount), interval: per });
  const pay = (b: HTMLButtonElement) => act(b, async () => { await open(); b.disabled = false; }, t.errors);
  const payButton = button(t.pay, 'btn primary', pay);
  render(accountNav('plans'), head(t.h1), card(data.plan.name,
    h('p', {}, price), limitItems(data.plan.limits),
    h('div', { class: 'row' }, payButton, back)));
  pay(payButton);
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
      const out = button(t.switchAccount, 'btn', (b) => act(b, async () => { await post('/signout'); signIn(); }));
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
    return render(accountNav('records'), head(t.h1, t.lead),
      card(null, h('div', { class: 'empty' }, h('strong', {}, t.emptyNoPlan), h('span', {}, t.emptyNoPlanHint), h('p', {}, plans))));
  }

  const search = h('input', { type: 'search', class: 'records-search', placeholder: t.search, 'aria-label': t.search, maxlength: 100, value: recordsFilter.q }) as HTMLInputElement;
  let timer = 0;
  search.addEventListener('input', () => {
    clearTimeout(timer);
    timer = window.setTimeout(() => { recordsFilter.q = search.value.trim(); recordsPage(); }, 350);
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

  render(accountNav('records'), head(t.h1, t.lead),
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
    fail(error, t.errors);
    // 精簡模式下 accountNav 可能沒有東西（prepend(null) 會放進「null」這個字）
    const nav = accountNav('records');
    if (nav) root.prepend(nav);
    return;
  }
  if (request !== recordsRequest) return;
  const title = data.title || T.common.untitled;
  document.title = `${title} · ${T.common.appName}`;
  const updated = data.updatedBy ? fmt(t.updated, { date: dayTime(data.updatedAt), device: data.updatedBy }) : fmt(t.updatedNoDevice, { date: dayTime(data.updatedAt) });
  const meta = [data.meetingDate, data.durationSeconds > 0 ? clock(data.durationSeconds) : null, data.folder, data.view?.participants, updated].filter(Boolean).join(' · ');
  const parts: Child[] = [
    accountNav('records'),
    h('p', {}, h('a', { href: '#' }, '← ' + t.back)),
    h('header', { class: 'share-head' }, h('h1', {}, title, data.trashed ? [' ', h('span', { class: 'badge plain' }, t.trashed)] : null), h('p', { class: 'muted' }, meta)),
  ];
  if (!data.view) parts.push(card(null, h('p', {}, t.cannotShow)));
  else parts.push(...meetingBody(data.view, data.audio, t));
  render(...parts);
  // 從搜尋結果點進來：捲到那一句
  const target = segment != null ? document.getElementById(`seg-${segment}`) : null;
  if (target) { target.classList.add('hit'); target.scrollIntoView({ block: 'center' }); } else window.scrollTo(0, 0);
}

const pages: Record<string, () => unknown> = {
  signin: signinPage, signinApp: signinAppPage, account: accountPage, devices: devicesPage, shares: sharesPage, records: recordsPage, plans: plansPage,
  delete: deletePage, checkout: checkoutPage, share: sharePage, sharedWithMe: sharedWithMePage, unsubscribed: unsubscribedPage,
};
pages[PAGE]?.();
// 雲端紀錄：列表和一場會議是同一頁，用 # 切換
if (PAGE === 'records') window.addEventListener('hashchange', () => { recordsPage(); });
