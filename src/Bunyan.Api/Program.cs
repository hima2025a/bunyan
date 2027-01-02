using System.Text;
using Bunyan.Api;
using Bunyan.Application;
using Bunyan.Domain;
using Bunyan.Infrastructure;
using Microsoft.EntityFrameworkCore;

var builder = WebApplication.CreateBuilder(args);

var settings = DatabaseSettings.FromConfiguration(
    builder.Configuration[DatabaseSettings.ProviderKey],
    builder.Configuration[DatabaseSettings.ConnectionKey],
    Environment.GetEnvironmentVariable);

var dbOptions = BunyanDatabase.Options(settings);

builder.Services.AddSingleton(dbOptions);
builder.Services.AddScoped<BunyanDbContext>();
builder.Services.AddScoped<UserSession>();
builder.Services.AddScoped<IUserContext>(sp => sp.GetRequiredService<UserSession>());
builder.Services.AddScoped<IAuthorizer, Authorizer>();
builder.Services.AddSingleton<IPasswordHasher>(_ => new PasswordHasher());
builder.Services.AddScoped<ISetupService, SetupService>();
builder.Services.AddScoped<IAuthenticationService, AuthenticationService>();
builder.Services.AddScoped<IUserManagementService, UserManagementService>();
builder.Services.AddScoped<IRoleManagementService, RoleManagementService>();
builder.Services.AddScoped<IAuditLog, AuditLogService>();
builder.Services.AddScoped<IProjectService, ProjectService>();
builder.Services.AddScoped<ICertificateService, CertificateService>();
builder.Services.AddScoped<IFinanceMovementService, FinanceMovementService>();
builder.Services.AddScoped<IProjectReportService, ProjectReportService>();
builder.Services.AddScoped<IPurchaseService, PurchaseService>();
builder.Services.AddScoped<IStoreService, StoreService>();
builder.Services.AddScoped<IPaymentService, PaymentService>();
builder.Services.AddScoped<IExpenseService, ExpenseService>();
builder.Services.AddScoped<IEquipmentService, EquipmentService>();
builder.Services.AddScoped<IPayrollService, PayrollService>();
builder.Services.AddScoped<IChequeService, ChequeService>();
builder.Services.AddScoped<IFinancialReportService, FinancialReportService>();
builder.Services.AddScoped<IClosingService, ClosingService>();
builder.Services.AddScoped<ICompanyProfileService, CompanyProfileService>();
builder.Services.AddScoped<IBackupService, BackupService>();
builder.Services.AddScoped<IPartyService, PartyService>();
builder.Services.AddScoped<IAccountService, AccountService>();
builder.Services.AddScoped<IPartyOpeningService, PartyOpeningService>();
builder.Services.AddScoped<IBusinessCancellationService, BusinessCancellationService>();
builder.Services.AddScoped<IAttachmentService, AttachmentService>();
builder.Services.AddScoped<IPartyImportExport, PartyImportExport>();
builder.Services.AddScoped<IApprovalService, ApprovalService>();
builder.Services.AddScoped<IPostingService, PostingService>();
builder.Services.AddScoped<ICancellationService, CancellationService>();
builder.Services.AddDataProtection();
builder.Services.AddSingleton(SessionLifetimeFrom(builder.Configuration));
builder.Services.AddSingleton<SessionCookie>();
builder.Services.AddSingleton<LoginThrottle>();
builder.Services.AddScoped<ISessionValidator, SessionValidationService>();

const string MustChangePasswordKey = "Bunyan.MustChangePassword";

var app = builder.Build();

// HTTPS: يُفرض حين يُطلب صراحة (Security:RequireHttps) أو حين يكون عنوان https مُهيَّأ.
// الافتراضي لا يفرضه، لأن تشغيله المحلي على http://localhost لا يحمل شهادة.
var requireHttps = app.Configuration.GetValue<bool>("Security:RequireHttps")
    || (app.Configuration["ASPNETCORE_URLS"] ?? "").Contains("https://", StringComparison.OrdinalIgnoreCase)
    || (Environment.GetEnvironmentVariable("ASPNETCORE_URLS") ?? "").Contains("https://", StringComparison.OrdinalIgnoreCase);

if (requireHttps)
{
    app.UseHsts();
    app.UseHttpsRedirection();
}

// القاعدة تُجهَّز مرة عند الإقلاع: Migrations + تحقق الحمايات، بنفس مسار التطبيق المكتبي.
DatabaseStatus status;
await using (var db = new BunyanDbContext(dbOptions))
    status = await DatabaseBootstrapper.InitializeAsync(db);

// لا تُكتب سلسلة الاتصال في السجل: تحمل كلمة مرور القاعدة. يُسجَّل المزوّد وأرقام الحالة فقط.
app.Logger.LogInformation("BUNYAN API: {Provider} | مستندات {Documents} | قيود {Entries} | Migrations {Migrations}",
    status.Provider, status.Documents, status.JournalEntries, status.AppliedMigrations);

// معالج أخطاء واحد لكل الطلبات: المصادقة والصلاحيات ترجع 401 و403 لا 500،
// وأي خطأ غير متوقع يرجع 500 برسالة عامة، والتفاصيل في السجل فقط.
app.Use(async (context, next) =>
{
    try
    {
        await next();
    }
    catch (BunyanException failure) when (!context.Response.HasStarted)
    {
        context.Response.Clear();
        context.Response.StatusCode = StatusOf(failure.Error);
        await context.Response.WriteAsJsonAsync(new { error = failure.Error.ToString(), message = failure.Message });
    }
    catch (Exception exception) when (!context.Response.HasStarted)
    {
        app.Logger.LogError(exception, "خطأ غير متوقع في {Path}", context.Request.Path);
        context.Response.Clear();
        context.Response.StatusCode = StatusCodes.Status500InternalServerError;
        await context.Response.WriteAsJsonAsync(new
        {
            error = "InternalError",
            message = "حدث خطأ غير متوقع. لم يُنفَّذ الطلب.",
        });
    }
});

// الجلسة: تُقرأ من الكوكي الموقّع في كل طلب، وتُبنى منها هوية الطلب.
app.Use(async (context, next) =>
{
    var cookie = context.RequestServices.GetRequiredService<SessionCookie>();
    if (cookie.TryRead(context, out var ticket) && ticket is not null)
    {
        // الجلسة تُتحقق من القاعدة في كل طلب: مستخدم نشط، وبصمة أمان مطابقة، وصلاحيات الدور الحالية.
        var validator = context.RequestServices.GetRequiredService<ISessionValidator>();
        var check = await validator.ValidateAsync(
            ticket.UserId, ticket.CompanyId, ticket.SecurityStamp, context.RequestAborted);

        if (check is null)
        {
            cookie.Clear(context);
            context.Items[SessionCookie.ExpiredItemKey] = true;
        }
        else
        {
            var session = context.RequestServices.GetRequiredService<UserSession>();
            session.SignIn(
                new AppUser { Id = check.UserId, CompanyId = check.CompanyId, DisplayName = check.DisplayName },
                check.Permissions);

            // تجديد انزلاقي، وتحديث الكوكي بالصلاحيات الحالية فلا تبقى فيها صلاحية قديمة.
            var refreshed = ticket with
            {
                Permissions = (int)check.Permissions,
                DisplayName = check.DisplayName,
            };
            cookie.Touch(context, refreshed,
                force: refreshed.Permissions != ticket.Permissions || refreshed.DisplayName != ticket.DisplayName);

            // كلمة المرور المؤقتة تُغيَّر قبل أي عمل: البوابة أدناه تمنع بقية المسارات.
            context.Items[MustChangePasswordKey] = check.MustChangePassword;
        }
    }

    await next();
});

// بوابة كلمة المرور المؤقتة: مستخدم أُنشئ أو أُعيد تعيين كلمته لا يعمل قبل أن يغيّرها.
// مسارات الدخول والخروج وتغيير كلمة المرور وحدها مسموحة.
app.Use(async (context, next) =>
{
    if (context.Items[MustChangePasswordKey] is true
        && context.Request.Path.StartsWithSegments("/api")
        && !context.Request.Path.StartsWithSegments("/api/auth"))
    {
        context.Response.StatusCode = StatusCodes.Status403Forbidden;
        await context.Response.WriteAsJsonAsync(new
        {
            error = "PasswordChangeRequired",
            message = "يجب تغيير كلمة المرور المؤقتة قبل استخدام النظام.",
        });
        return;
    }

    await next();
});

// حماية CSRF: كل طلب متغيّر يجب أن يكون من نفس هوية التطبيق.
app.Use(async (context, next) =>
{
    if (context.Request.Path.StartsWithSegments("/api"))
    {
        var verdict = CrossOriginGuard.Check(
            context.Request.Method,
            context.Request.Headers.Origin,
            context.Request.Headers.Referer,
            context.Request.Headers["Sec-Fetch-Site"],
            context.Request.Host.Value);

        if (verdict != CrossOriginVerdict.Allowed)
        {
            context.Response.StatusCode = StatusCodes.Status403Forbidden;
            await context.Response.WriteAsJsonAsync(new
            {
                error = verdict == CrossOriginVerdict.BlockedCrossSite ? "CrossSiteBlocked" : "CrossOriginBlocked",
                message = "تم رفض الطلب لأنه قادم من مصدر آخر.",
            });
            return;
        }
    }

    await next();
});

app.UseDefaultFiles();
app.UseStaticFiles();

static int StatusOf(BunyanError error) => error switch
{
    BunyanError.NotAuthenticated or BunyanError.InvalidCredentials or BunyanError.AccountLocked
        or BunyanError.AccountInactive => StatusCodes.Status401Unauthorized,
    BunyanError.NotAuthorized => StatusCodes.Status403Forbidden,
    BunyanError.NotFound => StatusCodes.Status404NotFound,
    BunyanError.CompanyMismatch or BunyanError.ProjectMismatch or BunyanError.ProjectClosed
        or BunyanError.DuplicateOperation or BunyanError.AlreadyCancelled => StatusCodes.Status409Conflict,
    _ => StatusCodes.Status400BadRequest,
};

static IResult Problem(BunyanException failure) => failure.Error switch
{
    BunyanError.NotAuthenticated => Results.Json(new { error = failure.Error.ToString(), message = failure.Message }, statusCode: 401),
    BunyanError.InvalidCredentials or BunyanError.AccountLocked or BunyanError.AccountInactive =>
        Results.Json(new { error = failure.Error.ToString(), message = failure.Message }, statusCode: 401),
    BunyanError.NotAuthorized => Results.Json(new { error = failure.Error.ToString(), message = failure.Message }, statusCode: 403),
    BunyanError.NotFound => Results.Json(new { error = failure.Error.ToString(), message = failure.Message }, statusCode: 404),
    BunyanError.CompanyMismatch or BunyanError.ProjectMismatch or BunyanError.ProjectClosed or BunyanError.DuplicateOperation
        or BunyanError.AlreadyCancelled => Results.Json(new { error = failure.Error.ToString(), message = failure.Message }, statusCode: 409),
    _ => Results.Json(new { error = failure.Error.ToString(), message = failure.Message }, statusCode: 400),
};

// ---------- التجهيز الأول ----------
app.MapGet("/api/setup/state", async (ISetupService setup, CancellationToken ct) =>
    Results.Ok(await setup.GetStateAsync(ct)));

app.MapPost("/api/setup", async (SetupRequest request, ISetupService setup, CancellationToken ct) =>
{
    try
    {
        return Results.Ok(await setup.CompleteAsync(request, ct));
    }
    catch (BunyanException failure)
    {
        return Problem(failure);
    }
});

// ---------- الدخول والخروج ----------
app.MapPost("/api/auth/login", async (SignInRequest request, IAuthenticationService authentication,
    SessionCookie cookie, LoginThrottle throttle, HttpContext context, CancellationToken ct) =>
{
    var key = LoginThrottleKey(context);
    var now = DateTime.UtcNow;

    if (throttle.IsBlocked(key, now))
        return Results.Json(new
        {
            error = "TooManyAttempts",
            message = "محاولات دخول كثيرة من هذا الجهاز. انتظر عشر دقائق ثم حاول مرة أخرى.",
        }, statusCode: 429);

    var result = await authentication.SignInAsync(request, ct);
    if (!result.Success)
    {
        throttle.RecordFailure(key, now);
        return Results.Json(new { error = result.Failure?.ToString(), message = "اسم المستخدم أو كلمة المرور غير صحيحة." }, statusCode: 401);
    }

    throttle.Reset(key);
    cookie.Write(context, result);
    return Results.Ok(new { displayName = result.DisplayName, permissions = (int)result.Permissions });
});

app.MapPost("/api/auth/logout", async (IAuthenticationService authentication, ISessionValidator validator,
    IUserContext user, SessionCookie cookie, HttpContext context, CancellationToken ct) =>
{
    // الخروج يُبطل بصمة الأمان: كل جلسات المستخدم على كل الأجهزة تنتهي، لا هذه الجلسة وحدها.
    if (user.UserId is { } userId)
        await validator.RevokeAllAsync(userId, ct);

    await authentication.SignOutAsync(ct);
    cookie.Clear(context);
    return Results.Ok(new { signedOut = true });
});

app.MapPost("/api/auth/change-password", async (ChangePasswordBody body, IUserContext user,
    IAuthenticationService authentication, SessionCookie cookie, HttpContext context, CancellationToken ct) =>
{
    if (user.UserId is not { } userId)
        return Results.Json(new { error = "NotAuthenticated", message = "يجب تسجيل الدخول أولًا." }, statusCode: 401);

    try
    {
        var result = await authentication.ChangePasswordAsync(
            new ChangePasswordRequest(userId, body.CurrentPassword, body.NewPassword), ct);

        // تغيير كلمة المرور يغيّر بصمة الأمان، فتُكتب كوكي جديدة وإلا انتهت الجلسة الحالية فورًا.
        cookie.Write(context, result);
        context.Items[MustChangePasswordKey] = false;
        return Results.Ok(new { changed = true });
    }
    catch (BunyanException failure)
    {
        return Problem(failure);
    }
});

app.MapGet("/api/auth/me", (IUserContext session, HttpContext context) => session.IsAuthenticated
    ? Results.Ok(new
    {
        displayName = session.DisplayName,
        permissions = (int)session.Permissions,
        userId = session.UserId,
        companyId = session.CompanyId,
        mustChangePassword = context.Items[MustChangePasswordKey] is true,
    })
    : Results.Json(new
    {
        error = "NotAuthenticated",
        sessionExpired = context.Items.ContainsKey(SessionCookie.ExpiredItemKey),
        message = context.Items.ContainsKey(SessionCookie.ExpiredItemKey)
            ? "انتهت الجلسة. سجّل الدخول من جديد."
            : "يجب تسجيل الدخول أولًا.",
    }, statusCode: 401));

// ---------- سياسة الاعتماد ----------
app.MapGet("/api/approvals/policy", (IApprovalService approvals, CancellationToken ct) =>
    Guard(async () => Results.Ok(await approvals.GetPolicyAsync(ct))));

app.MapPut("/api/approvals/policy", (SaveApprovalPolicyRequest request, IApprovalService approvals, CancellationToken ct) =>
    Guard(async () => Results.Ok(await approvals.SavePolicyAsync(request, ct))));

app.MapPost("/api/purchases/{id:guid}/approve", (Guid id, IApprovalService approvals, CancellationToken ct) =>
    Guard(async () => Results.Ok(await approvals.ApprovePurchaseAsync(id, ct))));

app.MapPost("/api/purchases/{id:guid}/reject", (Guid id, RejectRequest request, IApprovalService approvals, CancellationToken ct) =>
    Guard(async () => Results.Ok(await approvals.RejectPurchaseAsync(id, request.Reason, ct))));

// ---------- تصدير واستيراد (CSV يفتحه Excel) ----------
app.MapGet("/export/parties.csv", async (int? kind, IPartyImportExport io, CancellationToken ct) =>
{
    var bytes = await io.ExportAsync(kind is { } k ? (PartyKind)k : null, ct);
    return Results.File(bytes, "text/csv; charset=utf-8", $"bunyan-parties-{DateTime.Now:yyyyMMdd-HHmm}.csv");
});

app.MapPost("/api/parties/import", async (HttpRequest request, IPartyImportExport io, CancellationToken ct) =>
{
    try
    {
        if (!request.HasFormContentType)
            return Results.Json(new { error = "InvalidRequest", message = "الطلب ليس نموذج ملف." }, statusCode: 400);

        var form = await request.ReadFormAsync(ct);
        var file = form.Files.GetFile("file");
        if (file is null)
            return Results.Json(new { error = "InvalidRequest", message = "لم يُرفق ملف." }, statusCode: 400);

        await using var stream = file.OpenReadStream();
        var result = await io.ImportAsync(stream, ct);

        return result.Errors.Count > 0
            ? Results.Json(new { error = "InvalidRequest", message = "الملف مرفوض بالكامل: توجد صفوف غير صالحة.", result },
                statusCode: 400)
            : Results.Ok(result);
    }
    catch (BunyanException failure)
    {
        return Problem(failure);
    }
});

// ---------- دليل الحسابات ----------
app.MapGet("/api/accounts", (IAccountService accounts, CancellationToken ct) =>
    Guard(async () => Results.Ok(await accounts.ListAsync(ct))));

app.MapPost("/api/accounts", (SaveAccountRequest request, IAccountService accounts, CancellationToken ct) =>
    Guard(async () => Results.Ok(await accounts.CreateAsync(request, ct))));

app.MapPut("/api/accounts/{id:guid}", (Guid id, SaveAccountRequest request, IAccountService accounts, CancellationToken ct) =>
    Guard(async () => Results.Ok(await accounts.UpdateAsync(id, request, ct))));

// ---------- العملاء والمقاولون ----------
app.MapGet("/api/parties", (int? kind, IPartyService parties, CancellationToken ct) =>
    Guard(async () => Results.Ok(await parties.ListAsync(kind is { } k ? (PartyKind)k : null, ct))));

app.MapPost("/api/parties", (SavePartyRequest request, IPartyService parties, CancellationToken ct) =>
    Guard(async () => Results.Ok(await parties.CreateAsync(request, ct))));

app.MapPut("/api/parties/{id:guid}", (Guid id, SavePartyRequest request, IPartyService parties, CancellationToken ct) =>
    Guard(async () => Results.Ok(await parties.UpdateAsync(id, request, ct))));

app.MapPost("/api/parties/openings/preview", (PostPartyOpeningRequest request, IPartyOpeningService openings, CancellationToken ct) =>
    Guard(async () => Results.Ok(await openings.PreviewAsync(request, ct))));

app.MapPost("/api/parties/openings", (PostPartyOpeningRequest request, Guid? operationId, IPartyOpeningService openings, CancellationToken ct) =>
    Guard(async () => Results.Ok(await openings.PostAsync(request, operationId ?? Guid.CreateVersion7(), ct))));

app.MapGet("/api/parties/{id:guid}/statement", (Guid id, IPartyService parties, CancellationToken ct) =>
    Guard(async () => Results.Ok(await parties.StatementAsync(id, ct))));

app.MapPost("/api/parties/{id:guid}/active", (Guid id, PartyActiveRequest request, IPartyService parties, CancellationToken ct) =>
    Guard(async () => Results.Ok(await parties.SetActiveAsync(id, request.Active, ct))));

// ---------- النسخ الاحتياطي والاستعادة ----------
app.MapGet("/api/backup", (IBackupService backups) => Guard(() =>
    Task.FromResult(Results.Ok(new { folder = backups.Folder, files = backups.List() }))));

app.MapPost("/api/backup", (IBackupService backups, CancellationToken ct) =>
    Guard(async () => Results.Ok(await backups.CreateAsync(ct))));

app.MapPost("/api/backup/verify", (BackupRequest request, IBackupService backups) =>
    Guard(() => Task.FromResult(Results.Ok(backups.Verify(request.FileName)))));

app.MapPost("/api/backup/restore", (BackupRequest request, IBackupService backups, CancellationToken ct) =>
    Guard(async () => Results.Ok(await backups.RestoreAsync(request.FileName, ct))));

// ---------- المستخدمون ----------
app.MapGet("/api/users", (IUserManagementService users, CancellationToken ct) =>
    Guard(async () => Results.Ok(await users.ListAsync(ct))));

app.MapGet("/api/users/roles", (IUserManagementService users, CancellationToken ct) =>
    Guard(async () => Results.Ok(await users.ListRolesAsync(ct))));

app.MapPost("/api/users", (CreateUserRequest request, IUserManagementService users, CancellationToken ct) =>
    Guard(async () => Results.Ok(await users.CreateAsync(request, ct))));

app.MapPost("/api/users/{id:guid}/password", (Guid id, ResetPasswordRequest request, IUserManagementService users, CancellationToken ct) =>
    Guard(async () =>
    {
        await users.ResetPasswordAsync(request with { UserId = id }, ct);
        return Results.Ok(new { updated = true });
    }));

app.MapPost("/api/users/{id:guid}/active", (Guid id, bool isActive, IUserManagementService users, CancellationToken ct) =>
    Guard(async () =>
    {
        await users.SetActiveAsync(id, isActive, ct);
        return Results.Ok(new { updated = true });
    }));

app.MapPost("/api/users/{id:guid}/role", (Guid id, Guid roleId, IUserManagementService users, CancellationToken ct) =>
    Guard(async () =>
    {
        await users.ChangeRoleAsync(id, roleId, ct);
        return Results.Ok(new { updated = true });
    }));

// ---------- الأدوار ----------
app.MapGet("/api/roles", (IRoleManagementService roles, CancellationToken ct) =>
    Guard(async () => Results.Ok(await roles.ListAsync(ct))));

app.MapPost("/api/roles", (CreateRoleRequest request, IRoleManagementService roles, CancellationToken ct) =>
    Guard(async () => Results.Ok(await roles.CreateAsync(request, ct))));

app.MapPut("/api/roles/{id:guid}", (Guid id, Permission permissions, IRoleManagementService roles, CancellationToken ct) =>
    Guard(async () =>
    {
        await roles.UpdatePermissionsAsync(id, permissions, ct);
        return Results.Ok(new { updated = true });
    }));

app.MapDelete("/api/roles/{id:guid}", (Guid id, IRoleManagementService roles, CancellationToken ct) =>
    Guard(async () =>
    {
        await roles.DeleteAsync(id, ct);
        return Results.Ok(new { deleted = true });
    }));

// ---------- سجل التدقيق ----------
app.MapGet("/api/audit", (IAuditLog audit, string? userName, int? take, CancellationToken ct) =>
    Guard(async () => Results.Ok(await audit.QueryAsync(new AuditQuery(UserName: userName, Take: take ?? 200), ct))));

// ---------- المشروعات ----------
app.MapGet("/api/projects", (IProjectService projects, CancellationToken ct) =>
    Guard(async () => Results.Ok(await projects.ListAsync(ct))));

app.MapPost("/api/projects", (CreateProjectRequest request, IProjectService projects, CancellationToken ct) =>
    Guard(async () => Results.Ok(await projects.CreateAsync(request, ct))));

app.MapPut("/api/projects/{id:guid}", (Guid id, UpdateProjectRequest request, IProjectService projects, CancellationToken ct) =>
    Guard(async () => Results.Ok(await projects.UpdateAsync(id, request, ct))));

app.MapPost("/api/projects/{id:guid}/status", (Guid id, ProjectStatus status, IProjectService projects, CancellationToken ct) =>
    Guard(async () =>
    {
        await projects.SetStatusAsync(id, status, ct);
        return Results.Ok(new { updated = true });
    }));

// ---------- مستخلصات العملاء ----------
app.MapGet("/api/certificates", (Guid? projectId, CertificateKind? kind, ICertificateService certificates, CancellationToken ct) =>
    Guard(async () => Results.Ok(await certificates.ListAsync(projectId, kind, ct))));

app.MapGet("/api/certificates/{id:guid}", (Guid id, ICertificateService certificates, CancellationToken ct) =>
    Guard(async () => Results.Ok(await certificates.GetAsync(id, ct))));

app.MapPost("/api/certificates", (CreateCertificateRequest request, ICertificateService certificates, CancellationToken ct) =>
    Guard(async () => Results.Ok(await certificates.CreateAsync(request, ct))));

app.MapPut("/api/certificates/{id:guid}", (Guid id, UpdateCertificateRequest request, ICertificateService certificates, CancellationToken ct) =>
    Guard(async () => Results.Ok(await certificates.UpdateAsync(id, request, ct))));

app.MapPost("/api/certificates/{id:guid}/approve", (Guid id, ICertificateService certificates, CancellationToken ct) =>
    Guard(async () => Results.Ok(await certificates.ApproveAsync(id, ct))));

app.MapPost("/api/certificates/{id:guid}/post", (Guid id, Guid? operationId, ICertificateService certificates, CancellationToken ct) =>
    Guard(async () => Results.Ok(await certificates.PostAsync(id, operationId ?? Guid.CreateVersion7(), ct))));

// ---------- الدفعات المقدمة والمحتجزات ----------
app.MapGet("/api/movements", (Guid? projectId, MovementType? type, IFinanceMovementService movements, CancellationToken ct) =>
    Guard(async () => Results.Ok(await movements.ListAsync(projectId, type, ct))));

app.MapGet("/api/movements/balances", (Guid? projectId, IFinanceMovementService movements, CancellationToken ct) =>
    Guard(async () => Results.Ok(await movements.BalancesAsync(projectId, ct))));

app.MapPost("/api/movements", (CreateMovementRequest request, Guid? operationId, IFinanceMovementService movements, CancellationToken ct) =>
    Guard(async () => Results.Ok(await movements.CreateAsync(request, operationId ?? Guid.CreateVersion7(), ct))));

// ---------- تقرير المشروع مقابل المستخلص ----------
app.MapGet("/api/reports/projects", (Guid? projectId, IProjectReportService reports, CancellationToken ct) =>
    Guard(async () => Results.Ok(await reports.ProjectProfitAsync(projectId, ct))));

// ---------- المشتريات والموردون ----------
app.MapGet("/api/suppliers", (IPurchaseService purchases, CancellationToken ct) =>
    Guard(async () => Results.Ok(await purchases.SuppliersAsync(ct))));

app.MapPost("/api/suppliers", (CreateSupplierRequest request, IPurchaseService purchases, CancellationToken ct) =>
    Guard(async () => Results.Ok(await purchases.CreateSupplierAsync(request, ct))));

app.MapGet("/api/purchases", (Guid? projectId, IPurchaseService purchases, CancellationToken ct) =>
    Guard(async () => Results.Ok(await purchases.ListAsync(projectId, ct))));

app.MapGet("/api/purchases/{id:guid}", (Guid id, IPurchaseService purchases, CancellationToken ct) =>
    Guard(async () => Results.Ok(await purchases.GetAsync(id, ct))));

app.MapPost("/api/purchases", (CreatePurchaseRequest request, IPurchaseService purchases, CancellationToken ct) =>
    Guard(async () => Results.Ok(await purchases.CreateAsync(request, ct))));

app.MapPost("/api/purchases/{id:guid}/post", (Guid id, Guid? operationId, IPurchaseService purchases, CancellationToken ct) =>
    Guard(async () => Results.Ok(await purchases.PostAsync(id, operationId ?? Guid.CreateVersion7(), ct))));

// ---------- المخازن ----------
app.MapGet("/api/store/items", (IStoreService stores, CancellationToken ct) =>
    Guard(async () => Results.Ok(await stores.ItemsAsync(ct))));

app.MapPost("/api/store/items", (CreateStoreItemRequest request, IStoreService stores, CancellationToken ct) =>
    Guard(async () => Results.Ok(await stores.CreateItemAsync(request, ct))));

app.MapGet("/api/store/documents", (StoreDocumentKind? kind, Guid? projectId, IStoreService stores, CancellationToken ct) =>
    Guard(async () => Results.Ok(await stores.DocumentsAsync(kind, projectId, ct))));

app.MapGet("/api/store/documents/{id:guid}", (Guid id, IStoreService stores, CancellationToken ct) =>
    Guard(async () => Results.Ok(await stores.GetAsync(id, ct))));

app.MapPost("/api/store/documents", (CreateStoreDocumentRequest request, IStoreService stores, CancellationToken ct) =>
    Guard(async () => Results.Ok(await stores.CreateAsync(request, ct))));

app.MapPost("/api/store/documents/{id:guid}/post", (Guid id, Guid? operationId, IStoreService stores, CancellationToken ct) =>
    Guard(async () => Results.Ok(await stores.PostAsync(id, operationId ?? Guid.CreateVersion7(), ct))));

// ---------- المدفوعات وأرصدة الجهات ----------
app.MapGet("/api/payments", (string? partyName, IPaymentService payments, CancellationToken ct) =>
    Guard(async () => Results.Ok(await payments.ListAsync(partyName, ct))));

app.MapGet("/api/payments/balances", (IPaymentService payments, CancellationToken ct) =>
    Guard(async () => Results.Ok(await payments.BalancesAsync(ct))));

app.MapGet("/api/payments/{id:guid}/allocations", (Guid id, IPaymentService payments, CancellationToken ct) =>
    Guard(async () => Results.Ok(await payments.AllocationsAsync(id, ct))));

app.MapPut("/api/payments/allocations/{id:guid}", (Guid id, PaymentAllocationAmountRequest request,
    IPaymentService payments, CancellationToken ct) =>
    Guard(async () => Results.Ok(await payments.UpdateAllocationAsync(id, request.Amount, ct))));

app.MapDelete("/api/payments/allocations/{id:guid}", (Guid id, IPaymentService payments, CancellationToken ct) =>
    Guard(async () =>
    {
        await payments.ReleaseAllocationAsync(id, ct);
        return Results.Ok(new { released = true });
    }));

app.MapGet("/api/payments/open-documents", (string partyName, IPaymentService payments, CancellationToken ct) =>
    Guard(async () => Results.Ok(await payments.OpenDocumentsAsync(partyName, ct))));

app.MapPost("/api/payments", (CreatePaymentRequest request, Guid? operationId, IPaymentService payments, CancellationToken ct) =>
    Guard(async () => Results.Ok(await payments.CreateAsync(request, operationId ?? Guid.CreateVersion7(), ct))));

// ---------- المصروفات والنثريات ----------
app.MapGet("/api/expenses", (Guid? projectId, IExpenseService expenses, CancellationToken ct) =>
    Guard(async () => Results.Ok(await expenses.ListAsync(projectId, ct))));

app.MapGet("/api/expenses/totals", (Guid? projectId, IExpenseService expenses, CancellationToken ct) =>
    Guard(async () => Results.Ok(await expenses.TotalsAsync(projectId, ct))));

app.MapPost("/api/expenses", (CreateExpenseRequest request, Guid? operationId, IExpenseService expenses, CancellationToken ct) =>
    Guard(async () => Results.Ok(await expenses.CreateAsync(request, operationId ?? Guid.CreateVersion7(), ct))));

// ---------- المعدات والآليات ----------
app.MapGet("/api/equipment", (IEquipmentService equipment, CancellationToken ct) =>
    Guard(async () => Results.Ok(await equipment.ListAsync(ct))));

app.MapPost("/api/equipment", (CreateEquipmentRequest request, IEquipmentService equipment, CancellationToken ct) =>
    Guard(async () => Results.Ok(await equipment.CreateAsync(request, ct))));

app.MapGet("/api/equipment/usage", (Guid? projectId, IEquipmentService equipment, CancellationToken ct) =>
    Guard(async () => Results.Ok(await equipment.UsageAsync(projectId, ct))));

app.MapGet("/api/equipment/totals", (IEquipmentService equipment, CancellationToken ct) =>
    Guard(async () => Results.Ok(await equipment.TotalsAsync(ct))));

app.MapPost("/api/equipment/usage", (CreateEquipmentUsageRequest request, Guid? operationId, IEquipmentService equipment, CancellationToken ct) =>
    Guard(async () => Results.Ok(await equipment.RecordUsageAsync(request, operationId ?? Guid.CreateVersion7(), ct))));

// ---------- الرواتب والعمالة ----------
app.MapGet("/api/employees", (IPayrollService payroll, CancellationToken ct) =>
    Guard(async () => Results.Ok(await payroll.EmployeesAsync(ct))));

app.MapPost("/api/employees", (CreateEmployeeRequest request, IPayrollService payroll, CancellationToken ct) =>
    Guard(async () => Results.Ok(await payroll.CreateEmployeeAsync(request, ct))));

app.MapGet("/api/payroll", (IPayrollService payroll, CancellationToken ct) =>
    Guard(async () => Results.Ok(await payroll.RunsAsync(ct))));

app.MapGet("/api/payroll/{id:guid}", (Guid id, IPayrollService payroll, CancellationToken ct) =>
    Guard(async () => Results.Ok(await payroll.GetAsync(id, ct))));

app.MapPost("/api/payroll", (CreatePayrollRequest request, IPayrollService payroll, CancellationToken ct) =>
    Guard(async () => Results.Ok(await payroll.CreateRunAsync(request, ct))));

app.MapPost("/api/payroll/{id:guid}/post", (Guid id, Guid? operationId, IPayrollService payroll, CancellationToken ct) =>
    Guard(async () => Results.Ok(await payroll.PostAsync(id, operationId ?? Guid.CreateVersion7(), ct))));

// ---------- الشيكات ----------
app.MapGet("/api/cheques", (ChequeKind? kind, ChequeStatus? status, IChequeService cheques, CancellationToken ct) =>
    Guard(async () => Results.Ok(await cheques.ListAsync(kind, status, ct))));

app.MapGet("/api/cheques/totals", (IChequeService cheques, CancellationToken ct) =>
    Guard(async () => Results.Ok(await cheques.TotalsAsync(ct))));

app.MapPost("/api/cheques", (RegisterChequeRequest request, Guid? operationId, IChequeService cheques, CancellationToken ct) =>
    Guard(async () => Results.Ok(await cheques.RegisterAsync(request, operationId ?? Guid.CreateVersion7(), ct))));

app.MapPost("/api/cheques/{id:guid}/collect", (Guid id, Guid? operationId, IChequeService cheques, CancellationToken ct) =>
    Guard(async () => Results.Ok(await cheques.CollectAsync(id, operationId ?? Guid.CreateVersion7(), ct))));

app.MapPost("/api/cheques/{id:guid}/bounce", (Guid id, Guid? operationId, IChequeService cheques, CancellationToken ct) =>
    Guard(async () => Results.Ok(await cheques.BounceAsync(id, operationId ?? Guid.CreateVersion7(), ct))));

app.MapPost("/api/cheques/{id:guid}/cancel", (Guid id, Guid? operationId, IChequeService cheques, CancellationToken ct) =>
    Guard(async () => Results.Ok(await cheques.CancelAsync(id, operationId ?? Guid.CreateVersion7(), ct))));

// ---------- التقارير المالية ----------
app.MapGet("/api/reports/vat", (DateOnly? from, DateOnly? to, IFinancialReportService reports, CancellationToken ct) =>
    Guard(async () => Results.Ok(await reports.VatAsync(from, to, ct))));

app.MapGet("/api/reports/trial-balance", (DateOnly? from, DateOnly? to, IFinancialReportService reports, CancellationToken ct) =>
    Guard(async () => Results.Ok(await reports.TrialBalanceAsync(from, to, ct))));

app.MapGet("/api/reports/ledger/{accountId:guid}", (Guid accountId, DateOnly? from, DateOnly? to, IFinancialReportService reports, CancellationToken ct) =>
    Guard(async () => Results.Ok(await reports.LedgerAsync(accountId, from, to, ct))));

app.MapGet("/api/reports/cash-bank", (IFinancialReportService reports, CancellationToken ct) =>
    Guard(async () => Results.Ok(await reports.CashAndBankAsync(ct))));

app.MapGet("/api/reports/project-movement/{projectId:guid}", (Guid projectId, IFinancialReportService reports, CancellationToken ct) =>
    Guard(async () => Results.Ok(await reports.ProjectMovementAsync(projectId, ct))));

app.MapGet("/api/reports/ageing", (IFinancialReportService reports, CancellationToken ct) =>
    Guard(async () => Results.Ok(await reports.AgeingAsync(ct))));

// ---------- الإقفال ----------
app.MapGet("/api/closing/periods", (int year, IClosingService closing, CancellationToken ct) =>
    Guard(async () => Results.Ok(await closing.PeriodsAsync(year, ct))));

app.MapPost("/api/closing/months/{year:int}/{month:int}/close", (int year, int month, IClosingService closing, CancellationToken ct) =>
    Guard(async () =>
    {
        await closing.CloseMonthAsync(year, month, ct);
        return Results.Ok(new { closed = true });
    }));

app.MapPost("/api/closing/months/{year:int}/{month:int}/reopen", (int year, int month, IClosingService closing, CancellationToken ct) =>
    Guard(async () =>
    {
        await closing.ReopenMonthAsync(year, month, ct);
        return Results.Ok(new { reopened = true });
    }));

app.MapPost("/api/closing/years/{year:int}/close", (int year, IClosingService closing, CancellationToken ct) =>
    Guard(async () => Results.Ok(await closing.CloseYearAsync(year, ct))));

app.MapGet("/api/closing/opening-balances", (int year, IClosingService closing, CancellationToken ct) =>
    Guard(async () => Results.Ok(await closing.OpeningBalancesAsync(year, ct))));

// ---------- صفحات الطباعة (HTML عربي RTL، تُطبع أو تُحفظ PDF من المتصفح) ----------
// ---------- المرفقات ----------
app.MapGet("/api/attachments", (string entityType, Guid entityId, IAttachmentService attachments, CancellationToken ct) =>
    Guard(async () => Results.Ok(new
    {
        folder = attachments.Folder,
        files = await attachments.ListAsync(entityType, entityId, ct),
    })));

app.MapPost("/api/attachments", async (HttpRequest request, IAttachmentService attachments, CancellationToken ct) =>
{
    try
    {
        if (!request.HasFormContentType)
            return Results.Json(new { error = "InvalidRequest", message = "الطلب ليس نموذج ملف." }, statusCode: 400);

        var form = await request.ReadFormAsync(ct);
        var file = form.Files.GetFile("file");
        if (file is null)
            return Results.Json(new { error = "InvalidRequest", message = "لم يُرفق ملف." }, statusCode: 400);

        var entityType = form["entityType"].ToString();
        if (!Guid.TryParse(form["entityId"].ToString(), out var entityId))
            return Results.Json(new { error = "InvalidRequest", message = "معرّف المستند غير صالح." }, statusCode: 400);

        Guid? operationId = Guid.TryParse(form["operationId"].ToString(), out var parsedOperation)
            ? parsedOperation
            : null;

        await using var stream = file.OpenReadStream();
        var uploaded = await attachments.UploadAsync(entityType, entityId, file.FileName,
            file.ContentType, stream, form["notes"].ToString(), operationId, ct);
        return Results.Ok(uploaded);
    }
    catch (BunyanException failure)
    {
        return Problem(failure);
    }
});

app.MapGet("/api/attachments/{id:guid}/file", async (Guid id, IAttachmentService attachments, CancellationToken ct) =>
{
    try
    {
        var content = await attachments.ReadAsync(id, ct);
        return Results.File(content.Bytes, content.ContentType, content.FileName);
    }
    catch (BunyanException failure)
    {
        return Problem(failure);
    }
});

app.MapDelete("/api/attachments/{id:guid}", (Guid id, IAttachmentService attachments, CancellationToken ct) =>
    Guard(async () =>
    {
        await attachments.DeleteAsync(id, ct);
        return Results.Ok(new { deleted = true });
    }));

// ---------- إلغاء المستندات التجارية ----------
app.MapPost("/api/certificates/{id:guid}/cancel", (Guid id, CancelBusinessDocumentRequest request,
    IBusinessCancellationService cancellations, CancellationToken ct) =>
    Guard(async () => Results.Ok(await cancellations.CancelCertificateAsync(id, request, ct))));

app.MapPost("/api/purchases/{id:guid}/cancel", (Guid id, CancelBusinessDocumentRequest request,
    IBusinessCancellationService cancellations, CancellationToken ct) =>
    Guard(async () => Results.Ok(await cancellations.CancelPurchaseAsync(id, request, ct))));

app.MapGet("/print/statement", async (string partyName, IPartyService parties,
    ICompanyProfileService company, CancellationToken ct) =>
{
    // نفس حساب كشف الشاشة بالحرف: تكوين الموقف ثم حركة الحساب الأساسي.
    var statement = await parties.StatementForNameAsync(partyName, ct);
    var profile = await company.GetAsync(ct);

    var body = new StringBuilder();
    body.Append($"""
      <table>
        <tr><th>الجهة</th><td colspan="3">{PrintPages.Text(statement.Name)}</td></tr>
        <tr><th>عدد الحركات</th><td>{statement.Lines.Count}</td><th>رصيد الحساب الأساسي</th><td>{PrintPages.Money0(statement.ClosingBalance)}</td></tr>
      </table>
      <table>
        <tr><th>الحساب</th><th>مدين</th><th>دائن</th><th>الرصيد</th></tr>
      """);

    foreach (var account in statement.Accounts)
    {
        body.Append($"""
          <tr>
            <td>{PrintPages.Text($"{account.Code} — {account.Name}")}</td>
            <td>{PrintPages.Money0(account.Debit)}</td>
            <td>{PrintPages.Money0(account.Credit)}</td>
            <td>{PrintPages.Money0(account.Balance)}</td>
          </tr>
          """);
    }

    var direction = statement.NetPosition >= 0 ? "مستحق لنا على الجهة" : "مستحق للجهة علينا";
    body.Append($"""
      <tr><th colspan="3">صافي الموقف</th><th>{PrintPages.Money0(Math.Abs(statement.NetPosition))} ({direction})</th></tr>
      </table>
      <table>
        <tr><th>التاريخ</th><th>المستند</th><th>المرجع</th><th>مدين</th><th>دائن</th><th>الرصيد</th></tr>
      """);

    foreach (var row in statement.Lines)
    {
        body.Append($"""
          <tr>
            <td>{row.Date:yyyy-MM-dd}</td>
            <td>{PrintPages.Text(row.Document)}</td>
            <td>{PrintPages.Text(row.Reference)}</td>
            <td>{PrintPages.Money0(row.Debit)}</td>
            <td>{PrintPages.Money0(row.Credit)}</td>
            <td>{PrintPages.Money0(row.Balance)}</td>
          </tr>
          """);
    }

    body.Append($"""
      </table>
      <p class="stamp">{PrintPages.Text(statement.Note)}</p>
      <p class="stamp">المحتجز والدفعات المقدمة في حسابهما لا في حساب الطرف، فلا تُخصم مرتين. صافي الموقف موجب = مستحق لنا، سالب = مستحق علينا.</p>
      """);

    return Results.Content(PrintPages.Page(profile.Name, "كشف حساب جهة",
        $"{statement.Name} — {profile.CurrencyCode}", body.ToString()), "text/html; charset=utf-8");
});

app.MapGet("/print/certificate/{id:guid}", async (Guid id, ICertificateService certificates,
    ICompanyProfileService company, CancellationToken ct) =>
{
    var certificate = await certificates.GetAsync(id, ct);
    var profile = await company.GetAsync(ct);
    var lines = new StringBuilder();
    foreach (var line in certificate.Lines)
    {
        lines.Append($"""
          <tr>
            <td>{line.SortOrder}</td>
            <td>{PrintPages.Text(line.Description)}</td>
            <td>{PrintPages.Text(line.Unit)}</td>
            <td>{line.Quantity.ToString("N2")}</td>
            <td>{PrintPages.Money0(line.UnitPrice)}</td>
            <td>{PrintPages.Money0(line.Amount)}</td>
          </tr>
          """);
    }

    var kind = certificate.Kind switch
    {
        CertificateKind.Client => "مستخلص عميل",
        CertificateKind.Subcontractor => "مستخلص مقاول فرعي",
        _ => "مستخلص عمالة",
    };

    var body = $"""
      <table>
        <tr><th>المشروع</th><td>{PrintPages.Text(certificate.ProjectCode)} — {PrintPages.Text(certificate.ProjectName)}</td>
            <th>رقم المستخلص</th><td>{certificate.Year}/{certificate.Number}</td></tr>
        <tr><th>الفترة</th><td>{certificate.PeriodFrom:yyyy-MM-dd} ← {certificate.PeriodTo:yyyy-MM-dd}</td>
            <th>الحالة</th><td>{CertificateStatusName(certificate.Status)}</td></tr>
        <tr><th>الجهة</th><td colspan="3">{PrintPages.Text(certificate.Kind == CertificateKind.Client ? certificate.ProjectName : certificate.PayeeName)}</td></tr>
      </table>
      <table>
        <tr><th>#</th><th>البند</th><th>الوحدة</th><th>الكمية</th><th>سعر الوحدة</th><th>القيمة</th></tr>
        {lines}
      </table>
      <table class="totals">
        <tr><td>قيمة الأعمال</td><td>{PrintPages.Money0(certificate.GrossValue)}</td></tr>
        <tr><td>المحتجز ({certificate.RetentionBasisPoints / 100m:0.##}٪)</td><td>{PrintPages.Money0(certificate.RetentionValue)}</td></tr>
        <tr><td>استرداد دفعة مقدمة ({certificate.AdvanceBasisPoints / 100m:0.##}٪)</td><td>{PrintPages.Money0(certificate.AdvanceValue)}</td></tr>
        {(certificate.TaxValue > 0
            ? $"<tr><td>الضريبة ({certificate.TaxRateBasisPoints / 100m:0.##}٪)</td><td>{PrintPages.Money0(certificate.TaxValue)}</td></tr>"
              + $"<tr><td>الإجمالي بعد الضريبة</td><td>{PrintPages.Money0(certificate.NetValue + certificate.TaxValue)}</td></tr>"
            : "")}
        <tr><td>الصافي المستحق</td><td>{PrintPages.Money0(certificate.NetValue)}</td></tr>
      </table>
      """;

    return Results.Content(PrintPages.Page(profile.Name, kind,
        $"رقم {certificate.Year}/{certificate.Number} — {profile.CurrencyCode}", body), "text/html; charset=utf-8");
});

app.MapGet("/print/purchase/{id:guid}", async (Guid id, IPurchaseService purchases,
    ICompanyProfileService company, CancellationToken ct) =>
{
    var invoice = await purchases.GetAsync(id, ct);
    var profile = await company.GetAsync(ct);

    var lines = new StringBuilder();
    foreach (var line in invoice.Lines)
    {
        lines.Append($"""
          <tr>
            <td>{PrintPages.Text(line.Description)}</td>
            <td>{PrintPages.Text(line.Unit)}</td>
            <td>{line.Quantity.ToString("N2")}</td>
            <td>{PrintPages.Money0(line.UnitPrice)}</td>
            <td>{PrintPages.Money0(line.Amount)}</td>
          </tr>
          """);
    }

    var body = $"""
      <table>
        <tr><th>المورد</th><td>{PrintPages.Text(invoice.SupplierName)}</td>
            <th>التاريخ</th><td>{invoice.InvoiceDate:yyyy-MM-dd}</td></tr>
        <tr><th>المشروع</th><td>{PrintPages.Text(invoice.ProjectCode)} — {PrintPages.Text(invoice.ProjectName)}</td>
            <th>مرجع المورد</th><td>{PrintPages.Text(invoice.SupplierReference ?? "—")}</td></tr>
      </table>
      <table>
        <tr><th>البند</th><th>الوحدة</th><th>الكمية</th><th>سعر الوحدة</th><th>القيمة</th></tr>
        {lines}
      </table>
      <table class="totals">
        <tr><td>الإجمالي قبل الضريبة</td><td>{PrintPages.Money0(invoice.Total)}</td></tr>
        {(invoice.TaxValue > 0
            ? $"<tr><td>الضريبة ({invoice.TaxRateBasisPoints / 100m:0.##}٪)</td><td>{PrintPages.Money0(invoice.TaxValue)}</td></tr>"
              + $"<tr><td>الإجمالي بعد الضريبة</td><td>{PrintPages.Money0(invoice.Total + invoice.TaxValue)}</td></tr>"
            : "")}
      </table>
      """;

    return Results.Content(PrintPages.Page(profile.Name, "فاتورة مشتريات",
        $"{profile.CurrencyCode} — {invoice.Status}", body), "text/html; charset=utf-8");
});

app.MapGet("/print/payment/{id:guid}", async (Guid id, IPaymentService payments,
    ICompanyProfileService company, CancellationToken ct) =>
{
    var all = await payments.ListAsync(null, ct);
    var payment = all.SingleOrDefault(p => p.Id == id)
        ?? throw new BunyanException(BunyanError.NotFound, "السداد غير موجود.");
    var profile = await company.GetAsync(ct);

    var body = $"""
      <table>
        <tr><th>الجهة</th><td>{PrintPages.Text(payment.PartyName)}</td>
            <th>التاريخ</th><td>{payment.PaymentDate:yyyy-MM-dd}</td></tr>
        <tr><th>الطريقة</th><td>{(payment.Method == PaymentMethod.Cash ? "نقدية" : "بنك")}</td>
            <th>المرجع</th><td>{PrintPages.Text(payment.Reference ?? "—")}</td></tr>
        <tr><th>المشروع</th><td colspan="3">{PrintPages.Text(payment.ProjectCode ?? "بدون مشروع")}</td></tr>
      </table>
      <table class="totals">
        <tr><td>المبلغ المدفوع</td><td>{PrintPages.Money0(payment.Amount)}</td></tr>
      </table>
      """;

    return Results.Content(PrintPages.Page(profile.Name, "سند صرف", profile.CurrencyCode, body),
        "text/html; charset=utf-8");
});

app.MapGet("/print/cheque/{id:guid}", async (Guid id, IChequeService cheques,
    ICompanyProfileService company, CancellationToken ct) =>
{
    var all = await cheques.ListAsync(null, null, ct);
    var cheque = all.SingleOrDefault(c => c.Id == id)
        ?? throw new BunyanException(BunyanError.NotFound, "الشيك غير موجود.");
    var profile = await company.GetAsync(ct);

    var body = $"""
      <table>
        <tr><th>النوع</th><td>{(cheque.Kind == ChequeKind.Received ? "شيك وارد" : "شيك صادر")}</td>
            <th>رقم الشيك</th><td>{PrintPages.Text(cheque.ChequeNumber)}</td></tr>
        <tr><th>الجهة</th><td>{PrintPages.Text(cheque.PartyName)}</td>
            <th>البنك</th><td>{PrintPages.Text(cheque.BankName)}</td></tr>
        <tr><th>تاريخ الاستحقاق</th><td>{cheque.DueDate:yyyy-MM-dd}</td>
            <th>الحالة</th><td>{ChequeStatusName(cheque.Status)}</td></tr>
      </table>
      <table class="totals">
        <tr><td>قيمة الشيك</td><td>{PrintPages.Money0(cheque.Amount)}</td></tr>
      </table>
      """;

    return Results.Content(PrintPages.Page(profile.Name, "شيك", profile.CurrencyCode, body),
        "text/html; charset=utf-8");
});

app.MapGet("/api/health", () => Results.Ok(new { ok = true, provider = status.Provider.ToString(), migrations = status.AppliedMigrations }));

app.MapFallbackToFile("index.html");

static SessionLifetime SessionLifetimeFrom(IConfiguration configuration)
{
    var absolute = configuration.GetValue<double?>("Bunyan:Session:AbsoluteHours");
    var idle = configuration.GetValue<double?>("Bunyan:Session:IdleMinutes");
    var defaults = SessionLifetime.Default;

    return new SessionLifetime(
        absolute is > 0 ? TimeSpan.FromHours(absolute.Value) : defaults.Absolute,
        idle is > 0 ? TimeSpan.FromMinutes(idle.Value) : defaults.Idle,
        defaults.RenewAfter);
}

static string LoginThrottleKey(HttpContext context) =>
    context.Connection.RemoteIpAddress?.ToString() ?? "unknown";

app.Run();

static string CertificateStatusName(CertificateStatus status) => status switch
{
    CertificateStatus.Draft => "مسودة",
    CertificateStatus.Approved => "معتمد",
    CertificateStatus.Posted => "مُرحَّل",
    _ => "ملغى",
};

static string ChequeStatusName(ChequeStatus status) => status switch
{
    ChequeStatus.Pending => "في المحفظة",
    ChequeStatus.Collected => "محصَّل / مدفوع",
    ChequeStatus.Bounced => "مرتجع",
    _ => "ملغى",
};

static async Task<IResult> Guard(Func<Task<IResult>> action)
{
    try
    {
        return await action();
    }
    catch (BunyanException failure)
    {
        return Problem(failure);
    }
}

record BackupRequest(string FileName);

record ChangePasswordBody(string CurrentPassword, string NewPassword);

record PartyActiveRequest(bool Active);

record PaymentAllocationAmountRequest(long Amount);

record RejectRequest(string Reason);
