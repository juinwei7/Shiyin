#!/bin/bash
# GitHub Actions 用（design §12、§112.2）：把 secrets 裡的憑證放到 build-app.sh 認得的位置（簽章專用的鑰匙圈）。
# - 自簽憑證（SHIYIN_SIGNING_P12）：匯入並設成系統信任
# - Developer ID（SHIYIN_DEVID_P12，用 Developer ID 出的那一版才帶）：匯入憑證和 Apple 的中繼憑證；
#   有 SHIYIN_DEVID_PROFILE 時把 iCloud 用的描述檔放成 Shiyin_Mac_Developer_ID.provisionprofile（design §124.5）
# 兩個都沒有時什麼都不做，build-app.sh 會改用 ad-hoc 簽章。
set -euo pipefail
if [ -z "${SHIYIN_SIGNING_P12:-}" ] && [ -z "${SHIYIN_DEVID_P12:-}" ]; then
  echo "沒有設定 SHIYIN_SIGNING_P12、SHIYIN_DEVID_P12，改用 ad-hoc 簽章"
  exit 0
fi
DIR="$HOME/Library/Application Support/ShiyinSigning"
KEYCHAIN="$DIR/shiyin-signing.keychain-db"
mkdir -p "$DIR"
chmod 700 "$DIR"
PASSWORD="$(openssl rand -hex 24)"
printf '%s' "$PASSWORD" > "$DIR/password"
chmod 600 "$DIR/password"

WORK="$(mktemp -d)"
trap 'rm -rf "$WORK"' EXIT
security create-keychain -p "$PASSWORD" "$KEYCHAIN"
security set-keychain-settings "$KEYCHAIN"
security unlock-keychain -p "$PASSWORD" "$KEYCHAIN"

if [ -n "${SHIYIN_SIGNING_P12:-}" ]; then
  printf '%s' "$SHIYIN_SIGNING_P12" | base64 --decode > "$WORK/cert.p12"
  security import "$WORK/cert.p12" -k "$KEYCHAIN" -P "${SHIYIN_SIGNING_P12_PASSWORD:-}" -T /usr/bin/codesign
  # runner 的 sudo 不用密碼：設成系統信任，codesign 才肯用這張憑證
  security find-certificate -c "Shiyin Self-Signed" -p "$KEYCHAIN" > "$WORK/cert.pem"
  sudo security add-trusted-cert -d -r trustRoot -p codeSign -k /Library/Keychains/System.keychain "$WORK/cert.pem"
fi

if [ -n "${SHIYIN_DEVID_P12:-}" ]; then
  printf '%s' "$SHIYIN_DEVID_P12" | base64 --decode > "$WORK/devid.p12"
  security import "$WORK/devid.p12" -k "$KEYCHAIN" -P "${SHIYIN_DEVID_P12_PASSWORD:-}" -T /usr/bin/codesign
  # 匯出的只有自己那一張：codesign 要排出到 Apple 根憑證的鏈，中繼憑證從 Apple 的網站拿
  curl -fsSL -o "$WORK/DeveloperIDG2CA.cer" https://www.apple.com/certificateauthority/DeveloperIDG2CA.cer
  security import "$WORK/DeveloperIDG2CA.cer" -k "$KEYCHAIN"
  if [ -n "${SHIYIN_DEVID_PROFILE:-}" ]; then
    printf '%s' "$SHIYIN_DEVID_PROFILE" | base64 --decode > "$DIR/Shiyin_Mac_Developer_ID.provisionprofile"
  fi
fi

security set-key-partition-list -S apple-tool:,apple:,codesign: -s -k "$PASSWORD" "$KEYCHAIN" >/dev/null
security find-identity -v -p codesigning "$KEYCHAIN"
