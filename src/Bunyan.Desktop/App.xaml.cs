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

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        HookCrashLogging();
        UiLog.Write("بدء التطبيق");

        try
        {
            var settings = ReadSettings().ResolveRelativeSqlitePath(AppContext.BaseDirectory);
            var options = BunyanDatabase.Options(settings);

            DatabaseStatus status;
            await using (var db = new BunyanDbContext(options))
                status = await DatabaseBootstrapper.InitializeAsync(db);

            _services = BuildServices(options);
            ShutdownMode = ShutdownMode.OnExplicitShutdown;

            var setup = _services.GetRequiredService<ISetupService>();
            if (!(await setup.GetStateAsync()).IsComplete)
            {
                var wizard = new SetupWizardWindow(setup);
                if (wizard.ShowDialog() != true)
                {
                    Shutdown();
                    return;
                }

                // إعادة الفحص بعد التجهيز حتى تُقرأ الأعداد الصحيحة.
                await using var refreshed = new BunyanDbContext(options);
                status = await DatabaseBootstrapper.VerifyAsync(refreshed);
            }

            await RunSessionLoopAsync(status, options);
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
    /// دورة الجلسة: تسجيل دخول ← الشاشة الرئيسية ← خروج يعود إلى تسجيل الدخول.
    /// الشاشة الرئيسية تُغلق عند الخروج، فلا تبقى شاشات محمية مفتوحة بعد انتهاء الجلسة.
    /// </summary>
    private async Task RunSessionLoopAsync(DatabaseStatus status, DbContextOptions<BunyanDbContext> options)
    {
        var services = _services!;
        var authentication = services.GetRequiredService<IAuthenticationService>();

        while (true)
        {
            var login = new LoginWindow(authentication);
            if (login.ShowDialog() != true)
            {
                Shutdown();
                return;
            }

            DatabaseStatus current;
            await using (var db = new BunyanDbContext(options))
                current = await DatabaseBootstrapper.VerifyAsync(db);

            UiLog.Write("فتح الشاشة الرئيسية");
            var window = new MainWindow(current, services);
            MainWindow = window;
            window.ShowDialog();
            UiLog.Write("أُغلقت الشاشة الرئيسية");

            if (!window.SignOutRequested)
            {
                Shutdown();
                return;
            }
        }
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
