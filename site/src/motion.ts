// 每一頁頁首、公告列的互動（docs/website.md §4.12、§22.2、§25.3、§26.1）。段落不做「捲到才淡入」，內容打開就都在（§29.1）。
// 建置時用 Node 的 stripTypeScriptTypes 只拿掉型別（不轉語法），所以只寫瀏覽器都支援的語法，不用 enum、namespace。
// 沒有 JavaScript 時選單照樣能開（<details>），連結照樣能按

/** 頁首的選單、語言選單（docs/website.md §22.2）：一次只開一個；點外面、按 Esc、點了選單裡的連結就收起 */
function headMenus(): void {
  const menus = [...document.querySelectorAll<HTMLDetailsElement>('.site-head details')];
  const closeAll = (except?: HTMLDetailsElement) => { for (const d of menus) if (d !== except) d.open = false; };
  for (const d of menus) {
    d.addEventListener('toggle', () => { if (d.open) closeAll(d); });
    for (const a of d.querySelectorAll('a')) a.addEventListener('click', () => { d.open = false; });
  }
  document.addEventListener('click', (e) => {
    if (!(e.target instanceof Element) || !e.target.closest('.site-head details')) closeAll();
  });
  document.addEventListener('keydown', (e) => {
    if (e.key !== 'Escape') return;
    const open = menus.find((d) => d.open);
    if (!open) return;
    open.open = false;
    open.querySelector('summary')?.focus();
  });
}

/** 頁首的登入狀態（docs/website.md §25.3）：先是「登入」；cloud.js 在登入過的瀏覽器記名字（shiyinCloud），有記號就換成頭像，再問 API 確認，沒登入過的訪客不連 API。
 *  同一個分頁 10 分鐘內確認過就不再問；雲端的頁面不問（cloud.js 自己會確認、被登出時刪記號） */
function headAccount(): void {
  const chip = document.querySelector<HTMLAnchorElement>('.head-account');
  const items = [...document.querySelectorAll<HTMLElement>('.head-account, .menu-account')];
  const guest = [...document.querySelectorAll<HTMLElement>('.head-signin, .menu-signin')];
  if (!chip || !items.length) return;
  let saved: { name?: string } | null = null;
  try { saved = JSON.parse(localStorage.getItem('shiyinCloud') ?? 'null'); } catch { saved = null; }
  if (!saved) return;
  const show = (name: string): void => {
    const letter = (Array.from(name.trim())[0] ?? '·').toUpperCase();
    for (const el of items) {
      el.querySelector('.avatar')!.textContent = letter;
      el.querySelector('.who')!.textContent = name;
      el.hidden = false;
    }
    for (const el of guest) el.hidden = true;
    chip.setAttribute('aria-label', (chip.dataset.label ?? '{name}').replace('{name}', name));
  };
  const hide = (): void => {
    for (const el of items) el.hidden = true;
    for (const el of guest) el.hidden = false;
  };
  show(saved.name ?? '');
  // 雲端的頁面（外框有 data-page；方案頁的 #cloud 是錨點，不算）
  if (document.querySelector('#cloud[data-page]')) return;
  const checkedKey = 'shiyinCloudChecked';
  try { if (Date.now() - Number(sessionStorage.getItem(checkedKey) ?? 0) < 10 * 60 * 1000) return; } catch { /* 記不住就每頁問 */ }
  fetch(`${chip.dataset.api}/web/v1/session`, { credentials: 'include' })
    .then((r) => r.ok ? r.json() : null)
    .then((s) => {
      if (s?.signedIn && s.user) {
        const name = s.user.name || s.user.email || '';
        show(name);
        try { localStorage.setItem('shiyinCloud', JSON.stringify({ name })); sessionStorage.setItem(checkedKey, String(Date.now())); } catch { /* 記不住就下次再問 */ }
      } else if (s) {
        hide();
        try { localStorage.removeItem('shiyinCloud'); } catch { /* 同上 */ }
      }
    })
    .catch(() => { /* 連不上 API：照記著的顯示，點進去再說 */ });
}

/** 「把下載連結傳到電腦」（§26.1）：有系統分享面板就開，沒有就複製；都不行時照原本的 mailto */
function sendLinks(): void {
  for (const link of document.querySelectorAll<HTMLAnchorElement>('a.send')) {
    const label = link.querySelector<HTMLElement>('span')!;
    const original = label.textContent ?? '';
    let timer = 0;
    link.addEventListener('click', (event) => {
      const url = link.dataset.url ?? '';
      const canShare = typeof navigator.share === 'function';
      if (!canShare && !navigator.clipboard) return;
      event.preventDefault();
      const done = canShare ? navigator.share({ title: link.dataset.title, url }) : navigator.clipboard.writeText(url).then(() => {
        label.textContent = link.dataset.copied ?? '';
        link.classList.add('done');
        clearTimeout(timer);
        timer = window.setTimeout(() => { label.textContent = original; link.classList.remove('done'); }, 2400);
      });
      done.catch((error: DOMException) => {
        // 使用者自己關掉分享面板
        if (error.name !== 'AbortError') location.href = link.href;
      });
    });
  }
}

/** 頂部公告列（docs/website.md §4.12）：可以關掉，記住關掉的是哪一版，換了版本再出現 */
function announcement(): void {
  const bar = document.querySelector<HTMLElement>('.announce');
  const close = bar?.querySelector<HTMLButtonElement>('.announce-close');
  if (!bar || !close) return;
  const key = 'shiyin-announce-closed';
  const version = bar.dataset.version ?? '';
  let closed: string | null = null;
  try { closed = localStorage.getItem(key); } catch { /* 私密瀏覽、擋掉網站資料時照樣顯示 */ }
  if (closed === version) { bar.remove(); return; }
  close.hidden = false;
  close.addEventListener('click', () => {
    try { localStorage.setItem(key, version); } catch { /* 記不住就只關這一次 */ }
    bar.remove();
  });
}

/** 頁首捲動後加一條細線、底色變實（§4.12） */
function stickyHeader(): void {
  const head = document.querySelector<HTMLElement>('.site-head');
  if (!head) return;
  const update = (): void => { head.classList.toggle('scrolled', window.scrollY > 4); };
  window.addEventListener('scroll', update, { passive: true });
  update();
}

announcement();
headMenus();
headAccount();
stickyHeader();
sendLinks();
