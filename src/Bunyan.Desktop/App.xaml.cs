using System.Windows;
using Bunyan.Application;
using Bunyan.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bunyan.Desktop;

/// <summary>
/// نقطة الدخول الحقيقية: تقرأ الإعدادات، تجهّز القاعدة (Migrations + تحقق الحمايات)،
/// ثم تفتح الشاشة الرئيسية. أي فشل يظهر في نافذة خطأ مصنّفة، لا كاستثناء خام.
/// </summary>
public partial class App : System.Windows.Application
{
    private ServiceProvider? _services;
    private DbContextOptions<BunyanDbContext>? _options;

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        // لا يُغلق التطبيق إلا بأمر صريح منه: إغلاق أي نافذة فرعية لا يُنهي العملية.
        ShutdownMode = ShutdownMode.OnExplicitShutdown;
        HookCrashLogging();
        UiLog.Write("بدء التطبيق");

        try
        {
            var settings = ReadSettings().ResolveRelativeSqlitePath(AppContext.BaseDirectory);
            var options = BunyanDatabase.Options(settings);

            DatabaseStatus status;
            await using (var db = new BunyanDbContext(options))
                status = await DatabaseBootstrapper.InitializeAsync(db);

            _options = options;
            _services = BuildServices(options);

            var setup = _services.GetRequiredService<ISetupService>();
            if (!(await setup.GetStateAsync()).IsComplete)
            {
                var wizard = new SetupWizardWindow(setup);
                if (wizard.ShowDialog() != true)
                {
                    ExitApp("إلغاء التجهيز الأول");
                    return;
                }

                // إعادة الفحص بعد التجهيز حتى تُقرأ الأعداد الصحيحة.
                await using var refreshed = new BunyanDbContext(options);
                status = await DatabaseBootstrapper.VerifyAsync(refreshed);
            }

            UiLog.Write("عرض شاشة الدخول");
            ShowLogin();
        }
        catch (DatabaseStartupException failure)
        {
            ShowStartupError(failure);
        }
        catch (Exception exception)
        {
            ShowStartupError(DatabaseStartupException.FromUnexpected(exception));
        }
    }

    /// <summary>أي استثناء غير معالج يُكتب في السجل ويُعرض، ولا يختفي التطبيق بصمت.</summary>
    private void HookCrashLogging()
    {
        DispatcherUnhandledException += (_, args) =>
        {
            UiLog.Write("استثناء غير معالج في الواجهة", args.Exception);
            MessageBox.Show($"حدث خطأ غير متوقع:{Environment.NewLine}{args.Exception.Message}",
                "BUNYAN", MessageBoxButton.OK, MessageBoxImage.Error);
            args.Handled = true;
        };

        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
        {
            if (args.ExceptionObject is Exception exception)
                UiLog.Write("استثناء غير معالج في التطبيق", exception);
        };

        TaskScheduler.UnobservedTaskException += (_, args) =>
        {
            UiLog.Write("استثناء غير معالج في مهمة", args.Exception);
            args.SetObserved();
        };
    }

    /// <summary>
    /// دورة الجلسة بلا نوافذ حاجبة: شاشة الدخول تُعرض، وعند نجاح الدخول تُفتح الشاشة الرئيسية،
    /// والخروج يعيد شاشة الدخول. لا نستخدم ShowDialog حتى لا يُنهي إغلاق أي نافذة جلسة العمل.
    /// </summary>
    private void ShowLogin()
    {
        var services = _services!;
        var login = new LoginWindow(services.GetRequiredService<IAuthenticationService>());

        login.Closed += async (_, _) =>
        {
            if (!login.SignInSucceeded)
            {
                ExitApp("إغلاق شاشة الدخول بلا تسجيل دخول");
                return;
            }

            try
            {
                await ShowMainAsync();
            }
            catch (Exception exception)
            {
                UiLog.Write("فشل فتح الشاشة الرئيسية", exception);
                ShowStartupError(DatabaseStartupException.FromUnexpected(exception));
            }
        };

        login.Show();
    }

    private async Task ShowMainAsync()
    {
        var services = _services!;
        var options = _options!;

        DatabaseStatus current;
        await using (var db = new BunyanDbContext(options))
            current = await DatabaseBootstrapper.VerifyAsync(db);

        UiLog.Write("فتح الشاشة الرئيسية");
        var window = new MainWindow(current, services);

        window.Closed += (_, _) =>
        {
            UiLog.Write(window.SignOutRequested ? "أُغلقت الشاشة الرئيسية بتسجيل الخروج" : "أُغلقت الشاشة الرئيسية بإغلاق التطبيق");

            if (window.SignOutRequested)
                ShowLogin();
            else
                ExitApp("إغلاق الشاشة الرئيسية");
        };

        window.Show();
    }

    /// <summary>الخروج الوحيد المسموح: من هنا فقط تُنهى العملية.</summary>
    private void ExitApp(string reason)
    {
        UiLog.Write($"إغلاق التطبيق: {reason}");

        // الخروج الصريح هو الوحيد الذي يسمح بإغلاق الشاشة الرئيسية من خارجها.
        foreach (Window window in Windows)
        {
            if (window is MainWindow main)
                main.AllowClose();
        }

        Shutdown();
    }

    private static DatabaseSettings ReadSettings()
    {
        var configuration = new ConfigurationBuilder()
            .SetBasePath(AppContext.BaseDirectory)
            .AddJsonFile("appsettings.json", optional: true)
            .Build();

        return DatabaseSettings.FromConfiguration(
            configuration[DatabaseSettings.ProviderKey],
            configuration[DatabaseSettings.ConnectionKey],
            Environment.GetEnvironmentVariable);
    }

    /// <summary>حاوية الخدمات: هي الربط الفعلي بين الواجهة وطبقتَي Application و Infrastructure.</summary>
    private static ServiceProvider BuildServices(DbContextOptions<BunyanDbContext> options) =>
        new ServiceCollection()
            .AddSingleton(options)
            .AddTransient<BunyanDbContext>()
            .AddSingleton<IUserContext, UserSession>()
            .AddSingleton<IAuthorizer, Authorizer>()
            .AddSingleton<IPasswordHasher>(_ => new PasswordHasher())
            .AddTransient<ISetupService, SetupService>()
            .AddTransient<IAuthenticationService, AuthenticationService>()
            .AddTransient<IUserManagementService, UserManagementService>()
            .AddTransient<IRoleManagementService, RoleManagementService>()
            .AddTransient<IAuditLog, AuditLogService>()
            .AddTransient<IProjectService, ProjectService>()
            .AddTransient<ICertificateService, CertificateService>()
            .AddTransient<IFinanceMovementService, FinanceMovementService>()
            .AddTransient<IProjectReportService, ProjectReportService>()
            .AddTransient<IPurchaseService, PurchaseService>()
            .AddTransient<IStoreService, StoreService>()
            .AddTransient<IPaymentService, PaymentService>()
            .AddTransient<IExpenseService, ExpenseService>()
            .AddTransient<IEquipmentService, EquipmentService>()
            .AddTransient<IPayrollService, PayrollService>()
            .AddTransient<IChequeService, ChequeService>()
            .AddTransient<IFinancialReportService, FinancialReportService>()
            .AddTransient<IClosingService, ClosingService>()
            .AddTransient<ICompanyProfileService, CompanyProfileService>()
            .AddTransient<IBackupService, BackupService>()
            .AddTransient<IPartyService, PartyService>()
            .AddTransient<IAccountService, AccountService>()
            .AddTransient<IPartyOpeningService, PartyOpeningService>()
            .AddTransient<IBusinessCancellationService, BusinessCancellationService>()
            .AddTransient<IAttachmentService, AttachmentService>()
            .AddTransient<IApprovalService, ApprovalService>()
            .AddTransient<IPostingService, PostingService>()
            .AddTransient<ICancellationService, CancellationService>()
            .BuildServiceProvider();

    private void ShowStartupError(DatabaseStartupException failure)
    {
        var window = new StartupErrorWindow(failure);
        MainWindow = window;
        window.Show();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _services?.Dispose();
        base.OnExit(e);
    }
}
