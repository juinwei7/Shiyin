// 版本說明頁（docs/website.md §26.2）：搜尋、只列最新 10 版、依月份清單。
// 沒有 JavaScript 時全部版本都在、沒有搜尋框。
const SHOWN = 10;

const box = document.querySelector<HTMLInputElement>('.log-search');
if (box) setup(box);

function setup(box: HTMLInputElement): void {
  const articles = Array.from(document.querySelectorAll<HTMLElement>('.log article'));
  const status = document.querySelector<HTMLElement>('.log-status')!;
  const older = document.querySelector<HTMLButtonElement>('.log-older')!;
  const months = document.querySelector<HTMLElement>('.log-months');
  // 搜尋的範圍：版本號、小標、每一條（不含日期和下載連結）
  const parts = (article: HTMLElement) => Array.from(article.querySelectorAll<HTMLElement>('h2, h3, li'));
  const indexOfHash = () => articles.findIndex((a) => `#${a.id}` === location.hash);
  // 網址指到收起來的版本時（app、公告列連過來的）全部展開
  let expanded = articles.length <= SHOWN || indexOfHash() >= SHOWN;

  const unmark = (): void => {
    for (const mark of Array.from(document.querySelectorAll<HTMLElement>('.log mark'))) {
      const parent = mark.parentNode!;
      mark.replaceWith(mark.textContent ?? '');
      parent.normalize();
    }
  };

  const mark = (element: HTMLElement, query: string): void => {
    const walker = document.createTreeWalker(element, NodeFilter.SHOW_TEXT);
    const nodes: Text[] = [];
    while (walker.nextNode()) nodes.push(walker.currentNode as Text);
    for (let node of nodes) {
      let at = node.data.toLowerCase().indexOf(query);
      while (at >= 0) {
        const hit = node.splitText(at);
        node = hit.splitText(query.length);
        const wrap = document.createElement('mark');
        hit.replaceWith(wrap);
        wrap.append(hit);
        at = node.data.toLowerCase().indexOf(query);
      }
    }
  };

  const update = (): void => {
    const query = box.value.trim().toLowerCase();
    unmark();
    let found = 0;
    articles.forEach((article, i) => {
      if (!query) {
        article.hidden = !expanded && i >= SHOWN;
        return;
      }
      const hits = parts(article).filter((p) => (p.textContent ?? '').toLowerCase().includes(query));
      article.hidden = hits.length === 0;
      if (hits.length) found += 1;
      for (const hit of hits) mark(hit, query);
    });
    const template = found ? box.dataset.found! : box.dataset.none!;
    // 先換數字、再用函式換使用者打的字：字裡有 $、{n} 也照原樣
    status.textContent = query ? template.replace('{n}', String(found)).replace('{q}', () => box.value.trim()) : '';
    older.hidden = Boolean(query) || expanded;
    if (months) months.classList.toggle('off', Boolean(query));
  };

  const expand = (): void => {
    expanded = true;
    update();
  };

  older.textContent = older.dataset.label!.replace('{n}', String(articles.length - SHOWN));
  older.addEventListener('click', () => {
    expand();
    articles[SHOWN]?.querySelector<HTMLAnchorElement>('a')?.focus({ preventScroll: true });
  });
  box.hidden = false;
  box.addEventListener('input', update);
  // 月份清單、頁內連結指到收起來的版本：先展開，瀏覽器再捲過去
  document.addEventListener('click', (event) => {
    const link = (event.target as Element).closest<HTMLAnchorElement>('a[href^="#v"]');
    if (!link) return;
    const target = articles.find((a) => `#${a.id}` === link.getAttribute('href'));
    if (target?.hidden) { box.value = ''; expand(); }
  });
  window.addEventListener('hashchange', () => {
    const i = indexOfHash();
    if (i >= 0 && articles[i].hidden) {
      box.value = '';
      expand();
      articles[i].scrollIntoView();
    }
  });
  update();
}
