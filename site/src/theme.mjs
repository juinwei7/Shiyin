// 白主題、黑主題（docs/website.md §29）：跟著瀏覽器的深淺色（prefers-color-scheme）換，沒有切換的按鈕。
// 樣式裡寫 theme(白, 黑)，建置時展開：白的留在原地，黑的接在同一條規則後面、放進 @media (prefers-color-scheme: dark)。
// 選擇器一樣、順序也一樣，所以後面的規則（窄的畫面、滑過）照樣蓋得掉。不用 CSS 的 light-dark()：2024 年以前的瀏覽器沒有，也不能放圖片。

const DARK = '@media (prefers-color-scheme: dark)';

// 從 open（左括號、左大括號的位置）找到對應的結尾；字串、註解裡的不算
function closing(css, open) {
  const pair = css[open] === '(' ? '()' : '{}';
  let depth = 0;
  for (let i = open; i < css.length; i++) {
    const ch = css[i];
    if (ch === '"' || ch === "'") { while (css[++i] !== ch) if (css[i] === '\\') i++; }
    else if (ch === '/' && css[i + 1] === '*') i = css.indexOf('*/', i) + 1;
    else if (ch === pair[0]) depth++;
    else if (ch === pair[1] && --depth === 0) return i;
  }
  throw new Error(`樣式的括號沒有關：${css.slice(open, open + 80)}`);
}

// 照最外層的分隔（逗號、分號）切開
function split(text, mark) {
  const parts = [];
  let from = 0;
  for (let i = 0; i < text.length; i++) {
    const ch = text[i];
    if (ch === '(') i = closing(text, i);
    else if (ch === '"' || ch === "'") { while (text[++i] !== ch) if (text[i] === '\\') i++; }
    else if (ch === mark) { parts.push(text.slice(from, i)); from = i + 1; }
  }
  return [...parts, text.slice(from)];
}

// 一個值裡的每個 theme(白, 黑) 換成其中一邊
function pick(value, side) {
  let out = value;
  for (let at = out.indexOf('theme('); at >= 0; at = out.indexOf('theme(')) {
    const end = closing(out, at + 5);
    const sides = split(out.slice(at + 6, end), ',');
    if (sides.length !== 2) throw new Error(`theme() 要剛好兩個值（白, 黑）：${out.slice(at, end + 1)}`);
    out = out.slice(0, at) + sides[side].trim() + out.slice(end + 1);
  }
  return out;
}

/** 展開一份樣式裡的 theme(白, 黑) */
export function themed(css) {
  let out = '';
  let from = 0;
  for (let i = 0; i < css.length; i++) {
    if (css[i] === '/' && css[i + 1] === '*') { i = css.indexOf('*/', i) + 1; continue; }
    if (css[i] !== '{') continue;
    const end = closing(css, i);
    const head = css.slice(from, i), body = css.slice(i + 1, end);
    const selector = head.replace(/\/\*[\s\S]*?\*\//g, '').trim();
    if (selector.startsWith('@') && !selector.startsWith('@font-face')) {
      // 動畫的影格裡放不進 @media：用變數（var(--…)）
      if (selector.includes('keyframes') && body.includes('theme(')) throw new Error(`@keyframes 裡不能用 theme()，改用變數：${selector}`);
      out += `${head}{${themed(body)}}`;
    } else if (body.includes('theme(')) {
      const dark = split(body.replace(/\/\*[\s\S]*?\*\//g, ''), ';').filter((line) => line.includes('theme(')).map((line) => pick(line.trim(), 1));
      out += `${head}{${pick(body, 0)}}\n${DARK} { ${selector} { ${dark.join('; ')}; } }`;
    } else {
      out += css.slice(from, end + 1);
    }
    i = end;
    from = end + 1;
  }
  return out + css.slice(from);
}
