#!/bin/bash
# 在虛擬機的桌面跑一段測試，先帶上 ps/real.ps1（真的滑鼠、按鍵、觸控；有哪些函式看那份的開頭）：real.sh <腳本.ps1> [等幾秒，預設 60]
# 先 sync.sh 過，虛擬機裡才有 ps/real.ps1
set -euo pipefail
HERE="$(cd "$(dirname "$0")" && pwd)"
name="real-$$.ps1"
work="$(mktemp -d)"
trap 'rm -rf "$work"' EXIT
# 有中文的 .ps1 要有 BOM
{ printf '\xef\xbb\xbf'; sed $'1s/^\xef\xbb\xbf//' "$1"; } > "$work/$name"
"$HERE/scp.sh" "$work/$name" vm:C:/xfer/tmp/
printf '. C:\\src\\scripts\\windows\\vm\\ps\\real.ps1\n. C:\\xfer\\tmp\\%s\nRemove-Item C:\\xfer\\tmp\\%s\n' "$name" "$name" | "$HERE/insession.sh" "${2:-60}"
