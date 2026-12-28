// 躲在右邊的小精靈（docs/website.md §28）：捲過半個畫面後從畫面右邊探頭，點了跳出來、打開對話框，給一組兌換碼。
// build.mjs 在前面接上 GIFT（碼、三種語言的字）和 STYLE（sprite.css），整份包在一個函式裡；建置時雲端說這個碼還能兌才有這支 script。
// 這裡不連 API（沒登入過的訪客不連，§25.3）：碼還能不能兌，兌換頁會再檢查一次

type GiftText = { label: string; title: string; desc: string; copy: string; copied: string; claim: string; until: string; meta: string; close: string; href: string };
declare const GIFT: { code: string; endsAt: string | null; text: Record<string, GiftText> };
declare const STYLE: string;

// 青瓷的連帽、奶油色的臉；頭上的聲波跟 app 的圖示一樣，金色那根偏右。平常、嚇一跳、開心的眼睛和嘴巴都在，照 data-mood 換
const ART = `<svg class="sprite-art" viewBox="8 2 104 112" aria-hidden="true">
<defs>
<linearGradient id="sprite-hood" x1="0" y1="0" x2="0" y2="1"><stop offset="0" stop-color="#6BB7A4"/><stop offset="1" stop-color="#2F7566"/></linearGradient>
<linearGradient id="sprite-gold" x1="0" y1="0" x2="0" y2="1"><stop offset="0" stop-color="#F8D775"/><stop offset="1" stop-color="#E3AA3C"/></linearGradient>
<linearGradient id="sprite-face" x1="0" y1="0" x2="0" y2="1"><stop offset="0" stop-color="#FFFDF7"/><stop offset="1" stop-color="#F3EEDF"/></linearGradient>
</defs>
${[[35, 27, 18], [45, 17, 28], [55.5, 24, 20], [66, 8, 36], [76.5, 22, 22]].map(([x, y, h], i) => `<rect class="sprite-bar" style="--i:${i}" x="${x}" y="${y}" width="6.4" height="${h}" rx="3.2" fill="${i === 3 ? 'url(#sprite-gold)' : '#43907E'}"/>`).join('')}
<g fill="#2A6A5C"><ellipse cx="46" cy="106" rx="9.5" ry="5"/><ellipse cx="74" cy="106" rx="9.5" ry="5"/></g>
<path d="M20.5 78C20.5 50 37 33 60 33S99.5 50 99.5 78C99.5 97.5 86 106 60 106S20.5 97.5 20.5 78Z" fill="url(#sprite-hood)"/>
<path d="M33.5 52C37 46 42.5 41.8 49 39.8" fill="none" stroke="#fff" stroke-width="3.6" stroke-linecap="round" opacity=".32"/>
<path d="M29.5 79C29.5 62.5 43 55 60 55S90.5 62.5 90.5 79C90.5 93 79 99.5 60 99.5S29.5 93 29.5 79Z" fill="url(#sprite-face)"/>
<g fill="#43907E"><g class="sprite-hand"><ellipse cx="20" cy="85" rx="6" ry="8.5" transform="rotate(20 20 85)"/></g><ellipse cx="100" cy="85" rx="6" ry="8.5" transform="rotate(-20 100 85)"/></g>
<g fill="#FF9C94" opacity=".72"><ellipse cx="38.5" cy="84.5" rx="5.6" ry="3.5"/><ellipse cx="81.5" cy="84.5" rx="5.6" ry="3.5"/></g>
<g class="sprite-eyes">${[48, 72].map((x) => `<g class="sprite-eye"><ellipse cx="${x}" cy="74.5" rx="4.9" ry="6.2" fill="#10231E"/><circle cx="${x - 1.7}" cy="72" r="1.9" fill="#fff"/><circle cx="${x + 2}" cy="77" r=".9" fill="#fff" opacity=".8"/></g>`).join('')}</g>
<path class="sprite-smile" d="M56 82.6Q60 86.6 64 82.6" fill="none" stroke="#10231E" stroke-width="2.3" stroke-linecap="round"/>
<ellipse class="sprite-gasp" cx="60" cy="85.6" rx="3" ry="3.7" fill="#7A2E2A"/>
<g class="sprite-joy"><path d="M42.5 76.5Q48 69.5 53.5 76.5M66.5 76.5Q72 69.5 77.5 76.5" fill="none" stroke="#10231E" stroke-width="3" stroke-linecap="round"/><path d="M53.4 81Q60 79.6 66.6 81Q65.8 90.4 60 90.4T53.4 81Z" fill="#7A2E2A"/><path d="M55.8 87Q60 83.8 64.2 87Q62.8 90.4 60 90.4T55.8 87Z" fill="#F28B82"/></g>
</svg>`;

const lang = document.documentElement.lang;
const T = GIFT.text[lang.startsWith('en') ? 'en' : lang.startsWith('ja') ? 'ja' : 'zh'];

/** 過了截止時間、在這個瀏覽器領過或領不到的（兌換頁記的，cloud.ts 的 codeDone）：不出來 */
function wanted(): boolean {
  if (GIFT.endsAt && Date.now() > Date.parse(GIFT.endsAt)) return false;
  try { return localStorage.getItem('shiyin-code-' + GIFT.code) === null; } catch { return true; }
}

/** 捲過半個畫面才出來：第一屏留給產品。短到不太需要捲的頁面照能捲的一半算，不能捲的一打開就在 */
function waitForScroll(show: () => void): void {
  const due = (): boolean => window.scrollY >= Math.min(window.innerHeight, document.documentElement.scrollHeight - window.innerHeight) / 2;
  if (due()) { show(); return; }
  const onScroll = (): void => {
    if (!due()) return;
    window.removeEventListener('scroll', onScroll);
    if (wanted()) show();
  };
  window.addEventListener('scroll', onScroll, { passive: true });
}

/** 截止的時間：跟兌換頁同樣的寫法、看的人的時區 */
function until(): string {
  if (!GIFT.endsAt) return '';
  const d = new Date(GIFT.endsAt);
  const two = (n: number): string => String(n).padStart(2, '0');
  return T.until.replace('{date}', `${d.getFullYear()}-${two(d.getMonth() + 1)}-${two(d.getDate())} ${two(d.getHours())}:${two(d.getMinutes())}`);
}

function show(): void {
  const style = document.createElement('style');
  style.textContent = STYLE;
  document.head.append(style);

  const sprite = document.createElement('aside');
  sprite.className = 'sprite';
  sprite.dataset.state = 'away';
  sprite.innerHTML = `<div class="sprite-slot"><button type="button" class="sprite-body" aria-haspopup="dialog" aria-expanded="false" aria-controls="sprite-bubble" aria-label="${T.label}">${ART}</button>
<div class="sprite-burst" aria-hidden="true">${'<i></i>'.repeat(9)}</div></div>
<div class="sprite-bubble" id="sprite-bubble" role="dialog" aria-labelledby="sprite-title" tabindex="-1">
<button type="button" class="sprite-close" aria-label="${T.close}"><svg viewBox="0 0 14 14" fill="none" stroke="currentColor" stroke-width="1.7" stroke-linecap="round" aria-hidden="true"><path d="M2.5 2.5l9 9M11.5 2.5l-9 9"/></svg></button>
<p class="sprite-title" id="sprite-title">${T.title}</p>
<p class="sprite-desc">${T.desc}</p>
<div class="sprite-code"><code>${GIFT.code}</code><button type="button" class="sprite-copy"><span class="copy">${T.copy}</span><span class="copied"><svg viewBox="0 0 16 16" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true"><path d="M3.5 8.4l3 3 6-6.6"/></svg>${T.copied}</span></button></div>
<a class="sprite-claim" href="${T.href}">${T.claim}</a>
<p class="sprite-meta">${[until(), T.meta].filter(Boolean).join('<br>')}</p>
<p class="sprite-live" role="status"></p>
</div>`;
  document.body.append(sprite);
  const body = sprite.querySelector<HTMLButtonElement>('.sprite-body')!;
  const bubble = sprite.querySelector<HTMLElement>('.sprite-bubble')!;
  let timer = 0;

  const open = (): void => {
    clearTimeout(timer);
    delete sprite.dataset.act;
    sprite.dataset.state = 'found';
    // 先嚇一跳，再笑
    sprite.dataset.mood = 'gasp';
    timer = window.setTimeout(() => { sprite.dataset.mood = 'joy'; }, 320);
    body.setAttribute('aria-expanded', 'true');
    bubble.focus({ preventScroll: true });
  };
  const close = (refocus: boolean): void => {
    clearTimeout(timer);
    sprite.dataset.state = 'peek';
    delete sprite.dataset.mood;
    sprite.classList.remove('cheer');
    body.setAttribute('aria-expanded', 'false');
    if (refocus) body.focus({ preventScroll: true });
  };
  const found = (): boolean => sprite.dataset.state === 'found';
  // 不該再送的時候拿掉：領到之後按「上一頁」回來（瀏覽器直接拿出原本那一頁，script 不重跑）、別的分頁領到了、頁面開著過了截止時間
  const leave = (): void => { if (!wanted()) { sprite.dataset.state = 'away'; sprite.remove(); } };
  window.addEventListener('pageshow', leave);
  window.addEventListener('storage', leave);
  document.addEventListener('visibilitychange', leave);

  body.addEventListener('click', () => {
    leave();
    if (!sprite.isConnected) return;
    if (found()) close(true); else open();
  });
  sprite.querySelector('.sprite-close')!.addEventListener('click', () => close(true));
  document.addEventListener('keydown', (event) => { if (event.key === 'Escape' && found()) close(true); });
  document.addEventListener('pointerdown', (event) => { if (found() && !sprite.contains(event.target as Node)) close(false); });
  copyButton(sprite);
  lookAtPointer(sprite, body);
  idle(sprite);

  // 先讓瀏覽器畫出藏在畫面外的樣子，下一格再探頭，才看得到滑出來
  requestAnimationFrame(() => requestAnimationFrame(() => { if (!found()) sprite.dataset.state = 'peek'; }));
}

/** 「複製」：成功時按鈕換成「已複製」、小精靈跳一下；不給用剪貼簿的（有些 app 的內建瀏覽器）把碼選起來，自己按複製 */
function copyButton(sprite: HTMLElement): void {
  const button = sprite.querySelector<HTMLButtonElement>('.sprite-copy')!;
  const live = sprite.querySelector<HTMLElement>('.sprite-live')!;
  let timer = 0;
  const done = (): void => {
    clearTimeout(timer);
    button.classList.add('done');
    sprite.classList.add('cheer');
    live.textContent = T.copied;
    timer = window.setTimeout(() => {
      button.classList.remove('done');
      sprite.classList.remove('cheer');
      live.textContent = '';
    }, 2200);
  };
  const select = (): void => { getSelection()?.selectAllChildren(sprite.querySelector('code')!); };
  button.addEventListener('click', () => {
    if (navigator.clipboard) navigator.clipboard.writeText(GIFT.code).then(done, select);
    else select();
  });
}

/** 有滑鼠的電腦：探頭的時候眼睛跟著游標看。身體是斜的，畫面上的方向要轉成它自己的方向 */
function lookAtPointer(sprite: HTMLElement, body: HTMLElement): void {
  const tilt = 55 * Math.PI / 180;
  let frame = 0;
  window.addEventListener('pointermove', (event) => {
    if (frame || event.pointerType !== 'mouse' || sprite.dataset.state !== 'peek') return;
    frame = requestAnimationFrame(() => {
      frame = 0;
      const box = body.getBoundingClientRect();
      const dx = event.clientX - box.left - box.width / 2;
      const dy = event.clientY - box.top - box.height / 2;
      const far = Math.max(140, Math.hypot(dx, dy));
      sprite.style.setProperty('--look-x', ((Math.cos(tilt) * dx - Math.sin(tilt) * dy) / far).toFixed(2));
      sprite.style.setProperty('--look-y', ((Math.sin(tilt) * dx + Math.cos(tilt) * dy) / far).toFixed(2));
    });
  }, { passive: true });
}

/** 探頭的時候每隔幾秒做一個小動作（眨眼、聲波動一下、多探出來一點），做完就停：動畫不一直跑，不耗電。減少動態效果時不做 */
function idle(sprite: HTMLElement): void {
  if (matchMedia('(prefers-reduced-motion: reduce)').matches) return;
  const acts: [string, number][] = [['blink', 260], ['wave', 1500], ['blink', 260], ['lean', 1900]];
  let turn = 0;
  const next = (): void => {
    window.setTimeout(() => {
      if (!sprite.isConnected) return;
      if (sprite.dataset.state === 'peek' && !document.hidden) {
        const [act, ms] = acts[turn++ % acts.length];
        sprite.dataset.act = act;
        window.setTimeout(() => { if (sprite.dataset.act === act) delete sprite.dataset.act; }, ms);
      }
      next();
    }, 2800 + Math.random() * 2600);
  };
  next();
}

if (wanted()) waitForScroll(show);
