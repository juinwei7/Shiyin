// 首屏自動判斷平台（docs/website.md §4.12、§22.2）：首頁、Windows 頁照訪客的平台換掉首屏的下載按鈕、小字（data-alt-<平台>、data-alt-<平台>-href），
// 「也有…」那一行每個平台一個 <span>：data-on 是只給那些平台看的，data-off 是那些平台不看的。沒有 JavaScript、判斷不出來（iPad、Android）時照原本的
const ua = navigator.userAgent;
const platform = /iPhone/.test(ua) ? 'iphone' : /Windows/.test(ua) ? 'windows' : /Macintosh/.test(ua) && navigator.maxTouchPoints < 2 ? 'mac' : null;
if (platform) {
  for (const el of document.querySelectorAll(`[data-alt-${platform}]`)) {
    el.textContent = el.getAttribute(`data-alt-${platform}`);
    const href = el.getAttribute(`data-alt-${platform}-href`);
    if (href) el.setAttribute('href', href);
  }
  for (const el of document.querySelectorAll('[data-on]')) el.hidden = !el.dataset.on.split(' ').includes(platform);
  for (const el of document.querySelectorAll('[data-off]')) el.hidden = el.dataset.off.split(' ').includes(platform);
  // 下載區自己平台的那一台標「你正在用」。排第一只在第一屏的按鈕也換了的時候（§22.2）：用 Mac 的、看 iPhone 頁的不搬（§26.4）
  for (const list of document.querySelectorAll('.platforms')) {
    const card = list.querySelector(`[data-platform="${platform}"]`);
    if (!card) continue;
    if (platform !== 'mac' && list.firstElementChild.dataset.platform !== 'iphone') list.prepend(card);
    card.querySelector('.platform-you').hidden = false;
  }
}
// Windows ARM（Chrome、Edge 給得出架構）：下載按鈕直接給 ARM64 安裝檔，旁邊的小連結換成 x64
if (platform === 'windows') {
  navigator.userAgentData?.getHighEntropyValues(['architecture']).then(({ architecture }) => {
    if (architecture !== 'arm') return;
    for (const card of document.querySelectorAll('[data-platform="windows"]')) {
      const button = card.querySelector('a.download');
      const link = card.querySelector('.arm-link');
      const x64 = { href: button.getAttribute('href'), title: button.title };
      button.setAttribute('href', card.dataset.arm);
      button.title = card.dataset.armTitle;
      link.setAttribute('href', x64.href);
      link.title = x64.title;
      link.textContent = card.dataset.x64Label;
    }
  }).catch(() => {});
}
