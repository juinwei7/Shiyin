#!/bin/bash
# 把簽章的憑證匯出給 GitHub Actions 用（design §12、§112.1），讓 CI 簽出來的 app 跟這台電腦建的一致。
# 用法：
#   scripts/export-signing-cert.sh                          自簽憑證匯出成 .p12，印出位置和密碼
#   scripts/export-signing-cert.sh --to-github <owner/repo>  自簽憑證直接設成那個 repo 的 secrets（需要 gh）
#   scripts/export-signing-cert.sh --devid [--to-github <owner/repo>]
#       Developer ID 的憑證（SHIYIN_DEVID_P12、SHIYIN_DEVID_P12_PASSWORD）；--to-github 時連公證用的金鑰一起設
#       （SHIYIN_NOTARY_KEY、SHIYIN_NOTARY_KEY_ID、SHIYIN_NOTARY_ISSUER，讀 ShiyinSigning 裡的 AuthKey_*.p8 和 notary.env）
#       和 iCloud 用的描述檔（SHIYIN_DEVID_PROFILE，ShiyinSigning 裡的 Shiyin_Mac_Developer_ID.provisionprofile，design §124.5）
# 簽章的鑰匙圈裡有兩個身分（自簽、Developer ID），一次只匯出要的那一個。
# 注意：私鑰會離開這台電腦。只設在自己的 repo，不要放進任何檔案或 commit。
# 匯出私鑰時 macOS 會跳出視窗，要輸入簽章鑰匙圈「shiyin-signing」的密碼（在 ShiyinSigning/password，用 pbcopy < 那個檔 複製來貼）：
# 要有人在電腦前，不能在背景、測試裡跑。
set -euo pipefail
DIR="$HOME/Library/Application Support/ShiyinSigning"
KEYCHAIN="$DIR/shiyin-signing.keychain-db"
[ -f "$KEYCHAIN" ] || { echo "找不到憑證，請先執行 scripts/make-signing-cert.sh"; exit 1; }
security unlock-keychain -p "$(cat "$DIR/password")" "$KEYCHAIN"

NAME="Shiyin Self-Signed"
SECRET="SHIYIN_SIGNING_P12"
if [ "${1:-}" = "--devid" ]; then
  NAME="Developer ID Application"
  SECRET="SHIYIN_DEVID_P12"
  shift
fi

P12_PASSWORD="$(openssl rand -hex 16)"
WORK="$(mktemp -d)"
chmod 700 "$WORK"
P12="$WORK/shiyin-signing.p12"
# security 只能把鑰匙圈裡所有的身分一起匯出：先全部匯出，再挑出名字對的那一張憑證和它的私鑰重新包
ALL_PASSWORD="$(openssl rand -hex 16)"
echo "接下來 macOS 會問鑰匙圈「shiyin-signing」的密碼：在 $DIR/password（另開終端機 pbcopy < 那個檔，再貼上）"
security export -k "$KEYCHAIN" -t identities -f pkcs12 -P "$ALL_PASSWORD" -o "$WORK/all.p12"
/usr/bin/openssl pkcs12 -in "$WORK/all.p12" -passin "pass:$ALL_PASSWORD" -nodes -out "$WORK/all.pem" 2>/dev/null
NAME="$NAME" WORK="$WORK" /usr/bin/python3 - <<'PY'
import os, re, sys
work, name = os.environ["WORK"], os.environ["NAME"]
text = open(os.path.join(work, "all.pem")).read()
# 每一包：前面是 Bag Attributes（friendlyName、localKeyID），後面是一段 PEM
bags = re.findall(r"(Bag Attributes.*?)(-----BEGIN ([A-Z ]+)-----.*?-----END \3-----)", text, re.S)
certs = [(a, b) for a, b, kind in bags if kind == "CERTIFICATE" and name in a]
if len(certs) != 1:
    sys.exit(f"鑰匙圈裡名字有「{name}」的憑證有 {len(certs)} 張，要剛好一張")
key_id = re.search(r"localKeyID: ([0-9A-F ]+)", certs[0][0])
keys = [b for a, b, kind in bags if "PRIVATE KEY" in kind and key_id and key_id.group(1).strip() in a]
if len(keys) != 1:
    sys.exit("找不到這張憑證的私鑰")
open(os.path.join(work, "cert.pem"), "w").write(certs[0][1] + "\n")
fd = os.open(os.path.join(work, "key.pem"), os.O_WRONLY | os.O_CREAT, 0o600)
os.write(fd, (keys[0] + "\n").encode())
os.close(fd)
PY
/usr/bin/openssl pkcs12 -export -inkey "$WORK/key.pem" -in "$WORK/cert.pem" -out "$P12" -passout "pass:$P12_PASSWORD" 2>/dev/null
rm -f "$WORK/all.p12" "$WORK/all.pem" "$WORK/key.pem" "$WORK/cert.pem"

if [ "${1:-}" = "--to-github" ]; then
  REPO="${2:?要給 owner/repo}"
  base64 -i "$P12" | gh secret set "$SECRET" --repo "$REPO"
  printf '%s' "$P12_PASSWORD" | gh secret set "${SECRET}_PASSWORD" --repo "$REPO"
  SET="${SECRET}、${SECRET}_PASSWORD"
  if [ "$SECRET" = "SHIYIN_DEVID_P12" ]; then
    # 公證用的金鑰（design §112.1）：.p8 只能下載一次，收在 ShiyinSigning；金鑰 ID、Issuer 在 notary.env
    KEY="$(ls "$DIR"/AuthKey_*.p8 2>/dev/null | head -1)"
    [ -n "$KEY" ] && [ -f "$DIR/notary.env" ] || { echo "找不到 $DIR/AuthKey_*.p8 或 notary.env"; rm -rf "$WORK"; exit 1; }
    . "$DIR/notary.env"
    base64 -i "$KEY" | gh secret set SHIYIN_NOTARY_KEY --repo "$REPO"
    printf '%s' "$SHIYIN_NOTARY_KEY_ID" | gh secret set SHIYIN_NOTARY_KEY_ID --repo "$REPO"
    printf '%s' "$SHIYIN_NOTARY_ISSUER" | gh secret set SHIYIN_NOTARY_ISSUER --repo "$REPO"
    SET="${SET}、SHIYIN_NOTARY_KEY、SHIYIN_NOTARY_KEY_ID、SHIYIN_NOTARY_ISSUER"
    # iCloud 同步要的描述檔（design §124.5）：沒有的話 CI 出的 Developer ID 版不能用 iCloud
    PROFILE="$DIR/Shiyin_Mac_Developer_ID.provisionprofile"
    if [ -f "$PROFILE" ]; then
      base64 -i "$PROFILE" | gh secret set SHIYIN_DEVID_PROFILE --repo "$REPO"
      SET="${SET}、SHIYIN_DEVID_PROFILE"
    fi
  fi
  rm -rf "$WORK"
  echo "已設定 ${REPO} 的 ${SET}"
else
  echo "已匯出：${P12}"
  echo "密碼：${P12_PASSWORD}"
fi
