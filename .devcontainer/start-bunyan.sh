#!/usr/bin/env bash
# يشغّل الـAPI على 0.0.0.0:5099، ينتظر الصحة، ويعيد التشغيل إن خرج التطبيق.
# كل الخرج يذهب إلى /tmp/bunyan.log عبر postStartCommand.
set -uo pipefail

export PATH="$HOME/.dotnet:$PATH"
ROOT="/workspaces/bunyan"
PORT=5099
LOG="/tmp/bunyan.log"

cd "$ROOT" || { echo "[bunyan] لا يوجد $ROOT"; exit 1; }

export BUNYAN_PROVIDER="${BUNYAN_PROVIDER:-Sqlite}"
DATA_DIR="$HOME/bunyan-data"
mkdir -p "$DATA_DIR"
export BUNYAN_CONNECTION="${BUNYAN_CONNECTION:-Data Source=$DATA_DIR/bunyan.db}"
export ASPNETCORE_URLS="http://0.0.0.0:$PORT"
export DOTNET_CLI_TELEMETRY_OPTOUT=1
export DOTNET_NOLOGO=1

healthy() { curl -fsS -m 2 "http://127.0.0.1:$PORT/api/health" >/dev/null 2>&1; }

# يجلب آخر عمل على الفرع قبل البناء، فيرى أي تعديل جديد بمجرد إعادة تشغيل الحاوية.
BRANCH="bugfix/stability-security-accounting"
if git rev-parse --git-dir >/dev/null 2>&1; then
  echo "[bunyan] $(date -Is) جلب آخر $BRANCH"
  if git fetch --depth=1 origin "$BRANCH"; then
    if ! git reset --hard FETCH_HEAD; then
      echo "[bunyan] تعذّر إعادة الضبط على FETCH_HEAD، أكمل بالشجرة الحالية"
    fi
  else
    echo "[bunyan] تعذّر الجلب من origin، أكمل بالشجرة الحالية"
  fi
fi

echo "[bunyan] $(date -Is) بناء الـAPI"
if ! dotnet build src/Bunyan.Api -c Release; then
  echo "[bunyan] فشل البناء. السجل: $LOG"
  exit 1
fi

attempt=0
while true; do
  attempt=$((attempt + 1))
  echo "[bunyan] $(date -Is) تشغيل (محاولة $attempt)"
  dotnet run --project src/Bunyan.Api -c Release --no-build --urls "http://0.0.0.0:$PORT" &
  pid=$!

  up=0
  for _ in $(seq 1 90); do
    if ! kill -0 "$pid" 2>/dev/null; then break; fi
    if healthy; then up=1; break; fi
    sleep 1
  done
  if [ "$up" -eq 1 ]; then
    echo "[bunyan] $(date -Is) الخدمة تعمل على http://localhost:$PORT"
  else
    echo "[bunyan] $(date -Is) الصحة لم تستجب بعد 90 ثانية، أكمل المراقبة"
  fi

  wait "$pid"
  code=$?
  echo "[bunyan] $(date -Is) خرج التطبيق بالرمز $code، إعادة التشغيل بعد ثانيتين"
  sleep 2
done
