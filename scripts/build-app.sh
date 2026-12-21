#!/bin/bash
# 建置拾音：swift build → 組成 build/Shiyin.app → 簽章（自簽憑證、ad-hoc，或 Developer ID）。
# 用法：scripts/build-app.sh [--install | --debug]
#   SHIYIN_DEVELOPER_ID=1  用 Developer ID 簽（Hardened Runtime、時間戳、entitlements，design §112.2）；找不到身分就失敗。
#                          要連到 Apple 的時間戳伺服器，平常的本機建置不用開。簽章資料夾有 Developer ID 的描述檔時嵌進去、加 iCloud 的權限
#   SHIYIN_ICLOUD=1        測 iCloud 同步的版本（design §124.5）：用登入鑰匙圈的 Apple Development 身分簽、嵌這台 Mac 的開發描述檔，
#                          iCloud 用 Development 環境。平常的 DEBUG 是 ad-hoc，沒有 iCloud
#   --install  先結束執行中的拾音，再裝到 ~/Applications
#   --debug    建置 DEBUG 版（含驗證用控制通道，見 scripts/dev/shiyinctl.swift），不能和 --install 一起用
set -euo pipefail
cd "$(dirname "$0")/.."
ROOT="$(pwd)"
BUNDLE_ID="com.weiwei.shiyin"
# 建置暫存和 .app 都不放專案資料夾：桌面有 iCloud 同步，除了會上傳幾百 MB，
# iCloud 加在檔案上的延伸屬性也會讓 codesign 失敗。專案裡的 build 是指過去的捷徑。
# 好幾個工作同時建置時用 SHIYIN_SCRATCH 分開（例如 ~/Library/Caches/ShiyinBuild-<分支>），不會結束別人的測試版
SCRATCH="${SHIYIN_SCRATCH:-$HOME/Library/Caches/ShiyinBuild}"
APP="$SCRATCH/app/Shiyin.app"
CONFIG="release"
[ "${1:-}" = "--debug" ] && CONFIG="debug"

# macOS 的即時動態（R81.13、design §57.5）：SDK 27.3 以上才編（更舊的 SDK 裡 macOS 的 ActivityKit 是 unavailable，
# 那時不帶旗標、不建小工具 extension，其他照常）。按鈕的中繼資料要 Xcode 的工具，只裝 Command Line Tools 時也不建
SDK_VERSION="$(xcrun --sdk macosx --show-sdk-version)"
LIVE_ACTIVITY=""
if awk -v v="$SDK_VERSION" 'BEGIN { split(v, a, "."); exit !((a[1] > 27) || (a[1] == 27 && a[2] >= 3)) }'; then
  if xcrun --find appintentsmetadataprocessor >/dev/null 2>&1 && xcodebuild -version >/dev/null 2>&1; then
    LIVE_ACTIVITY=1
  else
    echo "沒有 Xcode（只有 Command Line Tools）：不建即時動態" >&2
  fi
fi
# 正式版（Developer ID）一定要有即時動態：CI 換了映像、少了工具時建置失敗，不悄悄發出沒有即時動態的版本
if [ "${SHIYIN_DEVELOPER_ID:-}" = "1" ] && [ -z "$LIVE_ACTIVITY" ]; then
  echo "SHIYIN_DEVELOPER_ID=1 要 Xcode 27.3 以上建（即時動態，design §57.5），現在的 SDK 是 ${SDK_VERSION}" >&2
  exit 1
fi
SWIFT_FLAGS=()
[ -n "$LIVE_ACTIVITY" ] && SWIFT_FLAGS=(-Xswiftc -DSHIYIN_LIVE_ACTIVITY)
# --disable-keychain：下載 whisper.cpp 的 XCFramework 時不要去鑰匙圈找 GitHub 帳密
swift build -c "$CONFIG" --arch arm64 --disable-keychain --scratch-path "$SCRATCH" ${SWIFT_FLAGS[@]+"${SWIFT_FLAGS[@]}"}
BIN_DIR="$(swift build -c "$CONFIG" --arch arm64 --disable-keychain --scratch-path "$SCRATCH" --show-bin-path)"

# 重建前先結束從這個路徑啟動的拾音：不然 LaunchServices 會把重建後的 bundle 當成另一個 app，
# 兩個程序共用同一個資料庫、同時跑工作。10 秒內沒結束（例如卡在結束確認）就強制結束：
# 錄音下次開啟會自動復原，工作會重新排隊。不影響 ~/Applications 裡安裝的那一份。
if pgrep -f "$APP/Contents/MacOS/Shiyin" >/dev/null; then
  pkill -TERM -f "$APP/Contents/MacOS/Shiyin" || true
  for _ in $(seq 1 20); do pgrep -f "$APP/Contents/MacOS/Shiyin" >/dev/null || break; sleep 0.5; done
  pkill -KILL -f "$APP/Contents/MacOS/Shiyin" || true
fi
rm -rf "$APP"
mkdir -p "$SCRATCH/app"
[ -L "$ROOT/build" ] || { rm -rf "$ROOT/build"; ln -s "$SCRATCH/app" "$ROOT/build"; }
mkdir -p "$APP/Contents/MacOS" "$APP/Contents/Frameworks" "$APP/Contents/Resources"
cp "$BIN_DIR/Shiyin" "$APP/Contents/MacOS/Shiyin"
cp Resources/Info.plist "$APP/Contents/Info.plist"
# 更新網址（design §12、R10.6）：發布時用 SHIYIN_UPDATE_URL=https://…/shiyin-update.json 帶入
if [ -n "${SHIYIN_UPDATE_URL:-}" ]; then
  /usr/libexec/PlistBuddy -c "Set :ShiyinUpdateURL ${SHIYIN_UPDATE_URL}" "$APP/Contents/Info.plist"
fi
# 匿名使用統計的網址（design §30.6、R40）：SHIYIN_USAGE_URL=https://… 帶入；沒帶就是不送統計的版本
if [ -n "${SHIYIN_USAGE_URL:-}" ]; then
  /usr/libexec/PlistBuddy -c "Set :ShiyinUsageURL ${SHIYIN_USAGE_URL}" "$APP/Contents/Info.plist"
fi
# whisper.cpp 是動態 framework（design §6.2）；SwiftPM 的資源 bundle 放 Resources
ditto "$BIN_DIR/whisper.framework" "$APP/Contents/Frameworks/whisper.framework"
# llama.cpp（Qwen3-ASR，design §32.2）也是動態 framework
ditto "$BIN_DIR/llama.framework" "$APP/Contents/Frameworks/llama.framework"
# 簡轉繁的字表（design §32.5）
ditto Resources/opencc "$APP/Contents/Resources/opencc"
# 會議語言的語言檔（design §41.1），Windows 內嵌同一份
cp Resources/languages.json "$APP/Contents/Resources/languages.json"
# 簡體介面的用語表（design §48.2）：執行時轉不查表的中文
mkdir -p "$APP/Contents/Resources/l10n"
cp Resources/l10n/zh-Hans-terms.tsv "$APP/Contents/Resources/l10n/zh-Hans-terms.tsv"
for bundle in "$BIN_DIR"/*.bundle; do ditto "$bundle" "$APP/Contents/Resources/$(basename "$bundle")"; done
chmod -R u+w "$APP"
if [ -f Resources/AppIcon.icns ]; then
  cp Resources/AppIcon.icns "$APP/Contents/Resources/AppIcon.icns"
fi
# AccentColor（青瓷綠）要編譯成 Assets.car，List 選取色等系統元件才會套用（design §9.3）
xcrun actool Resources/Assets.xcassets --compile "$APP/Contents/Resources" --platform macosx \
  --minimum-deployment-target 26.0 --accent-color AccentColor \
  --output-partial-info-plist "$SCRATCH/assets-partial.plist" >/dev/null
# 介面翻譯（design §16.1）：翻譯表編成各語言的 Localizable.strings；
# app 名稱、權限說明、檔案類型名稱的中文放在 Resources/zh-Hant.lproj/InfoPlist.strings（英文寫在 Info.plist）
xcrun xcstringstool compile Resources/Localizable.xcstrings --output-directory "$APP/Contents/Resources" >/dev/null
for lproj in Resources/*.lproj; do ditto "$lproj" "$APP/Contents/Resources/$(basename "$lproj")"; done
mkdir -p "$APP/Contents/Resources/en.lproj"
# 第三方授權（design §12.1、R13.1）：原文放一份；另外包成 Credits.html，系統的「關於拾音」視窗會顯示。
# Credits.html 放在各語言的 lproj（最上面一行是授權，分語言寫），Resources 底下不能再有一份，不然系統會先拿那份。
# 不放贊助、捐款的連結（R13.3：2026-12-07 申請金流時拿掉）
cp Resources/ThirdPartyLicenses.txt "$APP/Contents/Resources/ThirdPartyLicenses.txt"
# 拾音自己的授權（AGPL-3.0，design §12.1、R13.4）：全文附在 app 裡；「關於拾音」第二行寫授權、不提供保證、原始碼在哪
cp LICENSE "$APP/Contents/Resources/License.txt"
/usr/bin/python3 -c 'import html, sys
text = html.escape(open(sys.argv[1], encoding="utf-8").read())
repo = "https://github.com/juinwei7/Shiyin"
license = {
    "zh-Hant": f"拾音以 <a href=\"{repo}/blob/main/LICENSE\">GNU AGPL-3.0</a> 授權發布，不提供任何保證；<a href=\"{repo}\">原始碼在 GitHub</a>。",
    "zh-Hans": f"拾音以 <a href=\"{repo}/blob/main/LICENSE\">GNU AGPL-3.0</a> 授权发布，不提供任何保证；<a href=\"{repo}\">源代码在 GitHub</a>。",
    "en": f"Shiyin is released under the <a href=\"{repo}/blob/main/LICENSE\">GNU AGPL-3.0</a> and comes with no warranty. <a href=\"{repo}\">The source code is on GitHub</a>.",
}
for lang, line in license.items():
    with open(f"{sys.argv[2]}/{lang}.lproj/Credits.html", "w", encoding="utf-8") as f:
        f.write(f"<!doctype html><html lang=\"{lang}\"><meta charset=\"utf-8\">"
                f"<p style=\"font: 11px -apple-system; text-align: center\">{line}</p>"
                f"<pre style=\"font: 10px Menlo; white-space: pre-wrap\">{text}</pre>")' \
  Resources/ThirdPartyLicenses.txt "$APP/Contents/Resources"

# 即時動態的小工具 extension（design §57.5）：WidgetKit 的 @main WidgetBundle，跟主程式共用 RecordingActivityAttributes 的原始檔。
# bundle id 要以 app 的開頭（com.weiwei.shiyin.LiveActivity），版本號同 app；extension 一定要開 App Sandbox（簽章時給）。
# 進入點要是 Foundation 的 _NSExtensionMain（同 Xcode 建的 extension）：直接進 Swift 的 main，系統啟動它時 ExtensionFoundation 會當掉。
# 按鈕的 intent（D274）要 App Intents 的中繼資料：編譯時輸出 const values，再用 appintentsmetadataprocessor 產生 Resources/Metadata.appintents
if [ -n "$LIVE_ACTIVITY" ]; then
  APPEX="$APP/Contents/PlugIns/ShiyinLiveActivity.appex"
  APPEX_WORK="$SCRATCH/liveactivity"
  rm -rf "$APPEX_WORK"
  mkdir -p "$APPEX/Contents/MacOS" "$APPEX/Contents/Resources" "$APPEX_WORK"
  OPTIMIZE=$([ "$CONFIG" = "release" ] && echo "-O" || echo "-Onone")
  APPEX_SOURCES=(LiveActivity/ShiyinLiveActivity.swift LiveActivity/RecordingControlIntent.swift Sources/Shiyin/LiveActivity/RecordingActivityAttributes.swift)
  echo '["AppIntent","EntityQuery","AppEntity","TransientEntity","AppEnum","AppShortcutProviding","AppShortcutsProvider","AnyResolverProviding","AppIntentsPackage","DynamicOptionsProvider"]' \
    > "$APPEX_WORK/protocols.json"
  xcrun --sdk macosx swiftc "$OPTIMIZE" -target arm64-apple-macos27.3 -parse-as-library -application-extension -wmo \
    -Xlinker -e -Xlinker _NSExtensionMain \
    -emit-const-values-path "$APPEX_WORK/ShiyinLiveActivity.swiftconstvalues" \
    -Xfrontend -const-gather-protocols-file -Xfrontend "$APPEX_WORK/protocols.json" \
    -DSHIYIN_LIVE_ACTIVITY -module-name ShiyinLiveActivity "${APPEX_SOURCES[@]}" \
    -o "$APPEX/Contents/MacOS/ShiyinLiveActivity"
  for source in "${APPEX_SOURCES[@]}"; do echo "$PWD/$source"; done > "$APPEX_WORK/sources.txt"
  echo "$APPEX_WORK/ShiyinLiveActivity.swiftconstvalues" > "$APPEX_WORK/constvalues.txt"
  xcrun appintentsmetadataprocessor --output "$APPEX/Contents/Resources" \
    --toolchain-dir "$(dirname "$(dirname "$(dirname "$(xcrun --find swiftc)")")")" \
    --module-name ShiyinLiveActivity --sdk-root "$(xcrun --sdk macosx --show-sdk-path)" \
    --xcode-version "$(xcodebuild -version | awk '/Build version/ {print $3}')" \
    --platform-family macOS --deployment-target 27.3 --target-triple arm64-apple-macos27.3 \
    --source-file-list "$APPEX_WORK/sources.txt" --swift-const-vals-list "$APPEX_WORK/constvalues.txt" --force --quiet-warnings 2>&1 \
    | grep -v "Starting App Intents\|Writing Metadata\|Metadata root" || true
  [ -f "$APPEX/Contents/Resources/Metadata.appintents/extract.actionsdata" ] || { echo "沒有產生 App Intents 的中繼資料" >&2; exit 1; }
  cp LiveActivity/Info.plist "$APPEX/Contents/Info.plist"
  for key in CFBundleShortVersionString CFBundleVersion; do
    /usr/libexec/PlistBuddy -c "Set :$key $(/usr/libexec/PlistBuddy -c "Print :$key" "$APP/Contents/Info.plist")" "$APPEX/Contents/Info.plist"
  done
  /usr/libexec/PlistBuddy -c "Add :NSSupportsLiveActivities bool true" "$APP/Contents/Info.plist"
fi

xattr -cr "$APP"
# 簽章（design §12、R10.7）：有已信任的自簽憑證就用它；沒有就用 ad-hoc，
# 並把 designated requirement 指定成只看 bundle identifier，讓更新後的 app 仍符合同一個要求
SIGN_DIR="$HOME/Library/Application Support/ShiyinSigning"
SIGN_KC="$SIGN_DIR/shiyin-signing.keychain-db"
IDENTITY=""
# Developer ID（design §112.2）：要明說才用（SHIYIN_DEVELOPER_ID=1）。過渡版還是自簽的，換的那一版才打開；
# 身分是「Developer ID Application: …（Team ID）」，Team ID 對才算
TEAM_ID="YBKD3L94QR"
DEVELOPER_ID=""
if [ -f "$SIGN_KC" ] && [ -f "$SIGN_DIR/password" ]; then
  security unlock-keychain -p "$(cat "$SIGN_DIR/password")" "$SIGN_KC" 2>/dev/null || true
  if [ "${SHIYIN_DEVELOPER_ID:-}" = "1" ]; then
    IDENTITY="$(security find-identity -v -p codesigning "$SIGN_KC" 2>/dev/null | awk -v team="($TEAM_ID)" '/Developer ID Application:/ && index($0, team) {print $2; exit}')"
    DEVELOPER_ID="$IDENTITY"
  else
    IDENTITY="$(security find-identity -v -p codesigning "$SIGN_KC" 2>/dev/null | awk '/Shiyin Self-Signed/ {print $2; exit}')"
  fi
fi
if [ "${SHIYIN_DEVELOPER_ID:-}" = "1" ] && [ -z "$DEVELOPER_ID" ]; then
  echo "SHIYIN_DEVELOPER_ID=1，但簽章的鑰匙圈（${SIGN_KC}）裡找不到 Team ${TEAM_ID} 的 Developer ID Application 身分" >&2
  exit 1
fi
# iCloud 同步（design §124.5）：描述檔嵌進 app、entitlements 加 iCloud 的容器、推播。沒有描述檔就不加（那版不能用 iCloud 同步）
ICLOUD_ENV=""
PROFILE=""
DEV_IDENTITY=""
if [ -n "$DEVELOPER_ID" ] && [ -f "$SIGN_DIR/Shiyin_Mac_Developer_ID.provisionprofile" ]; then
  ICLOUD_ENV="Production"
  PROFILE="$SIGN_DIR/Shiyin_Mac_Developer_ID.provisionprofile"
elif [ -n "$DEVELOPER_ID" ]; then
  echo "注意：簽章資料夾沒有 Developer ID 的描述檔，這一版不能用 iCloud 同步" >&2
elif [ "${SHIYIN_ICLOUD:-}" = "1" ]; then
  DEV_IDENTITY="$(security find-identity -v -p codesigning 2>/dev/null | awk '/Apple Development:/ {print $2; exit}')"
  [ -n "$DEV_IDENTITY" ] || { echo "SHIYIN_ICLOUD=1，但登入鑰匙圈裡沒有 Apple Development 的簽章身分" >&2; exit 1; }
  [ -f "$SIGN_DIR/Shiyin_Mac_Development.provisionprofile" ] || { echo "SHIYIN_ICLOUD=1，但簽章資料夾沒有 Shiyin_Mac_Development.provisionprofile" >&2; exit 1; }
  ICLOUD_ENV="Development"
  PROFILE="$SIGN_DIR/Shiyin_Mac_Development.provisionprofile"
  IDENTITY=""   # 不用自簽憑證
fi
ENTITLEMENTS="Resources/Shiyin.entitlements"
if [ -n "$ICLOUD_ENV" ]; then
  APS=$([ "$ICLOUD_ENV" = "Production" ] && echo production || echo development)
  ENTITLEMENTS="$SCRATCH/Shiyin-icloud.entitlements"
  cat > "$ENTITLEMENTS" <<PLIST
<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0">
<dict>
	<key>com.apple.security.device.audio-input</key>
	<true/>
	<key>com.apple.application-identifier</key>
	<string>${TEAM_ID}.${BUNDLE_ID}</string>
	<key>com.apple.developer.team-identifier</key>
	<string>${TEAM_ID}</string>
	<key>com.apple.developer.icloud-container-identifiers</key>
	<array><string>iCloud.com.weiwei.shiyin</string></array>
	<key>com.apple.developer.icloud-services</key>
	<array><string>CloudKit</string></array>
	<key>com.apple.developer.icloud-container-environment</key>
	<string>${ICLOUD_ENV}</string>
	<key>com.apple.developer.aps-environment</key>
	<string>${APS}</string>
</dict>
</plist>
PLIST
  cp "$PROFILE" "$APP/Contents/embedded.provisionprofile"
  xattr -c "$APP/Contents/embedded.provisionprofile"   # 從網站下載的有隔離屬性，codesign 不接受
else
  rm -f "$APP/Contents/embedded.provisionprofile"
fi
# codesign 只在鑰匙圈搜尋清單裡找簽章身分（加了 --keychain 也一樣，不然會 no identity found），
# 簽章期間暫時加進清單，簽完或失敗都還原
ORIG_KCS=()
if [ -n "$IDENTITY" ]; then
  while IFS= read -r kc; do ORIG_KCS+=("$kc"); done < <(security list-keychains -d user | sed -e 's/^[[:space:]]*"//' -e 's/"$//')
  restore_keychains() { security list-keychains -d user -s ${ORIG_KCS[@]+"${ORIG_KCS[@]}"}; }
  trap restore_keychains EXIT
  security list-keychains -d user -s "$SIGN_KC" ${ORIG_KCS[@]+"${ORIG_KCS[@]}"}
fi
sign() {
  if [ -n "$DEV_IDENTITY" ]; then
    codesign --force --sign "$DEV_IDENTITY" --timestamp=none "$@"
  elif [ -n "$DEVELOPER_ID" ]; then
    # 公證的條件：Hardened Runtime、Apple 的時間戳
    codesign --force --sign "$DEVELOPER_ID" --keychain "$SIGN_KC" --options runtime --timestamp "$@"
  elif [ -n "$IDENTITY" ]; then
    codesign --force --sign "$IDENTITY" --keychain "$SIGN_KC" --timestamp=none "$@"
  else
    codesign --force --sign - "$@"
  fi
}
sign "$APP/Contents/Frameworks/whisper.framework"
sign "$APP/Contents/Frameworks/llama.framework"
# extension 在 app 之前簽（app 的簽章包住裡面的程式，不用 --deep）
if [ -n "$LIVE_ACTIVITY" ]; then
  sign --entitlements LiveActivity/ShiyinLiveActivity.entitlements "$APP/Contents/PlugIns/ShiyinLiveActivity.appex"
fi
if [ -n "$DEV_IDENTITY" ]; then
  sign --identifier "$BUNDLE_ID" --entitlements "$ENTITLEMENTS" "$APP"
  echo "簽章：Apple Development（iCloud 同步用 Development 環境）"
elif [ -n "$DEVELOPER_ID" ]; then
  # entitlements：麥克風（Hardened Runtime 下收音要它），有描述檔時加 iCloud；框架先簽、app 最後簽
  sign --identifier "$BUNDLE_ID" --entitlements "$ENTITLEMENTS" "$APP"
  restore_keychains
  trap - EXIT
  echo "簽章：Developer ID（Team ${TEAM_ID}，Hardened Runtime${ICLOUD_ENV:+，iCloud ${ICLOUD_ENV}}）"
elif [ -n "$IDENTITY" ]; then
  sign --identifier "$BUNDLE_ID" "$APP"
  restore_keychains
  trap - EXIT
  echo "簽章：Shiyin Self-Signed"
else
  sign --identifier "$BUNDLE_ID" -r="designated => identifier \"$BUNDLE_ID\"" "$APP"
  echo "簽章：ad-hoc（還沒有信任的自簽憑證；執行 scripts/make-signing-cert.sh --trust 後重建，權限才確定能在更新後保留）"
fi
codesign --verify --strict --deep "$APP"
echo "已建置（${CONFIG}${LIVE_ACTIVITY:+，含即時動態}）：${APP}（專案裡的 build/Shiyin.app 指向這裡）"

if [ "${1:-}" = "--install" ]; then
  if pgrep -xq Shiyin; then
    echo "結束執行中的拾音…"
    osascript -e "tell application id \"$BUNDLE_ID\" to quit" || true
    for _ in $(seq 1 60); do pgrep -xq Shiyin || break; sleep 0.5; done
    pgrep -xq Shiyin && { echo "拾音沒有結束（可能在錄音或工作中，請手動結束後再試）"; exit 1; }
  fi
  mkdir -p "$HOME/Applications"
  rm -rf "$HOME/Applications/Shiyin.app"
  cp -R "$APP" "$HOME/Applications/Shiyin.app"
  echo "已安裝：$HOME/Applications/Shiyin.app"
fi
