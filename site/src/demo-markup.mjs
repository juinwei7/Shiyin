// 首屏示範的 HTML（docs/website.md §10）：用 HTML 重刻拾音的視窗，尺寸照 app 截圖量的 pt（視窗 960×672）。
// 這裡產生的是「還沒開始錄音」的畫面；劇本由 src/demo.js 照 JSON 資料播。沒有 JavaScript 時改顯示截圖。

import { demoContent } from './demo-content.mjs';
import { laptop } from './look.mjs';

const esc = (text) => String(text).replace(/[&<>"']/g, (c) => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;' })[c]);

// 圖示照 SF Symbols 的樣子畫
const icon = (body, attrs = '') => `<svg${attrs} viewBox="0 0 16 16">${body}</svg>`;
const I = {
  record: icon('<circle cx="8" cy="8" r="6.4"/><circle cx="8" cy="8" r="2.7" class="f"/>'),
  chevron: icon('<path d="M4.5 6.5 8 10l3.5-3.5"/>'),
  // 問所有會議（questionmark.bubble）；匯入在側邊欄最下面（app 的 design §22.2）
  askAll: icon('<path d="M3.4 2.4h9.2a1.6 1.6 0 0 1 1.6 1.6v6.2a1.6 1.6 0 0 1-1.6 1.6H7.4L4.6 14v-2.2H3.4a1.6 1.6 0 0 1-1.6-1.6V4a1.6 1.6 0 0 1 1.6-1.6z"/><path d="M6.5 5.5a1.5 1.5 0 1 1 2.2 1.3c-.5.3-.7.6-.7 1.1v.2"/><circle cx="8" cy="9.8" r=".3" class="f"/>'),
  stopSquare: icon('<rect x="3.4" y="3.4" width="9.2" height="9.2" rx="1.6" class="f"/>'),
  sidebar: icon('<rect x="1.6" y="2.6" width="12.8" height="10.8" rx="2.4"/><path d="M6 2.6v10.8M3.4 5.2h1M3.4 7.2h1M3.4 9.2h1"/>'),
  search: icon('<circle cx="7" cy="7" r="4.6"/><path d="m10.4 10.4 3.4 3.4"/>'),
  importFile: icon('<path d="M8 1.8v8.4M5.2 7.6 8 10.4l2.8-2.8"/><path d="M5.3 5H4.4A1.6 1.6 0 0 0 2.8 6.6v5.8A1.6 1.6 0 0 0 4.4 14h7.2a1.6 1.6 0 0 0 1.6-1.6V6.6A1.6 1.6 0 0 0 11.6 5h-.9"/>'),
  trash: icon('<path d="M2.8 4.4h10.4M6.3 4.4V2.8h3.4v1.6M4.2 4.4l.7 9.2h6.2l.7-9.2M6.7 6.9v4.6M9.3 6.9v4.6"/>'),
  more: icon('<circle cx="8" cy="8" r="6.4"/><circle cx="5.3" cy="8" r=".75" class="f"/><circle cx="8" cy="8" r=".75" class="f"/><circle cx="10.7" cy="8" r=".75" class="f"/>'),
  waveform: '<svg viewBox="0 0 40 40"><path d="M6 17v6M11 12v16M16 8v24M21 14v12M26 10v20M31 15v10M36 18v4"/></svg>',
  mic: icon('<rect x="5.9" y="1.6" width="4.2" height="8" rx="2.1"/><path d="M3.6 7.6a4.4 4.4 0 0 0 8.8 0M8 12v2.3"/>'),
  speaker: icon('<path d="M2.4 6h2.4L8 3.2v9.6L4.8 10H2.4z"/><path d="M10.4 6a2.8 2.8 0 0 1 0 4M12.1 4.2a5.3 5.3 0 0 1 0 7.6"/>'),
  pause: icon('<rect x="4" y="3" width="2.7" height="10" rx=".8" class="f"/><rect x="9.3" y="3" width="2.7" height="10" rx=".8" class="f"/>'),
  star: icon('<path d="m8 1.9 1.85 3.85 4.2.55-3.07 2.92.78 4.16L8 11.35 4.24 13.38l.78-4.16L1.95 6.3l4.2-.55z"/>'),
  stop: icon('<rect x="3.6" y="3.6" width="8.8" height="8.8" rx="1.2" class="f"/>'),
  pencil: icon('<path d="m2.7 13.3.8-2.9 7.9-7.9a1 1 0 0 1 1.5 0l.6.6a1 1 0 0 1 0 1.5l-7.9 7.9z"/>'),
  updown: icon('<path d="M5 6.2 8 3.4l3 2.8M5 9.8l3 2.8 3-2.8"/>', ' class="pc"'),
  play: icon('<path d="M4.6 2.6v10.8L13.2 8z" class="f"/>', ' class="i-play"'),
  // doc.badge.clock、person.crop.circle.badge.questionmark、arrow.right
  draft: icon('<path d="M8.4 14.2H3.6V1.8h5.2l3 3v2.4"/><path d="M8.6 1.8V5h3.2"/><circle cx="11.6" cy="11.6" r="3"/><path d="M11.6 10.2v1.5l.9.7"/>'),
  guess: icon('<circle cx="7.2" cy="8" r="5.8"/><circle cx="7.2" cy="6.5" r="1.9"/><path d="M3.7 12.1c.8-1.4 2-2.1 3.5-2.1s2.7.7 3.5 2.1"/><circle cx="12.6" cy="11.4" r="3.1" class="f"/><path d="M11.7 10.6a.95.95 0 1 1 1.4.85c-.3.2-.5.4-.5.7M12.6 13h0" class="w"/>'),
  arrow: icon('<path d="M2.8 8h10.4M9.4 4.4 13 8l-3.6 3.6"/>'),
  up: icon('<path d="M8 12.8V3.6M4.2 7.2 8 3.4l3.8 3.8"/>'),
  // 側欄：tray、person.2、character.book.closed、folder、plus、slider.horizontal.3
  tray: icon('<path d="M2 9.3 3.9 4.4a1.3 1.3 0 0 1 1.2-.8h5.8a1.3 1.3 0 0 1 1.2.8L14 9.3v2.4a1.4 1.4 0 0 1-1.4 1.4H3.4A1.4 1.4 0 0 1 2 11.7z"/><path d="M2 9.3h3.3c.3 1 1.3 1.7 2.7 1.7s2.4-.7 2.7-1.7H14"/>'),
  people: icon('<circle cx="5.8" cy="5.4" r="2.2"/><path d="M1.6 12.8c.2-2.6 1.8-4 4.2-4s4 1.4 4.2 4z"/><path d="M10 3.4a2.1 2.1 0 1 1 .7 4.1M11.3 8.9c1.9.1 3 1.5 3.1 3.9h-2"/>'),
  book: icon('<rect x="3" y="1.9" width="10.4" height="12.2" rx="1.6"/><path d="M5.3 1.9v12.2M3 5H2M3 8H2M3 11H2M7.4 5.5h4.2M9.5 5.5V10M7.6 7.7h3.8"/>'),
  folder: icon('<path d="M1.6 12V4.3A1.3 1.3 0 0 1 2.9 3h3.2l1.5 1.6h5.5a1.3 1.3 0 0 1 1.3 1.3V12a1.3 1.3 0 0 1-1.3 1.3H2.9A1.3 1.3 0 0 1 1.6 12zM1.6 6.7h12.8"/>'),
  plus: icon('<path d="M8 3v10M3 8h10"/>'),
  sliders: icon('<path d="M1.8 4.2h6.3M11.5 4.2h2.7M1.8 8h2.4M7.6 8h6.6M1.8 11.8h6.3M11.5 11.8h2.7"/><circle cx="9.8" cy="4.2" r="1.5"/><circle cx="5.9" cy="8" r="1.5"/><circle cx="9.8" cy="11.8" r="1.5"/>'),
  // 頁首：person.badge.plus、paperclip、square.and.arrow.up、gearshape、checklist、note.text
  addPerson: icon('<circle cx="7" cy="4.9" r="2.5"/><path d="M2.2 13.2c.2-2.9 2-4.5 4.8-4.5 1 0 1.8.2 2.5.6"/><circle cx="11.9" cy="11.7" r="2.6"/><path d="M11.9 10.5v2.4M10.7 11.7h2.4"/>'),
  clip: icon('<path d="m13.2 7.3-5.4 5.4a3 3 0 0 1-4.3-4.3l5.8-5.8a2 2 0 0 1 2.9 2.9L6.5 11.2a1 1 0 0 1-1.4-1.4l4.8-4.9"/>'),
  share: icon('<path d="M8 1.6v8.2M5.4 4 8 1.5 10.6 4"/><path d="M5.2 6.2h-.9a1.4 1.4 0 0 0-1.4 1.4v5A1.4 1.4 0 0 0 4.3 14h7.4a1.4 1.4 0 0 0 1.4-1.4v-5a1.4 1.4 0 0 0-1.4-1.4h-.9"/>'),
  gear: icon('<circle cx="8" cy="8" r="4.7"/><circle cx="8" cy="8" r="1.8"/><circle cx="8" cy="8" r="6.1" stroke-width="1.7" stroke-dasharray="2.3 2.49" stroke-linecap="butt"/>'),
  checklist: icon('<circle cx="3.6" cy="4.6" r="1.6"/><circle cx="3.6" cy="11.4" r="1.6"/><path d="M7.6 4.6h6.2M7.6 11.4h6.2"/>'),
  note: icon('<rect x="2.2" y="2.8" width="11.6" height="10.4" rx="1.6"/><path d="M2.2 5.8h11.6M4.8 8.4h6.4M4.8 10.6h3.6"/>'),
  cursor: '<svg class="cursor" data-k="cursor" viewBox="0 0 20 26" width="20" height="26"><path d="M2 1.5v19.3l4.6-4.4 3 7 3.3-1.4-3-6.8h6.4z" fill="#000" stroke="#fff" stroke-width="1.4" stroke-linejoin="round"/></svg>',
};
const chev = I.chevron.replace('<svg', '<svg class="pc"');
// 時間點用 <span>：示範整塊是 aria-hidden（鍵盤用下面的控制列），沒有 href 的 <a> 會被搜尋引擎當成壞連結
const ts = (time, key = '') => `<span class="ts"${key ? ` data-k="${key}"` : ''}>${time}</span>`;

// 播放列的波形：一段一段的說話（秒數，lo 是比較小聲的地方），段落之間有空白
const BLOCKS = [[3, ''], [0.5, 'gap'], [4.5, ''], [1, 'lo'], [3.5, ''], [0.5, 'gap'], [5, ''], [2, 'lo'], [3.5, ''], [0.5, 'gap'], [4, ''], [1, 'lo'], [4.5, ''], [0.5, 'gap'],
  [3, ''], [2.5, 'lo'], [4, ''], [0.5, 'gap'], [5.5, ''], [1.5, 'lo'], [1, 'lo']];
const LENGTH = 52;
const blocks = BLOCKS.map(([d, c]) => `<i class="${c}" style="flex:${d} 0 0"></i>`).join('');
const seconds = (text) => { const [m, s] = text.split(':').map(Number); return m * 60 + s; };

// 頭像上的字（app 的 PersonAvatar.initials）：預設名稱寫數字，中日文取第一個字，其他取前兩段的第一個字母。demo.js 換名字時也用同樣的規則
const initials = (name) => name.match(/\d+/)?.[0] ?? (/^[぀-ヿ㐀-鿿]/.test(name) ? [...name][0] : name.split(/\s+/).slice(0, 2).map((w) => w[0].toUpperCase()).join(''));

function windowMarkup(d) {
  const { ui: u, meeting: m } = d;
  const ml = ` lang="${d.meetingLang}"`;
  // 說話者 1 的聲紋之前記過：轉錄完就帶入名字，後面標「自動」；說話者 2 是猜的，套用後才換（demo.js）
  const speakerName = (n) => (n === m.auto.speaker ? m.auto.name : m.speakers[n - 1]);
  const who = (n) => `<i class="av s${n}" data-av="${n}">${esc(initials(speakerName(n)))}</i><i class="nm s${n}" data-spk="${n}"${ml}>${esc(speakerName(n))}</i>`;
  const t = u.tabs;
  const due = `<span class="due${m.due.pad ? ' pad' : ''}" data-k="due0">${esc(m.due.before)}</span>`;
  // 英文放不下時，「暫停」「標記重點」只留圖示，「停止並轉錄」保留文字（跟 app 的 ViewThatFits 一樣）
  const btn = (image, label, key = '') => {
    const k = key ? ` data-k="${key}btn"` : '';
    if (u.compactButtons && key !== 'stop') return `<span class="btn icon"${k}>${image}</span>`;
    return `<span class="btn"${k}>${image}${esc(label)}</span>`;
  };
  // 議題帶（app 的 TopicBand）：每個議題一段，從它的時間到下一個議題
  const topics = m.details.map(([name, , time], i) => [name, seconds(time), i + 1 < m.details.length ? seconds(m.details[i + 1][2]) : LENGTH]);
  return `<div class="win" data-mode="idle" lang="${u.lang}">
  <aside class="side">
    <div class="tb tb-left">
      <span class="lights"><i></i><i></i><i></i></span>
      <span class="tb-idle"><span class="ib tb-rec" data-k="recbtn">${I.record}</span><span class="tb-sep"></span><span class="ib tb-chev">${I.chevron}</span><span class="ib tb-ask">${I.askAll}</span></span>
      <span class="tb-live"><i class="dot"></i><span class="tb-time" data-k="tbtime">00:00</span><span class="ib tb-stop">${I.stopSquare}</span></span>
      <span class="ib tb-side">${I.sidebar}</span>
    </div>
    <div class="search">${I.search}${esc(u.search)}</div>
    <ul class="nav">
${[I.tray, I.people, I.book].map((image, i) => `      <li>${image}${esc(u.nav[i])}</li>`).join('\n')}
    </ul>
    <p class="sect">${esc(u.folders)}${I.plus}</p>
    <ul class="nav">
${m.folders.map((name) => `      <li${ml}>${I.folder}${esc(name)}</li>`).join('\n')}
    </ul>
    <p class="sect">${esc(u.others)}${I.sliders}</p>
    <ul class="mlist">
      <li class="m m-new"><b data-k="rowtitle">${esc(u.recTitle)}</b><span><time>10/19</time><em data-k="rowst" class="st-rec">${esc(u.status.recording)}</em></span><i class="mini-bar" data-k="rowbar"><i></i></i></li>
${m.others.map(([title, date, status]) => `      <li class="m"><b${ml}>${esc(title)}</b><span><time>${date}</time><em${status ? '' : ' class="st-done"'}>${esc(status || u.status.done)}</em></span></li>`).join('\n')}
    </ul>
    <div class="trash">${I.trash}${esc(u.trash)}<span class="import">${I.importFile}${esc(u.importFile)}</span></div>
  </aside>

  <section class="main">
    <div class="tb tb-main">
      <span class="tb-title" data-k="wintitle">${esc(u.appTitle)}</span>
      <div class="segs">${Object.entries(t).map(([key, label]) => `<span class="sg${key === 'summary' ? ' on' : ''}" data-tab="${key}"><span>${esc(label)}</span></span>`).join('')}</div>
      <span class="tb-right"><span class="tb-exp">${I.share}<span>${esc(u.export)}</span><i></i>${chev}</span><span class="tb-more">${I.more}${chev}</span>${I.gear}</span>
    </div>

    <div class="empty">${I.waveform}<b><span class="empty-wide">${esc(u.empty[0])}</span><span class="empty-narrow">${esc((u.emptyNarrow ?? u.empty)[0])}</span></b><span class="empty-wide">${esc(u.empty[1])}</span><span class="empty-narrow">${esc((u.emptyNarrow ?? u.empty)[1])}</span></div>

    <div class="detail">
      <div class="head">
        <div class="h-row"><h3 class="mtitle" data-k="mtitle">${esc(u.recTitle)}</h3>${I.pencil}${I.addPerson}</div>
        <div class="meta"><span>${esc(u.date)}</span><span class="m-dur">${esc(u.duration)}</span>${m.speakers.map((_, i) => `<span class="m-spk">${who(i + 1)}${i + 1 === m.auto.speaker ? `<span class="auto">${esc(u.auto)}</span>` : ''}</span>`).join('')}</div>
        <div class="pickers"><span class="pop">${I.sliders}${esc(u.template)}・${esc(m.language)}${chev}</span><span class="pop pop-docs">${I.clip}<span>${esc(u.addDocs)}</span>${chev}</span></div>
        <div class="hb hb-status" data-k="banner"><span class="spin"></span><span data-k="bantext"></span><span class="bar" data-k="banbar"><i></i></span><span class="bbtn">${esc(u.cancel)}</span></div>
        <div class="hb hb-helper" data-k="helper"><span class="spin"></span><span>${esc(u.banner.naming)}</span><span class="bbtn">${esc(u.cancel)}</span></div>
        <div class="hb hb-draft" data-k="draft">${I.draft}<span>${esc(u.draft)}</span></div>
        <div class="hb hb-suggest" data-k="suggest">${I.guess}<span>${esc(u.suggest)}</span><span class="btn" data-k="suggestbtn">${esc(u.suggestOpen)}</span></div>
      </div>

      <div class="recbar">
        <span class="rb-state"><i class="dot"></i>${esc(u.recording)}<span class="rb-time" data-k="rbtime">00:00</span></span>
        <span class="vu-wrap">${I.mic}<span class="vu" data-k="vu1">${'<i></i>'.repeat(14)}</span></span>
        <span class="vu-wrap">${I.speaker}<span class="vu" data-k="vu2">${'<i></i>'.repeat(14)}</span></span>
        <span class="rb-btns">${btn(I.pause, u.pause)}${btn(I.star, u.bookmark, 'mark')}${btn(I.stop, u.stop, 'stop')}</span>
      </div>

      <div class="live">
        <div class="live-tx" data-k="livetx"${ml}><p class="live-hint" lang="${u.lang}">${esc(u.liveHint)}</p></div>
        <div class="mynotes">
          <b>${esc(u.myNotes)}</b>
          <small>${esc(u.notesHint)}</small>
          <div class="nbox" data-k="nbox"${ml}><span data-k="ntext"></span><i class="caret"></i></div>
        </div>
      </div>

      <div class="panes">
        <div class="pane p-wait"><p class="dim">${esc(u.waiting)}</p></div>

        <div class="pane p-summary">
          <div class="nbar"><span class="views">${u.views.map((v, i) => `<span${i ? '' : ' class="on"'}>${esc(v)}</span>`).join('')}</span><span class="rvb" data-k="rvb"><i>?</i><span data-k="revlabel">${esc(u.reviewTab)}</span>${chev}</span>${I.pencil}</div>
          <div class="rv" data-k="rv">
            <p class="dim">${esc(u.reviewIntro)}</p>
${m.questions.map(([time, q], i) => `            <div class="q" data-k="q${i + 1}">
              <div class="q-line"><b>${i + 1}</b>${ts(time)}<span class="qt"${ml}>${esc(q)}</span><span class="unskip">${esc(u.unskip)}</span></div>
              <div class="q-ans"><span class="field"${i === 0 ? ' data-k="ans1"' : ''}><span class="ph">${esc(u.answer)}</span><span class="val"${i === 0 ? ` data-k="ans1v"${ml}` : ''}></span><i class="caret"></i></span><span class="q-skip"${i === 1 ? ' data-k="skip2"' : ''}>${esc(u.skip)}</span></div>
            </div>`).join('\n')}
            <div class="rv-foot"><span class="dim">${esc(u.footnote)}</span><span class="btn prim dis" data-k="submit">${esc(u.submit.none)}</span></div>
          </div>
          <h4 class="in">${esc(u.headings[0])}</h4>
          <ul class="card in">
${m.summary.map(([text, time], i) => `            <li${ml}><span>${esc(text).replace('{due}', due)}</span>${ts(time, i === 1 ? 'ts13' : '')}</li>`).join('\n')}
          </ul>
          <h4 class="in">${esc(u.headings[1])}</h4>
          <ul class="card in">
${m.decisions.map(([text, time]) => `            <li${ml}><span>${esc(text)}</span>${ts(time)}</li>`).join('\n')}
          </ul>
          <h4 class="in">${esc(u.headings[2])}<span class="h-act">${I.checklist}${esc(u.reminders)}</span></h4>
          <div class="card in"><table>
            <tr>${u.tableHead.map((h) => `<th>${esc(h)}</th>`).join('')}<th></th></tr>
${m.actions.map(([owner, item, time, dueText], i) => `            <tr><td${ml}>${esc(owner)}</td><td${ml}>${esc(item)}</td><td>${i === 0 ? `<span class="due" data-k="due1">${esc(dueText)}</span>` : esc(dueText)}</td><td>${ts(time)}</td></tr>`).join('\n')}
          </table></div>
          <h4 class="in">${esc(u.headings[3])}</h4>
          <div class="card topics in">
${m.details.map(([h, p, time]) => `            <h5><span>${esc(h)}</span>${ts(time)}</h5>\n            <p>${esc(p)}</p>`).join('\n')}
          </div>
        </div>

        <div class="pane p-transcript">
          <div class="tx-tools"><span class="tfield">${I.search}${esc(u.txSearch)}</span><span class="btn">${esc(u.allSpeakers)}${I.updown}</span><span class="views">${u.wording.map((v, i) => `<span${i ? '' : ' class="on"'}>${esc(v)}</span>`).join('')}</span><span class="btn tx-fix">${esc(u.fixWording)}</span></div>
          <div class="nt-row">${I.note}<span>${esc(u.notesRow)}</span>${chev}<p data-k="notes" class="nt-body"${ml}>[00:06] ${esc(m.note)}</p></div>
          <div class="tx" data-k="tx">
${m.transcript.map(([at, n, text]) => `            <div class="row" data-at="${at}">${ts(`00:${String(at).padStart(2, '0')}`)}<span class="row-who">${who(n)}</span><p${ml}>${esc(text)}</p></div>`).join('\n')}
          </div>
        </div>

        <div class="pane p-ask" data-k="ask">
          <div class="ask-list">
            <div class="ask-empty"><h4>${esc(u.askTitle)}</h4><p class="dim">${esc(u.askIntro)}</p></div>
            <div class="ask-busy"><span class="spin"></span><span class="dim">${esc(u.answering)}</span><span class="lk">${esc(u.cancel)}</span></div>
            <div class="qa">
              <b${ml}>${esc(m.ask.question)}</b>
              <p${ml}>${esc(m.ask.answer)}</p>
              <small>${esc(u.sources)}</small>
${m.ask.cites.map(([time, quote], i) => `              <div class="cite"><span class="cite-n">①</span>${ts(time, i === 0 ? 'cite1' : '')}<span${ml}>${esc(quote)}</span></div>`).join('\n')}
            </div>
          </div>
          <div class="ask-bar"><span class="field" data-k="askfield"><span class="ph">${esc(u.askPlaceholder)}</span><span class="val" data-k="askval"${ml}></span><i class="caret"></i></span><span class="send-btn dis" data-k="askbtn">${I.up}</span></div>
        </div>
      </div>

      <div class="player">
        <span class="pl-btn" data-k="plbtn">${I.play}${I.pause.replace('<svg', '<svg class="i-pause"')}</span>
        <span class="pl-time" data-k="pltime">00:00</span>
        <span class="track" data-k="track"><span class="tband">${topics.map(([name, from, to], i) => `<i class="tp${i + 1}" data-from="${from}" data-to="${to}" style="left:${((from / LENGTH) * 100).toFixed(2)}%;width:calc(${(((to - from) / LENGTH) * 100).toFixed(2)}% - 2px)"${ml}>${esc(name)}</i>`).join('')}</span><span class="marks">${m.questions.map(([time]) => `<i style="left:${((seconds(time) / LENGTH) * 100).toFixed(1)}%"></i>`).join('')}</span><span class="blocks">${blocks}</span><i class="phead"></i></span>
        <span class="pl-time">00:${LENGTH}</span>
        <span class="pl-rate">1x${chev}</span>
      </div>
    </div>

    <div class="toast" data-k="toast"></div>
    <div class="popv" data-k="popv">
      <i class="pv-arrow"></i>
      <b class="pv-title">${esc(u.suggestTitle)}</b>
      <div class="pv-row"><i class="s${m.guess.speaker}"${ml}>${esc(m.speakers[m.guess.speaker - 1])}</i>${I.arrow}<b${ml}>${esc(m.guess.name)}</b><span class="pv-links"><span class="lk">${esc(u.ignore)}</span><span class="lk on" data-k="applybtn">${esc(u.apply)}</span></span></div>
      <div class="pv-why">${ts(m.guess.time)}<small${ml}>${esc(m.guess.reason)}</small></div>
      <div class="pv-foot"><small>${esc(u.applyHint)}</small><span class="btn prim">${esc(u.applyAll)}</span></div>
    </div>
  </section>
</div>
${I.cursor}`;
}

// 筆電的選單列右邊：Wi-Fi、電池、控制中心
const STATUS = '<svg viewBox="0 0 74 16" aria-hidden="true"><path d="M10 13.4a1.3 1.3 0 1 0 0-2.6 1.3 1.3 0 0 0 0 2.6zM4.9 8.9a7.3 7.3 0 0 1 10.2 0M2 5.8a11.4 11.4 0 0 1 16 0" fill="none" stroke="currentColor" stroke-width="1.7" stroke-linecap="round"/><rect x="28" y="3.6" width="19" height="9.4" rx="2.8" fill="none" stroke="currentColor" stroke-opacity=".5"/><rect x="29.6" y="5.2" width="13" height="6.2" rx="1.5" fill="currentColor"/><path d="M48.6 6.8v3c.7-.2 1.1-.8 1.1-1.5s-.4-1.3-1.1-1.5z" fill="currentColor" fill-opacity=".5"/><rect x="59.6" y="3.2" width="13" height="4.4" rx="2.2" fill="none" stroke="currentColor" stroke-width="1.2"/><rect x="59.6" y="9.4" width="13" height="4.4" rx="2.2" fill="none" stroke="currentColor" stroke-width="1.2"/><circle cx="62" cy="5.4" r="1.2" fill="currentColor"/><circle cx="70.2" cy="11.6" r="1.2" fill="currentColor"/></svg>';

// 示範放進一台畫出來的筆電（§29.2）：錄音時瀏海兩邊長出錄音島（紅點、時間），demo.js 加 recording
const onDesk = ({ menu, clock }, window, fallback) => laptop(`
<div class="menubar" aria-hidden="true"><b>${esc(menu[0])}</b>${menu.slice(1).map((x) => `<span>${esc(x)}</span>`).join('')}<span class="mb-right">${STATUS}<span>${esc(clock)}</span></span></div>
<div class="demo-box">${window}<noscript>${fallback}</noscript></div>
<div class="isle" aria-hidden="true"><i></i><span>00:00</span></div>
`);

// fallback：沒有 JavaScript 時顯示的截圖（<noscript>）；mac：筆電選單列的字、時間
export function demoSection(lang, { fallback, mac }) {
  const d = demoContent[lang];
  const data = {
    meetingLang: d.meetingLang,
    length: LENGTH,
    speed: d.speed,
    text: { status: d.ui.status, banner: d.ui.banner, bookmarked: d.ui.bookmarked, reviewTab: d.ui.reviewTab, submit: d.ui.submit, recTitle: d.ui.recTitle },
    meeting: { title: d.meeting.title, live: d.meeting.live, note: d.meeting.note, due: d.meeting.due, dueAfter: d.meeting.dueAfter, answer: d.meeting.answer,
      guess: { speaker: d.meeting.guess.speaker, name: d.meeting.guess.name, initial: initials(d.meeting.guess.name) }, question: d.meeting.ask.question },
    captions: d.captions,
    endCaption: d.endCaption,
    previewCaption: d.previewCaption,
    controls: d.controls,
  };
  const frame = `<div class="demo-frame"><div class="stage" aria-hidden="true">
<!--stage-->${windowMarkup(d)}<!--/stage-->
</div></div>`;
  return `<div class="demo" id="demo">
${onDesk(mac, frame, fallback)}
<div class="demo-bar" role="group" aria-label="${esc(d.controls.label)}">
  <button class="d-play" type="button" aria-label="${esc(d.controls.pause)}"><svg class="i-pause" viewBox="0 0 16 16" aria-hidden="true"><rect x="4" y="3" width="2.7" height="10" rx=".8"/><rect x="9.3" y="3" width="2.7" height="10" rx=".8"/></svg><svg class="i-play" viewBox="0 0 16 16" aria-hidden="true"><path d="M4.6 2.6v10.8L13.2 8z"/></svg><svg class="i-replay" viewBox="0 0 16 16" aria-hidden="true"><path d="M3.2 8.6a4.9 4.9 0 1 0 1.5-3.9" fill="none" stroke="currentColor" stroke-width="1.6" stroke-linecap="round"/><path d="M2.6 2.4v3.4H6z"/></svg><span class="d-label">${esc(d.controls.watch)}</span></button>
  <ol class="chapters" aria-label="${esc(d.controls.chapters)}">
${d.chapters.map((label, i) => `    <li><button type="button" data-ch="${i}"><i></i>${esc(label)}</button></li>`).join('\n')}
  </ol>
</div>
<p class="demo-cap"></p>
<script type="application/json" id="demo-data">${JSON.stringify(data).replace(/</g, '\\u003c')}</script>
</div>`;
}
