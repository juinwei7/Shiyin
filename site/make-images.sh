#!/bin/bash
# 官網用的圖（docs/website.md §6），只能在 macOS 上跑（用系統的 sips 和 Chrome）。
# 截圖（docs/images）或圖示換過之後跑一次，連同 site/public 一起 commit。
#   - 截圖轉成 AVIF：原尺寸、960 寬，品質 60；淺色、深色各一張（<name>-dark.png，docs/website.md §16.5）；iPhone（含 Duo）、iPad 版只有原尺寸（§22.1、§29.10）
#   - favicon、apple-touch-icon
#   - 分享預覽圖 og.png、og-en.png、og-ja.png（1200×630，用 site/og.html 截圖；沒有 Chrome 就跳過）
set -euo pipefail
cd "$(dirname "$0")/.."
out=site/public

# Windows 版的截圖在 windows/ 底下（docs/website.md §16.1：原尺寸一份、960 寬一份）
# 長寬要是偶數（960 寬的版本也是）：sips 轉奇數尺寸的圖會產生壞掉的 AVIF（grid 不對），Chrome 看得到，Safari、Firefox 一片空白
# 每個資料夾要轉的截圖：Windows 的只有 summary 用在網頁上
names() {
  case "$1" in
    docs/images|docs/images/en) echo {summary,recording,transcript,mindmap,organize}{,-dark} ;;
    *) echo summary summary-dark ;;
  esac
}
for dir in docs/images docs/images/en docs/images/windows docs/images/en/windows; do
  for name in $(names "$dir"); do
    w=$(sips -g pixelWidth "$dir/$name.png" | awk '/pixelWidth/ {print $2}')
    h=$(sips -g pixelHeight "$dir/$name.png" | awk '/pixelHeight/ {print $2}')
    if (( w % 2 || h % 2 )); then
      echo "$dir/$name.png 是 ${w}×${h}：長寬要是偶數，請先裁切" >&2
      exit 1
    fi
  done
done
for dir in docs/images docs/images/en docs/images/windows docs/images/en/windows; do
  dst="$out/images${dir#docs/images}"
  mkdir -p "$dst"
  for name in $(names "$dir"); do
    sips -s format avif -s formatOptions 60 "$dir/$name.png" --out "$dst/$name.avif" >/dev/null
    sips -s format avif -s formatOptions 60 --resampleWidth 960 "$dir/$name.png" --out "$dst/$name-960.avif" >/dev/null
    # 縮出來的高度看實際的檔案：sips 有時捨去、有時進位，用算的會放過奇數
    small=$(sips -g pixelHeight "$dst/$name-960.avif" | awk '/pixelHeight/ {print $2}')
    if (( small % 2 )); then
      echo "$dir/$name.png 縮成 960 寬是高 ${small}：要偶數，上下裁掉幾列再跑一次" >&2
      exit 1
    fi
  done
done
# iPhone 版的截圖（docs/website.md §22.1，660×1434）：網頁上最寬 330 點，原尺寸一份就夠
for dir in docs/images/iphone docs/images/en/iphone; do
  dst="$out/images${dir#docs/images}"
  mkdir -p "$dst"
  for name in {list,notes,transcript,ask,mindmap}{,-dark}; do
    sips -s format avif -s formatOptions 60 "$dir/$name.png" --out "$dst/$name.avif" >/dev/null
  done
done
# iPad（1032×1376）、iPhone Duo 打開的內螢幕（1426×1002）的截圖（docs/website.md §29.10），都是原本的一半
for dir in docs/images/{,en/}{ipad,duo}; do
  dst="$out/images${dir#docs/images}"
  mkdir -p "$dst"
  for name in notes{,-dark}; do
    sips -s format avif -s formatOptions 60 "$dir/$name.png" --out "$dst/$name.avif" >/dev/null
  done
done
shasum -a 256 docs/images/{,en/}{summary,recording,transcript,mindmap,organize}{,-dark}.png docs/images/{windows/,en/windows/}summary{,-dark}.png docs/images/{iphone/,en/iphone/}{list,notes,transcript,ask,mindmap}{,-dark}.png docs/images/{,en/}{ipad,duo}/notes{,-dark}.png > "$out/images/sources.sha256"

sips -z 64 64 docs/images/icon.png --out "$out/favicon.png" >/dev/null
# 搜尋引擎會直接抓 /favicon.ico（docs/website.md §14.1）
sips -z 48 48 -s format ico docs/images/icon.png --out "$out/favicon.ico" >/dev/null
sips -z 180 180 docs/images/icon.png --out "$out/apple-touch-icon.png" >/dev/null

chrome="/Applications/Google Chrome.app/Contents/MacOS/Google Chrome"
if [ -x "$chrome" ]; then
  profile="$(mktemp -d)"
  for lang in zh en ja; do
    name=og.png; [ "$lang" != zh ] && name="og-$lang.png"
    "$chrome" --headless=new --disable-gpu --hide-scrollbars --user-data-dir="$profile" \
      --force-device-scale-factor=1 --window-size=1200,630 --virtual-time-budget=3000 \
      --screenshot="$PWD/$out/$name" "file://$PWD/site/og.html?$lang" 2>/dev/null
  done
  rm -rf "$profile"
else
  echo "找不到 Google Chrome，沒有更新分享預覽圖"
fi

ls -la "$out" "$out/images" "$out/images/en"
