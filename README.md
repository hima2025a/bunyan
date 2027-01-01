# BUNYAN | بُنيان

## المتطلبات (Windows 10)
- Windows 10 64-bit بإصدار ما زالت مايكروسوفت تدعمه (Home/Pro/Education/Enterprise). بعد انتهاء الدعم العام يلزم تحديثات ESU.
- Visual Studio 2026 مع workload «‎.NET desktop development». يشمل .NET 10 SDK.
- للتأكد: `dotnet --list-sdks` يجب أن يظهر 10.0.x.
- PostgreSQL 17 اختياري، لاختبارات التوافق فقط.

## أول تشغيل
افتح PowerShell في فولدر المشروع (فيه `Bunyan.slnx`):

    dotnet restore Bunyan.slnx
    dotnet tool restore
    dotnet build Bunyan.slnx -c Release
    dotnet test tests/Bunyan.Infrastructure.Tests

ملفات `Migrations` محفوظة في Git ولا تُولّد مرة أخرى. أي تغيير لاحق في النموذج له Migration جديدة لكل مزود:

    powershell -ExecutionPolicy Bypass -File scripts/add-migrations.ps1 AddSomethingDescriptive

على Linux/macOS:

    ./scripts/add-migrations.sh AddSomethingDescriptive

## بناء قاعدة جديدة
الـMigrations تبني الجداول والفهارس والعلاقات **والـTriggers** معًا، فلا خطوة يدوية بعدها:

    $env:BUNYAN_SQLITE = "Data Source=$PWD\bunyan.db"
    dotnet ef database update --project src/Bunyan.Migrations.Sqlite

استخدم مسارًا مطلقًا: `dotnet ef` يشغّل مضيف التصميم من مجلد المشروع، فالمسار النسبي ينتهي
داخل `src/Bunyan.Migrations.Sqlite` لا في مجلد التشغيل.

لماذا Triggers داخل الـMigrations: لأن أي قاعدة تُبنى بـ`dotnet ef database update` تبقى محمية حتى لو لم يُشغّل التطبيق.
`DatabaseGuards.InstallAsync` بقي طريقًا للإصلاح لو حُذف Trigger يدويًا، وهو آمن التكرار.

## من Visual Studio
افتح `Bunyan.slnx`، واجعل `Bunyan.Desktop` هو Startup Project، ثم F5. الاختبارات من Test Explorer (على SQLite).

## إعدادات التطبيق
`src/Bunyan.Desktop/appsettings.json` يُنسخ بجانب الملف التنفيذي:

    {
      "Database": {
        "Provider": "Sqlite",
        "ConnectionString": "Data Source=bunyan.db;Foreign Keys=True"
      }
    }

- `Provider`: `Sqlite` أو `Postgres`.
- مسار SQLite النسبي يُثبَّت على مجلد التطبيق، لا على مجلد التشغيل الحالي.
- يمكن تجاوز أي قيمة بمتغيّر بيئة: `BUNYAN_PROVIDER` و`BUNYAN_CONNECTION`.
- عند الإقلاع يطبّق التطبيق الـMigrations ويتحقق أن كل الحمايات مركّبة. أي فشل يظهر في نافذة
  تصنّف السبب: إعدادات، اتصال، ترقية، أو قاعدة غير مطابقة.

## إصدارات الحزم
كل الإصدارات مثبّتة في `Directory.Packages.props` (Central Package Management)، والملفات `.csproj` بلا أرقام.
أداة `dotnet-ef` مثبّتة في `.config/dotnet-tools.json` على نفس إصدار EF Core.

## اختبارات PostgreSQL

    $env:BUNYAN_POSTGRES = "Host=localhost;Username=postgres;Password=<password>"
    $env:BUNYAN_TEST_PROVIDER = "postgres"
    dotnet test tests/Bunyan.Infrastructure.Tests
    Remove-Item Env:BUNYAN_TEST_PROVIDER

المستخدم يحتاج صلاحية إنشاء قواعد بيانات. كلمة المرور لا تُحفظ في المستودع.

## مقارنة المخطط بين المزودين
بعد بناء قاعدتين فارغتين بالـMigrations:

    python3 scripts/compare-schema.py --sqlite bunyan.db --postgres bunyan --host localhost

يقارن الجداول والأعمدة والفهارس والمفاتيح الأجنبية والـTriggers، ويخرج بكود 1 عند أي اختلاف.

## البناء على Linux/macOS
المشروع كله يُبنى على غير Windows أيضًا (`EnableWindowsTargeting` في `Bunyan.Desktop`). هذا يثبت الترجمة فقط؛
التشغيل الفعلي لبرنامج WPF يحتاج Windows.

## مشاكل متوقعة
- `NETSDK1045`: الـSDK أقدم من 10.
- فشل restore: تأكد من الاتصال ومن مصدر nuget.org.
- `42804: column "IsSealed" is of type boolean but expression is of type integer`: SQL كتب يدويًا في اختبار يمرر 0/1
  بدل باراميتر منطقي. PostgreSQL لا يقبل ذلك بينما SQLite يقبله.
- `لا توجد Migrations`: تأكد أن فولدرات `Migrations` موجودة في `src/Bunyan.Migrations.*`.

## واجهة الويب (React) — المسار الحالي للتسليم

BUNYAN يُفتح من المتصفح: خدمة ASP.NET Core تخدم نفس طبقة العمل، وواجهة React عربية RTL.

### تشغيل محلي بأمر واحد

    dotnet run --project src/Bunyan.Api

ثم افتح المتصفح على `http://localhost:5000` (أو العنوان الذي يطبعه `dotnet run`). أول مرة تظهر شاشة التجهيز: شركة + مدير نظام، وبعدها تسجيل الدخول.

الواجهة مبنية ومحفوظة في `src/Bunyan.Api/wwwroot`، فلا حاجة إلى Node للتشغيل العادي.

### تعديل الواجهة

    cd web
    npm install
    npm run build     # يبني إلى src/Bunyan.Api/wwwroot

وللتطوير مع إعادة التحميل الفوري (proxy إلى الـAPI على 5099):

    dotnet run --project src/Bunyan.Api --urls http://127.0.0.1:5099
    cd web && npm run dev

### اختبارات الواجهة (Playwright)

    cd web
    npm install
    npx playwright install chromium
    npx playwright test

الاختبار يشغّل الـAPI على قاعدة مؤقتة ويقود المتصفح من التجهيز إلى الخروج.

### قاعدة البيانات

- الافتراضي SQLite: `bunyan.db` بجانب التطبيق، يُنشأ ويُهاجَر تلقائيًا عند الإقلاع.
- PostgreSQL: مرّر `BUNYAN_PROVIDER=Postgres` و`BUNYAN_CONNECTION="Host=...;Database=...;Username=...;Password=..."`.

### ما هو متاح في هذه المرحلة

التجهيز الأول، الدخول والخروج، المستخدمون، الأدوار والصلاحيات، سجل التدقيق، والمشروعات. المستخلصات والمشتريات والمخازن والرواتب لم تُبنَ بعد.

### واجهة WPF

تبقى في المستودع (`src/Bunyan.Desktop`) كما هي، لكنها ليست مسار التسليم بعد الآن، واختبار واجهتها في CI غير حاجب.
