#!/usr/bin/env bash
# يتأكد أن حزمة .NET 10 موجودة، وينزّلها إن كانت صورة الحاوية تحمل إصداراً آخر.
set -uo pipefail

export PATH="$HOME/.dotnet:$PATH"

have10() { dotnet --list-sdks 2>/dev/null | awk '{print $1}' | grep -q '^10\.0\.'; }

if have10; then
  echo "[sdk] .NET SDK $(dotnet --version) جاهز"
  exit 0
fi

echo "[sdk] لا يوجد SDK 10.0، يجري تنزيله"
curl -fsSL https://dot.net/v1/dotnet-install.sh -o /tmp/dotnet-install.sh || { echo "[sdk] فشل تنزيل المثبّت"; exit 1; }
bash /tmp/dotnet-install.sh --channel 10.0 --install-dir "$HOME/.dotnet" || { echo "[sdk] فشل التثبيت"; exit 1; }
have10 || { echo "[sdk] التثبيت لم ينتج SDK 10.0"; exit 1; }
echo "[sdk] .NET SDK $(dotnet --version) جاهز"
