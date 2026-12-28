// 躲在右邊的小精靈（docs/website.md §28）：送哪一個兌換碼、三種語言的字。樣子和動作在 sprite.ts、sprite.css。
// 建置時問雲端這個碼還能不能兌、送什麼（天數、方案照後台設的，這裡不寫死）；結束了、兌滿了、問不到就不放。

import { readFile } from 'node:fs/promises';
import { content, LANGS } from './content.mjs';
import { escape } from './pages.mjs';

// 後台「兌換碼」那一組的共用碼（雲端的 design §21）：換一次活動就改這裡
export const GIFT_CODE = 'SHIYIN20';

// 對話框的字（HTML）。{days}、{plan} 從雲端來；plan 是送會員天數的，other 是送其他東西的（用後台寫的標題）；until 的 {date} 在瀏覽器裡填（看的人的時區）
const TEXT = {
  zh: {
    label: '有一隻小精靈躲在旁邊，點一下看看',
    title: '咦，被你聽到了！',
    plan: { desc: '送你 <b>{days}&nbsp;天拾音雲端&nbsp;{plan}</b>：轉錄和整理都交給雲端，不用自己設定&nbsp;AI。', claim: '領取 {days}&nbsp;天', meta: '不用信用卡，到期自動回到免費方案' },
    other: { desc: '這個送你：<b>{title}</b>', claim: '領取', meta: '' },
    until: '{date} 截止',
    copy: '複製', copied: '已複製', close: '關閉',
  },
  en: {
    label: 'Someone is peeking from the side. Click to say hi',
    title: 'Oh, you heard me!',
    plan: { desc: 'Here’s <b>{days} days of Shiyin Cloud {plan}</b>: transcription and notes in the cloud, no AI to set up.', claim: 'Claim {days} days', meta: 'No credit card. Back to Free when it ends' },
    other: { desc: 'This is for you: <b>{title}</b>', claim: 'Claim', meta: '' },
    until: 'Claim by {date}',
    copy: 'Copy', copied: 'Copied', close: 'Close',
  },
  ja: {
    label: '小さな精霊が横からのぞいています。クリックしてみてください',
    title: 'あっ、聞こえちゃった？',
    plan: { desc: '<b>拾音クラウド {plan} を {days}&nbsp;日分</b>プレゼント。文字起こしも要約もクラウドにおまかせ、AI の設定はいりません。', claim: '{days}&nbsp;日分を受け取る', meta: 'カード登録不要、終了後は無料プランへ' },
    other: { desc: 'こちらをプレゼント：<b>{title}</b>', claim: '受け取る', meta: '' },
    until: '{date} まで受け取れます',
    copy: 'コピー', copied: 'コピー済み', close: '閉じる',
  },
};
// 雲端說不能兌的原因（雲端 design §21.2），寫在建置的紀錄
const WHY = { not_found: '後台沒有這個碼，或停用了', not_started: '還沒開始', ended: '結束或暫停了', full: '兌滿了', used: '用過了' };

const fill = (text, values) => text.replace(/\{(\w+)\}/g, (_, key) => escape(String(values[key] ?? '')));

/** 雲端的 /web/v1/redeem/check（不用登入）：回 { ok, problem, title, rewards, endsAt }；file 是同樣格式的檔案（本機、測試） */
async function check({ api, site, file }) {
  if (file) return JSON.parse(await readFile(file, 'utf8'));
  const res = await fetch(`${api}/web/v1/redeem/check`, {
    method: 'POST', headers: { 'Content-Type': 'application/json', Origin: site }, body: JSON.stringify({ code: GIFT_CODE }), signal: AbortSignal.timeout(10000),
  });
  const data = await res.json().catch(() => null);
  if (data?.error?.kind === 'not_found') return { ok: false, problem: { kind: 'not_found' } };
  if (!res.ok || !data) throw new Error(`HTTP ${res.status}`);
  return data;
}

/** 問不到（斷線、雲端出錯）就等一下再問，最多三次：平常一天才建置一次，沒問到小精靈就不見一天 */
async function ask(options) {
  for (let tries = 1; ; tries++) {
    try { return await check(options); } catch (e) { if (options.file || tries === 3) throw e; }
    await new Promise((resolve) => { setTimeout(resolve, tries * 2000); });
  }
}

/** 放進 script 的 GIFT；不放的時候 gift 是 null。note 印在建置的紀錄 */
export async function loadGift({ api, site, file, offline = false }) {
  if (!file && offline) return { gift: null, note: '離線建置，不放' };
  let offer;
  try { offer = await ask({ api, site, file }); } catch (e) {
    return { gift: null, note: `問不到雲端（${e.message}），這次不放` };
  }
  if (!offer.ok) return { gift: null, note: `${GIFT_CODE} 現在不能兌（${WHY[offer.problem?.kind] ?? offer.problem?.kind}），不放` };
  const reward = offer.rewards?.find((r) => r.kind === 'plan' && r.days);
  const text = {};
  for (const lang of LANGS) {
    const t = TEXT[lang];
    const kind = reward ? t.plan : t.other;
    const title = offer.title?.[lang] ?? offer.title?.zh;
    const values = { days: reward?.days, plan: reward?.plan?.name, title };
    text[lang] = {
      label: t.label, title: t.title, copy: t.copy, copied: t.copied, close: t.close,
      desc: fill(kind.desc, values),
      claim: fill(kind.claim, values),
      until: t.until, meta: kind.meta,
      href: `${content[lang].prefix}/redeem/#${GIFT_CODE}`,
    };
  }
  return { gift: { code: GIFT_CODE, endsAt: offer.endsAt ?? null, text }, note: `${GIFT_CODE}，${reward ? `${reward.plan.name} ${reward.days} 天` : offer.title?.zh}${offer.endsAt ? `，到 ${offer.endsAt}` : ''}` };
}
