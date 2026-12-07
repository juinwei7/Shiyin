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
}
