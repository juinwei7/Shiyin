// 功能段落右邊的小動畫（docs/website.md §4.10）：重刻的拾音畫面片段，HTML 本身就是最後一格（沒有 JavaScript、
// 減少動態效果時直接看到結果），播放由 motion.ts 照下面的 data 屬性演：
//   data-at="毫秒"           這時候出現（之前藏著）
//   data-off="毫秒"          這時候消失（最後一格是消失的；sc-collapse 會收起高度）
//   sc-expand 配 data-cls="+open@… -open@…"：中間一段展開高度、之後收起（最後一格是收起的）
//   data-type                從 data-at 開始一個字一個字打出來（先灰色暫定、打完變定稿），data-dur 是打字的毫秒數
//   data-from="舊字" data-swap-at="毫秒"   先顯示舊字，這時候換成 HTML 裡的字並閃一下（打字的元素打的是舊字）
//   data-cls="+名稱@毫秒 -名稱@毫秒"     這時候加上、拿掉 class（HTML 寫的是最後一格的 class）
//   data-tick="起,迄,開始,結束,格式"     數字從起跑到迄（格式 time 是 mm:ss、pct 是整數）
//   data-path="錨點@毫秒 …"  移到 data-anchor 那個元素的中心（「錨點+dx,dy」加位移），第一點直接放上去
// 會議內容沿用首屏示範的那一場（demo-content.mjs）。介面用詞照 app；日文版的介面是英文（app 沒有日文介面）。

const esc = (s) => String(s).replace(/&/g, '&amp;').replace(/</g, '&lt;').replace(/>/g, '&gt;').replace(/"/g, '&quot;');

const S = {
  zh: {
    replay: '重播',
    live: {
      rec: '錄音中', bookmark: '標記重點', toast: '已標記 00:07 為重點', translated: '翻譯',
      lines: [
        { t: '00:02', text: 'Let’s go over the launch timeline for Lumio.', tr: '我們來看一下 Lumio 的上市時程。' },
        { t: '00:05', text: 'The osmanthus latte recipe is final.', from: 'The osmanthus latte recipe is fine', tr: '桂花拿鐵的配方已經定案。' },
        { t: '00:09', text: 'Mia has the packaging by next Wednesday.', tr: '包裝設計小美下週三前給。' },
      ],
    },
    transcribe: {
      progress: '轉錄中', identifying: '辨識說話者…', done: '正式版：在這台 Mac 上用 Breeze ASR 25 轉錄', doneWindows: '正式版：在這台電腦上用 Breeze ASR 25 轉錄', auto: '自動',
      rows: [
        { from: '說話者 1', who: '怡君', auto: true, t: '00:00', draft: '好，今天主要對一下 lumio 秋季新品的 launch time line', text: '好，今天主要對一下 <mark>Lumio</mark> 秋季新品的 launch timeline。' },
        { from: '說話者 2', who: '家豪', t: '00:13', draft: '上市日期從十月一號延到十月十五號', text: '上市日期從 10 月 1 號延到 10 月 15 號。' },
        { from: '說話者 3', who: '說話者 3', t: '00:34', draft: 'pay link 會員點數要等 finance 確認成本', text: '<mark>PayLink</mark> 會員點數要等 finance 確認成本。' },
      ],
    },
    notes: {
      title: 'Lumio 秋季新品上市時程會議', headings: ['摘要', '決議', '待辦'],
      summary: ['桂花拿鐵配方定案，包裝由小美負責。', '上市日期延到 10 月 15 日，讓門市做員工訓練。'],
      actions: [['小美', '完成桂花拿鐵包裝設計', '下週三', '2026-10-28'], ['阿傑', 'Instagram 投放計畫貼到 Slack', null, '2026-10-23']],
      confirm: '待確認', question: '包裝設計的期限是「下週三」，是指 10/21 還是 10/28？', choices: ['10/21', '10/28'],
    },
    organize: {
      folders: '資料夾', other: '其他會議', toast: '標題有「週會」，自動放進「週會」',
      launch: ['產品上市', 2], weekly: ['週會', 4],
      rows: [['Lumio 秋季新品上市時程會議', '10/19'], ['行銷週會', '10/20'], ['外帶顧客需求訪談', '10/09']],
    },
  },
  en: {
    replay: 'Replay',
    live: {
      rec: 'Recording', bookmark: 'Bookmark', toast: 'Bookmarked 00:07', translated: 'Translation',
      lines: [
        { t: '00:02', text: 'では、Lumio の秋の新商品のスケジュールを確認します。', tr: 'Let’s go over the schedule for Lumio’s fall launch.' },
        { t: '00:05', text: '金木犀ラテのレシピは確定しました。', from: '金木犀ラテのレシピは確定し', tr: 'The osmanthus latte recipe is final.' },
        { t: '00:09', text: 'パッケージは来週水曜までに仕上げます。', tr: 'The packaging will be done by next Wednesday.' },
      ],
    },
    transcribe: {
      progress: 'Transcribing', identifying: 'Identifying speakers…', done: 'Final transcript, made on this Mac', doneWindows: 'Final transcript, made on this PC', auto: 'Auto',
      rows: [
        { from: 'Speaker 1', who: 'Grace', auto: true, t: '00:00', draft: 'okay let’s go over the launch time line for lumio’s fall lineup', text: 'Okay, let’s go over the launch timeline for <mark>Lumio</mark>’s fall lineup.' },
        { from: 'Speaker 2', who: 'Kevin', t: '00:13', draft: 'we’re pushing the launch from october first to october fifteenth', text: 'We’re pushing the launch from October 1 to October 15.' },
        { from: 'Speaker 3', who: 'Speaker 3', t: '00:34', draft: 'the pay link points promo is still open', text: 'The <mark>PayLink</mark> points promo is still open.' },
      ],
    },
    notes: {
      title: 'Lumio Fall Launch Timeline', headings: ['Summary', 'Decisions', 'Action items'],
      summary: ['The osmanthus latte recipe is final; Mia owns the packaging.', 'Launch moves to October 15 so stores can train staff.'],
      actions: [['Mia', 'Finish the latte packaging', 'Next Wednesday', '2026-10-28'], ['Jay', 'Post the Instagram ad plan', null, '2026-10-23']],
      confirm: 'To confirm', question: 'The packaging is due “next Wednesday”: is that 10/21 or 10/28?', choices: ['10/21', '10/28'],
    },
    organize: {
      folders: 'Folders', other: 'Other meetings', toast: 'Title contains “weekly sync”, so it went into Weekly sync',
      launch: ['Product launch', 2], weekly: ['Weekly sync', 4],
      rows: [['Lumio Fall Launch Timeline', '10/19'], ['Marketing weekly sync', '10/20'], ['Takeaway customer interview', '10/09']],
    },
  },
  ja: {
    replay: 'もう一度',
    live: {
      rec: 'Recording', bookmark: 'Bookmark', toast: 'Bookmarked 00:07', translated: null,
      lines: [
        { t: '00:02', text: 'では、Lumio の秋の新商品のスケジュールを確認します。' },
        { t: '00:05', text: 'まず、金木犀ラテのレシピは確定しました。', from: 'まず、金木犀ラテのレシピは確定し' },
        { t: '00:09', text: 'パッケージは小川さんが来週水曜までに仕上げます。' },
        { t: '00:13', text: '次に、発売日は10月15日に延期します。' },
      ],
    },
    transcribe: {
      progress: 'Transcribing', identifying: 'Identifying speakers…', done: 'Final transcript, made on this Mac', doneWindows: 'Final transcript, made on this PC', auto: 'Auto',
      rows: [
        { from: '話者 1', who: '田中', auto: true, t: '00:00', draft: 'では lumio の秋の新商品のスケジュールを確認します', text: 'では、<mark>Lumio</mark> の秋の新商品のスケジュールを確認します。' },
        { from: '話者 2', who: '佐藤', t: '00:13', draft: '発売日は十月一日から十月十五日に延期して', text: '発売日は10月1日から10月15日に延期して。' },
        { from: '話者 3', who: '話者 3', t: '00:34', draft: 'ペイリンクのポイントキャンペーンは次回に持ち越しです', text: '<mark>PayLink</mark> のポイントキャンペーンは次回に持ち越しです。' },
      ],
    },
    notes: {
      title: 'Lumio 秋の新商品 発売スケジュール会議', headings: ['Summary', 'Decisions', 'Action items'],
      summary: ['金木犀ラテのレシピを確定。パッケージは小川さんが担当。', '発売日を10月15日に延期し、店舗の研修時間を確保。'],
      actions: [['小川', '金木犀ラテのパッケージを仕上げる', '来週水曜', '2026-10-28'], ['中村', 'Instagram のプランを Slack で共有', null, '2026-10-23']],
      confirm: 'To confirm', question: 'パッケージの期限「来週水曜」は 10/21 と 10/28 のどちらですか？', choices: ['10/21', '10/28'],
    },
    organize: {
      folders: 'Folders', other: 'Other meetings', toast: 'タイトルに「定例」があるので「定例会議」に自動で入りました',
      launch: ['新商品の発売', 2], weekly: ['定例会議', 4],
      rows: [['Lumio 秋の新商品 発売スケジュール会議', '10/19'], ['マーケティング定例', '10/20'], ['テイクアウト顧客インタビュー', '10/09']],
    },
  },
};

const ICON = {
  star: '<svg viewBox="0 0 16 16" width="12" height="12" aria-hidden="true"><path fill="currentColor" d="M8 1.3l2 4.1 4.5.6-3.3 3.1.8 4.5L8 11.5l-4 2.1.8-4.5L1.5 6l4.5-.6z"/></svg>',
  check: '<svg viewBox="0 0 16 16" width="13" height="13" aria-hidden="true"><path fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round" d="M3.5 8.4l3 3 6-6.6"/></svg>',
  folder: '<svg class="closed" viewBox="0 0 20 16" width="17" height="14" aria-hidden="true"><path fill="none" stroke="currentColor" stroke-width="1.4" stroke-linejoin="round" d="M1.7 3.2c0-.8.6-1.4 1.4-1.4h4l1.6 1.8h8.2c.8 0 1.4.6 1.4 1.4v8.2c0 .8-.6 1.4-1.4 1.4H3.1c-.8 0-1.4-.6-1.4-1.4z"/></svg><svg class="open" viewBox="0 0 20 16" width="17" height="14" aria-hidden="true"><path fill="none" stroke="currentColor" stroke-width="1.4" stroke-linejoin="round" d="M1.7 13V3.2c0-.8.6-1.4 1.4-1.4h4l1.6 1.8h7.4c.8 0 1.4.6 1.4 1.4V6M1.7 13l2.4-6.2c.2-.5.7-.8 1.3-.8h12.2c.6 0 1 .6.8 1.2l-2.1 5.6c-.2.5-.7.8-1.2.8H3.1c-.8 0-1.4-.6-1.4-1.4z"/></svg>',
  doc: '<svg viewBox="0 0 16 16" width="13" height="13" aria-hidden="true"><path fill="none" stroke="currentColor" stroke-width="1.3" stroke-linejoin="round" d="M4 1.8h5.2L12.5 5v8.7c0 .3-.2.5-.5.5H4c-.3 0-.5-.2-.5-.5V2.3c0-.3.2-.5.5-.5zM9 1.8v3.4h3.4"/></svg>',
  mic: '<svg viewBox="0 0 16 16" width="13" height="13" aria-hidden="true"><path fill="none" stroke="currentColor" stroke-width="1.4" stroke-linecap="round" d="M8 1.8a2.2 2.2 0 0 1 2.2 2.2v3.6a2.2 2.2 0 0 1-4.4 0V4A2.2 2.2 0 0 1 8 1.8zM3.8 7.4a4.2 4.2 0 0 0 8.4 0M8 11.6v2.6"/></svg>',
  speaker: '<svg viewBox="0 0 16 16" width="13" height="13" aria-hidden="true"><path fill="none" stroke="currentColor" stroke-width="1.4" stroke-linecap="round" stroke-linejoin="round" d="M2.5 6h2.3L8 3.2v9.6L4.8 10H2.5zM10.6 5.6a3.2 3.2 0 0 1 0 4.8M12.4 3.9a5.6 5.6 0 0 1 0 8.2"/></svg>',
  cursor: '<svg viewBox="0 0 20 22" width="20" height="22" aria-hidden="true"><path d="M2 1.5v16.2l4.3-4.1 2.9 6.6 2.7-1.2-2.9-6.5h5.9z" fill="#fff" stroke="#000" stroke-width="1.3" stroke-linejoin="round"/></svg>',
};

// 開會時：錄音中的計時、音量條，逐字稿一句一句打出來（先灰色暫定、再定稿），翻譯接在下面，按「標記重點」閃一下
function live(s) {
  const L = s.live;
  // 每一句的時間：出現、打字的長度、翻譯出現；第二句打完之後換字（即時辨識改字）
  const starts = [300, 2900, 6300, 8300];
  const lines = L.lines.map((line, i) => {
    const at = starts[i];
    const dur = Math.min(1600, 40 * (line.from ?? line.text).length + 300);
    const swap = line.from ? ` data-from="${esc(line.from)}" data-swap-at="${at + dur + 500}"` : '';
    const tr = line.tr && L.translated ? `\n      <p class="sc-tr" data-at="${at + dur + (line.from ? 900 : 500)}">${esc(line.tr)}</p>` : '';
    return `    <div class="sc-line" data-at="${at}">
      <span class="sc-time">${line.t}</span>
      <div><p class="sc-orig" data-type data-at="${at}" data-dur="${dur}"${swap}>${esc(line.text)}</p>${tr}</div>
    </div>`;
  }).join('\n');
  // 跟 app 一樣用麥克風、喇叭的圖示，不寫字（英文的字太長，錄音列放不下）
  const meter = (cls, icon) => `<span class="sc-meter ${cls}">${icon}<i></i><i></i><i></i><i></i><i></i><i></i></span>`;
  return `<div class="sc-card sc-live">
  <div class="sc-bar">
    <span class="sc-rec"><i></i>${esc(L.rec)} <b data-tick="0,13,0,9600,time">00:13</b></span>
    ${meter('mic', ICON.mic)}
    ${meter('sys', ICON.speaker)}
    <span class="sc-btn" data-cls="+press@5600 -press@5900">${ICON.star}${esc(L.bookmark)}</span>
  </div>
  <div class="sc-lines">
${lines}
  </div>
  <div class="sc-toast" data-at="5700" data-off="7800">${esc(L.toast)}</div>
</div>`;
}

// 停止後轉錄：進度條跑完，草稿的逐字稿換成正式版（改字、閃一下），說話者換成名字，詞彙表的詞亮起來
function transcribe(s, { windows }) {
  const T = s.transcribe;
  const rows = T.rows.map((r, i) => {
    const swapText = 3500 + i * 250;
    const swapWho = 4300 + i * 300;
    const who = r.from === r.who ? `<b>${esc(r.who)}</b>` : `<b data-from="${esc(r.from)}" data-swap-at="${swapWho}">${esc(r.who)}</b>`;
    const auto = r.auto ? `<em data-at="${swapWho}">${esc(T.auto)}</em>` : '';
    const text = r.text.replace(/<mark>/g, '<mark data-cls="+lit@5600">');
    return `    <div class="sc-row">
      <span class="sc-who">${who}${auto}</span><span class="sc-time">${r.t}</span>
      <p data-from="${esc(r.draft)}" data-swap-at="${swapText}" class="sc-text">${text}</p>
    </div>`;
  }).join('\n');
  return `<div class="sc-card sc-tx">
  <div class="sc-banner">
    <span class="sc-state" data-off="3500">${esc(T.progress)} <b data-tick="0,100,300,3200,pct">100</b>%<span class="sc-progress"><i data-cls="+full@300"></i></span></span>
    <span class="sc-state" data-at="3500" data-off="5200">${esc(T.identifying)}</span>
    <span class="sc-state sc-done" data-at="5200">${ICON.check}${esc(windows ? T.doneWindows : T.done)}</span>
  </div>
  <div class="sc-rows">
${rows}
  </div>
</div>`;
}

// 整理：摘要、待辦一條一條長出來（決議放不下，首屏的示範有）；不確定的期限跳出待確認，選了答案後期限改掉、閃一下
function notes(s) {
  const N = s.notes;
  let at = 300;
  const next = (step) => (at += step);
  const sec = (title, items) => `  <div class="sc-sec">
    <h5 data-at="${next(200)}">${esc(title)}</h5>
${items}
  </div>`;
  const summary = sec(N.headings[0], N.summary.map((x) => `    <p class="sc-li" data-at="${next(350)}">${esc(x)}</p>`).join('\n'));
  const actions = sec(N.headings[2], N.actions.map(([who, what, before, due]) => {
    const row = next(330);
    const dueCell = before
      ? `<em class="sc-due" data-from="${esc(before)}" data-swap-at="6400" data-cls="+unsure@${row} -unsure@6400">${esc(due)}</em>`
      : `<em class="sc-due">${esc(due)}</em>`;
    return `    <div class="sc-todo" data-at="${row}"><b>${esc(who)}</b><span>${esc(what)}</span>${dueCell}</div>`;
  }).join('\n'));
  return `<div class="sc-card sc-notes">
  <h4 data-at="100">${ICON.doc}${esc(N.title)}</h4>
${summary}
${actions}
  <div class="sc-expand" data-cls="+open@4000 -open@6400"><div><div class="sc-ask">
    <span class="sc-tag">${esc(N.confirm)}</span>
    <p>${esc(N.question)}</p>
    <div class="sc-chips"><span>${esc(N.choices[0])}</span><span data-cls="+picked@5500">${esc(N.choices[1])}</span></div>
  </div></div></div>
</div>`;
}

// 資料夾：游標把一場會議拖進資料夾（資料夾打開、數字加一）；另一場依條件自動跑進「週會」
function organize(s) {
  const O = s.organize;
  const folder = (anchor, [name, count], cls) => `    <div class="sc-folder" data-anchor="${anchor}" data-cls="${cls}">${ICON.folder}<span>${esc(name)}</span><b data-from="${count}" data-swap-at="${anchor === 'launch' ? 2900 : 4700}">${count + 1}</b></div>`;
  const [drag, auto, stay] = O.rows;
  return `<div class="sc-card sc-org">
  <h5>${esc(O.folders)}</h5>
${folder('launch', O.launch, '+target@2300 -target@3000 +flash@2900 -flash@3700')}
${folder('weekly', O.weekly, '+target@4300 -target@4800 +flash@4700 -flash@5500')}
  <h5 class="sc-other">${esc(O.other)}</h5>
  <div class="sc-collapse" data-off="2900"><div><div class="sc-meeting" data-anchor="drag" data-cls="+dragging@1500"><span>${esc(drag[0])}</span><small>${drag[1]}</small></div></div></div>
  <div class="sc-collapse" data-off="4700"><div><div class="sc-meeting" data-cls="+fly@4100"><span>${esc(auto[0])}</span><small>${auto[1]}</small></div></div></div>
  <div class="sc-meeting"><span>${esc(stay[0])}</span><small>${stay[1]}</small></div>
  <div class="sc-ghost" data-at="1500" data-off="2900" data-path="drag+-70,-18@1500 launch+-70,-18@2600"><span>${esc(drag[0])}</span></div>
  <span class="sc-cursor" data-at="200" data-off="3900" data-path="stay+120,30@200 drag+-40,0@1300 launch+-40,0@2600 launch+40,60@3500" data-cls="+press@1400 -press@2800">${ICON.cursor}</span>
  <div class="sc-toast" data-at="4800">${esc(O.toast)}</div>
</div>`;
}

const BUILD = { live, transcribe, notes, organize };

/** 一個動畫：外框是淡灰的面板，舞台固定 480 寬、照欄寬縮放（motion.ts）；label 給讀螢幕的人；windows：Windows 頁用（「這台電腦」） */
export function sceneHtml(lang, id, label, { windows = false } = {}) {
  const s = S[lang];
  return `<div class="scene-wrap">
<div class="scene" data-scene="${id}" role="img" aria-label="${esc(label)}">
<div class="scene-stage" aria-hidden="true">
${BUILD[id](s, { windows })}
</div>
</div>
<button class="scene-replay" type="button" hidden>${esc(s.replay)}</button>
</div>`;
}
