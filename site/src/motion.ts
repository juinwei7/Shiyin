// 官網的動畫（docs/website.md §4.7）：首屏依序出現、捲到才淡入、數字從 0 跑到實際的值。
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

function start(): void {
  if (reduceMotion || !('IntersectionObserver' in window)) return;
  document.documentElement.classList.add('motion');
  heroEntrance();
  revealOnScroll(document.querySelectorAll('[data-reveal]'));
  // 首屏的數字在畫面上就開始跑；下面的（點星、下載次數）捲到才跑
  revealOnScroll(document.querySelectorAll('[data-count]'), (el) => countUp(el as HTMLElement));
}

start();
