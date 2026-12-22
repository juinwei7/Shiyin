#!/bin/bash
# 回歸測試（design §130）：用暫存資料開 DEBUG 版，自動走一遍常用的操作，每一步檢查資料庫和畫面的狀態。發版前跑一次。
#   scripts/dev/smoke.sh [DEBUG 版 app 的路徑，預設 build/Shiyin.app]
#
# 不碰使用者的東西：
# - 資料：暫存的 SHIYIN_HOME（models 連到正式資料夾的模型，只讀），跑完刪掉
# - 設定：複製一份 app、bundle id 改成 com.weiwei.shiyin.smoke<pid> 再簽，UserDefaults 存在自己的網域，跑完刪掉（同時跑兩份也不會互相刪），
#   也從 LaunchServices 拿掉這份複本（不然 shiyin:// 連結可能開到它）
# - 畫面：主視窗放桌面層、不跳系統通知、不搶前景；控制通道用自己的名字，不會送到別的測試版
# - 整理工具：本機的假伺服器（fake-llm-server.py），不送到真的服務
# 使用者在錄音（audio/recording/ 有檔案）、有別的轉錄在跑（GPU 一次一個）時不跑；跑的時候不讓電腦休眠。真的拖曳模擬不了（beginDraggingSession 讀真的游標），放下的判斷在單元測試
set -u
ROOT="$(cd "$(dirname "$0")/../.." && pwd)"
SOURCE_APP="${1:-$ROOT/build/Shiyin.app}"
REAL_HOME="$HOME/Library/Application Support/Shiyin"

if [ -n "$(ls -A "$REAL_HOME/audio/recording" 2>/dev/null)" ]; then
  echo "正在錄音（$REAL_HOME/audio/recording 有檔案），先不跑" >&2; exit 2
fi
# 使用者的拾音正在轉錄（只讀正式資料庫的工作狀態）、或有評估、llama-server 在跑
RUNNING=$(sqlite3 "file:$REAL_HOME/shiyin.sqlite?mode=ro" "SELECT COUNT(*) FROM jobs WHERE status = 'running' AND kind = 'transcribe'" 2>/dev/null)
if [ "${RUNNING:-0}" != 0 ] || pgrep -x llama-server >/dev/null || pgrep -f "transcribe-eval|shiyin-eval" >/dev/null; then
  echo "有別的轉錄在跑（GPU 一次一個），先不跑" >&2; exit 2
fi
caffeinate -i -w $$ &
[ -d "$SOURCE_APP" ] || { echo "找不到 $SOURCE_APP（先跑 scripts/build-app.sh --debug）" >&2; exit 2; }

WORK="$(mktemp -d "$HOME/Library/Caches/ShiyinSmoke.XXXXXX")"
HOMEDIR="$WORK/home"; mkdir -p "$HOMEDIR"
[ -d "$REAL_HOME/models" ] && ln -s "$REAL_HOME/models" "$HOMEDIR/models"
DB="$HOMEDIR/shiyin.sqlite"
CHANNEL="smoke-$$"
BUNDLE="com.weiwei.shiyin.smoke$$"
PASS=0; FAIL=0; FAILED=()

ctl() { SHIYIN_DEBUG_CHANNEL="$CHANNEL" "$WORK/shiyinctl" "$@" >/dev/null 2>&1; }
q() { sqlite3 "$DB" "$1" 2>/dev/null; }
step() { echo; echo "▸ $1"; }
ok() { PASS=$((PASS + 1)); echo "  ✓ $1"; }
bad() { FAIL=$((FAIL + 1)); FAILED+=("$1"); echo "  ✗ $1"; }
# check <說明> <拿到的> <應該是的>
check() { if [ "$2" == "$3" ]; then ok "$1"; else bad "$1（拿到「$2」，應該是「$3」）"; fi; }
# until_true <秒> <命令…>：命令成功就回 0，時間到回 1
until_true() { local end=$((SECONDS + $1)); shift; while [ $SECONDS -lt $end ]; do "$@" && return 0; sleep 0.3; done; return 1; }
# until_out <秒> <比較> <值> <命令…>：每一輪重新跑命令、拿輸出比（不能寫成 until_true … test "$(q …)"：$(…) 只在呼叫前展開一次）
until_out() {
  local end=$((SECONDS + $1)) op=$2 want=$3; shift 3
  while [ $SECONDS -lt $end ]; do [ "$("$@")" "$op" "$want" ] 2>/dev/null && return 0; sleep 0.3; done; return 1
}
# state <Python 運算式，d 是 state 的 JSON>
state() {
  rm -f "$WORK/st.json"; ctl state "$WORK/st.json"
  until_true 10 test -s "$WORK/st.json" || { echo "?"; return; }
  python3 -c "import json; d = json.load(open('$WORK/st.json')); print($1)" 2>/dev/null
}
job_done() { [ "$(q "SELECT status FROM jobs WHERE meeting_id = $1 AND kind = '$2' ORDER BY id DESC LIMIT 1")" == "${3:-done}" ]; }

cleanup() {
  ctl quit
  # 等 app 真的結束（結束時會寫視窗位置）再刪它的設定網域
  [ -n "${PID:-}" ] && { until_true 10 bash -c "! kill -0 $PID 2>/dev/null" || kill "$PID" 2>/dev/null; }
  [ -n "${LLM_PID:-}" ] && kill "$LLM_PID" 2>/dev/null
  defaults delete "$BUNDLE" >/dev/null 2>&1; defaults delete "$BUNDLE.login" >/dev/null 2>&1
  rm -f "$HOME/Library/Preferences/$BUNDLE.plist" "$HOME/Library/Preferences/$BUNDLE.login.plist"
  # 系統照 bundle id 另外存的快取、網路暫存、視窗狀態（不刪的話每跑一次留一份，2026-12-21 清出幾十份）
  rm -rf "$HOME/Library/Caches/$BUNDLE" "$HOME/Library/HTTPStorages/$BUNDLE" "$HOME/Library/HTTPStorages/$BUNDLE.binarycookies" \
    "$HOME/Library/Saved Application State/$BUNDLE.savedState"
  /System/Library/Frameworks/CoreServices.framework/Frameworks/LaunchServices.framework/Support/lsregister -u "$WORK/Shiyin.app" >/dev/null 2>&1
  if [ $FAIL -eq 0 ]; then rm -rf "$WORK"; else echo "失敗時的資料留在 $WORK"; fi
}
trap cleanup EXIT

# ── 準備：控制工具、複製改 bundle id 的 app、假的整理伺服器 ──
swiftc "$ROOT/scripts/dev/shiyinctl.swift" -o "$WORK/shiyinctl" 2>/dev/null || { echo "編不出 shiyinctl" >&2; exit 2; }
ditto "$SOURCE_APP" "$WORK/Shiyin.app"
/usr/libexec/PlistBuddy -c "Set :CFBundleIdentifier $BUNDLE" "$WORK/Shiyin.app/Contents/Info.plist"
codesign --force --deep --sign - "$WORK/Shiyin.app" 2>/dev/null
PORT=$(python3 -c "import socket; s = socket.socket(); s.bind(('127.0.0.1', 0)); print(s.getsockname()[1])")
python3 -u "$ROOT/scripts/dev/fake-llm-server.py" "$WORK/llm.jsonl" "$PORT" > "$WORK/llm.log" 2>&1 &
LLM_PID=$!
disown "$LLM_PID"
say -v Meijia -o "$WORK/voice.aiff" "今天的會議先確認上線時程" 2>/dev/null || say -o "$WORK/voice.aiff" "today we confirm the release schedule"

launch() {
  open -g -n --env SHIYIN_HOME="$HOMEDIR" --env SHIYIN_DEBUG_CHANNEL="$CHANNEL" --env SHIYIN_DEBUG_LOGIN_SUITE="$BUNDLE.login" "$WORK/Shiyin.app" --args \
    -ApplePersistenceIgnoreState YES -llmProvider none -autoSummarize NO -correctTranscript NO -debugNoNotifications YES -transcriptionEngine breeze
  until_true 20 test -e "$DB" || { bad "app 沒有開起來"; exit 1; }
  until_true 20 pgrep -f "$WORK/Shiyin.app/Contents/MacOS/Shiyin" >/dev/null
  PID=$(pgrep -f "$WORK/Shiyin.app/Contents/MacOS/Shiyin" | head -1)
  sleep 2
  ctl closewindow onboarding
  ctl windowlevel main desktop
}
launch

step "啟動"
check "用的是暫存的資料庫" "$(lsof -p "$PID" 2>/dev/null | grep -c "$HOMEDIR/shiyin.sqlite$" | awk '{print ($1 > 0)}')" "1"
check "一開始沒有會議" "$(state "len(d['meetings'])")" "0"

step "測試資料"
ctl seedfixtures "$ROOT/shared/golden/fixtures.json"
until_out 10 -ge 5 q 'SELECT COUNT(*) FROM meetings'
check "種了 5 場會議" "$(q 'SELECT COUNT(*) FROM meetings')" "5"
ZH=$(q "SELECT id FROM meetings WHERE language = 'zh' LIMIT 1")
EN=$(q "SELECT id FROM meetings WHERE language = 'en' LIMIT 1")
JA=$(q "SELECT id FROM meetings WHERE language = 'ja' LIMIT 1")
check "畫面上的會議數" "$(state "len(d['meetings'])")" "5"

step "資料夾"
ctl foldernew 測試A
until_out 5 != "" q "SELECT id FROM folders WHERE name = '測試A'"
A=$(q "SELECT id FROM folders WHERE name = '測試A'")
check "建立資料夾" "$([ -n "$A" ] && echo 有)" "有"
ctl foldernew 子資料夾 "$A"
until_out 5 != "" q "SELECT id FROM folders WHERE name = '子資料夾'"
check "建立子資料夾" "$(q "SELECT parent_id FROM folders WHERE name = '子資料夾'")" "$A"
ctl renamefolder 測試A 測試B
until_out 5 == 測試B q "SELECT name FROM folders WHERE id = $A"
check "重新命名資料夾" "$(q "SELECT name FROM folders WHERE id = $A")" "測試B"
ctl folder "$EN" 測試B
until_out 5 == "$A" q "SELECT folder_id FROM meetings WHERE id = $EN"
check "會議移進資料夾" "$(q "SELECT folder_id FROM meetings WHERE id = $EN")" "$A"
ctl folder "$EN" -
until_out 5 == "" q "SELECT folder_id FROM meetings WHERE id = $EN"
check "會議移出資料夾" "$(q "SELECT IFNULL(folder_id, '空') FROM meetings WHERE id = $EN")" "空"

step "說話者"
ctl speaker "$ZH" 2 李大華
until_out 5 == 李大華 q "SELECT name FROM speakers WHERE meeting_id = $ZH AND idx = 2"
check "改說話者的名字" "$(q "SELECT name FROM speakers WHERE meeting_id = $ZH AND idx = 2")" "李大華"
BEFORE=$(q "SELECT COUNT(*) FROM segments WHERE meeting_id = $ZH AND speaker = 1")
ctl mergespeaker "$ZH" 3 1
until_out 5 == 0 q "SELECT COUNT(*) FROM segments WHERE meeting_id = $ZH AND speaker = 3"
check "合併說話者（3 → 1）" "$(q "SELECT COUNT(*) FROM segments WHERE meeting_id = $ZH AND speaker = 3")" "0"
check "合併後的句子算到說話者 1" "$(( $(q "SELECT COUNT(*) FROM segments WHERE meeting_id = $ZH AND speaker = 1") > BEFORE ))" "1"

step "會議紀錄、筆記"
ctl select "$ZH"; sleep 0.3
ctl noteitem edit summary 0 改過的摘要
until_out 5 == 改過的摘要 q "SELECT json_extract(notes, '\$.summary[0].text') FROM meetings WHERE id = $ZH"
check "就地改一條紀錄" "$(q "SELECT json_extract(notes, '\$.summary[0].text') FROM meetings WHERE id = $ZH")" "改過的摘要"
ctl undo "$ZH"
until_out 5 != 改過的摘要 q "SELECT json_extract(notes, '\$.summary[0].text') FROM meetings WHERE id = $ZH"
check "復原上一版" "$(q "SELECT json_extract(notes, '\$.summary[0].text') FROM meetings WHERE id = $ZH")" "確認 v3.6 上線時程"
# 改到一半時前面刪了一條、復原：編輯框跟著原本那一條，存到的也是它（只認第幾條會蓋掉別條，2026-12-22）
SECOND=$(q "SELECT json_extract(notes, '\$.summary[1].text') FROM meetings WHERE id = $ZH")
ctl noteitem editui summary 1; ctl noteitem delete summary 0
until_out 5 == "$SECOND" q "SELECT json_extract(notes, '\$.summary[0].text') FROM meetings WHERE id = $ZH"
check "前面刪了一條，編輯框跟著往前" "$(state "d['editingNoteItem']")" "summary(0)"
ctl noteitem save summary 0 改的是第二條
until_out 5 == 改的是第二條 q "SELECT json_extract(notes, '\$.summary[0].text') FROM meetings WHERE id = $ZH"
check "存到原本那一條" "$(q "SELECT json_extract(notes, '\$.summary[0].text') FROM meetings WHERE id = $ZH")" "改的是第二條"
# 看以前的版本時不能改、刪（動到的會是目前的版本，R115.2）
VERSION=$(q "SELECT MIN(id) FROM notes_versions WHERE meeting_id = $ZH")
ctl notesversion "$ZH" "$VERSION"; ctl noteitem delete summary 0; ctl noteitem editui summary 0; sleep 0.5
check "看以前的版本時不能刪" "$(q "SELECT json_extract(notes, '\$.summary[0].text') FROM meetings WHERE id = $ZH")" "改的是第二條"
check "看以前的版本時不能改" "$(state "str(d['viewingNotesVersion']) + d['editingNoteItem']")" "$VERSION"
ctl notesversion "$ZH" current; ctl undo "$ZH"; ctl undo "$ZH"
until_out 5 == "確認 v3.6 上線時程" q "SELECT json_extract(notes, '\$.summary[0].text') FROM meetings WHERE id = $ZH"
check "復原兩次回到原本的紀錄" "$(q "SELECT json_extract(notes, '\$.summary[0].text') FROM meetings WHERE id = $ZH")" "確認 v3.6 上線時程"
# 選單拿到的字是「事項（期限…）」，刪除要照原文找
TASKS() { q "SELECT json_array_length(notes, '\$.actionItems') FROM meetings WHERE id = $ZH"; }
BEFORE=$(TASKS)
ctl noteitem delete actionItems 0
until_out 5 == $((BEFORE - 1)) TASKS
check "刪除有期限的待辦" "$(TASKS)" "$((BEFORE - 1))"
ctl undo "$ZH"; until_out 5 == "$BEFORE" TASKS
# 改到一半時整份換字（用詞修正、改說話者的名字）：框和打的字都留著，存到原本那一條；還沒動過的框跟著換成新的字
KO=$(q "SELECT id FROM meetings WHERE language = 'ko' LIMIT 1")
KO_SUMMARY() { q "SELECT json_extract(notes, '\$.summary[0].text') FROM meetings WHERE id = $KO"; }
ctl select "$KO"; sleep 0.3
ctl noteitem editui summary 0; sleep 0.3; ctl noteitem draft summary 0 打到一半
ctl replace "$KO" Redis Valkey 0 "$WORK/replace.json"
until_out 5 == "Valkey 캐시로 응답 시간 단축" KO_SUMMARY
check "整份換字，打到一半的框還在" "$(state "d['editingNoteItem'] + d['noteItemDraft'] + d['lostNoteDraft']")" "summary(0)打到一半"
ctl noteitem save summary 0 換字之後存的
until_out 5 == 換字之後存的 KO_SUMMARY
check "整份換字之後存到原本那一條" "$(KO_SUMMARY)" "換字之後存的"
ctl noteitem editui summary 0; sleep 0.3
ctl replace "$KO" 換字 換詞 0 "$WORK/replace.json"
until_out 5 == 換詞之後存的 KO_SUMMARY
check "還沒動過的框跟著換字" "$(state "d['editingNoteItem'] + d['noteItemDraft']")" "summary(0)換詞之後存的"
ctl noteitem cancel summary 0; ctl select "$ZH"; sleep 0.3
ctl usernotes "$ZH" "[00:10] 冒煙測試的筆記"
until_out 5 == "[00:10] 冒煙測試的筆記" q "SELECT user_notes FROM meetings WHERE id = $ZH"
check "我的筆記" "$(q "SELECT user_notes FROM meetings WHERE id = $ZH")" "[00:10] 冒煙測試的筆記"

step "待確認（假的整理伺服器）"
ctl llmurl openaiCompatible "http://127.0.0.1:$PORT/v1"
ctl llmkey openaiCompatible smoke-key
ctl llmprovider openaiCompatible fake-model
REVIEW_COUNT() { q "SELECT json_array_length(notes, '\$.reviewItems') FROM meetings WHERE id = $1"; }
ctl review "$ZH" '{"0":"是"}' ""
until_out 5 == 1 REVIEW_COUNT "$ZH"
check "回答「是」直接移除（不送整理工具）" "$(REVIEW_COUNT "$ZH")" "1"
check "「是」的提示" "$(state "d['noticeMessage']")" "已確認 1 題，會議紀錄不用修改"
check "「是」沒有排修正" "$(q "SELECT COUNT(*) FROM jobs WHERE meeting_id = $ZH AND kind = 'revise'")" "0"
ctl review "$EN" "{}" 0
until_out 5 == 0 REVIEW_COUNT "$EN"
check "略過直接移除" "$(REVIEW_COUNT "$EN")" "0"
YUE=$(q "SELECT id FROM meetings WHERE language = 'yue' LIMIT 1")
ctl review "$YUE" '{"0":"不是"}' ""
until_out 5 == 0 REVIEW_COUNT "$YUE"
check "「不是」沒填答案：跟略過一樣移除" "$(REVIEW_COUNT "$YUE")" "0"
check "「不是」的提示不說「不用修改」" "$(state "d['noticeMessage']")" "已處理 1 題；回答「不是」的 1 題沒有填正確答案，會議紀錄沒有修改"
check "「不是」沒有排修正" "$(q "SELECT COUNT(*) FROM jobs WHERE meeting_id = $YUE AND kind = 'revise'")" "0"
ctl review "$ZH" '{"0":"王小明"}' ""
until_true 30 job_done "$ZH" revise
check "打字的回答交給整理工具修正" "$(q "SELECT status FROM jobs WHERE meeting_id = $ZH AND kind = 'revise' ORDER BY id DESC LIMIT 1")" "done"
check "整理工具收到修正的請求" "$(grep -c "王小明" "$WORK/llm.jsonl" 2>/dev/null | awk '{print ($1 > 0)}')" "1"
ctl resummarize "$JA"
until_true 30 job_done "$JA" summarize
check "重新整理" "$(q "SELECT status FROM jobs WHERE meeting_id = $JA AND kind = 'summarize' ORDER BY id DESC LIMIT 1")" "done"
check "整理出來的紀錄寫進去" "$(q "SELECT json_extract(notes, '\$.summary[0].text') FROM meetings WHERE id = $JA")" "這是假伺服器回傳的摘要。"
ctl select "$KO"; sleep 0.3
ctl noteitem editui summary 0; sleep 0.3; ctl noteitem draft summary 0 還沒存的字
ctl resummarize "$KO"
until_true 30 job_done "$KO" summarize; sleep 0.5
check "重新整理後那一條不在了，打的字留在提示條" "$(state "d['editingNoteItem'] + d['lostNoteDraft']")" "還沒存的字"

step "垃圾桶"
ctl trash "$EN"
until_out 5 != "" q "SELECT deleted_at FROM meetings WHERE id = $EN"
check "移到垃圾桶" "$(q "SELECT deleted_at IS NOT NULL FROM meetings WHERE id = $EN")" "1"
ctl restore "$EN"
until_out 5 == "" q "SELECT deleted_at FROM meetings WHERE id = $EN"
check "從垃圾桶還原" "$(q "SELECT deleted_at IS NULL FROM meetings WHERE id = $EN")" "1"

step "匯出"
ctl export notes md "$WORK/notes.md" 1 1 "$ZH"
until_true 15 test -s "$WORK/notes.md"
check "匯出會議紀錄（Markdown）" "$(grep -c '^## ' "$WORK/notes.md" 2>/dev/null | awk '{print ($1 > 0)}')" "1"
ctl exporttranscript "$ZH" srt "$WORK/transcript.srt"
until_true 15 test -s "$WORK/transcript.srt"
check "匯出逐字稿（字幕檔）" "$(grep -c -- '-->' "$WORK/transcript.srt" 2>/dev/null | awk '{print ($1 > 0)}')" "1"

step "搜尋、詞彙"
ctl search Redis
until_out 10 -gt 0 state "len(d['search']['results'])"
check "搜尋找得到" "$(state "len(d['search']['results']) > 0")" "True"
ctl addterm Kubernetes
until_out 5 == 1 q "SELECT COUNT(*) FROM glossary WHERE term = 'Kubernetes'"
check "加詞彙" "$(q "SELECT COUNT(*) FROM glossary WHERE term = 'Kubernetes'")" "1"
ctl search ""

step "匯入、轉錄"
ctl import "$WORK/voice.aiff"
until_out 10 -ge 6 q 'SELECT COUNT(*) FROM meetings'
NEW=$(q "SELECT MAX(id) FROM meetings")
check "匯入一個錄音檔" "$(q 'SELECT COUNT(*) FROM meetings')" "6"
if [ -L "$HOMEDIR/models" ]; then
  until_true 180 job_done "$NEW" transcribe
  check "轉錄完成" "$(q "SELECT status FROM jobs WHERE meeting_id = $NEW AND kind = 'transcribe' ORDER BY id DESC LIMIT 1")" "done"
  check "有逐字稿" "$(( $(q "SELECT COUNT(*) FROM segments WHERE meeting_id = $NEW AND kind = 'final'") > 0 ))" "1"
else
  echo "  - 沒有模型，略過轉錄"
fi

step "共用資料夾（看著時新會議不自動放進去，R151.2）"
ctl foldernew 共用測試
until_out 5 != "" q "SELECT id FROM folders WHERE name = '共用測試'"
q "UPDATE folders SET shared = 1 WHERE name = '共用測試'"
ctl reload; sleep 0.5
ctl folderfilter 共用測試; sleep 0.3
ctl import "$WORK/voice.aiff"
until_out 10 -ge 7 q 'SELECT COUNT(*) FROM meetings'
check "看著共用資料夾時匯入的不放進去" "$(q "SELECT IFNULL(folder_id, '空') FROM meetings WHERE id = (SELECT MAX(id) FROM meetings)")" "空"
ctl folderfilter 測試B; sleep 0.3
ctl import "$WORK/voice.aiff"
until_out 10 -ge 8 q 'SELECT COUNT(*) FROM meetings'
check "看著一般資料夾時匯入的放進去" "$(q "SELECT folder_id FROM meetings WHERE id = (SELECT MAX(id) FROM meetings)")" "$A"
ctl folderfilter -

step "錄音"
COUNT=$(q 'SELECT COUNT(*) FROM meetings')
ctl record-sim "$WORK/voice.aiff" 1 0
until_out 10 -gt "$COUNT" q 'SELECT COUNT(*) FROM meetings'
REC=$(q "SELECT MAX(id) FROM meetings")
check "開始錄音就有這場會議" "$(q "SELECT source || '/' || audio_file FROM meetings WHERE id = $REC")" "recording/"
sleep 2
ctl bookmark "$REC" 1
until_out 5 == 1 q "SELECT COUNT(*) FROM bookmarks WHERE meeting_id = $REC"
check "錄音中標記重點" "$(q "SELECT COUNT(*) FROM bookmarks WHERE meeting_id = $REC")" "1"
ctl record stop
until_out 15 != "" q "SELECT audio_file FROM meetings WHERE id = $REC"
check "停止後錄音接到會議上" "$(q "SELECT audio_file != '' AND duration_seconds > 0 FROM meetings WHERE id = $REC")" "1"
check "錄音的暫存清掉" "$(ls "$HOMEDIR/audio/recording" | wc -l | tr -d ' ')" "0"
if [ -L "$HOMEDIR/models" ]; then
  until_true 180 job_done "$REC" transcribe
  check "錄完自動轉錄" "$(q "SELECT status FROM jobs WHERE meeting_id = $REC AND kind = 'transcribe' ORDER BY id DESC LIMIT 1")" "done"
  check "標記還在" "$(q "SELECT COUNT(*) FROM bookmarks WHERE meeting_id = $REC")" "1"
fi
check "過程沒有錯誤訊息" "$(state "d['errorMessage']")" ""

step "重開 app（中斷的錄音接回來、只刪真的空的，design §20.6）"
# 等背景的工作（壓縮、轉錄）做完再關：結束前還有工作會跳確認
until_out 60 == 0 q "SELECT COUNT(*) FROM jobs WHERE status IN ('queued', 'running')"
ctl quit
until_true 15 bash -c "! kill -0 $PID 2>/dev/null"
check "app 結束了" "$(kill -0 "$PID" 2>/dev/null && echo 在 || echo 結束)" "結束"
unfinished() {   # unfinished <長度，沒有是 NULL>：新增一場沒有錄音檔的錄音，印出 id
  sqlite3 "$DB" "INSERT INTO meetings (title, meeting_date, source_filename, template_id, source, audio_file, duration_seconds, created_at, updated_at)
    VALUES ('', '2026-01-02', '錄音', 'general', 'recording', '', $1, '2026-01-02T00:00:00Z', '2026-01-02T00:00:00Z'); SELECT last_insert_rowid()"
}
MOVED=$(unfinished NULL); LEFT=$(unfinished NULL); BOTH=$(unfinished NULL); OFFLOADED=$(unfinished 600); EMPTY=$(unfinished NULL)
afconvert -f WAVE -d LEI16@16000 -c 1 "$WORK/voice.aiff" "$HOMEDIR/audio/$MOVED.wav"
cp "$HOMEDIR/audio/$MOVED.wav" "$HOMEDIR/audio/recording/$LEFT-smoke.wav"
cp "$HOMEDIR/audio/$MOVED.wav" "$HOMEDIR/audio/recording/$BOTH-smoke.wav"; cp "$HOMEDIR/audio/$MOVED.wav" "$HOMEDIR/audio/$BOTH.wav"
launch
until_out 15 != "" q "SELECT audio_file FROM meetings WHERE id = $LEFT"
check "錄到一半中斷的接回來" "$(q "SELECT audio_file != '' FROM meetings WHERE id = $LEFT")" "1"
check "錄音已經搬走、會議沒寫好的也接回來" "$(q "SELECT audio_file != '' FROM meetings WHERE id = $MOVED")" "1"
check "兩個錄音檔都在：一份接回這場、另一份變成單獨一場" "$(q "SELECT (SELECT audio_file != '' FROM meetings WHERE id = $BOTH) + (SELECT COUNT(*) FROM meetings WHERE id > $EMPTY)")" "2"
check "錄音移走（雲端、公司規定）的會議不刪" "$(q "SELECT COUNT(*) FROM meetings WHERE id = $OFFLOADED")" "1"
check "真的空的才刪" "$(q "SELECT COUNT(*) FROM meetings WHERE id = $EMPTY")" "0"
check "其他會議都在" "$(q "SELECT COUNT(*) FROM meetings WHERE id <= $REC")" "$((COUNT + 1))"
if [ -L "$HOMEDIR/models" ]; then
  until_true 180 job_done "$MOVED" transcribe && until_true 180 job_done "$LEFT" transcribe
  check "接回來的有轉錄" "$(q "SELECT COUNT(DISTINCT meeting_id) FROM segments WHERE meeting_id IN ($MOVED, $LEFT) AND kind = 'final'")" "2"
fi

step "畫面沒有錯誤"
check "沒有錯誤訊息" "$(state "d['errorMessage']")" ""
check "app 還在跑" "$(kill -0 "$PID" 2>/dev/null && echo 在)" "在"

echo
echo "通過 $PASS 項、失敗 $FAIL 項"
for f in ${FAILED[@]+"${FAILED[@]}"}; do echo "  ✗ $f"; done
[ $FAIL -eq 0 ]
