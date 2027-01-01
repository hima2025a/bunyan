# BUNYAN | بُنيان

## المتطلبات (Windows 10)
- Windows 10 64-bit بإصدار ما زالت مايكروسوفت تدعمه (Home/Pro/Education/Enterprise). بعد انتهاء الدعم العام يلزم تحديثات ESU.
- Visual Studio 2026 مع workload «‎.NET desktop development». يشمل .NET 10 SDK.
- للتأكد: `dotnet --list-sdks` يجب أن يظهر 10.0.x.
- PostgreSQL 17 اختياري، لاختبارات التوافق فقط.

## أول تشغيل
افتح PowerShell في فولدر المشروع (فيه `Bunyan.slnx`):

    dotnet restore Bunyan.slnx
    powershell -ExecutionPolicy Bypass -File scripts/add-migrations.ps1
    dotnet build Bunyan.slnx
    dotnet test tests/Bunyan.Infrastructure.Tests

ملفات `Migrations` الناتجة **تُحفظ في Git** ولا تُولّد مرة أخرى. أي تغيير لاحق في النموذج له Migration جديدة لكل مزود.

## من Visual Studio
افتح `Bunyan.slnx`، واجعل `Bunyan.Desktop` هو Startup Project، ثم F5. الاختبارات من Test Explorer (على SQLite).

## اختبارات PostgreSQL

    $env:BUNYAN_POSTGRES = "Host=localhost;Username=postgres;Password=<password>"
    $env:BUNYAN_TEST_PROVIDER = "postgres"
    dotnet test tests/Bunyan.Infrastructure.Tests
    Remove-Item Env:BUNYAN_TEST_PROVIDER

المستخدم يحتاج صلاحية إنشاء قواعد بيانات. كلمة المرور لا تُحفظ في المستودع.

## تطبيق الـMigrations يدويًا
`dotnet ef database update` يطبق الجداول فقط. الـTriggers يركبها `DatabaseInitializer.InitializeAsync`، وهو الطريق الوحيد المعتمد لتجهيز قاعدة حقيقية.

## مشاكل متوقعة
- `لا توجد Migrations`: لم يتم تشغيل السكربت.
- `NETSDK1045`: الـSDK أقدم من 10.
- فشل restore: تأكد من الاتصال ومن مصدر nuget.org.
