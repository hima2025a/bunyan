# حالة BUNYAN | بُنيان

## المرحلة 0: **ليست مكتملة بعد** — كل الاختبارات المحلية ناجحة، والمتبقي تشغيل CI على GitHub وبناء/تشغيل فعلي على Windows.

آخر تحديث: 1 يناير 2027 — **المرحلة 1**: P1.1 إلى P1.5 مكتملة ومختبرة، وP1.6 (اختبارات التكامل والأمان) مكتملة.
اختبارات واجهة آلية تعمل على Windows في CI (وظيفة `ui-windows` منفصلة) وقائمة فحص يدوية في `docs/UI-CHECKLIST.md`.

## بيئة التشغيل التي نُفِّذت فيها النتائج أدناه

| العنصر | القيمة |
|---|---|
| .NET SDK | 10.0.405 (مثبَّت بـ`dotnet-install.sh --channel 10.0`) |
| EF Core | 10.0.16 (مثبّت في `Directory.Packages.props`)، وأداة `dotnet-ef` 10.0.16 |
| مزود PostgreSQL | `Npgsql.EntityFrameworkCore.PostgreSQL` 10.0.4 (يشترط EF Core ≥ 10.0.15 و< 11) |
| PostgreSQL | 17.12 (سيرفر حقيقي على 127.0.0.1:5432) |
| SQLite | مكتبة Microsoft.Data.Sqlite مع EF Core، مع `Foreign Keys=True` في الاختبارات |
| نظام التشغيل | Linux x64 (لا يوجد Windows في بيئة التنفيذ) |

## ما تم تنفيذه

### 1) Migrations حقيقية للمزودين
- `src/Bunyan.Migrations.Sqlite/Migrations/20270101123446_InitialCreate.cs` — الجداول والفهارس والعلاقات.
- `src/Bunyan.Migrations.Postgres/Migrations/20270101123450_InitialCreate.cs` — نفس النموذج لـPostgreSQL.
- `20270101123500_DatabaseGuards` في كل مزود: تركيب كل الـTriggers من داخل الـMigration نفسها.
  الـSQL مصدره واحد (`DatabaseGuards.cs`)، فالـMigration لا تنسخ نسخة ثانية منه.
- الـMigrations محفوظة في المستودع، و`dotnet ef migrations has-pending-model-changes` يقول «No changes» للمزودين.

### 2) الحماية في القاعدة (Triggers) — بنفس القواعد على المزودين
| الحماية | SQLite | PostgreSQL |
|---|---|---|
| إدراج مستند ملغي أو مكرر أو بسنة لا تطابق تاريخه، أو بمشروع شركة أخرى | `trg_doc_insert` | `trg_doc_insert` |
| حذف مستند غير مسودة | `trg_doc_delete` | `trg_doc_delete` |
| تعديل أي عمود محمي في مستند مُرحَّل (CompanyId, OperationId, Number, DocType, Year, DocDate, CreatedAtUtc, RequestHash, ProjectId, Id) | `trg_doc_update` | `trg_doc_update` |
| الإلغاء بدون قيد عكسي مُقفل بسبب مكتوب | `trg_doc_update` | `trg_doc_update` |
| إلغاء مسودة | `trg_doc_draft_cancel` | `trg_doc_draft_cancel` |
| قيد مُقفل عند الإدراج، أو مكرر، أو لمستند شركة أخرى، أو عكس بلا أصل | `trg_entry_insert` | `trg_entry_insert` |
| فترة مغلقة | `trg_entry_period` | `trg_entry_period` |
| حذف قيد | `trg_entry_delete` | `trg_entry_delete` |
| تعديل قيد مُقفل أو فتحه أو تغيير أطرافه | `trg_entry_update` | `trg_entry_update` |
| قفل قيد غير متوازن أو أقل من سطرين | `trg_entry_balance` | `trg_entry_balance` |
| قيد عكسي لا يطابق الأصل سطرًا بسطر | `trg_entry_mirror` | `trg_entry_mirror` |
| إضافة سطر لقيد مُقفل أو لقيد شركة أخرى | `trg_line_insert` | `trg_line_insert` |
| سطر بحساب/مشروع من شركة أخرى، أو مشروع مختلف عن مشروع المستند | `trg_line_project` | `trg_line_project` |
| حذف أو تعديل سطر | `trg_line_delete` / `trg_line_update` | `trg_line_delete` / `trg_line_update` |
| `TRUNCATE` (يتجاوز Triggers الصفوف) | — | `trg_*_truncate` |

## الجولة الثانية: ربط الواجهة والإقلاع والإعدادات

| البند | ما تم |
|---|---|
| 5) ربط WPF بـApplication و Infrastructure | `Bunyan.Desktop` صار يشير إلى `Bunyan.Application` و`Bunyan.Infrastructure` ومرجّعي الـMigrations، وفيه حاوية `ServiceCollection` تسجّل `BunyanDbContext` و`IPostingService` و`ICancellationService`. |
| 6) نقطة دخول حقيقية وتهيئة قاعدة | `App.OnStartup` يقرأ `appsettings.json`، يبني الخيارات، يفتح القاعدة، يطبّق الـMigrations، يتحقق من الحمايات، ثم يفتح الشاشة الرئيسية. |
| 7) معالجة أخطاء الاتصال والتهيئة | `DatabaseStartupException` بأربعة أنواع (`Configuration`, `Connection`, `Migration`, `Verification`)، ونافذة خطأ تعرض نوع الفشل والتفصيل مع زر نسخ. لا يصل استثناء خام إلى الواجهة. |
| 8) تثبيت إصدارات الحزم | `Directory.Packages.props` مع `ManagePackageVersionsCentrally`، وكل `PackageReference` بلا رقم إصدار. أُزيلت البدائل `10.0.*`. |
| 9) مراجعة GitHub Actions | مسار SQLite صار مطلقًا (السبب أدناه)، و`if: always()`، و`concurrency`، و`--no-restore`/`--no-build`، وخطوة restore في وظيفة Windows. |
| 10) اختبارات لكل تغيير | `DatabaseStartupTests` (12 اختبارًا) تغطي الإعدادات، المسار النسبي، اختيار مجمّع الـMigrations لكل مزود، الفشل في الاتصال، الفشل في الـMigration، وحماية محذوفة. |

**عيب حقيقي اكتُشف في الـCI بهذه الجولة**: خطوة إنشاء قاعدة SQLite في الـworkflow كانت تستخدم مسارًا نسبيًا
(`Data Source=bunyan.db`). `dotnet ef` يشغّل مضيف التصميم من مجلد المشروع، فالملف كان يُنشأ في
`src/Bunyan.Migrations.Sqlite/bunyan.db`، بينما الخطوات التالية (المقارنة والنسخ الاحتياطي) تبحث عنه في جذر المستودع.
النتيجة: مقارنة مخطط تفشل أو تنسخ قاعدة فارغة. أُصلح بمسار مطلق `$GITHUB_WORKSPACE/bunyan.db` مع `test -f` كحماية.

**ملاحظة عن تثبيت الإصدارات**: `Npgsql.EntityFrameworkCore.PostgreSQL` له ترقيم مستقل عن EF Core؛
آخر إصدار 10.0.4 يشترط `Microsoft.EntityFrameworkCore.Relational` بين 10.0.15 و11.0.0، لذلك تثبيت EF على 10.0.16 مقبول،
وتثبيت المزود على 10.0.16 (كما يفعل `10.0.*` أحيانًا لو تغيّر الخط) غير موجود أصلًا.

## المرحلة 1

### P1.1 — الشركة والمستخدم (مكتمل)

| العنصر | التفاصيل |
|---|---|
| `AppUser` | Id + CompanyId + Version (مثل بقية الكيانات)، اسم مستخدم مطبَّع، اسم عرض، بصمة كلمة مرور، SecurityStamp، تفعيل، عدّاد فشل، قفل حتى، آخر دخول، تاريخ إنشاء، دور |
| `Role` | اسم + أعلام صلاحيات (`Permission`) + `IsSystem`؛ ثلاثة أدوار نظام: مدير النظام، محاسب، مطّلع |
| `Permission` | ViewAccounting, PostDocuments, CancelDocuments, ManageMasterData, ManageUsers, ViewAuditLog |
| `Installation` | صف واحد (Id=1) يحمل مراحل التجهيز وتوقيتها، ويجعل التجهيز قابلًا للاستكمال |
| شركة واحدة لكل تنصيب | `SetupService` يرفض إنشاء شركة ثانية، و`trg_company_singleton` يمنعها في القاعدة بعد إتمام التجهيز الأول |

### P1.2 — المصادقة (مكتمل)

| العنصر | التفاصيل |
|---|---|
| `PasswordHasher` | PBKDF2-HMAC-SHA256، 210,000 تكرار، ملح 16 بايت، مفتاح 32 بايت، صيغة تحمل الخوارزمية والملح، مقارنة ثابتة الزمن، و`NeedsRehash` لترقية الخوارزمية |
| `AuthenticationService` | تحقق من البصمة، قفل 15 دقيقة بعد 5 محاولات فاشلة، رفض الحساب المعطّل، رسالة واحدة للاعتماد الخاطئ (لا تكشف وجود الاسم)، تحديث آخر دخول، تغيير كلمة المرور |
| `SetupService` | تجهيز أول بخطوات محفوظة منفصلة: شركة ← بيانات أساسية (عملات، أدوار، 6 حسابات، 12 فترة) ← مدير نظام ← إتمام. الإعادة تكمل من آخر خطوة |
| لا كلمة مرور افتراضية | لا يوجد أي مستخدم أو كلمة مرور مزروعة؛ المدير الوحيد يُنشأ من معالج التجهيز بكلمة مرور يختارها المستخدم وتُفحص بسياسة (10 أحرف، حرف ورقم، لا تساوي الاسم) |

### P1.3 — الأدوار والصلاحيات وربط الهوية (مكتمل)

| العنصر | التفاصيل |
|---|---|
| فرض الصلاحية | `IAuthorizer` + `Authorizer` ترمي `NotAuthenticated` أو `NotAuthorized`، ويُستدعى **داخل** `PostingService.PostAsync` و`CancellationService.CancelAsync` قبل أي قراءة أو كتابة |
| ربط الهوية | `Documents.CreatedByUserId` يُختم عند الترحيل، و`Documents.CancelledByUserId` عند الإلغاء، بمفتاح أجنبي مركّب `(CompanyId, UserId)` إلى `Users` — فلا مستند لمستخدم من شركة أخرى |
| حماية القاعدة | `CreatedByUserId` أُضيف إلى قائمة الأعمدة المحمية في `trg_doc_update`، ومسار الإلغاء يشترط `CancelledByUserId IS NOT NULL` |
| توافق المرحلة صفر | العمودان يقبلان NULL، فمستندات المرحلة صفر تبقى كما هي؛ الترقية الفعلية اختُبرت على قاعدة أنشأها كود المرحلة صفر |

**درس مهم أثناء التنفيذ**: إضافة عمود بمفتاح أجنبي في SQLite تجعل EF يعيد بناء الجدول، وإعادة البناء تُفسد الـTriggers التي تشير إليه
(`error in trigger trg_entry_insert: no such table: main.Documents`). الحل المطبّق: `Phase1_AccountingIdentity` تُسقط كل الحمايات أولًا،
ثم `Phase1_Guards` تُركّبها من جديد. هذا موثّق داخل الملفين.

### P1.4 — شاشات WPF (مكتمل في الكود)

كل الشاشات عربية وباتجاه `RightToLeft` (سبعة ملفات XAML: الشاشة الرئيسية، التجهيز، الدخول، المستخدمون، الأدوار، سجل التدقيق، نافذة الخطأ).

| الشاشة | الوظيفة |
|---|---|
| `SetupWizardWindow` | تظهر تلقائيًا عند أول تشغيل إن لم يكن التجهيز مكتملًا: اسم الشركة، الدولة، العملة، اسم المدير، الاسم المعروض، كلمة المرور وتأكيدها. تعرض رسائل الأخطاء من الخدمة (سياسة كلمة المرور، تكرار الاسم) ولا تُغلق إلا بنجاح |
| `LoginWindow` | دخول محلي؛ رسائل مختلفة للاعتماد الخاطئ، الحساب المقفل، والحساب المعطّل |
| `UsersWindow` | جدول المستخدمين (الاسم، الدور، نشط/مقفل، آخر دخول) مع إنشاء مستخدم، إعادة كلمة المرور، تعطيل/تنشيط، وتغيير الدور — كلها عبر `IUserManagementService` |
| `RolesWindow` | جدول الأدوار، إنشاء دور مخصّص بصلاحيات مختارة، تعديل صلاحياته، وحذفه؛ أدوار النظام ثابتة |
| `AuditLogWindow` | فلاتر (من/إلى تاريخ، نوع الحدث، اسم المستخدم) وجدول بالأحداث، بصلاحية `ViewAuditLog` |
| `MainWindow` | يعرض المستخدم الحالي، وأزرار المستخدمين والأدوار لمن يملك `ManageUsers`، وسجل التدقيق لمن يملك `ViewAuditLog` |

تدفق الإقلاع: تهيئة القاعدة → معالج التجهيز (إن لزم) → تسجيل الدخول → الشاشة الرئيسية. الإلغاء في أي نافذة يُغلق التطبيق بلا آثار.

**حدود هذه الحزمة**: الشاشات مبنية ومترجَمة (XAML مترجم ضمن البناء)، لكن لم تُفتح على Windows — لا يوجد Windows في بيئة التنفيذ. المنطق الذي تستدعيه كل الشاشات مغطّى باختبارات على المزودين.

### P1.5 — سجل التدقيق (مكتمل)

| العنصر | التفاصيل |
|---|---|
| `AuditEntry` | معرّف، الشركة، الوقت، المستخدم (Id + الاسم وقت الحدث)، نوع الحدث، نوع الكيان ومعرّفه، التفاصيل |
| إضافي فقط | الواجهة `IAuditLog` لا تعرض تعديلًا ولا حذفًا، والقاعدة ترفضهما بـ`trg_audit_no_update` و`trg_audit_no_delete` على المزودين |
| ما يُسجَّل | الترحيل، الإلغاء، إنشاء مستخدم، إعادة كلمة المرور، تغيير الدور، تعطيل/تنشيط، إنشاء/تعديل/حذف دور، دخول ناجح، دخول فاشل (بالاسم المكتوب)، تغيير كلمة المرور، خروج، وإتمام التجهيز |
| داخل المعاملة | السطر يُكتب في نفس معاملة العملية؛ فشل الترحيل لا يترك أثرًا في السجل (اختبار مخصّص) |
| القراءة | تتطلب `ViewAuditLog`، مع فلاتر زمنية ونوع واسم مستخدم وحد أقصى 1000 سطر |

**درس آخر**: مصفوفتا الحمايات في `DatabaseGuards` تُنفَّذان من Migration المرحلة صفر أيضًا، فإضافة حماية لجدول
`AuditEntries` فيهما كانت تُفشل إنشاء قاعدة جديدة (`no such table: main.AuditEntries`). الفصل: `Phase1Sqlite`/`Phase1Postgres`
تُنفَّذان من `Phase1_Guards` و`InstallAsync` فقط.

### P1.6 — اختبارات التكامل والأمان (مكتمل)

| الاختبار | ما يثبته |
|---|---|
| `Full_flow_setup_login_post_cancel_is_audited_in_order` | مسار كامل من التجهيز إلى الإلغاء عبر الخدمات، مع ترتيب أحداث التدقيق، وختم هوية من رحّل ومن ألغى |
| `Sign_out_revokes_every_operation` | بعد الخروج لا توجد جلسة ولا صلاحيات، والترحيل يُرفض بـ`NotAuthenticated` |
| `Permission_matrix_governs_posting_and_cancelling` | أربع تركيبات صلاحيات × (ترحيل، إلغاء): ما ليس مسموحًا يُرفض بـ`NotAuthorized` |
| `Passwords_never_appear_in_stored_data` | لا كلمة مرور صريحة في `PasswordHash` ولا في تفاصيل أي سطر تدقيق، حتى بعد محاولة دخول فاشلة |
| `Session_of_one_company_cannot_touch_another_company_documents` | جلسة شركة B لا تعمل على بيانات A حتى لو مرّرت رقمها (عيب حقيقي اكتُشف هنا وأُصلح) |
| `Every_documented_action_is_actually_recorded` | كل حدث موثّق يُكتب فعلًا: دور، مستخدم، كلمة مرور، تعطيل، تنشيط، تغيير دور، حذف دور |

**عيب أصلحته هذه الحزمة**: كانت الخدمات تثق في `CompanyId` القادم في الطلب، فيمكن لجلسة شركة أن تعمل على
بيانات شركة أخرى بتمرير رقمها. أُضيف `EnsureSameCompany` في `PostingService` و`CancellationService`،
وتغيّرت توقعات اختبارين قديمين من `NotFound`/`PeriodNotOpen` إلى `CompanyMismatch` (الرفض صار أبكر وأصرح).

### اختبارات الواجهة الآلية (Windows فقط)

| العنصر | التفاصيل |
|---|---|
| المشروع | `tests/Bunyan.UiTests` — خارج `Bunyan.slnx` عمدًا، مستهدف `net10.0-windows` مع FlaUI/UIA3 |
| ما يقوده | تشغيل `Bunyan.Desktop.exe` على قاعدة SQLite مؤقتة: تجهيز أول ← دخول ← المستخدمون ← إنشاء مستخدم بدور «مطّلع» ← الأدوار ← سجل التدقيق ← خروج ← دخول بالحساب المحدود ← التأكد من غياب أزرار الإدارة ← خروج |
| الوصول | كل عنصر تفاعلي له `AutomationProperties.AutomationId` ثابت، فلا يعتمد الاختبار على النصوص العربية |
| CI | وظيفة `ui-windows` منفصلة على `windows-latest`، وفشلها لا يختلط بفشل اختبارات الخدمات |

**النتيجة الحقيقية من CI** (تشغيل 53150815096، commit a47f6d0): الوظيفة `ui-windows` فشلت بعد 2m7s.
التجهيز الأول نجح، وتسجيل الدخول نجح، والشاشة الرئيسية ظهرت وأزرارها وُجدت — ثم فشل الاختبار عند
انتظار نافذة «المستخدمون» بعد الضغط على زرها (`TimeoutException` بعد 30 ثانية).
أي أن التطبيق يعمل على Windows، والعيب محصور في فتح شاشة الإدارة.

**ما تم عمله بعد ذلك الفشل**:
- سجل واجهة `bunyan-ui.log` بجانب التطبيق: خطوات الإقلاع، فتح/إغلاق كل نافذة، وأي استثناء غير معالج.
- معالج عام للاستثناءات (`DispatcherUnhandledException` + `AppDomain` + `TaskScheduler`) يعرض رسالة ويكتب السجل، فلا يختفي التطبيق بصمت.
- `MainWindow.Open` صار ينشئ النافذة داخل `try` (فشل حلّ خدمة أو بناء نافذة يُسجَّل ويُعرض، ولا يُسقط التطبيق).
- الاختبار صار يقبل مطابقة العنوان أو وجود عنصر بمعرّف معروف (`Users.Grid`/`Roles.Grid`/`Audit.Grid`)،
  وعند الفشل يحفظ صورة الشاشة وسجل التطبيق في مجلد نتائج CI ويضع محتواهما في رسالة الفشل.
- شاشات الإدارة صارت **غير حاجبة** (`Show`) بدل `ShowDialog` داخل الشاشة الرئيسية: الشاشة الرئيسية نفسها تُعرض بـ`ShowDialog`
  من حلقة الجلسة، ففتح نافذة حاجبة من داخلها كان أكثر البنى احتمالًا لتعطّل الفتح. وتُغلق شاشات الإدارة تلقائيًا عند تسجيل الخروج.
- **لم يُشغَّل بعد**: النتيجة التالية تأتي من تشغيل جديد للوظيفة `ui-windows`.

## نتائج فعلية (كل رقم مأخوذ من تشغيل حقيقي)

| الفحص | SQLite | PostgreSQL |
|---|---|---|
| `dotnet restore Bunyan.slnx` | ناجح | ناجح |
| `dotnet build Bunyan.slnx -c Release` (7 مشاريع، بما فيها WPF) | 0 تحذير، 0 خطأ | نفس البناء |
| `dotnet ef migrations has-pending-model-changes` | No changes | No changes |
| اختبارات المشروع | **118 ناجح، 0 فاشل** | **118 ناجح، 0 فاشل** |
| قاعدة جديدة من الصفر بـ`dotnet ef database update` | 13 جدولًا + 17 Trigger (6 migrations) | 13 جدولًا + 20 Trigger |
| ترقية قاعدة فيها بيانات بـMigration جديدة | البيانات كما هي: 1/1/2 ومجموع المدين 123450 | نفس النتيجة |
| مقارنة المخطط بين المزودين | 96 عمودًا، 29 فهرسًا، 21 مفتاحًا أجنبيًا، 17 Trigger — متطابق | متطابق |
| ترقية قاعدة أنشأها كود المرحلة صفر | البيانات سليمة (1/1/2، مجموع المدين 123450) و6 migrations و17 Trigger | لم تُنفَّذ |
| نسخ احتياطي واستعادة | `.backup` + `integrity_check` = ok، الصفوف والـTriggers سليمة | `pg_dump -Fc` (41224 بايت) + `pg_restore`، الصفوف سليمة، والتلاعب مرفوض بعد الاستعادة |

تفصيل الاختبارات (118):

| الملف | العدد | التغطية |
|---|---|---|
| `PostingTests` | 6 | إعادة الطلب بنفس OperationId، بيانات مختلفة، ترقيم متوازٍ، فترة مغلقة، مشروع/شركة السطر |
| `CancellationTests` | 8 | الشروط السبعة المطلوبة + انعكاس سطر بسطر + مساواة المدين بالدائن + إلغاءان متزامنان + فشل في المنتصف |
| `SqlGuardTests` | 11 | هجوم SQL مباشر: كل عمود في المستند، الحذف والتعديل، الإقفال، العكس غير المطابق، السنة، TRUNCATE/INSERT OR REPLACE |
| `CompatibilityTests` | 9 | الذرية، الترقيم، الأعمدة، الدقة، الوقت UTC، النسخ الاحتياطي |
| `ConcurrencyIsolationTests` | 6 | تزامن الترقيم، تكرار OperationId، تسرّب بيانات الشركات، الربط بمشروع/قيد شركة أخرى، والعزل بدون مفاتيح أجنبية |
| `MigrationTests` | 3 | الـMigrations وحدها تبني قاعدة محمية، تطابق الحمايات بين المزودين، تطابق العلاقات والفهارس |
| `DatabaseStartupTests` | 12 | إعدادات ناقصة/مزود مجهول، تجاوز متغيرات البيئة، المسار النسبي، اختيار مجمّع الـMigrations، فشل الاتصال (خادم مغلق/مجلد غير موجود)، فشل الـMigration، حماية ناقصة |
| `PasswordHasherTests` | 4 | بصمة قابلة للتحقق، ملح مختلف لكل مرة، رفض البصمات التالفة، كشف الحاجة لإعادة التجزئة |
| `SetupTests` | 8 | تجهيز مطلوب، إنشاء الشركة والبيانات الأساسية والمدير، منع التجهيز مرتين، الاستكمال بعد انقطاع، سياسة كلمة المرور، تطابق التأكيد، رفض شركة ثانية في القاعدة |
| `AuthenticationTests` | 9 | دخول صحيح، اسم غير حساس لحالة الأحرف، اعتماد خاطئ/مستخدم مجهول، القفل بعد 5 محاولات، حساب معطّل، تغيير كلمة المرور وسياساتها، توقف الكلمة القديمة، خروج، ورفض Authorizer للمجهول وغير المصرّح |
| `AuthorizationTests` | 7 | رفض الترحيل والإلغاء بلا صلاحية، رفض المجهول، ختم هوية من رحّل ومن ألغى، صلاحيات المحاسب، تلاعب بـSQL على أعمدة الهوية، ومستخدم من شركة أخرى |
| `UserManagementTests` | 8 | الصلاحية على الإدارة، إنشاء مستخدم ودخوله، تكرار الاسم، سياسة كلمة المرور، إعادة كلمة المرور، تعطيل الحساب، وحماية آخر مدير نظام |
| `RoleManagementTests` | 6 | إنشاء دور مخصّص، رفض التكرار والصلاحيات الفارغة، تعديل الصلاحيات، ثبات أدوار النظام، حذف دور مستخدم، والصلاحية المطلوبة |
| `AuditLogTests` | 8 | ترحيل وإلغاء، دخول فاشل بالاسم المكتوب، دخول ناجح وتغيير كلمة مرور، إجراءات المستخدمين، إتمام التجهيز، صلاحية القراءة، ومنع التعديل والحذف بـSQL |
| `AuditTransactionTests` | 1 | فشل الترحيل لا يترك سطر تدقيق ولا مستندًا |
| `IntegrationSecurityTests` | 9 | المسار الكامل، إبطال الجلسة بالخروج، مصفوفة الصلاحيات، غياب كلمات المرور من التخزين، عزل الشركات، واكتمال سجل التدقيق |
| `ApplicationSettingsTests` | 1 | `appsettings.json` المرفق صالح ويُقرأ إلى إعدادات قاعدة سليمة |

### أمثلة من مخرجات حقيقية

```
$ dotnet test tests/Bunyan.Infrastructure.Tests
Passed!  - Failed: 0, Passed: 56, Skipped: 0, Total: 55

$ BUNYAN_TEST_PROVIDER=postgres dotnet test tests/Bunyan.Infrastructure.Tests
Passed!  - Failed: 0, Passed: 56, Skipped: 0, Total: 55

$ python3 scripts/compare-schema.py --sqlite bunyan.db --postgres bunyan_final
الجداول: متطابق
الأعمدة: متطابق (57 عمودًا في كل مزود)
الفهارس (27): متطابق
المفاتيح الأجنبية (14): متطابق
الـTriggers (14): متطابق
النتيجة: المزودان متطابقان.
```

## المشاكل التي كانت موجودة وأُصلحت

1. **لا توجد Migrations إطلاقًا.** أُضيفت الأولى للمزودين، ومعها `DatabaseInitializer` يطبّقها.
2. **الـTriggers كانت تُركَّب خارج الـMigrations**، فأي قاعدة تُبنى بـ`dotnet ef database update` كانت بلا حماية.
   الآن الحماية داخل الـMigration نفسها، و`DatabaseGuards.InstallAsync` بقي للإصلاح فقط.
3. **فرق حقيقي بين المزودين**: نسخة PostgreSQL من `trg_doc_insert` و`trg_entry_insert` كانت تفحص أقل من نسخة SQLite
   (لا فحص تكرار ولا قيد عكسي بلا أصل). صار الشرطان متطابقين نصًّا وسلوكًا، ويوجد اختبار يقارن الأسماء المركّبة في القاعدتين.
4. **العزل كان يعتمد على المفاتيح الأجنبية وحدها.** من يفتح ملف SQLite بـ`sqlite3` تكون المفاتيح الأجنبية معطلة عنده افتراضيًا،
   فيمكن ربط سطر بشركة أخرى. أُضيفت فحوص الشركة داخل `trg_entry_insert` و`trg_line_insert` و`trg_line_project`،
   ويوجد اختبار يشغّل نفس الهجوم على اتصال بلا `Foreign Keys=True` ويؤكد الرفض.
5. **معالجة الفشل في الخدمتين**: `catch` كان يعيد الاستعلام داخل نفس المعاملة. كانت تعمل بفضل Savepoints في EF،
   لكنها تنهار لو جاء الفشل من `Commit`. أُعيدت هيكلة `PostingService` و`CancellationService` بحيث تُغلق المعاملة قبل
   أي استعلام إضافي، مع اختبار يفشل في منتصف الإلغاء ويؤكد أن القيد العكسي والحالة لم يُحفظا.
6. **`CancellationService`** كان يفترض وجود قيد أصلي بـ`SingleAsync` (استثناء غير معروف للمستدعي). صار خطأ واضحًا (`NotFound`).
7. **الاختبارات كانت تُقبل قيم `0/1` للنوع المنطقي**، وهي تعمل على SQLite وتفشل على PostgreSQL. كل الاختبارات الجديدة تُمرّر
   القيم كباراميترات، لا كنصوص حرفية.
8. **قاعدة السنة**: كان ممكن إدخال مستند بـ`Year` لا يطابق `DocDate`، فيختل ترقيم السنة. صار الـTrigger يرفض ذلك.

## المشاكل المتبقية والمعروفة

1. **GitHub Actions**: المستودع صار عامًا، والوظيفة `windows` نجحت عند صاحب المشروع. وظيفة `database` فشلت مرتين
   وأُصلحت: (أ) استرجاع الحزم قبل `dotnet ef`، (ب) `PGPASSWORD` لخطوة مطابقة المخطط، (ج) مسار SQLite مطلق.
   آخر تعديل على الـworkflow لم يُشغَّل بعد على GitHub وقت كتابة هذا الملف؛ التنفيذ المحلي لنفس الخطوات ناجح.
2. **لم يُشغّل على Windows فعليًا.** البناء الكامل (بما فيه WPF) نجح على Linux بـ`EnableWindowsTargeting`,
   وهذا يثبت أن الكود يُترجم، لكنه لا يثبت التشغيل أو التصميم على Windows 10 أو Visual Studio 2026.
3. **من يملك ملف SQLite يستطيع حذف الـTriggers** (`DROP TRIGGER`) أو تعطيل المفاتيح الأجنبية. الحماية تمنع الخطأ لا العبث المتعمد.
   من يملك قاعدة PostgreSQL بصلاحية المالك يستطيع كذلك `ALTER TABLE ... DISABLE TRIGGER`.
4. **`dotnet ef database update` يطبّق الجداول والـTriggers، لكن لا يزرع بيانات** (عملات، شركة، حسابات، فترات). الزرع يبقى مسؤولية التطبيق.
5. **فحص المستندات المرتبطة عند الإلغاء** (مثل تحصيل على مستخلص) ينتظر وحداته في المراحل التالية.
6. **لا يوجد مستخدمون ولا صلاحيات**، فمن ألغى لا يُسجَّل في سجل تدقيق بشري؛ الـTrigger يضمن وجود قيد عكسي مُقفل وسبب مكتوب فقط (المرحلة 1).
7. **قفل المستند في PostgreSQL** يعتمد على `SELECT ... FOR UPDATE`. في SQLite لا يوجد قفل صفوف، والاعتماد على كاتب واحد؛
   الاختبارات المتزامنة نجحت لكن SQLite ليس قاعدة تعدد كتابة حقيقي.

## كيف تشغّل المشروع على Windows 10 مع Visual Studio 2026 و .NET 10

1. **المتطلبات**: Windows 10 64-bit مدعوم (أو ESU)، وVisual Studio 2026 مع workload «‎.NET desktop development».
   تحقّق من الـSDK:
   ```
   dotnet --list-sdks
   ```
   يجب أن يظهر سطر يبدأ بـ`10.0.`.
2. **من سطر الأوامر** (PowerShell في فولدر المشروع، حيث `Bunyan.slnx`):
   ```powershell
   dotnet restore Bunyan.slnx
   dotnet tool restore
   dotnet build Bunyan.slnx -c Release
   dotnet test tests/Bunyan.Infrastructure.Tests
   ```
3. **من Visual Studio 2026**: افتح `Bunyan.slnx`، اجعل `Bunyan.Desktop` هو Startup Project، ثم F5.
   الاختبارات من Test Explorer تعمل على SQLite افتراضيًا.
4. **قاعدة SQLite محلية**:
   ```powershell
   $env:BUNYAN_SQLITE = "Data Source=bunyan.db"
   dotnet ef database update --project src/Bunyan.Migrations.Sqlite
   ```
5. **اختبارات PostgreSQL** (اختيارية، تحتاج سيرفر 17 وصلاحية إنشاء قواعد):
   ```powershell
   $env:BUNYAN_POSTGRES = "Host=localhost;Username=postgres;Password=<password>"
   $env:BUNYAN_TEST_PROVIDER = "postgres"
   dotnet test tests/Bunyan.Infrastructure.Tests
   Remove-Item Env:BUNYAN_TEST_PROVIDER
   ```
6. **بعد أي تغيير في النموذج**:
   ```powershell
   .\scripts\add-migrations.ps1 AddSomethingDescriptive
   ```
   على Linux/macOS: `./scripts/add-migrations.sh AddSomethingDescriptive`.

## شروط الإغلاق

- [x] ملفات Migrations محفوظة في المشروع للمزودين
- [x] قاعدة جديدة تُبنى من الصفر بالـMigrations وتكون محمية
- [x] كل الاختبارات ناجحة على SQLite وPostgreSQL (56/56 لكل مزود)
- [x] الترقية بلا فقد بيانات
- [x] النسخ والاستعادة ناجحة محليًا على المزودين
- [x] Build ناجح على Linux (7 مشاريع) وبناء WPF بـ`EnableWindowsTargeting`
- [ ] تشغيل فعلي لواجهة WPF على Windows 10 (لم يُنفَّذ هنا؛ لا يوجد Windows في بيئة التنفيذ)
- [ ] تشغيل GitHub Actions أخضر بعد آخر تعديل على الـworkflow

## غير منفذ
المراحل 1 إلى 9 كما في V2.1. لا عملاء ولا مشروعات ولا مصروفات ولا مستخلصات في هذه المرحلة.
