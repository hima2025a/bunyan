# Run from the repository root.
#   .\scripts\add-migrations.ps1              -> ينشئ InitialCreate للمزودين لو غير موجود
#   .\scripts\add-migrations.ps1 AddIndexes   -> يضيف Migration جديدة للمزودين بعد تغيير النموذج
param([string]$Name = "")
$ErrorActionPreference = 'Stop'

dotnet tool restore
if ($LASTEXITCODE) { exit 1 }

foreach ($p in 'Sqlite', 'Postgres') {
    $project = "src/Bunyan.Migrations.$p"
    if ($Name) {
        dotnet ef migrations add $Name --project $project
        if ($LASTEXITCODE) { exit 1 }
        continue
    }
    if (Test-Path "$project/Migrations/*_InitialCreate.cs") {
        Write-Host "$p migrations already exist"
        continue
    }
    dotnet ef migrations add InitialCreate --project $project
    if ($LASTEXITCODE) { exit 1 }
}
