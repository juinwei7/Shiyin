#!/bin/bash
# Windows 版先建成草稿、檢查過再公開（design-windows §14.3、D300）：檢查的和公開的是同一份檔案。虛擬機要先開著
#   release-draft.sh check <版本>     下載 Release 的安裝檔、更新包，在虛擬機看會不會被 Microsoft Defender 擋（公開後隔幾小時也再跑一次）
#   release-draft.sh publish <版本>   檢查過的草稿才公開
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
# GitHub 的 API 偶爾會卡住不回應：等 30 秒就重來
github() { for _ in 1 2 3 4 5; do perl -e 'alarm 30; exec @ARGV' gh "$@" && return 0; sleep 5; done; die "GitHub 沒有回應：gh $1 $2"; }
sha() { shasum -a 256 "$1" | cut -d' ' -f1; }
# 要檢查的檔案：「SHA-256 檔名」一行一個
files() { github release view "win-v$1" --repo "$REPO" --json assets --jq '.assets[] | select(.name | test("Setup\\.exe$|\\.nupkg$")) | "\(.digest | ltrimstr("sha256:")) \(.name)"' | sort -k2; }

scan() {
  local dir="$1" out f list
  shopt -s nullglob; list=("$dir"/*.exe "$dir"/*.nupkg); shopt -u nullglob
  [ ${#list[@]} -gt 0 ] || die "$dir 裡沒有 .exe、.nupkg"
  mkdir -p "$CACHE"
  [ -f "$CACHE/$CONTROL" ] && [ "$(sha "$CACHE/$CONTROL")" = "$CONTROL_SHA" ] ||
    curl -fsSL --retry 3 -o "$CACHE/$CONTROL" "https://github.com/$REPO/releases/download/win-v$CONTROL_VERSION/$CONTROL"
  [ "$(sha "$CACHE/$CONTROL")" = "$CONTROL_SHA" ] || die "對照的檔案不對：$CACHE/$CONTROL"
  $VM/ssh.sh 'Remove-Item C:\src\scan, C:\xfer\scan -Recurse -Force -ErrorAction SilentlyContinue; New-Item -ItemType Directory -Force C:\src\scan | Out-Null' || die "連不到虛擬機，先打開它"
  $VM/scp.sh "$CACHE/$CONTROL" "${list[@]}" vm:C:/src/scan/ || die "檔案傳不進虛擬機"
  echo "檢查中（虛擬機久沒開的話，先更新特徵碼要幾分鐘）…"
  out=$($VM/run.sh -dir "'C:\src\scan'" -control "'$CONTROL'" < $VM/ps/download-check.ps1 | tr -d '\r') || true
  $VM/ssh.sh 'Remove-Item C:\src\scan, C:\xfer\scan -Recurse -Force -ErrorAction SilentlyContinue' || true
  echo "$out"
  [ "$(tail -1 <<< "$out")" = 全部通過 ] || return 1
  # 每一個檔案都要看到「通過」：少檢查一個不能算過（要檢查的剛好是對照那一個時也是）
  for f in "${list[@]}"; do grep -q "^$(basename "$f") .*通過" <<< "$out" || { echo "沒有檢查到：$(basename "$f")"; return 1; }; done
}

check() {
  local version="$1" dir="$CACHE/$1" list
  list=$(files "$version")
  [ "$(grep -c . <<< "$list")" = 4 ] || die "win-v${version} 應該有兩個安裝檔、兩個更新包：
$list"
  rm -rf "$dir"; mkdir -p "$dir"
  perl -e 'alarm 900; exec @ARGV' gh release download "win-v$version" --repo "$REPO" --dir "$dir" --pattern '*-Setup.exe' --pattern '*.nupkg'
  while read -r digest name; do [ "$(sha "$dir/$name")" = "$digest" ] || die "下載的跟 GitHub 上的不一樣：$name"; done <<< "$list"
  scan "$dir" || die "沒有通過，不要公開。被擋的檔案留著：要送微軟更正的就是這一份"
  echo "$list" > "$dir.passed"
  rm -rf "$dir"
}

publish() {
  local version="$1" latest now url
  [ -f "$CACHE/$version.passed" ] || die "還沒檢查過：先跑 release-draft.sh check $version"
  [ "$(files "$version")" = "$(cat "$CACHE/$version.passed")" ] || die "草稿的檔案跟檢查過的不一樣，要重新檢查"
  [ "$(github release view "win-v$version" --repo "$REPO" --json isDraft --jq .isDraft)" = true ] || die "win-v${version} 不是草稿"
  # Windows 版變成 latest 時，Mac 的 app 內更新會找不到檔案：公開前後的 latest 要一樣
  latest=$(github api "repos/$REPO/releases/latest" --jq .tag_name)
  github release edit "win-v$version" --repo "$REPO" --draft=false --latest=false
  now=$(github api "repos/$REPO/releases/latest" --jq .tag_name)
  [ "$now" = "$latest" ] || { github release edit "$latest" --repo "$REPO" --latest; echo "latest 變成 ${now}，已經改回 $latest"; }
  echo "公開了：win-v${version}（latest 還是 ${latest}）。等官網換新的下載連結…"
  for _ in $(seq 1 30); do
    url=$(curl -sI -m 10 https://shiyin.weibuilds.com/download/windows | tr -d '\r' | awk 'tolower($1)=="location:" {print $2}') || true
    case "$url" in *"win-v$version/"*) echo "官網的 Windows 下載是 ${version} 了"; return ;; esac
    sleep 10
  done
  die "官網五分鐘了還沒換（現在是 ${url}）：看 Actions 的「官網」有沒有跑"
}

case "${1:-}" in
  check|publish|scan) [ -n "${2:-}" ] || die "用法：release-draft.sh $1 <版本或資料夾>"; "$1" "$2" ;;
  *) die "用法：release-draft.sh check|publish <版本>、scan <資料夾>" ;;
esac
