// 首屏自動判斷平台（docs/website.md §4.12）：首頁用 Windows 的訪客、Windows 頁用 Mac 的訪客，
// 首屏的下載按鈕、小字、「也有…」換成自己平台的（data-alt-text、data-alt-href）。沒有 JavaScript、判斷不出來時照原本的
const ua = navigator.userAgent;
const platform = /Windows/.test(ua) ? 'windows' : /Macintosh/.test(ua) && navigator.maxTouchPoints < 2 ? 'mac' : null;
for (const el of document.querySelectorAll('[data-alt-when]')) {
  if (el.dataset.altWhen !== platform) continue;
  el.textContent = el.dataset.altText;
  if (el.dataset.altHref) el.setAttribute('href', el.dataset.altHref);
}
