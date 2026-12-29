// 指南的搜尋（docs/website.md §19）：索引是另一個檔案 /docs-index-<語言>.js（§30.1），放在這支前面，
// 打字就列出符合的頁面和小標題，↑↓ 選、Enter 或點了過去、Esc 清掉。沒有 JavaScript 時搜尋框藏著。
// 建置時用 Node 的 stripTypeScriptTypes 只拿掉型別，所以只寫瀏覽器都支援的語法。

// 一列：[標題, 網址, 主題, 一句話, [[小標題, 錨點]], 內文]
type Row = [string, string, string, string, Array<[string, string]>, string];

interface Hit {
  row: Row;
  score: number;
  heading: [string, string] | null;
}

const MAX = 8;

function loadIndex(): Row[] {
  return (window as unknown as { DOCS_INDEX?: Row[] }).DOCS_INDEX ?? [];
}

/** 手機的下拉跟電腦的側欄是同一份目錄（§30.1）：網頁裡只有側欄那一份，這裡複製過去 */
function copyMenu(): void {
  const from = document.querySelector('.docs-panel .docs-topics');
  const to = document.querySelector('.docs-menu .docs-topics[data-copy]');
  if (from && to) to.innerHTML = from.innerHTML;
}

const escapeHtml = (s: string): string => s.replace(/&/g, '&amp;').replace(/</g, '&lt;').replace(/>/g, '&gt;').replace(/"/g, '&quot;');

/** 每個詞都要出現；標題最重要，再來小標題、一句話、內文 */
function search(rows: Row[], query: string): Hit[] {
  const terms = query.toLowerCase().split(/\s+/).filter(Boolean);
  if (!terms.length) return [];
  const hits: Hit[] = [];
  for (const row of rows) {
    const [title, , topic, desc, headings, text] = row;
    const all = [title, topic, desc, headings.map((h) => h[0]).join(' '), text].join(' ').toLowerCase();
    if (!terms.every((t) => all.includes(t))) continue;
    let score = 0;
    let heading: [string, string] | null = null;
    for (const t of terms) {
      if (title.toLowerCase().includes(t)) score += 10;
      const h = headings.find((x) => x[0].toLowerCase().includes(t));
      if (h) { score += 5; heading ??= h; }
      if (desc.toLowerCase().includes(t)) score += 3;
      if (text.toLowerCase().includes(t)) score += 1;
    }
    hits.push({ row, score, heading });
  }
  return hits.sort((a, b) => b.score - a.score).slice(0, MAX);
}

/** 把詞標出來：所有的詞一次找完（長的先），一段一段跳脫，不會插進 HTML */
function mark(text: string, terms: string[]): string {
  const any = [...terms].sort((a, b) => b.length - a.length).map((t) => t.replace(/[.*+?^${}()|[\]\\]/g, '\\$&')).join('|');
  if (!any) return escapeHtml(text);
  return text.split(new RegExp(`(${any})`, 'gi')).map((part, i) => i % 2 ? `<mark>${escapeHtml(part)}</mark>` : escapeHtml(part)).join('');
}

/** 摘要：一句話裡有詞就用一句話，不然從內文第一個詞前後各截一段 */
function snippet(row: Row, terms: string[]): string {
  const [, , , desc, , text] = row;
  const lower = desc.toLowerCase();
  if (terms.some((t) => lower.includes(t)) || !text) return desc;
  const at = Math.min(...terms.map((t) => text.toLowerCase().indexOf(t)).filter((i) => i >= 0));
  if (!Number.isFinite(at)) return desc;
  let start = Math.max(0, at - 30);
  // 英文從單字開頭截（前面 15 個字以內有空白就從空白後面開始）
  const space = text.indexOf(' ', start);
  if (start > 0 && space >= 0 && space < at && space - start < 15) start = space + 1;
  return `${start > 0 ? '…' : ''}${text.slice(start, at + 60)}…`;
}

function setup(box: HTMLElement, rows: Row[]): void {
  const input = box.querySelector<HTMLInputElement>('input')!;
  const results = box.querySelector<HTMLElement>('.docs-results')!;
  const panel = box.closest('.docs-panel, .docs-menu-body');
  let hits: Hit[] = [];
  let active = -1;
  box.hidden = false;

  const href = (hit: Hit): string => `${hit.row[1]}${hit.heading ? `#${hit.heading[1]}` : ''}`;
  const highlight = (): void => {
    results.querySelectorAll('a').forEach((a, i) => {
      a.classList.toggle('active', i === active);
      a.setAttribute('aria-selected', String(i === active));
    });
  };
  const render = (): void => {
    const query = input.value.trim();
    const terms = query.toLowerCase().split(/\s+/).filter(Boolean);
    hits = search(rows, query);
    active = hits.length ? 0 : -1;
    box.classList.toggle('active', Boolean(query));
    panel?.classList.toggle('searching', Boolean(query));
    if (!query) { results.innerHTML = ''; return; }
    if (!hits.length) { results.innerHTML = `<p class="docs-empty">${escapeHtml(box.dataset.empty ?? '')}</p>`; return; }
    results.innerHTML = hits.map((hit) => {
      const [title, , topic] = hit.row;
      const where = [topic, hit.heading?.[0]].filter(Boolean).join(' / ');
      return `<a href="${escapeHtml(href(hit))}" role="option"><strong>${mark(title, terms)}</strong>${where ? `<span>${mark(where, terms)}</span>` : ''}<small>${mark(snippet(hit.row, terms), terms)}</small></a>`;
    }).join('');
    highlight();
  };

  input.addEventListener('input', render);
  input.addEventListener('keydown', (event) => {
    // 輸入法選字的 Enter、上下鍵不是在選搜尋結果（229：Safari 選完字的那一下）
    if (event.isComposing || event.keyCode === 229) return;
    if (event.key === 'ArrowDown' || event.key === 'ArrowUp') {
      if (!hits.length) return;
      event.preventDefault();
      active = (active + (event.key === 'ArrowDown' ? 1 : -1) + hits.length) % hits.length;
      highlight();
      results.querySelectorAll('a')[active]?.scrollIntoView({ block: 'nearest' });
    } else if (event.key === 'Enter') {
      if (active >= 0 && hits[active]) { event.preventDefault(); window.location.href = href(hits[active]); }
    } else if (event.key === 'Escape') {
      if (input.value) { event.preventDefault(); input.value = ''; render(); }
    }
  });
}

function start(): void {
  copyMenu();
  const boxes = document.querySelectorAll<HTMLElement>('.docs-search');
  if (!boxes.length) return;
  const rows = loadIndex();
  if (!rows.length) return;
  boxes.forEach((box) => setup(box, rows));
}

start();
