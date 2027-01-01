# Run from the repository root. Creates the first migration for both providers if missing.
$ErrorActionPreference = 'Stop'
dotnet tool restore
if ($LASTEXITCODE) { exit 1 }
foreach ($p in 'Sqlite', 'Postgres') {
    $project = "src/Bunyan.Migrations.$p"
    if (Test-Path "$project/Migrations") { Write-Host "$p migrations already exist"; continue }
    dotnet ef migrations add InitialCreate --project $project
    if ($LASTEXITCODE) { exit 1 }
}
