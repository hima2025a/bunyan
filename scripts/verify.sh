#!/usr/bin/env bash
# التحقق قبل أي تسليم: بناء الحل كاملًا ثم بناء مشروع اختبار الواجهة،
# لأن مشروع UiTests خارج الحل عمدًا (يحتاج Windows) وبناء الحل وحده لا يثبته.
set -euo pipefail
dotnet build Bunyan.slnx -c Release
dotnet build tests/Bunyan.UiTests/Bunyan.UiTests.csproj -c Release
