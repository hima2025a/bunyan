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

            var login = new LoginWindow(_services.GetRequiredService<IAuthenticationService>());
            if (login.ShowDialog() != true)
            {
                Shutdown();
                return;
            }

            var window = new MainWindow(status, _services);
            MainWindow = window;
            ShutdownMode = ShutdownMode.OnMainWindowClose;
            window.Show();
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
