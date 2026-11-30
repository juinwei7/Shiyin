// 官網的動畫（docs/website.md §4.7）：首屏依序出現、捲到才淡入、數字從 0 跑到實際的值；右邊的進度條（§4.9）。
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

function start(): void {
  progressRail();
  if (reduceMotion || !('IntersectionObserver' in window)) return;
  document.documentElement.classList.add('motion');
  heroEntrance();
  revealOnScroll(document.querySelectorAll('[data-reveal]'));
  // 首屏的數字在畫面上就開始跑；下面的（點星、下載次數）捲到才跑
  revealOnScroll(document.querySelectorAll('[data-count]'), (el) => countUp(el as HTMLElement));
}

start();
