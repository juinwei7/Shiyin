// 介紹頁共用的動作（docs/website.md §29.1）：左右滑的圖、手機上收著的安裝步驟。沒有 JavaScript 時圖照樣滑得到、步驟都打開

{
  const still = matchMedia('(prefers-reduced-motion: reduce)').matches;

  /** 左右滑的一排圖（§29.4）：電腦上右下角兩顆箭頭，一次滑到下一張；手機直接滑 */
  function gallery(root: HTMLElement): void {
    const rail = root.querySelector<HTMLElement>('.gal-rail');
    const go = root.querySelector<HTMLElement>('.gal-go');
    if (!rail || !go) return;
    const [prev, next] = go.querySelectorAll<HTMLButtonElement>('button');
    const tiles = [...rail.querySelectorAll<HTMLElement>('.tile')];
    const starts = (): number[] => { const base = tiles[0].offsetLeft; return tiles.map((x) => x.offsetLeft - base); };
    const end = (): number => rail.scrollWidth - rail.clientWidth;
    // 到底了用 aria-disabled：用鍵盤按到底時，焦點還留在按鈕上
    const update = (): void => {
      go.hidden = end() < 8;
      prev.setAttribute('aria-disabled', String(rail.scrollLeft < 4));
      next.setAttribute('aria-disabled', String(rail.scrollLeft > end() - 4));
    };
    // 正要滑過去的位置：還在滑的時候再按，從那一張接著算
    let goal: number | null = null, settled = 0;
    const by = (dir: 1 | -1): void => {
      const at = goal ?? rail.scrollLeft, list = starts();
      const to = Math.min(end(), dir > 0 ? list.find((x) => x > at + 8) ?? end() : [...list].reverse().find((x) => x < at - 8) ?? 0);
      if (Math.abs(to - rail.scrollLeft) < 1) return;
      goal = to;
      rail.scrollTo({ left: to, behavior: still ? 'auto' : 'smooth' });
    };
    prev.addEventListener('click', () => by(-1));
    next.addEventListener('click', () => by(1));
    rail.addEventListener('scroll', () => { update(); clearTimeout(settled); settled = window.setTimeout(() => { goal = null; }, 140); }, { passive: true });
    new ResizeObserver(update).observe(rail);
    update();
    // 箭頭捲到右下角時，小精靈先躲起來（sprite.css 的 gal-on）
    new IntersectionObserver(([entry]) => { document.documentElement.classList.toggle('gal-on', entry.isIntersecting); }, { rootMargin: '-60% 0px 0px' }).observe(go);
  }

  /** 手機上「第一次打開」「系統需求」先收著；電腦上一直打開、不能收（樣子在 look.css），變寬時（手機轉成橫的）也打開 */
  function install(): void {
    const small = matchMedia('(max-width: 640px)');
    const parts = [...document.querySelectorAll<HTMLDetailsElement>('.install details')];
    const set = (): void => {
      for (const part of parts) {
        if (!small.matches) part.open = true;
        part.querySelector('summary')!.tabIndex = small.matches ? 0 : -1;
      }
    };
    if (small.matches) for (const part of parts) part.open = false;
    small.addEventListener('change', set);
    set();
  }

  /** 示範的畫面（/stage/，§10.7）沒載入時，把空的框拿掉；左右排的段落剩字那一邊，排成一欄 */
  function bare(): void {
    for (const empty of document.querySelectorAll('[data-stage]')) {
      const box = empty.closest('.gal, .half-art, .keep-art, .ent-stage');
      box?.closest('.first, .half, .keep')?.classList.add('alone');
      box?.remove();
    }
  }

  bare();
  document.querySelectorAll<HTMLElement>('.gal').forEach(gallery);
  install();
}
