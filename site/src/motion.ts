// 官網的動畫（docs/website.md §4.7）：首屏依序出現、捲到才淡入、數字從 0 跑到實際的值；右邊的進度條（§4.9）、功能段落的小動畫（§4.10）。
// 建置時用 Node 的 stripTypeScriptTypes 只拿掉型別（不轉語法），所以只寫瀏覽器都支援的語法，不用 enum、namespace。
// 沒有 JavaScript、或系統打開「減少動態效果」時什麼都不做：內容照樣都看得到（要動的元素由這支腳本先藏起來再顯示）

const reduceMotion: boolean = window.matchMedia('(prefers-reduced-motion: reduce)').matches;

/** 進到畫面時加上 `in`，只做一次 */
function revealOnScroll(elements: Iterable<Element>, onShow?: (el: Element) => void): void {
  const observer = new IntersectionObserver((entries) => {
    for (const entry of entries) {
      if (!entry.isIntersecting) continue;
      entry.target.classList.add('in');
      onShow?.(entry.target);
      observer.unobserve(entry.target);
    }
  }, { rootMargin: '0px 0px -12% 0px', threshold: 0.08 });
  for (const el of elements) observer.observe(el);
}

/** 首屏：標題、說明、按鈕依序淡入；示範視窗（Windows 版是截圖）從下方浮上來 */
function heroEntrance(): void {
  const parts = document.querySelectorAll<HTMLElement>('.intro > *, .hero > .demo, .hero > figure');
  parts.forEach((el, index) => {
    el.style.setProperty('--delay', `${index * 70}ms`);
    el.classList.add('rise');
  });
  // 先讓瀏覽器畫出藏起來的樣子，下一格再加 in，轉場才看得到
  requestAnimationFrame(() => requestAnimationFrame(() => parts.forEach((el) => el.classList.add('in'))));
}

/** 數字從 0 跑到 data-count 的值（先快後慢），格式照這一頁的語言加千分位 */
function countUp(el: HTMLElement): void {
  const target = Number(el.dataset.count);
  if (!Number.isFinite(target) || target <= 0) return;
  const format = new Intl.NumberFormat(document.documentElement.lang || undefined);
  // 先用最後的數字量好寬度固定住，跑的時候按鈕、那一行不會跟著變寬變窄
  el.style.display = 'inline-block';
  el.style.minWidth = `${el.getBoundingClientRect().width}px`;
  el.style.textAlign = 'right';
  const duration = 1000;
  const start = performance.now();
  const step = (now: number): void => {
    const t = Math.min(1, (now - start) / duration);
    const eased = 1 - Math.pow(1 - t, 3);
    el.textContent = format.format(Math.round(target * eased));
    if (t < 1) requestAnimationFrame(step);
  };
  el.textContent = format.format(0);
  requestAnimationFrame(step);
}

/** 右邊的進度條（docs/website.md §4.9）：每一段一個點，捲到哪裡填到哪裡；滑過列出每一段的標題，點了捲過去 */
function progressRail(): void {
  const headings = [...document.querySelectorAll<HTMLElement>('main .intro h1, main .split-hero h1, main section h2')];
  const targets = headings.map((h) => ({ label: (h.textContent ?? '').trim(), el: (h.closest('.hero, section') ?? h) as HTMLElement }));
  if (targets.length < 3) return;
  const lang = document.documentElement.lang;
  const rail = document.createElement('nav');
  rail.className = 'rail';
  rail.setAttribute('aria-label', lang.startsWith('en') ? 'Sections on this page' : lang.startsWith('ja') ? 'このページのセクション' : '這一頁的段落');
  const track = document.createElement('div');
  track.className = 'rail-track';
  const fill = document.createElement('div');
  fill.className = 'rail-fill';
  rail.append(track, fill);
  const last = targets.length - 1;
  const buttons = targets.map((target, index) => {
    const button = document.createElement('button');
    button.type = 'button';
    button.style.top = `${(index / last) * 100}%`;
    const dot = document.createElement('i');
    const label = document.createElement('span');
    label.textContent = target.label;
    button.append(dot, label);
    button.addEventListener('click', () => {
      const behavior: ScrollBehavior = reduceMotion ? 'auto' : 'smooth';
      if (index === 0) window.scrollTo({ top: 0, behavior });
      else target.el.scrollIntoView({ behavior, block: 'start' });
    });
    rail.append(button);
    return button;
  });
  document.body.append(rail);

  // 每一段在捲到哪裡時算「到了」：段落的頂端到畫面上方 30% 的位置
  let triggers: number[] = [];
  let maxScroll = 1;
  const update = (): void => {
    const y = window.scrollY;
    let current = 0;
    while (current < last && triggers[current + 1] <= y) current++;
    let position = 1;
    if (current < last && y < maxScroll - 1) {
      const span = triggers[current + 1] - triggers[current];
      position = (current + (span > 0 ? (y - triggers[current]) / span : 1)) / last;
    }
    fill.style.height = `${Math.min(1, Math.max(0, position)) * 100}%`;
    if (y >= maxScroll - 1) current = last;
    buttons.forEach((button, index) => {
      button.classList.toggle('passed', index < current);
      button.classList.toggle('current', index === current);
      if (index === current) button.setAttribute('aria-current', 'step');
      else button.removeAttribute('aria-current');
    });
  };
  const measure = (): void => {
    maxScroll = Math.max(1, document.documentElement.scrollHeight - window.innerHeight);
    let previous = 0;
    triggers = targets.map((target, index) => {
      const top = target.el.getBoundingClientRect().top + window.scrollY - window.innerHeight * 0.3;
      previous = index === 0 ? 0 : Math.max(previous, Math.min(maxScroll, Math.max(0, top)));
      return previous;
    });
    rail.style.setProperty('--rail-h', `${Math.min(window.innerHeight * 0.56, last * 44)}px`);
    update();
  };
  let frame = 0;
  window.addEventListener('scroll', () => {
    if (!frame) frame = requestAnimationFrame(() => { frame = 0; update(); });
  }, { passive: true });
  window.addEventListener('resize', measure);
  // 圖片載入、點開常見問題時頁面會變長
  new ResizeObserver(measure).observe(document.body);
  measure();
}

/** 功能段落的小動畫（docs/website.md §4.10）：HTML 是最後一格，這裡先倒回開頭再照 data 屬性演一次（屬性的意思見 scenes.mjs） */
class Scene {
  private timers: number[] = [];
  private generation = 0;
  private k = 1;
  private readonly root: HTMLElement;
  private readonly replay: HTMLButtonElement | null;
  private readonly stage: HTMLElement;
  // 換字、打字的元素原本的子節點（裡面可能有 <mark>，演完要放回去）
  private readonly original = new Map<HTMLElement, Node[]>();

  constructor(root: HTMLElement, replay: HTMLButtonElement | null) {
    this.root = root;
    this.replay = replay;
    this.stage = root.querySelector<HTMLElement>('.scene-stage')!;
    for (const el of this.all('[data-type], [data-from]')) this.original.set(el, [...el.childNodes]);
    replay?.addEventListener('click', () => this.play());
    // 照欄寬縮放：舞台固定 480 寬，最多放大到 1.3 倍。手機上整個縮小字會小到讀不到（§26.1）：
    // 放不下 480 的 0.8 倍時舞台改成跟可用寬度一樣寬（290～340，scenes.css 的 .compact），字維持原本大小
    const fit = (): void => {
      const style = getComputedStyle(root);
      const width = root.clientWidth - parseFloat(style.paddingLeft) - parseFloat(style.paddingRight);
      const compact = width < 480 * 0.8;
      root.classList.toggle('compact', compact);
      const stage = compact ? Math.max(290, Math.min(340, width)) : 480;
      this.k = Math.min(1.3, width / stage);
      root.style.setProperty('--k', String(this.k));
      root.style.setProperty('--stage', `${stage}px`);
    };
    new ResizeObserver(fit).observe(root);
    fit();
  }

  private all(selector: string): HTMLElement[] {
    return [...this.stage.querySelectorAll<HTMLElement>(selector)];
  }

  private at(ms: number, action: () => void): void {
    this.timers.push(window.setTimeout(action, ms));
  }

  /** data-cls 的每一步：[加或拿掉, class, 毫秒] */
  private static steps(el: HTMLElement): Array<[boolean, string, number]> {
    return (el.dataset.cls ?? '').split(/\s+/).filter(Boolean).map((step): [boolean, string, number] => {
      const [name, ms] = step.slice(1).split('@');
      return [step[0] === '+', name, Number(ms)];
    });
  }

  /** 錨點的位置（舞台座標）：「名稱」是那個元素的中心，「名稱+dx,dy」再加位移 */
  private point(spec: string): [number, number] {
    const [name, offset] = spec.split('+');
    const [dx, dy] = (offset ?? '0,0').split(',').map(Number);
    const anchor = this.stage.querySelector<HTMLElement>(`[data-anchor="${name}"]`);
    if (!anchor) return [dx, dy];
    const box = anchor.getBoundingClientRect(), stage = this.stage.getBoundingClientRect();
    return [(box.left - stage.left + box.width / 2) / this.k + dx, (box.top - stage.top + box.height / 2) / this.k + dy];
  }

  private static format(n: number, format: string): string {
    const v = Math.round(n);
    return format === 'time' ? `${String(Math.floor(v / 60)).padStart(2, '0')}:${String(v % 60).padStart(2, '0')}` : String(v);
  }

  /** 倒回第一格 */
  private reset(): void {
    for (const id of this.timers) clearTimeout(id);
    this.timers = [];
    this.generation++;
    this.root.classList.remove('done');
    for (const el of this.all('[data-at]')) el.classList.remove('on');
    for (const el of this.all('[data-off]')) el.classList.remove('off');
    for (const el of this.all('[data-type], [data-from]')) {
      el.classList.remove('swapped', 'typing');
      el.replaceChildren(el.hasAttribute('data-type') ? '' : el.dataset.from ?? '');
      el.classList.add('was');
    }
    // class 從最後一格倒著還原
    for (const el of this.all('[data-cls]')) {
      for (const [add, name] of Scene.steps(el).sort((a, b) => b[2] - a[2])) el.classList.toggle(name, !add);
    }
    for (const el of this.all('[data-tick]')) {
      const [from, , , , format] = el.dataset.tick!.split(',');
      el.textContent = Scene.format(Number(from), format);
    }
  }

  play(): void {
    this.reset();
    if (this.replay) this.replay.hidden = true;
    this.root.classList.add('playing');
    // 路徑的第一點要在版面倒回開頭之後才量得準
    for (const el of this.all('[data-path]')) {
      const [x, y] = this.point(el.dataset.path!.split(/\s+/)[0].split('@')[0]);
      el.style.transition = 'none';
      el.style.transform = `translate(${x}px, ${y}px)`;
    }
    void this.root.offsetWidth;
    const generation = this.generation;
    let end = 0;
    const later = (ms: number, action: () => void): void => { end = Math.max(end, ms); this.at(ms, action); };
    for (const el of this.all('[data-at]')) later(Number(el.dataset.at), () => el.classList.add('on'));
    for (const el of this.all('[data-off]')) later(Number(el.dataset.off), () => el.classList.add('off'));
    for (const el of this.all('[data-cls]')) {
      for (const [add, name, ms] of Scene.steps(el)) later(ms, () => el.classList.toggle(name, add));
    }
    // 換字：換回原本的子節點、閃一下
    const restore = (el: HTMLElement): void => {
      el.replaceChildren(...this.original.get(el)!);
      el.classList.remove('was', 'typing');
    };
    for (const el of this.all('[data-from]')) {
      if (el.hasAttribute('data-type')) continue;
      later(Number(el.dataset.swapAt), () => { restore(el); el.classList.add('swapped'); });
    }
    // 打字：打暫定的字（有 data-from 就打舊字），打完變定稿；有 data-from 的到 swap-at 才換
    for (const el of this.all('[data-type]')) {
      const text = el.dataset.from ?? this.original.get(el)!.map((n) => n.textContent).join('');
      const start = Number(el.dataset.at), dur = Number(el.dataset.dur ?? 1200);
      const chars = [...text];
      later(start, () => el.classList.add('typing'));
      chars.forEach((_, i) => this.at(start + (dur * (i + 1)) / chars.length, () => { el.textContent = chars.slice(0, i + 1).join(''); }));
      if (el.dataset.from) later(Number(el.dataset.swapAt), () => { restore(el); el.classList.add('swapped'); });
      else later(start + dur + 250, () => restore(el));
    }
    for (const el of this.all('[data-tick]')) {
      const [from, to, t0, t1, format] = el.dataset.tick!.split(',');
      const a = Number(from), b = Number(to), start = Number(t0), stop = Number(t1);
      later(start, () => {
        const begin = performance.now();
        const step = (now: number): void => {
          if (generation !== this.generation) return;
          const t = Math.min(1, (now - begin) / (stop - start));
          el.textContent = Scene.format(a + (b - a) * t, format);
          if (t < 1) requestAnimationFrame(step);
        };
        requestAnimationFrame(step);
      });
    }
    // 移動：從上一點到這一點，用兩點之間的時間滑過去
    for (const el of this.all('[data-path]')) {
      const points = el.dataset.path!.split(/\s+/).map((p) => { const [spec, ms] = p.split('@'); return { spec, ms: Number(ms) }; });
      points.forEach((p, i) => {
        if (i === 0) return;
        const prev = points[i - 1];
        later(prev.ms, () => {
          const [x, y] = this.point(p.spec);
          el.style.transition = `transform ${p.ms - prev.ms}ms cubic-bezier(.45, .05, .25, 1)`;
          el.style.transform = `translate(${x}px, ${y}px)`;
        });
      });
    }
    this.at(end + 600, () => {
      this.root.classList.add('done');
      if (this.replay) this.replay.hidden = false;
    });
  }
}

/** 照欄寬縮放（減少動態效果時也要）；可以動的時候，捲到畫面裡（露出四成）才播，每個動畫播一次，之後用「重播」 */
function scenes(): void {
  const players = new Map<Element, Scene>();
  for (const wrap of document.querySelectorAll<HTMLElement>('.scene-wrap')) {
    const root = wrap.querySelector<HTMLElement>('.scene')!;
    players.set(root, new Scene(root, wrap.querySelector<HTMLButtonElement>('.scene-replay')));
  }
  if (!players.size || reduceMotion || !('IntersectionObserver' in window)) return;
  const observer = new IntersectionObserver((entries) => {
    for (const entry of entries) {
      if (!entry.isIntersecting) continue;
      observer.unobserve(entry.target);
      players.get(entry.target)?.play();
    }
  }, { threshold: 0.4 });
  for (const root of players.keys()) observer.observe(root);
}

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

function start(): void {
  announcement();
  headMenus();
  headAccount();
  stickyHeader();
  sendLinks();
  // 進度條只放在首頁、Windows 頁、企業版這種一段一段的頁面
  if (document.querySelector('.hero, .split-hero')) progressRail();
  scenes();
  if (reduceMotion || !('IntersectionObserver' in window)) return;
  document.documentElement.classList.add('motion');
  heroEntrance();
  revealOnScroll(document.querySelectorAll('[data-reveal]'));
  // 首屏的數字在畫面上就開始跑；下面的（點星、下載次數）捲到才跑
  revealOnScroll(document.querySelectorAll('[data-count]'), (el) => countUp(el as HTMLElement));
}

start();
