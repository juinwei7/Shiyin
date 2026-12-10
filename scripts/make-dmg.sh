#!/bin/bash
# 產生發布用的 DMG（design §12、§16.7、R10.1）：拾音.app、Applications 捷徑、中英文安裝說明、第三方授權
# 用法：scripts/make-dmg.sh   （會先跑 release 建置）
#   SHIYIN_UPDATE_URL=https://…/shiyin-update.json  寫進 app，之後可以 app 內更新
#   SHIYIN_USAGE_URL=https://…                      寫進 app 的匿名使用統計網址（design §30.6）；沒帶就不送統計
#   SHIYIN_RELEASE_NOTES="這版改了什麼"               寫進更新資訊
#   SHIYIN_DEVELOPER_ID=1                           用 Developer ID 簽，app 和 DMG 都送 Apple 公證、釘上（design §112.2）。
#       公證的帳密：本機用鑰匙圈的設定 shiyin-notary；CI 設 SHIYIN_NOTARY_KEY_FILE（.p8 的路徑）、SHIYIN_NOTARY_KEY_ID、SHIYIN_NOTARY_ISSUER
#   SHIYIN_SCRATCH=<資料夾>                          建置的位置（同 build-app.sh），預設 ~/Library/Caches/ShiyinBuild
set -euo pipefail
cd "$(dirname "$0")/.."
ROOT="$(pwd)"
SCRATCH="${SHIYIN_SCRATCH:-$HOME/Library/Caches/ShiyinBuild}"
VERSION="$(/usr/libexec/PlistBuddy -c 'Print CFBundleShortVersionString' Resources/Info.plist)"
STAGE="$SCRATCH/dmg-stage"
OUT_DIR="$SCRATCH/dist"
DMG="$OUT_DIR/Shiyin-${VERSION}.dmg"

# 送 Apple 公證、等結果（design §112.2）：不是 Accepted 就印出原因、失敗
NOTARY=(--keychain-profile shiyin-notary)
if [ -n "${SHIYIN_NOTARY_KEY_FILE:-}" ]; then
  NOTARY=(--key "$SHIYIN_NOTARY_KEY_FILE" --key-id "${SHIYIN_NOTARY_KEY_ID:?}" --issuer "${SHIYIN_NOTARY_ISSUER:?}")
fi
notarize() {
  local result id status
  result="$(xcrun notarytool submit "$1" "${NOTARY[@]}" --wait --output-format json)"
  id="$(printf '%s' "$result" | /usr/bin/python3 -c 'import json, sys; print(json.load(sys.stdin).get("id", ""))')"
  status="$(printf '%s' "$result" | /usr/bin/python3 -c 'import json, sys; print(json.load(sys.stdin).get("status", ""))')"
  echo "公證 $(basename "$1")：${status}（${id}）"
  if [ "$status" != "Accepted" ]; then
    [ -n "$id" ] && xcrun notarytool log "$id" "${NOTARY[@]}" || true
    exit 1
  fi
}

scripts/build-app.sh
rm -rf "$STAGE"
mkdir -p "$STAGE" "$OUT_DIR"
if [ "${SHIYIN_DEVELOPER_ID:-}" = "1" ]; then
  # app 先公證、釘上（離線第一次打開也不會被擋）；送的是 zip，釘在 app 上
  ZIP="$SCRATCH/notarize-app.zip"
  rm -f "$ZIP"
  ditto -c -k --keepParent "$SCRATCH/app/Shiyin.app" "$ZIP"
  notarize "$ZIP"
  rm -f "$ZIP"
  xcrun stapler staple "$SCRATCH/app/Shiyin.app"
fi
ditto "$SCRATCH/app/Shiyin.app" "$STAGE/Shiyin.app"   # Finder 會依在地化設定顯示成「拾音」
# 中英文共用一個 DMG：捷徑和磁碟名稱用不分語言的英文
ln -s /Applications "$STAGE/Applications"
# 安裝說明：HTML 用系統的文字排版轉成 PDF；Developer ID 版拿掉「第一次打開被擋」那段（design §112.6）
GUIDE_ZH=scripts/install-guide.html
GUIDE_EN=scripts/install-guide.en.html
if [ "${SHIYIN_DEVELOPER_ID:-}" = "1" ]; then
  GUIDE_ZH="$SCRATCH/install-guide.devid.html"
  GUIDE_EN="$SCRATCH/install-guide.devid.en.html"
  python3 scripts/install-guide-variant.py scripts/install-guide.html "$GUIDE_ZH"
  python3 scripts/install-guide-variant.py scripts/install-guide.en.html "$GUIDE_EN"
fi
swift scripts/html-to-pdf.swift "$GUIDE_ZH" "$STAGE/安裝說明.pdf"
swift scripts/html-to-pdf.swift "$GUIDE_EN" "$STAGE/Install Guide.pdf"
cp Resources/ThirdPartyLicenses.txt "$STAGE/Third-Party Licenses.txt"   # 第三方授權（design §12.1、R13.1）
cp LICENSE "$STAGE/License.txt"   # 拾音自己的授權（AGPL-3.0，R13.4）

rm -f "$DMG"
# CI 上 hdiutil 偶爾會回「資源忙碌」，最多試三次
for attempt in 1 2 3; do
  hdiutil create -volname "Shiyin ${VERSION}" -srcfolder "$STAGE" -fs HFS+ -format UDZO -ov "$DMG" >/dev/null && break
  [ "$attempt" = 3 ] && exit 1
  echo "hdiutil 失敗，5 秒後重試（第 ${attempt} 次）"
  sleep 5
done
rm -rf "$STAGE"
[ -L "$ROOT/dist" ] || { rm -rf "$ROOT/dist"; ln -s "$OUT_DIR" "$ROOT/dist"; }

if [ "${SHIYIN_DEVELOPER_ID:-}" = "1" ]; then
  # DMG 也用 Developer ID 簽、公證、釘上。簽章的身分同 build-app.sh（簽章專用的鑰匙圈，簽的時候暫時加進搜尋清單）
  SIGN_DIR="$HOME/Library/Application Support/ShiyinSigning"
  SIGN_KC="$SIGN_DIR/shiyin-signing.keychain-db"
  security unlock-keychain -p "$(cat "$SIGN_DIR/password")" "$SIGN_KC"
  DEVELOPER_ID="$(security find-identity -v -p codesigning "$SIGN_KC" | awk '/Developer ID Application:/ && /\(YBKD3L94QR\)/ {print $2; exit}')"
  [ -n "$DEVELOPER_ID" ] || { echo "找不到 Developer ID 的簽章身分" >&2; exit 1; }
  ORIG_KCS=()
  while IFS= read -r kc; do ORIG_KCS+=("$kc"); done < <(security list-keychains -d user | sed -e 's/^[[:space:]]*"//' -e 's/"$//')
  restore_keychains() { security list-keychains -d user -s ${ORIG_KCS[@]+"${ORIG_KCS[@]}"}; }
  trap restore_keychains EXIT
  security list-keychains -d user -s "$SIGN_KC" ${ORIG_KCS[@]+"${ORIG_KCS[@]}"}
  codesign --force --sign "$DEVELOPER_ID" --keychain "$SIGN_KC" --timestamp "$DMG"
  restore_keychains
  trap - EXIT
  notarize "$DMG"
  xcrun stapler staple "$DMG"
  # 檢查：Gatekeeper 認得（公證過的 Developer ID）、兩個都釘好了
  spctl -a -vv "$SCRATCH/app/Shiyin.app" 2>&1 | tail -3
  spctl -a -t open --context context:primary-signature -vv "$DMG" 2>&1 | tail -3
  xcrun stapler validate "$SCRATCH/app/Shiyin.app"
  xcrun stapler validate "$DMG"
fi

# 更新資訊（design §12、R10.6）：跟 DMG 放在同一個位置；更新內容可以用 SHIYIN_RELEASE_NOTES 帶入
SHA="$(shasum -a 256 "$DMG" | cut -d' ' -f1)"
# 更新網址是 GitHub 的 releases/latest/download/ 時，DMG 寫這一版 tag 底下的完整網址（D253）：
# 相對路徑會解析到 latest，下一版一發布，還開著的舊詢問按「下載並更新」就 404
DMG_URL="$(basename "$DMG")"
case "${SHIYIN_UPDATE_URL:-}" in
  https://github.com/*/releases/latest/download/*)
    DMG_URL="${SHIYIN_UPDATE_URL%%/releases/latest/download/*}/releases/download/v${VERSION}/${DMG_URL}" ;;
esac
VERSION="$VERSION" DMG_URL="$DMG_URL" SHA="$SHA" NOTES="${SHIYIN_RELEASE_NOTES:-}" \
  /usr/bin/python3 -c 'import json, os; print(json.dumps({"version": os.environ["VERSION"], "url": os.environ["DMG_URL"], "sha256": os.environ["SHA"], "notes": os.environ["NOTES"]}, ensure_ascii=False, indent=2))' \
  > "$OUT_DIR/shiyin-update.json"

echo "已產生：${DMG}（專案裡的 dist/ 指向這裡）"
echo "更新資訊：${OUT_DIR}/shiyin-update.json（跟 DMG 一起上傳到更新網址的位置）"
du -h "$DMG"
