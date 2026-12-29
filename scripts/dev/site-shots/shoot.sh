#!/bin/bash
# 官網、README 的 Mac 截圖（docs/website.md §16.5）：五張、淺色深色各一張，一次拍完一種語言（約 2 分鐘）。
#   先建 DEBUG 版：SHIYIN_SCRATCH=~/Library/Caches/ShiyinBuild-siteshots scripts/build-app.sh --debug
#   scripts/dev/site-shots/shoot.sh zh & scripts/dev/site-shots/shoot.sh en & wait     # 兩種語言可以同時拍
#   scripts/dev/site-shots/shoot.sh zh recording mindmap                               # 只重拍其中幾張
#   輸出在 ~/Library/Caches/ShiyinBuild-siteshots/shots/<zh|en>/，看過再放進 docs/images、跑 site/make-images.sh
# 測試版換成自己的 bundle id、用示範資料的複本、視窗放在桌面層：不會動到使用者的設定和資料，也不會出現在畫面上。
# 示範資料和錄音畫面用的聲音檔在 ~/Library/Caches/ShiyinDemo2、ShiyinDemo2EN（怎麼做出來的見 §16.5）。
set -euo pipefail
L="${1:-}"
case "$L" in
  zh) DEMO="$HOME/Library/Caches/ShiyinDemo2";   LIVE="$DEMO/lumio-live-2.m4a"; SIDEBAR=264; ZOOM=0.79; DECISION=252; LINE=60.5; AT=49.5
      MIC="AirPods"; TITLE="Lumio 新品週會"; NOTES=$'[00:12] 桂花拿鐵配方先定案\n[00:41] 上市日期跟門市確認'; EXTRA=() ;;
  en) DEMO="$HOME/Library/Caches/ShiyinDemo2EN"; LIVE="$DEMO/pricing-live.m4a"; SIDEBAR=280; ZOOM=0.56; DECISION=210; LINE=48.5; AT=47
      MIC="MacBook Pro Mic"; TITLE="Pricing check-in"; NOTES=$'[00:15] Keep the price under 25 euros\n[00:40] Check production cost with the factory'
      EXTRA=(-AppleLanguages "(en)" -defaultMeetingLanguage en) ;;
  *) echo "用法：$0 <zh|en> [summary organize transcript mindmap recording]" >&2; exit 1 ;;
esac
shift; WANT=" ${*:-summary organize transcript mindmap recording} "
want() { [[ "$WANT" == *" $1 "* ]]; }
cd "$(dirname "$0")/../../.."
BASE="$HOME/Library/Caches/ShiyinBuild-siteshots"
SRC="${SHIYIN_SHOTS_APP:-$BASE/app/Shiyin.app}"
WORK="$BASE/shoot/$L"; OUT="$BASE/shots/$L"; APP="$WORK/Shiyin.app"; HOME_DIR="$WORK/home"
ID="com.weiwei.shiyin.siteshots-$L"
[ -d "$SRC" ] || { echo "找不到 DEBUG 版：$SRC" >&2; exit 1; }
[ -f "$DEMO/home/shiyin.sqlite" ] && [ -f "$LIVE" ] || { echo "找不到示範資料：$DEMO" >&2; exit 1; }
mkdir -p "$WORK" "$OUT"

# 工具：控制測試版、列出它的視窗（編號 層 x y 寬 高）
[ -x "$WORK/shiyinctl" ] || swiftc -O scripts/dev/shiyinctl.swift -o "$WORK/shiyinctl" 2>/dev/null
[ -x "$WORK/winlist" ] || { cat > "$WORK/winlist.swift" <<'SWIFT'
import CoreGraphics
let pid = Int(CommandLine.arguments[1])!
for w in CGWindowListCopyWindowInfo([.optionAll], kCGNullWindowID) as! [[String: Any]] where (w[kCGWindowOwnerPID as String] as? Int) == pid {
    let b = w[kCGWindowBounds as String] as! [String: Double]
    print(w[kCGWindowNumber as String]!, w[kCGWindowLayer as String]!, Int(b["X"]!), Int(b["Y"]!), Int(b["Width"]!), Int(b["Height"]!))
}
SWIFT
  swiftc -O "$WORK/winlist.swift" -o "$WORK/winlist"; }

# 測試版（每次重新複製，才不會拍到上次的舊版）：自己的 bundle id，資料夾和通道寫死在 Info.plist
# （被系統重開時不帶環境變數，不能開到正式的資料）
rsync -a --delete --exclude=/Contents/PlugIns "$SRC/" "$APP/"
sed -i '' "s#<string>com.weiwei.shiyin</string>#<string>$ID</string>#" "$APP/Contents/Info.plist"
/usr/libexec/PlistBuddy -c "Add :ShiyinDebugHome string $HOME_DIR" -c "Add :ShiyinDebugChannel string siteshots-$L" "$APP/Contents/Info.plist"
codesign --force --deep --sign - "$APP" 2>/dev/null
[ "$(/usr/libexec/PlistBuddy -c 'Print :CFBundleIdentifier' "$APP/Contents/Info.plist")" = "$ID" ] || { echo "bundle id 沒換成功" >&2; exit 1; }

# 示範資料的複本：上次留下的整個移開（模擬錄音到一半就關掉，留著會被當成沒錄完的會議救回來）
if [ -e "$HOME_DIR" ]; then mkdir -p "$WORK/old"; mv "$HOME_DIR" "$WORK/old/$(date +%s)"; fi
mkdir -p "$HOME_DIR/audio/recording"
sqlite3 -cmd ".timeout 8000" "file:$DEMO/home/shiyin.sqlite?mode=ro" ".backup '$HOME_DIR/shiyin.sqlite'"
cp -c "$DEMO/home/audio/1.m4a" "$HOME_DIR/audio/1.m4a"
ln -sfn "$HOME/Library/Application Support/Shiyin/models" "$HOME_DIR/models"

# 不跳引導、帳號提示；錄音島關掉（會出現在使用者的螢幕上）；側欄寬度：中文 264 時標題下面那列剛好一行，英文照預設
for k in hasCompletedOnboarding hasSeenGuide accountPromptShown accountPromptCloud; do defaults write "$ID" "$k" -bool YES; done
defaults write "$ID" recordingIsland -bool NO
defaults write "$ID" notesView list
open -g -n --env SHIYIN_HOME="$HOME_DIR" --env SHIYIN_DEBUG_CHANNEL="siteshots-$L" --env SHIYIN_DEBUG_LOGIN_SUITE="$ID.login" "$APP" \
  --args -ApplePersistenceIgnoreState YES -llmProvider none -autoSummarize NO -correctTranscript NO -transcriptionEngine breeze \
  "-NSSplitView Subview Frames main, SidebarNavigationSplitView" \
  "(\"0.000000, 0.000000, $SIDEBAR.000000, 780.000000, NO, NO\", \"$SIDEBAR.000000, 0.000000, $((1200 - SIDEBAR)).000000, 780.000000, NO, NO\")" \
  ${EXTRA[@]+"${EXTRA[@]}"}
PID=""
for _ in $(seq 60); do PID="$(pgrep -f "$APP/Contents/MacOS/Shiyin" | head -1 || true)"; [ -n "$PID" ] && break; sleep 0.25; done
[ -n "$PID" ] || { echo "測試版沒有打開" >&2; exit 1; }
trap 'kill "$PID" 2>/dev/null || true' EXIT

C() { SHIYIN_DEBUG_CHANNEL="siteshots-$L" "$WORK/shiyinctl" "$@" >/dev/null; sleep 0.15; }
state() { rm -f "$WORK/state.json"; for _ in $(seq 60); do C state "$WORK/state.json"; sleep 0.4; [ -s "$WORK/state.json" ] && return; done; echo "測試版沒有回應" >&2; exit 1; }
# 主視窗、選單：編號 x y
main() { "$WORK/winlist" "$PID" | awk '$2 < -1000 && $5 > 1000 {print $1, $3, $4; exit}'; }
menu() { "$WORK/winlist" "$PID" | awk '$2 < -1000 && $5 > 100 && $5 < 1000 {print $1, $3, $4; exit}'; }
name() { [ "$2" = dark ] && echo "$1-dark" || echo "$1"; }
snap() { local a; for a in light dark; do C appearance $a; sleep 1.2; screencapture -x -o -l "$(main | cut -d' ' -f1)" "$OUT/$(name "$1" $a).png"; done; C appearance light; }

state
[ "$(python3 -c "import json; d=json.load(open('$WORK/state.json')); print(len(d['meetings']))")" = 10 ] || { echo "不是示範資料，停下來" >&2; exit 1; }
C closewindow onboarding; C playvolume 0; C floatothers off; C windowlevel main desktop; C windowsize 1200 780
C sidebarexpand folderid:1 on; C select 1; sleep 1.5

# 紀錄：第三條決議亮著，播放條停在同一個時間
C tab summary; sleep 0.5; C seekitem $DECISION decisions:2; sleep 2
if want summary; then snap summary; fi

# 資料夾：在「其他會議」第一場按右鍵、移到「移到資料夾 ▸ Lumio」。選單是另一個視窗，照位置疊上去
if want organize; then for a in light dark; do
  C floatclose; C appearance $a; sleep 1; C mouseat rightq 130 504 main app; sleep 0.7
  for k in down down down down right down down; do C keyat $k main app; done; sleep 0.8
  read -r mid mx my <<< "$(main)"; read -r pid px py <<< "$(menu)"
  screencapture -x -o -l "$mid" "$WORK/main.png"; screencapture -x -o -l "$pid" "$WORK/menu.png"
  python3 - "$WORK/main.png" "$WORK/menu.png" $((px - mx)) $((py - my)) "$OUT/$(name organize $a).png" <<'PY'
import sys
from PIL import Image
window, menu = (Image.open(p).convert('RGBA') for p in sys.argv[1:3])
window.alpha_composite(menu, (int(sys.argv[3]) * 2, int(sys.argv[4]) * 2))
window.save(sys.argv[5])
PY
  C floatclose
done; C appearance light; fi

# 逐字稿：正在播放的那一段在畫面裡
if want transcript; then C tab transcript; sleep 0.8; C seek $LINE; sleep 2; snap transcript; fi

# 心智圖：收起側欄、縮到整張放得下，捲到底
if want mindmap; then
C togglesidebar hide; C mindmapzoom $ZOOM; C tab summary; C notesview mindmap; C seek 100; sleep 1.5; C livescroll 1; sleep 1; snap mindmap
C mindmapzoom off; C notesview list; C togglesidebar show; sleep 0.8
fi

# 錄音：用聲音檔模擬只錄麥克風（同時錄兩邊會多一條音量，按鈕只剩圖示），第 AT 秒拍（有人在講話、音量條亮著的時候，停頓時是空的）。
# 即時逐字稿是真的辨識出來的，每次會差一點：字聽錯了就只重拍這一張
if want recording; then
C fakemic "$MIC" 0; C record-sim "$LIVE" 1 0; t0=$(python3 -c 'import time; print(time.time())'); sleep 4; state
rid="$(python3 -c "import json; d=json.load(open('$WORK/state.json')); print(max(m['id'] for m in d['meetings']))")"
C info "$rid" "$TITLE" "$(date +%F)" ""; C usernotes "$rid" "$NOTES"
python3 -c "import time; time.sleep(max(0, $t0 + $AT - time.time()))"
snap recording
fi

kill "$PID"; sleep 1
defaults delete "$ID" 2>/dev/null || true; defaults delete "$ID.login" 2>/dev/null || true
# 每張都要是 2400×1560、中間不透明（視窗淡入時截會是半透明的）
python3 - "$OUT" <<'PY'
import glob, sys
from PIL import Image
files = sorted(glob.glob(sys.argv[1] + '/*.png')); bad = 0
for f in files:
    im = Image.open(f).convert('RGBA')
    if im.size != (2400, 1560) or im.getpixel((1500, 700))[3] != 255: bad += 1; print('不對：', f, im.size)
print(len(files), '張，', bad, '張不對')
sys.exit(bad or len(files) != 10)
PY
