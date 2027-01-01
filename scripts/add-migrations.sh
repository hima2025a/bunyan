#!/usr/bin/env bash
# Run from the repository root (Linux/macOS).
#   ./scripts/add-migrations.sh              -> ينشئ InitialCreate للمزودين لو غير موجود
#   ./scripts/add-migrations.sh AddIndexes   -> يضيف Migration جديدة للمزودين بعد تغيير النموذج
set -euo pipefail
name="${1:-}"

dotnet tool restore
for p in Sqlite Postgres; do
  project="src/Bunyan.Migrations.$p"
  if [ -n "$name" ]; then
    dotnet ef migrations add "$name" --project "$project"
    continue
  fi
  if ls "$project"/Migrations/*_InitialCreate.cs >/dev/null 2>&1; then
    echo "$p migrations already exist"
    continue
  fi
  dotnet ef migrations add InitialCreate --project "$project"
done
