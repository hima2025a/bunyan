# نشر BUNYAN على ويندوز: ملفات تنفيذية جاهزة في مجلد publish
# يُشغَّل على جهاز ويندوز فيه .NET SDK 10.
$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
Set-Location $root

Write-Host "1/4 بناء الواجهة..." -ForegroundColor Cyan
Push-Location web
npm ci
npm run build
Pop-Location

Write-Host "2/4 اختبارات..." -ForegroundColor Cyan
dotnet test Bunyan.slnx -c Release

Write-Host "3/4 نشر تطبيق سطح المكتب (WPF)..." -ForegroundColor Cyan
dotnet publish src/Bunyan.Desktop -c Release -r win-x64 --self-contained true `
  -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true `
  -o publish/desktop

Write-Host "4/4 نشر خدمة الـAPI (ويب داخلي)..." -ForegroundColor Cyan
dotnet publish src/Bunyan.Api -c Release -r win-x64 --self-contained true `
  -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true `
  -o publish/api

Write-Host "تم. الملفات في: $root\publish" -ForegroundColor Green
Write-Host "التطبيق: publish\desktop\Bunyan.Desktop.exe"
Write-Host "الويب  : publish\api\Bunyan.Api.exe (يُشغَّل ثم يُفتح http://localhost:5000)"
