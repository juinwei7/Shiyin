#!/bin/bash
# Windows 版先建成草稿、檢查過再公開（design-windows §14.3、D300）：檢查的和公開的是同一份檔案。虛擬機要先開著
#   release-draft.sh check <版本>     下載 Release 的安裝檔、更新包，在虛擬機看會不會被 Microsoft Defender 擋（公開後隔幾小時也再跑一次）；
#                                     官網固定給新用戶的安裝檔每次一起查
#   release-draft.sh publish <版本>   檢查過的草稿才公開；被擋的安裝檔先從草稿拿掉
#   release-draft.sh scan <資料夾>    只檢查資料夾裡的 .exe、.nupkg（例如 Actions 試建出來的）
set -euo pipefail
cd "$(dirname "$0")/../.."
REPO=juinwei7/Shiyin
CACHE="$HOME/Library/Caches/ShiyinBuild-win/release"
VM=scripts/windows/vm
# 對照：確定會被擋的檔案。它沒被擋，那一次檢查就不算。6.6.2 的 x64 2026-12-30 送微軟更正了，不能當對照
CONTROL_VERSION=6.1.0
CONTROL="Shiyin-$CONTROL_VERSION-win-x64-Setup.exe"
CONTROL_SHA=72bd544caf43cb46f2ae0d751d3833bf43da936922a785ddaccfbc017255200a

die() { echo "$*" >&2; exit 1; }
# limit <秒> <指令…>：超過時間就結束它。要從外面結束：gh 是 Go 寫的，收到自己設的 SIGALRM 不會停
limit() { perl -e 'my $t=shift; my $p=fork; if(!$p){exec @ARGV; exit 127} $SIG{ALRM}=sub{kill 15,$p}; alarm $t; waitpid $p,0; exit($?>>8 || ($? ? 1 : 0))' "$@"; }
# GitHub 的 API 偶爾會卡住不回應：等 30 秒就重來
github() { for _ in 1 2 3 4 5; do limit 30 gh "$@" && return 0; sleep 5; done; die "GitHub 沒有回應：gh $1 $2"; }
sha() { shasum -a 256 "$1" | cut -d' ' -f1; }
# 要檢查的檔案：「SHA-256 檔名」一行一個
files() { github release view "win-v$1" --repo "$REPO" --json assets --jq '.assets[] | select(.name | test("Setup\\.exe$|\\.nupkg$")) | "\(.digest | ltrimstr("sha256:")) \(.name)"' | sort -k2; }

# 結果放在 SCAN。回傳 0 全部通過、2 有檔案被擋（每一個都查過了）、1 這次不算
scan() {
  local dir="$1" f list rc=0
  shopt -s nullglob; list=("$dir"/*.exe "$dir"/*.nupkg); shopt -u nullglob
  [ ${#list[@]} -gt 0 ] || die "$dir 裡沒有 .exe、.nupkg"
  mkdir -p "$CACHE"
  [ -f "$CACHE/$CONTROL" ] && [ "$(sha "$CACHE/$CONTROL")" = "$CONTROL_SHA" ] ||
    curl -fsSL --retry 3 -o "$CACHE/$CONTROL" "https://github.com/$REPO/releases/download/win-v$CONTROL_VERSION/$CONTROL"
  [ "$(sha "$CACHE/$CONTROL")" = "$CONTROL_SHA" ] || die "對照的檔案不對：$CACHE/$CONTROL"
  $VM/ssh.sh 'Remove-Item C:\src\scan, C:\xfer\scan -Recurse -Force -ErrorAction SilentlyContinue; New-Item -ItemType Directory -Force C:\src\scan | Out-Null' || die "連不到虛擬機，先打開它"
  $VM/scp.sh "$CACHE/$CONTROL" "${list[@]}" vm:C:/src/scan/ || die "檔案傳不進虛擬機"
  echo "檢查中（虛擬機久沒開的話，先更新特徵碼要幾分鐘）…"
  SCAN=$($VM/run.sh -dir "'C:\src\scan'" -control "'$CONTROL'" < $VM/ps/download-check.ps1 | tr -d '\r') || true
  $VM/ssh.sh 'Remove-Item C:\src\scan, C:\xfer\scan -Recurse -Force -ErrorAction SilentlyContinue' || true
  echo "$SCAN"
  case "$(tail -1 <<< "$SCAN")" in 全部通過) ;; 有檔案被擋：*) rc=2 ;; *) return 1 ;; esac
  # 每一個檔案都要看到結果：少檢查一個不能算過（要檢查的剛好是對照那一個時也是）
  for f in "${list[@]}"; do grep -qE "^$(basename "$f") +(通過|被擋) " <<< "$SCAN" || { echo "沒有檢查到：$(basename "$f")"; return 1; }; done
  return $rc
}

# fetch <版本> <清單> <資料夾>：照清單下載，不在清單上的刪掉。已經有、SHA-256 對的不重抓
fetch() {
  local digest name f
  mkdir -p "$3"
  for f in "$3"/*; do [ ! -e "$f" ] || grep -qF " $(basename "$f")" <<< "$2" || rm -rf "$f"; done
  while read -r digest name; do
    [ -f "$3/$name" ] && [ "$(sha "$3/$name")" = "$digest" ] && continue
    for _ in 1 2 3; do limit 900 gh release download "win-v$1" --repo "$REPO" --dir "$3" --pattern "$name" --clobber < /dev/null && break; sleep 5; done
    [ -f "$3/$name" ] || die "下載不了：$name"
    [ "$(sha "$3/$name")" = "$digest" ] || die "下載的跟 GitHub 上的不一樣：$name"
  done <<< "$2"
}

check() {
  local version="$1" dir="$CACHE/$1" list rc=0 digest name passed="" blocked="" pin pins="" bad=""
  list=$(files "$version")
  [ "$(grep -c '\.nupkg$' <<< "$list")" = 2 ] || die "win-v${version} 應該有兩個更新包：
$list"
  rm -f "$dir.passed" "$dir.blocked"
  fetch "$version" "$list" "$dir"
  # 新用戶裝的是官網固定的那一版（D301），一起查：特徵碼會變，它被擋的那天新用戶就裝不起來
  pin=$(pinned); [ -n "$pin" ] || die "site/src/releases.mjs 裡找不到 WINDOWS_INSTALLER"
  if [ "$pin" != "$version" ]; then
    pins=$(files "$pin"); pins=$(grep 'Setup\.exe$' <<< "$pins") || die "win-v${pin} 沒有安裝檔，官網的 Windows 下載是壞的"
    fetch "$pin" "$pins" "$CACHE/pinned"
    while read -r _ name; do cp "$CACHE/pinned/$name" "$dir/"; done <<< "$pins"
  fi
  scan "$dir" || rc=$?
  [ $rc != 1 ] || die "這次沒有查成，不能公開，再跑一次"
  # 固定的那一版被擋，影響的是正在下載的新用戶，跟這次要發的版本分開講
  [ -z "$pins" ] || while read -r _ name; do grep -qE "^$name +通過 " <<< "$SCAN" || bad+=" $name"; done <<< "$pins"
  [ -z "$bad" ] || echo "官網現在給新用戶的安裝檔被擋了：${bad# }。要換 site/src/releases.mjs 的 WINDOWS_INSTALLER"
  while read -r digest name; do
    if grep -qE "^$name +通過 " <<< "$SCAN"; then passed+="$digest $name"$'\n'; continue; fi
    # 更新包是已經裝好的人要用的，被擋就不能發；安裝檔可以不放，新用戶裝的是官網固定的那一版（D301）
    [[ "$name" == *-Setup.exe ]] || die "更新包被擋了，不要公開：${name}（留在 ${dir}，要送微軟更正的就是這一份）"
    [ "$version" != "$(pinned)" ] || die "官網固定給新用戶的就是這一版，安裝檔被擋了：${name}（留在 ${dir}）。要換 site/src/releases.mjs 的 WINDOWS_INSTALLER"
    blocked+="$digest $name"$'\n'
    mkdir -p "$CACHE/blocked"; mv "$dir/$name" "$CACHE/blocked/"
    echo "安裝檔被擋：${name}。publish 會先從草稿拿掉（已經公開的要自己用 gh release delete-asset 拿掉），檔案留在 $CACHE/blocked（要送微軟更正的就是這一份）"
  done <<< "$list"
  printf %s "$passed" > "$dir.passed"; printf %s "$blocked" > "$dir.blocked"
  rm -rf "$dir"
  [ -z "$bad" ] || die "${version} 的檢查照樣算，可以 publish；官網固定的安裝檔要換"
}

# 官網固定給新用戶的 Windows 版本（website.md §7）
pinned() { sed -n "s/^const WINDOWS_INSTALLER = '\([0-9.]*\)';.*/\1/p" site/src/releases.mjs; }

publish() {
  local version="$1" latest now url pin page name
  [ -f "$CACHE/$version.passed" ] || die "還沒檢查過：先跑 release-draft.sh check $version"
  now=$(files "$version")
  [ "$now" = "$(cat "$CACHE/$version.passed" "$CACHE/$version.blocked" | sort -k2)" ] || [ "$now" = "$(cat "$CACHE/$version.passed")" ] || die "草稿的檔案跟檢查過的不一樣，要重新檢查"
  [ "$(github release view "win-v$version" --repo "$REPO" --json isDraft --jq .isDraft)" = true ] || die "win-v${version} 不是草稿"
  while read -r _ name; do
    ! grep -q " $name\$" <<< "$now" || github release delete-asset "win-v$version" "$name" --repo "$REPO" --yes < /dev/null
  done < "$CACHE/$version.blocked"
  [ "$(files "$version")" = "$(cat "$CACHE/$version.passed")" ] || die "被擋的安裝檔沒有拿掉，不公開"
  # Windows 版變成 latest 時，Mac 的 app 內更新會找不到檔案：公開前後的 latest 要一樣
  latest=$(github api "repos/$REPO/releases/latest" --jq .tag_name)
  github release edit "win-v$version" --repo "$REPO" --draft=false --latest=false
  now=$(github api "repos/$REPO/releases/latest" --jq .tag_name)
  [ "$now" = "$latest" ] || { github release edit "$latest" --repo "$REPO" --latest; echo "latest 變成 ${now}，已經改回 $latest"; }
  # 官網的安裝檔固定在 WINDOWS_INSTALLER 那一版（website.md §7），發新版不會換：看「新功能」的連結知道官網重新部署了，再看下載還是固定的那一版
  pin=$(pinned)
  [ -n "$pin" ] || die "公開了，但 site/src/releases.mjs 裡找不到 WINDOWS_INSTALLER，自己看官網的下載對不對"
  echo "公開了：win-v${version}（latest 還是 ${latest}）。等官網重新部署…"
  for _ in $(seq 1 30); do
    page=$(curl -s -m 10 "https://shiyin.weibuilds.com/windows/?v=$version") || true
    url=$(curl -sI -m 10 https://shiyin.weibuilds.com/download/windows | tr -d '\r' | awk 'tolower($1)=="location:" {print $2}') || true
    case "$page" in *"releases/tag/win-v$version\""*)
      case "$url" in *"win-v$pin/"*) echo "官網更新了：新功能是 ${version}，下載給 ${pin}"; return ;; esac ;;
    esac
    sleep 10
  done
  die "官網五分鐘了還沒換好（下載現在是 ${url}，應該是 ${pin}）：看 Actions 的「官網」有沒有跑"
}

case "${1:-}" in
  check|publish|scan) [ -n "${2:-}" ] || die "用法：release-draft.sh $1 <版本或資料夾>"; "$1" "$2" ;;
  *) die "用法：release-draft.sh check|publish <版本>、scan <資料夾>" ;;
esac
