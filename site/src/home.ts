// 首頁的動作（docs/website.md §29）：一條聲音、介紹影片的封面（左右滑的圖在 look.ts）。沒有 JavaScript 時字都看得到、影片照樣播得到

const still = matchMedia('(prefers-reduced-motion: reduce)').matches;
const clamp = (v: number, a: number, b: number): number => Math.min(b, Math.max(a, v));
const ease = (u: number): number => (u < .5 ? 4 * u * u * u : 1 - Math.pow(-2 * u + 2, 3) / 2);

/** 一條聲音（§29.3）：同一條波形，捲到哪一段就換上面的字、下面的紀錄。
 *  第一段照決議跳到那一句、字照說的速度亮起來；第二段換成說話者的顏色；第三段縮成整場，標出五個議題 */
function sound(): void {
  const root = document.querySelector<HTMLElement>('.snd');
  const scene = root?.querySelector<HTMLElement>('.snd-scene');
  const wave = root?.querySelector<HTMLElement>('.snd-wave');
  const canvas = wave?.querySelector('canvas');
  const g = canvas?.getContext('2d');
  // 示範的內容（/stage/）沒載入時，三段的標題照順序排
  if (!root || !scene || !wave || !canvas || !g?.roundRect) { root?.classList.add('snd-plain'); return; }

  const LENGTH = Number(wave.dataset.length);
  const SEG: Array<[number, number, number]> = JSON.parse(wave.dataset.seg ?? '[]');
  const PEOPLE: string[] = JSON.parse(wave.dataset.people ?? '[]');
  const COLORS = ['#7C93E0', '#E08BB4', '#93BE63', '#A98BE0'];
  const parts = [...root.querySelectorAll<HTMLElement>('.snd-part')];
  const say = root.querySelector<HTMLElement>('.snd-say')!;
  const people = root.querySelector<HTMLElement>('.snd-people')!;
  const bands = [...root.querySelectorAll<HTMLButtonElement>('.snd-bands button')];
  const points = [...root.querySelectorAll<HTMLElement>('[data-points]')];
  const stop = root.querySelector<HTMLButtonElement>('.snd-stop')!;
  const TOPICS = bands.map((b) => Number(b.dataset.at));
  const TINTS = bands.map((b) => getComputedStyle(b).getPropertyValue('--tp').trim());

  // ---- 波形：0.18 秒一根，說話的地方一個字一個字高低，沒人說話是小點；往上每一層兩根併一根，縮小時用 ----
  const DT = 0.18;
  const total = Math.ceil(LENGTH / DT);
  let seed = 11;
  const random = (): number => (seed = (seed * 16807) % 2147483647) / 2147483647;
  const heights = new Float32Array(total).fill(.05), speakers = new Int8Array(total).fill(-1);
  for (const [start, dur, who] of SEG) {
    const end = Math.min(total, Math.round((start + dur) / DT));
    let i = Math.round(start / DT);
    while (i < end) {
      const words = Math.min(end - i, 6 + Math.floor(random() * 14));
      for (let k = 0; k < words; k++) {
        const swell = Math.sin(Math.PI * (k + .5) / words) ** .5;
        heights[i + k] = clamp(swell * (.2 + .8 * random() ** .8) * (.62 + .38 * Math.sin((i + k) * .21 + 1)) * 1.28 * [1, .92, 1, .86][who], .09, 1);
        speakers[i + k] = who;
      }
      i += words + 1;
    }
  }
  const levels = [{ h: heights, who: speakers }];
  while (levels[levels.length - 1].h.length > 40) {
    const from = levels[levels.length - 1], n = Math.ceil(from.h.length / 2);
    const h = new Float32Array(n), who = new Int8Array(n);
    for (let i = 0; i < n; i++) {
      const a = from.h[2 * i], b = from.h[2 * i + 1] ?? .05;
      h[i] = clamp((.7 * Math.max(a, b) + .3 * Math.min(a, b)) * (.9 + .2 * random()), .05, 1);
      who[i] = a >= b ? from.who[2 * i] : from.who[2 * i + 1] ?? -1;
      if (who[i] < 0) who[i] = Math.max(from.who[2 * i], from.who[2 * i + 1] ?? -1);
    }
    levels.push({ h, who });
  }

  // ---- 畫面 ----
  let width = 0, height = 0, small = false;
  const measure = (): void => {
    const box = wave.getBoundingClientRect(), dpr = Math.min(2, devicePixelRatio || 1);
    width = box.width; height = box.height; small = width < 641;
    canvas.width = Math.round(width * dpr); canvas.height = Math.round(height * dpr);
    g.setTransform(dpr, 0, 0, dpr, 0, 0);
  };
  const rgb = (hex: string): number[] => [1, 3, 5].map((i) => parseInt(hex.slice(i, i + 2), 16));
  const WHO = COLORS.map(rgb), TOPIC = TINTS.map(rgb);
  // 播過的、還沒播的、頁面的底：跟著白主題、黑主題（style.css 的變數），開著網頁時換了也重拿
  let INK: number[] = [], PALE: number[] = [], PAPER: number[] = [];
  const dye = (): void => { const css = getComputedStyle(root); [INK, PALE, PAPER] = ['--text', '--bar', '--bg'].map((name) => rgb(css.getPropertyValue(name).trim())); };
  dye();
  const mix = (a: number[], b: number[], t: number): number[] => a.map((v, i) => v + (b[i] - v) * t);

  let part = -1;                    // 現在是哪一段
  let t = Number(root.querySelector<HTMLElement>('[data-at]')!.dataset.at) - 1.4; // 播到哪裡（秒）
  let fly: { from: number; to: number; begin: number; ms: number; dip: number } | null = null;
  let whole = 0, wholeTo = 0;       // 0 跟著播放的位置，1 整場都在畫面裡
  const tone = [1, 0, 0];           // 三種顏色各佔多少
  let playing = false, auto = true; // 使用者自己點了一列就不再自動往下跳
  // 說話時亮起來的單位：中文、日文一個字，英文一個詞；PACE 是一個單位說幾秒
  const WORDS = document.documentElement.lang === 'en', PACE = WORDS ? .42 : .165;
  let current = -1, until = 0, chars: HTMLElement[] = [], speech = 0;
  let near = false, flow = false;       // 捲到附近了；畫面放得下、黏得住
  let held = false, rested = false;     // 停著；rested 是自己停的（點了一條，放完就停在那裡），不是按了暫停
  // 停著的時候不會一格一格走：直接換到最後的樣子
  const frozen = (): boolean => still || held;
  // 這一段點得到的：窄的、矮的畫面少幾列，所以每次重新算
  const stops = (): HTMLButtonElement[] => part === 2 ? bands : [...parts[part].querySelectorAll<HTMLButtonElement>('.snd-paper button')].filter((b) => b.offsetParent);

  function draw(): void {
    const mid = width / 2, thin = small ? 4.6 : 7, least = small ? 7.4 : 10;
    const near = (small ? 11 : 15) / DT;
    const margin = small ? 20 : Math.max(20, (innerWidth - 1240) / 2);   // 同樣式的 --side（含捲軸），跟上面那五塊、頁首對齊
    const far = (width - margin * 2) / LENGTH;
    const v = ease(whole);
    let zoom = Math.exp(Math.log(near) * (1 - v) + Math.log(far) * v);
    if (fly) zoom *= Math.exp(-fly.dip * Math.sin(Math.PI * flight()) * (1 - v));
    // 金色指針：平常在正中間，縮成整場時走到它在整場裡的位置
    const needle = mid + v * (t - LENGTH / 2) * far;
    const x0 = needle - t * zoom;
    let level = 0, pitch = DT * zoom;
    while (pitch < least && level < levels.length - 2) { pitch *= 2; level++; }
    // 快要併成下一層時，單數的那幾根縮掉
    const keep = clamp((pitch - least) / (least * .4), 0, 1);
    const now = levels[level], next = levels[level + 1];
    g.clearRect(0, 0, width, height);
    const from = Math.max(0, Math.floor(-x0 / pitch) - 1), to = Math.min(now.h.length - 1, Math.ceil((width - x0) / pitch) + 1);
    for (let i = from; i <= to; i++) {
      const x = x0 + i * pitch;
      if (Math.abs(x - needle) < thin * 1.15) continue;
      const odd = i % 2 === 1;
      const h = odd ? now.h[i] : next.h[i >> 1] + (now.h[i] - next.h[i >> 1]) * keep;
      const past = x < needle, at = i * pitch / zoom;
      let color = past ? INK : PALE;
      if (tone[1] > .01) color = mix(color, now.who[i] < 0 ? PALE : past ? WHO[now.who[i]] : mix(WHO[now.who[i]], PAPER, .5), tone[1]);
      if (tone[2] > .01) {
        let k = 0; while (k < TOPICS.length - 1 && TOPICS[k + 1] <= at) k++;
        color = mix(color, k === topic ? mix(TOPIC[k], INK, .16) : mix(TOPIC[k], PAPER, .42), tone[2]);
      }
      // 兩邊淡出；縮成整場時不用
      const edge = v + (1 - v) * clamp(Math.min(x, width - x) / (width * .07), 0, 1);
      g.globalAlpha = edge * (odd ? keep : 1);
      g.fillStyle = `rgb(${color.map(Math.round).join()})`;
      const tall = Math.max(thin, h * height * .94) * (odd ? .4 + .6 * keep : 1);
      g.beginPath(); g.roundRect(x - thin / 2, (height - tall) / 2, thin, tall, thin / 2); g.fill();
    }
    g.globalAlpha = 1;
    const gold = g.createLinearGradient(needle - 3.5, 0, needle + 3.5, 0);
    gold.addColorStop(0, '#FFE392'); gold.addColorStop(.45, '#E6B34C'); gold.addColorStop(1, '#D9A441');
    g.fillStyle = gold; g.beginPath(); g.roundRect(needle - thin / 2, 0, thin, height, thin / 2); g.fill();
  }

  // ---- 跳到一個時間：先縮小、滑過去、再放大，看得出是同一條聲音 ----
  let clock = 0;
  let topic = 0;
  const flight = (): number => (fly ? clamp((clock - fly.begin) / fly.ms, 0, 1) : 0);
  function goTo(to: number): void {
    const far = Math.abs(to - t);
    if (frozen()) { t = to; fly = null; return; }
    fly = { from: t, to, begin: clock, ms: clamp(520 + far * 5, 600, 1250), dip: Math.min(2.3, Math.log(1 + far / 7)) };
  }
  function mark(button: HTMLButtonElement | null): void {
    for (const b of root!.querySelectorAll<HTMLButtonElement>('.snd-paper button')) {
      b.classList.toggle('on', b === button);
      if (b === button) b.setAttribute('aria-current', 'true'); else b.removeAttribute('aria-current');
    }
  }
  function choose(index: number): void {
    current = index;
    const b = stops()[index], at = Number(b.dataset.at), who = Number(b.dataset.who ?? -1);
    if (part === 2) {
      topic = Number(b.dataset.topic);
      bands.forEach((x) => { x.classList.toggle('on', x === b); if (x === b) x.setAttribute('aria-current', 'true'); else x.removeAttribute('aria-current'); });
      points.forEach((x, i) => x.classList.toggle('on', i === topic));
      mark(null);
      goTo(at + 2);
      until = clock + 5600;
      return;
    }
    mark(b);
    goTo(at - .35);
    const text = b.dataset.say;
    chars = [];
    if (text) {
      const name = document.createElement('b');
      name.className = `who-${who + 1}`;
      name.textContent = PEOPLE[who];
      say.replaceChildren(name);
      // 標點後面可以換行（手機上一句放不下一行）
      for (const c of WORDS ? text.match(/\S+\s*/g)! : text) {
        const el = document.createElement('i');
        el.textContent = c;
        if (frozen()) el.className = 'd';
        chars.push(el);
        say.append(el);
        if ('，。、'.includes(c)) say.append(document.createElement('wbr'));
      }
    }
    speech = at;
    people.classList.toggle('told', part === 1);
    [...people.children].forEach((x, i) => x.classList.toggle('on', i === who));
    until = clock + (fly ? fly.ms : 0) + (text ? chars.length * PACE * 1000 + 1500 : 3000);
  }
  function show(next: number): void {
    if (next === part) return;
    part = next;
    auto = true;
    parts.forEach((el, i) => el.classList.toggle('on', i === part));
    // 換到下一段：自己停的接著放；按了暫停的還是停著，直接換成這一段的樣子
    if (rested) pause(false);
    wholeTo = part === 2 ? 1 : 0;
    if (frozen()) { whole = wholeTo; tone.fill(0); tone[part] = 1; }
    choose(0);
    if (frozen()) draw();
  }

  // ---- 一格一格 ----
  let last = 0, frame = 0;
  function tick(now: number): void {
    const dt = last ? Math.min(50, now - last) : 16;
    last = now;
    clock += dt;
    if (fly) {
      const u = flight();
      t = fly.from + (fly.to - fly.from) * ease(u);
      if (u >= 1) fly = null;
    } else if (part !== 2) t = Math.min(LENGTH, t + dt / 1000);
    whole = clamp(whole + Math.sign(wholeTo - whole) * dt / 900, 0, 1);
    for (let k = 0; k < 3; k++) tone[k] += ((k === part ? 1 : 0) - tone[k]) * (1 - Math.exp(-dt / 160));
    if (!fly && chars.length) { const lit = (t - speech) / PACE; chars.forEach((el, i) => el.classList.toggle('d', i < lit)); }
    if (clock > until) {
      if (auto) choose((current + 1) % stops().length);
      else if (clock > until + 4000) pause(true, true);
    }
    draw();
    frame = playing ? requestAnimationFrame(tick) : 0;
  }
  function run(): void {
    playing = near && !held && !still && flow;
    if (playing && !frame) { last = 0; frame = requestAnimationFrame(tick); }
  }
  function pause(on: boolean, self = false): void {
    held = on;
    rested = on && self;
    stop.classList.toggle('off', on);
    stop.setAttribute('aria-label', on ? stop.dataset.play! : stop.dataset.pause!);
    run();
  }
  stop.dataset.pause = stop.getAttribute('aria-label') ?? '';
  stop.addEventListener('click', () => { if (held) auto = true; pause(!held); });
  if (still) stop.hidden = true;

  // ---- 捲動、點、鍵盤 ----
  const follow = (): void => {
    const box = root.getBoundingClientRect(), room = box.height - scene.offsetHeight;
    show(room > 0 ? Math.min(2, Math.floor(clamp(-box.top / room, 0, 1) * 3)) : 0);
  };
  root.addEventListener('click', (e) => {
    const b = (e.target as Element).closest<HTMLButtonElement>('.snd-paper button, .snd-bands button');
    if (!b) return;
    if (held) pause(false);
    auto = false;
    if (part === 2 && !b.dataset.topic) { mark(b); goTo(Number(b.dataset.at)); until = clock + 9000; }
    else choose(stops().indexOf(b));
    if (still) draw();
  });
  // Tab 走到別段的按鈕：捲到那一段
  root.addEventListener('focusin', (e) => {
    const i = parts.findIndex((el) => el.contains(e.target as Node));
    if (i < 0 || i === part) return;
    const box = root.getBoundingClientRect(), room = box.height - scene.offsetHeight;
    scrollTo({ top: scrollY + box.top + room * (i + .5) / 3, behavior: 'instant' as ScrollBehavior });
    follow();
  });

  // 放不放得下要看內容（語言、寬度、放大的倍數都會變）：先照平常的排，放不下就一級一級收緊，
  // 還是放不下（橫放的手機）就不黏住：三段字照順序排、不播
  const fits = (): boolean => {
    const room = scene.offsetHeight;
    scene.style.height = 'auto';
    // 每個議題的列數不一樣，量最高的那一個：不然答案會跟著播到哪裡變，手機的網址列一收（也會送 resize）標題就變大變小
    const need = Math.max(...points.map((one) => { points.forEach((x) => x.classList.toggle('on', x === one)); return scene.offsetHeight; }));
    points.forEach((x, i) => x.classList.toggle('on', i === topic));
    scene.style.height = '';
    return need <= room;
  };
  const arrange = (): void => {
    root.classList.remove('snd-close', 'snd-snug', 'snd-plain');
    root.classList.add('flow');
    flow = fits();
    for (const size of ['snd-close', 'snd-snug']) if (!flow) { root.classList.add(size); flow = fits(); }
    if (!flow) { root.classList.remove('flow', 'snd-close', 'snd-snug'); root.classList.add('snd-plain'); return run(); }
    measure();
    follow();
    draw();
    run();
  };
  arrange();
  addEventListener('resize', arrange);
  addEventListener('scroll', () => { if (flow) follow(); }, { passive: true });
  new ResizeObserver(() => { if (!flow) return; measure(); draw(); }).observe(wave);
  matchMedia('(prefers-color-scheme: dark)').addEventListener?.('change', () => { dye(); if (flow) draw(); });
  new IntersectionObserver(([entry]) => { near = entry.isIntersecting; run(); }, { rootMargin: '80px 0px' }).observe(scene);
  // 停在畫面上的這一段，右下角是每一條的時間：小精靈先躲起來（sprite.css 的 snd-on）
  new IntersectionObserver(([entry]) => { document.documentElement.classList.toggle('snd-on', entry.isIntersecting); }, { rootMargin: '-65% 0px 0px' }).observe(root);
}

/** 介紹影片：封面按了才載入、播放；播完封面回來 */
function film(): void {
  const box = document.querySelector<HTMLElement>('.film-box');
  const video = box?.querySelector('video');
  const cover = box?.querySelector<HTMLButtonElement>('.film-cover');
  if (!box || !video || !cover) return;
  // 封面蓋著時播放器的控制列也收掉，按 Tab 才不會停在看不到的按鈕上
  const close = (): void => { cover.hidden = false; video.controls = false; };
  close();
  cover.addEventListener('click', () => {
    cover.hidden = true;
    video.controls = true;
    video.play().catch(() => { /* 播不了時留著播放器自己的按鈕 */ });
    video.focus({ preventScroll: true });
  });
  video.addEventListener('ended', () => { if (!document.fullscreenElement) close(); });
}

sound();
film();
