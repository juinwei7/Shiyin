#!/bin/zsh
# 驗證 app 內更新用（tasks T-F6）：用 build/Shiyin.app（先跑 scripts/build-app.sh）做出測試用的更新檔。
# 用法：scripts/dev/make-update-fixtures.sh <輸出資料夾>
# 然後在輸出資料夾跑 `python3 -m http.server 18765 --bind 127.0.0.1`，用 shiyinctl setupdateurl 指到下面的 JSON：
#   good.json    正常的新版（目前版本的修訂號加 1，同樣的簽法）
#   badsha.json  SHA-256 不符
#   badsig.json  簽章的 identifier 不同
#   same.json    版本跟目前一樣
#   devid.json   Developer ID 簽的新版（design §112.3；鑰匙圈裡有 Developer ID 的身分才做）。自簽的版本要能更新成它
# 環境變數：SHIYIN_FIXTURE_SRC 換來源的 app（預設 ~/Library/Caches/ShiyinBuild/app/Shiyin.app）；
#   SHIYIN_FIXTURE_HOME、SHIYIN_FIXTURE_CHANNEL 寫進新版的 Info.plist（ShiyinDebugHome、ShiyinDebugChannel）：
#   替換完是用 open 重新打開的、不帶環境變數，**不設的話裝好的那一份會開到正式的資料**
set -euo pipefail
OUT="${1:?要給輸出資料夾}"
SRC="${SHIYIN_FIXTURE_SRC:-$HOME/Library/Caches/ShiyinBuild/app/Shiyin.app}"
rm -rf "$OUT"; mkdir -p "$OUT/good" "$OUT/other"
mkdmg() { hdiutil create -volname "Shiyin Test" -srcfolder "$1" -fs HFS+ -format UDZO -ov "$2" >/dev/null; }
# 版本號跟著建置出來的 app 走：3.1.0 → 新版 3.1.1
CUR="$(/usr/libexec/PlistBuddy -c "Print :CFBundleShortVersionString" "$SRC/Contents/Info.plist")"
NEXT="${CUR%.*}.$(( ${CUR##*.} + 1 ))"

ditto "$SRC" "$OUT/good/Shiyin.app"
/usr/libexec/PlistBuddy -c "Set :CFBundleShortVersionString $NEXT" "$OUT/good/Shiyin.app/Contents/Info.plist"
[ -n "${SHIYIN_FIXTURE_HOME:-}" ] && /usr/libexec/PlistBuddy -c "Add :ShiyinDebugHome string $SHIYIN_FIXTURE_HOME" "$OUT/good/Shiyin.app/Contents/Info.plist"
[ -n "${SHIYIN_FIXTURE_CHANNEL:-}" ] && /usr/libexec/PlistBuddy -c "Add :ShiyinDebugChannel string $SHIYIN_FIXTURE_CHANNEL" "$OUT/good/Shiyin.app/Contents/Info.plist"
codesign --force --sign - "$OUT/good/Shiyin.app/Contents/Frameworks/whisper.framework"
codesign --force --sign - --identifier com.weiwei.shiyin -r='designated => identifier "com.weiwei.shiyin"' "$OUT/good/Shiyin.app"
mkdmg "$OUT/good" "$OUT/Shiyin-$NEXT.dmg"

ditto "$OUT/good/Shiyin.app" "$OUT/other/Shiyin.app"
codesign --force --sign - --identifier com.example.notshiyin -r='designated => identifier "com.example.notshiyin"' "$OUT/other/Shiyin.app"
mkdmg "$OUT/other" "$OUT/Shiyin-$NEXT-other.dmg"

# Developer ID 簽的新版：簽章專用的鑰匙圈裡有身分才做（簽的時候暫時把鑰匙圈加進搜尋清單，同 build-app.sh）
SIGN_DIR="$HOME/Library/Application Support/ShiyinSigning"
SIGN_KC="$SIGN_DIR/shiyin-signing.keychain-db"
DEVID=""
if [ -f "$SIGN_KC" ] && [ -f "$SIGN_DIR/password" ]; then
  security unlock-keychain -p "$(cat "$SIGN_DIR/password")" "$SIGN_KC" 2>/dev/null || true
  DEVID="$(security find-identity -v -p codesigning "$SIGN_KC" 2>/dev/null | awk '/Developer ID Application:/ {print $2; exit}')"
fi
if [ -n "$DEVID" ]; then
  mkdir -p "$OUT/devid"
  ditto "$OUT/good/Shiyin.app" "$OUT/devid/Shiyin.app"
  ORIG_KCS=("${(@f)$(security list-keychains -d user | sed -e 's/^[[:space:]]*"//' -e 's/"$//')}")
  security list-keychains -d user -s "$SIGN_KC" "${ORIG_KCS[@]}"
  {
    for framework in "$OUT/devid/Shiyin.app/Contents/Frameworks/"*.framework; do
      codesign --force --sign "$DEVID" --keychain "$SIGN_KC" --options runtime --timestamp "$framework"
    done
    codesign --force --sign "$DEVID" --keychain "$SIGN_KC" --options runtime --timestamp --identifier com.weiwei.shiyin "$OUT/devid/Shiyin.app"
  } always { security list-keychains -d user -s "${ORIG_KCS[@]}" }
  mkdmg "$OUT/devid" "$OUT/Shiyin-$NEXT-devid.dmg"
fi

GOOD="$(shasum -a 256 "$OUT/Shiyin-$NEXT.dmg" | cut -d' ' -f1)"
OTHER="$(shasum -a 256 "$OUT/Shiyin-$NEXT-other.dmg" | cut -d' ' -f1)"
ZERO="0000000000000000000000000000000000000000000000000000000000000000"
manifest() { printf '{"version":"%s","url":"%s","sha256":"%s","notes":"%s"}\n' "$@"; }
manifest "$NEXT" "Shiyin-$NEXT.dmg" "$GOOD" "測試用的更新" > "$OUT/good.json"
manifest "$NEXT" "Shiyin-$NEXT.dmg" "$ZERO" "" > "$OUT/badsha.json"
manifest "$NEXT" "Shiyin-$NEXT-other.dmg" "$OTHER" "" > "$OUT/badsig.json"
manifest "$CUR" "Shiyin-$NEXT.dmg" "$GOOD" "" > "$OUT/same.json"
if [ -n "$DEVID" ]; then
  manifest "$NEXT" "Shiyin-$NEXT-devid.dmg" "$(shasum -a 256 "$OUT/Shiyin-$NEXT-devid.dmg" | cut -d' ' -f1)" "Developer ID 簽的測試更新" > "$OUT/devid.json"
fi
# SHIYIN_FIXTURE_KEEP=1：留著簽好的 app（給 shiyinctl checksignature 直接比）
[ -n "${SHIYIN_FIXTURE_KEEP:-}" ] || rm -rf "$OUT/good" "$OUT/other" "$OUT/devid"
ls -la "$OUT"
