// 使用情境分頁（docs/website.md §4.12）：「不只一般會議」，四個分頁照 app 的內建範本（Sources/Shiyin/Notes/Templates.swift），
// 點了換成那種範本整理出來的紀錄範例。段落的順序照 app 的紀錄畫面：摘要、決議、待辦、未決問題、議題，再接範本自己的段落。
// 分頁用 radio 做，不用 JavaScript（CSP 不允許 inline script）；卡片疊在同一格，高度是最高的那張，換分頁時頁面不跳。
// 會議是虛構的示範（跟首屏示範同一間 Lumio），日文版的介面用詞照 app 的英文（app 沒有日文介面），範本自己的段落照日文範本。

const esc = (s) => String(s).replace(/&/g, '&amp;').replace(/</g, '&lt;').replace(/>/g, '&gt;').replace(/"/g, '&quot;');

// 內建段落的名稱（app 的介面用詞；日文版的介面是英文）
const LABEL = {
  zh: { summary: '摘要', decisions: '決議', actionItems: '待辦', openQuestions: '未決問題', topics: '議題' },
  en: { summary: 'Summary', decisions: 'Decisions', actionItems: 'Action items', openQuestions: 'Open questions', topics: 'Topics' },
};
LABEL.ja = LABEL.en;

// 每一段：[段落 id 或範本的段落名稱, 內容]；內容是 [文字, 時間]，待辦是 [負責人, 事項, 期限]，議題是 [議題, 說明, 時間]
const U = {
  zh: {
    eyebrow: '範本', h2: '不只一般會議', group: '範本',
    lead: '選一個範本，紀錄就照那種場合的重點整理：一對一記回饋，訪談留下原話，課堂整理概念。也可以自己做範本。',
    cases: [
      { tab: '一對一', title: '怡君 × 小美 一對一', meta: '10/20・28 分鐘', sections: [
        ['summary', [['小美這兩週在做桂花拿鐵的包裝，第二版已經完成，印刷廠的打樣時間比預期長。', '00:35']]],
        ['actionItems', [['怡君', '跟行銷約好文案定稿的時間', '10/23'], ['小美', '問第二家印刷廠的打樣時間', '10/22']]],
        ['近況與進展', [['包裝第二版完成，門市說價格的字太小，這週改。', '03:10'], ['印刷廠打樣要 10 個工作天，可能壓到 10/15 上市。', '07:45']]],
        ['回饋', [['怡君給小美：跟門市同步的節奏很好，風險可以再早一點說出來。', '15:20']]],
        ['需要的支持', [['希望行銷先確認文案，避免改版後重印。', '19:05']]],
      ] },
      { tab: '訪談', title: '外帶顧客需求訪談', meta: '10/09・41 分鐘', sections: [
        ['summary', [['受訪者每天早上外帶，最在意等待時間；常用會員 App 預點，但取餐時常找不到杯子。', '00:50']]],
        ['topics', [['取餐流程', '預點的杯子沒有分區，尖峰時要在櫃台前找。', '11:30']]],
        ['受訪者背景', [['上班族，每週外帶 4、5 次，八成用會員 App 預點。', '01:20']]],
        ['重點引述', [['「早上趕時間，等超過五分鐘我就去別家了。」', '06:12'], ['「App 預點很好，但我常常找不到自己的杯子。」', '11:48']]],
        ['洞察與機會', [['取餐區的分區和叫號，是尖峰時段流失的關鍵。', '34:10'], ['預點完成時推播通知，可以減少在櫃台前等。', '36:40']]],
      ] },
      { tab: '課堂／演講', title: '門市新人訓練：手沖和出杯流程', meta: '10/16・52 分鐘', sections: [
        ['summary', [['講師說明手沖的三個變數，和尖峰時段的出杯順序。', '00:30']]],
        ['openQuestions', [['新 POS 的出杯提醒什麼時候上線？', '47:15']]],
        ['重點概念', [['粉水比 1:15：15 克的豆子配 225 毫升的水。', '05:40'], ['悶蒸 30 秒：讓咖啡粉排氣，萃取比較均勻。', '12:05'], ['先熱後冰：熱飲放久風味掉得快，先出。', '28:30']]],
        ['問答', [['問：尖峰時可以一次悶蒸兩杯嗎？答：可以，但兩杯的粉量要一樣，時間照算。', '41:20']]],
      ] },
      { tab: '腦力激盪', title: '秋季新品宣傳發想', meta: '10/14・35 分鐘', sections: [
        ['summary', [['為桂花拿鐵上市發想宣傳點子，決定先做 Instagram 口味投票。', '00:25']]],
        ['decisions', [['先做 Instagram 的第三款口味投票', '29:40']]],
        ['actionItems', [['阿傑', 'Instagram 投票貼文和圖', '10/24']]],
        ['點子清單', [['「金秋桂香」系列名（家豪）', '03:15'], ['門市限定杯套，集滿三款換贈品（阿傑）', '07:50'], ['Instagram 投票決定第三款口味（小美）', '12:30'], ['跟書店聯名的閱讀套餐（怡君）', '18:05']]],
        ['評估與取捨', [['投票成本低又能互動，先做；書店聯名要談合作，時程來不及，留到冬季。', '26:10']]],
      ] },
    ],
  },
  en: {
    eyebrow: 'Templates', h2: 'Not just team meetings', group: 'Templates',
    lead: 'Pick a template and the notes follow what matters in that setting: feedback for one-on-ones, quotes for interviews, concepts for lectures. You can make your own, too.',
    cases: [
      { tab: 'One-on-one', title: 'Grace × Mia one-on-one', meta: 'Oct 20 · 28 min', sections: [
        ['summary', [['Mia spent the last two weeks on the osmanthus latte packaging. Version two is done, but the printer’s proofs are taking longer than expected.', '00:35']]],
        ['actionItems', [['Grace', 'Agree a copy deadline with Marketing', '10/23'], ['Mia', 'Ask a second printer about proof times', '10/22']]],
        ['Updates and progress', [['Packaging v2 is done; stores say the price text is too small, so it gets fixed this week.', '03:10'], ['Proofs take 10 business days, which could squeeze the Oct 15 launch.', '07:45']]],
        ['Feedback', [['Grace to Mia: great rhythm keeping stores in the loop; flag risks a little earlier.', '15:20']]],
        ['Support needed', [['Wants Marketing to lock the copy first so nothing gets reprinted.', '19:05']]],
      ] },
      { tab: 'Interview', title: 'Takeaway customer interview', meta: 'Oct 9 · 41 min', sections: [
        ['summary', [['Buys takeaway every morning and cares most about wait time; preorders in the app but often can’t find the cup at pickup.', '00:50']]],
        ['topics', [['Pickup', 'Preordered cups aren’t sorted, so at peak times people search at the counter.', '11:30']]],
        ['Interviewee background', [['Office worker; takeaway 4–5 times a week, about 80% preordered in the app.', '01:20']]],
        ['Key quotes', [['“If I wait more than five minutes in the morning, I go somewhere else.”', '06:12'], ['“Preordering is great, but I can never find my cup.”', '11:48']]],
        ['Insights and opportunities', [['Pickup zones and calling names are where peak-time customers drop off.', '34:10'], ['A push notification when the order is ready would cut waiting at the counter.', '36:40']]],
      ] },
      { tab: 'Lecture / talk', title: 'New staff training: pour-over and drink order', meta: 'Oct 16 · 52 min', sections: [
        ['summary', [['The trainer covered the three variables of pour-over and the drink order at peak times.', '00:30']]],
        ['openQuestions', [['When does the new POS drink reminder go live?', '47:15']]],
        ['Key concepts', [['Ratio 1:15: 15 g of beans to 225 ml of water.', '05:40'], ['Bloom for 30 seconds so the grounds degas and extract evenly.', '12:05'], ['Hot before iced: hot drinks lose flavor fastest, so they go out first.', '28:30']]],
        ['Q&A', [['Q: Can we bloom two cups at once at peak times? A: Yes, as long as both use the same dose and the same timing.', '41:20']]],
      ] },
      { tab: 'Brainstorm', title: 'Fall launch promo ideas', meta: 'Oct 14 · 35 min', sections: [
        ['summary', [['Ideas to promote the osmanthus latte launch; the Instagram flavor poll goes first.', '00:25']]],
        ['decisions', [['Run an Instagram poll for the third flavor first', '29:40']]],
        ['actionItems', [['Jay', 'Instagram poll post and images', '10/24']]],
        ['Ideas', [['“Golden Autumn” series name (Kevin)', '03:15'], ['Store-only cup sleeves; collect three for a gift (Jay)', '07:50'], ['Instagram poll for the third flavor (Mia)', '12:30'], ['Reading set with a bookstore (Grace)', '18:05']]],
        ['Evaluation and trade-offs', [['The poll is cheap and gets people involved, so it goes first; the bookstore deal needs a partner and won’t make the timeline, so it waits for winter.', '26:10']]],
      ] },
    ],
  },
  ja: {
    eyebrow: 'テンプレート', h2: '定例会議だけじゃない', group: 'Templates',
    lead: 'テンプレートを選ぶと、その場面に合わせて議事録をまとめます。1on1 ならフィードバック、インタビューなら発言、授業なら重要な概念。自分で作ることもできます。',
    cases: [
      { tab: 'One-on-one', title: '田中 × 小川 1on1', meta: '10/20・28 分', sections: [
        ['summary', [['小川さんはこの 2 週間、金木犀ラテのパッケージを担当。第 2 版は完成したが、印刷所の校正に予想より時間がかかっている。', '00:35']]],
        ['actionItems', [['田中', 'マーケティングと原稿の確定日を決める', '10/23'], ['小川', '別の印刷所に校正の日数を確認', '10/22']]],
        ['近況と進捗', [['パッケージ第 2 版が完成。店舗から価格の文字が小さいと指摘があり、今週直す。', '03:10'], ['校正に 10 営業日かかり、10/15 の発売に響く可能性がある。', '07:45']]],
        ['フィードバック', [['田中さんから小川さんへ：店舗との共有のペースがいい。リスクはもう少し早めに伝えてほしい。', '15:20']]],
        ['必要なサポート', [['刷り直しを避けるため、先にマーケティングで原稿を確定してほしい。', '19:05']]],
      ] },
      { tab: 'Interview', title: 'テイクアウト顧客インタビュー', meta: '10/09・41 分', sections: [
        ['summary', [['毎朝テイクアウトし、待ち時間を最も気にしている。会員アプリで事前注文するが、受け取り時にカップが見つからないことが多い。', '00:50']]],
        ['topics', [['受け取りの流れ', '事前注文のカップが分けて置かれておらず、混雑時はカウンターの前で探すことになる。', '11:30']]],
        ['回答者の背景', [['会社員。週に 4〜5 回テイクアウトし、8 割は会員アプリで事前注文。', '01:20']]],
        ['主な発言', [['「朝は急いでいるので、5 分以上待つなら別の店に行きます。」', '06:12'], ['「事前注文は便利だけど、自分のカップがいつも見つからない。」', '11:48']]],
        ['気づきと機会', [['受け取りエリアの区分けと呼び出しが、混雑時の離脱の分かれ目。', '34:10'], ['注文ができたらプッシュ通知を送れば、カウンターでの待ちを減らせる。', '36:40']]],
      ] },
      { tab: 'Lecture / talk', title: '新人研修：ハンドドリップと提供の順番', meta: '10/16・52 分', sections: [
        ['summary', [['講師がハンドドリップの 3 つの変数と、混雑時の提供の順番を説明した。', '00:30']]],
        ['openQuestions', [['新しい POS の提供リマインダーはいつから使える？', '47:15']]],
        ['重要な概念', [['粉と湯の比率 1:15：豆 15 g に湯 225 ml。', '05:40'], ['蒸らし 30 秒：粉のガスを抜き、抽出を均一にする。', '12:05'], ['ホットが先、アイスが後：ホットは時間とともに風味が落ちやすいので先に出す。', '28:30']]],
        ['質疑応答', [['質問：混雑時に 2 杯同時に蒸らしてもいい？　回答：いい。ただし 2 杯の粉の量をそろえ、時間は同じに。', '41:20']]],
      ] },
      { tab: 'Brainstorm', title: '秋の新商品 プロモーションのアイデア出し', meta: '10/14・35 分', sections: [
        ['summary', [['金木犀ラテの発売に向けたプロモーション案を出し、まず Instagram のフレーバー投票を行うことにした。', '00:25']]],
        ['decisions', [['3 つ目のフレーバーを決める Instagram 投票を先に行う', '29:40']]],
        ['actionItems', [['中村', 'Instagram 投票の投稿と画像', '10/24']]],
        ['アイデア一覧', [['「金秋キンモクセイ」シリーズ名（佐藤）', '03:15'], ['店舗限定のカップスリーブ、3 種集めると景品（中村）', '07:50'], ['Instagram 投票で 3 つ目のフレーバーを決める（小川）', '12:30'], ['書店とコラボした読書セット（田中）', '18:05']]],
        ['評価と取捨選択', [['投票は低コストで参加感もあるので先に実施。書店コラボは提携の交渉が必要でスケジュールに間に合わないため冬に回す。', '26:10']]],
      ] },
    ],
  },
};

const DOC = '<svg viewBox="0 0 16 16" width="14" height="14" aria-hidden="true"><path fill="none" stroke="currentColor" stroke-width="1.3" stroke-linejoin="round" d="M4 1.8h5.2L12.5 5v8.7c0 .3-.2.5-.5.5H4c-.3 0-.5-.2-.5-.5V2.3c0-.3.2-.5.5-.5zM9 1.8v3.4h3.4"/></svg>';

// 一個段落：內建段落用 app 的名稱，範本自己的段落直接用範本的名稱
function section(lang, [id, items]) {
  const label = LABEL[lang][id] ?? id;
  let body;
  if (id === 'actionItems') {
    body = `<div class="uc-todos">${items.map(([who, what, due]) => `<div class="uc-todo"><b>${esc(who)}</b><span>${esc(what)}</span><em>${esc(due)}</em></div>`).join('')}</div>`;
  } else if (id === 'topics') {
    body = `<ul class="uc-items">${items.map(([topic, text, time]) => `<li><span class="uc-time">${time}</span><span><b>${esc(topic)}</b>　${esc(text)}</span></li>`).join('')}</ul>`;
  } else {
    body = `<ul class="uc-items">${items.map(([text, time]) => `<li><span class="uc-time">${time}</span><span>${esc(text)}</span></li>`).join('')}</ul>`;
  }
  return `<div class="uc-sec"><h4>${esc(label)}</h4>${body}</div>`;
}

/** 首頁的「不只一般會議」一段（主線放進首頁、加上色帶） */
export function useCasesSection(lang) {
  const u = U[lang];
  const name = `uc-${lang}`;
  const radios = u.cases.map((_, i) => `<input class="uc-r uc-r${i}" type="radio" name="${name}" id="${name}-${i}"${i === 0 ? ' checked' : ''}>`).join('\n  ');
  const tabs = u.cases.map((c, i) => `<label class="uc-l${i}" for="${name}-${i}">${esc(c.tab)}</label>`).join('');
  const cards = u.cases.map((c, i) => `<article class="uc-card uc-c${i}">
      <header class="uc-head"><span class="uc-chip">${esc(c.tab)}</span><h3>${DOC}${esc(c.title)}</h3><span class="uc-meta">${esc(c.meta)}</span></header>
      ${c.sections.map((s) => section(lang, s)).join('\n      ')}
    </article>`).join('\n    ');
  return `<section class="uc band" id="templates" data-reveal>
<div class="uc-text">
  <p class="eyebrow">${esc(u.eyebrow)}</p>
  <h2>${esc(u.h2)}</h2>
  <p class="uc-lead">${esc(u.lead)}</p>
</div>
<div class="uc-tabs">
  ${radios}
  <div class="uc-bar">${tabs}</div>
  <div class="uc-cards">
    <!--stage-->${cards}<!--/stage-->
  </div>
</div>
</section>`;
}
