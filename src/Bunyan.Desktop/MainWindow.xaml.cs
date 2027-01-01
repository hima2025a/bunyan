using System.Windows;
using Bunyan.Application;
using Bunyan.Domain;
using Bunyan.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Bunyan.Desktop;

public partial class MainWindow : Window
{
    private readonly IServiceProvider _services;

    /// <summary>صحيح لو أغلق المستخدم النافذة بتسجيل الخروج لا بإغلاق التطبيق.</summary>
    public bool SignOutRequested { get; private set; }

    public MainWindow(DatabaseStatus status, IServiceProvider services)
    {
        InitializeComponent();
        _services = services;

        // تشخيص: أي شيء يُغلق الشاشة الرئيسية يُكتب في السجل مع مسار النداء.
        Closing += (_, _) => UiLog.Write($"طلب إغلاق الشاشة الرئيسية (شاشات مفتوحة: {OwnedWindows.Count})" + Environment.NewLine + Environment.StackTrace);

        var user = services.GetRequiredService<IUserContext>();
        ProjectsButton.Visibility = user.Has(Permission.ManageMasterData) || user.Has(Permission.ViewAccounting)
            ? Visibility.Visible : Visibility.Collapsed;
        UsersButton.Visibility = user.Has(Permission.ManageUsers) ? Visibility.Visible : Visibility.Collapsed;
        RolesButton.Visibility = UsersButton.Visibility;
        AuditButton.Visibility = user.Has(Permission.ViewAuditLog) ? Visibility.Visible : Visibility.Collapsed;
        FooterText.Text = $"المستخدم: {user.DisplayName} | المستندات: {status.Documents} | القيود: {status.JournalEntries}";

        Show(status);
    }

    private void Show(DatabaseStatus status)
    {
        ProviderText.Text = status.Provider;
        DatabaseText.Text = status.Database;
        MigrationsText.Text = status.AppliedMigrations.ToString();
        GuardsText.Text = $"{status.InstalledGuards.Count} مركّبة، {status.MissingGuards.Count} ناقصة";
        var user = _services.GetRequiredService<IUserContext>();
        FooterText.Text = $"المستخدم: {user.DisplayName} | المستندات: {status.Documents} | القيود: {status.JournalEntries}";
        StatusBox.Text = status.IsHealthy
            ? "القاعدة سليمة: كل الـMigrations مطبقة وكل الحمايات مركّبة."
            : $"مشاكل: migrations معلّقة ({status.PendingMigrations.Count})، حمايات ناقصة ({status.MissingGuards.Count}).";
    }

    private async void OnSignOutClick(object sender, RoutedEventArgs e)
    {
        await _services.GetRequiredService<IAuthenticationService>().SignOutAsync();

        // أي شاشة إدارة ما زالت مفتوحة تُغلق مع الجلسة، فلا تبقى بيانات معروضة بعد الخروج.
        foreach (Window owned in OwnedWindows)
            owned.Close();

        SignOutRequested = true;
        Close();
    }

    private void OnProjectsClick(object sender, RoutedEventArgs e) =>
        Open("ProjectsWindow", () => new ProjectsWindow(_services.GetRequiredService<IProjectService>()));

    private void OnUsersClick(object sender, RoutedEventArgs e) =>
        Open("UsersWindow", () => new UsersWindow(_services.GetRequiredService<IUserManagementService>()));

    private void OnRolesClick(object sender, RoutedEventArgs e) =>
        Open("RolesWindow", () => new RolesWindow(_services.GetRequiredService<IRoleManagementService>()));

    private void OnAuditClick(object sender, RoutedEventArgs e) =>
        Open("AuditLogWindow", () => new AuditLogWindow(_services.GetRequiredService<IAuditLog>()));

    /// <summary>
    /// يفتح شاشة إدارة. الإنشاء داخل try أيضًا: فشل بناء النافذة أو حلّ خدمة
    /// لا يجب أن يُسقط التطبيق كله، ويُسجَّل السبب في سجل الواجهة.
    /// </summary>
    private void Open(string name, Func<Window> factory)
    {
        try
        {
            UiLog.Write($"فتح نافذة {name}");
            var window = factory();
            window.Owner = this;
            // عرض غير حاجب: شاشة إدارة لا يجب أن تجمّد الشاشة الرئيسية،
            // وتُغلق تلقائيًا مع الشاشة الرئيسية عند الخروج.
            window.Show();
            UiLog.Write($"عُرضت نافذة {name}");
        }
        catch (Exception exception)
        {
            UiLog.Write($"فشل فتح نافذة {name}", exception);
            MessageBox.Show($"تعذّر فتح الشاشة:{Environment.NewLine}{exception.Message}",
                "BUNYAN", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private async void OnRefreshClick(object sender, RoutedEventArgs e)
    {
        try
        {
            var options = _services.GetRequiredService<DbContextOptions<BunyanDbContext>>();
            await using var db = new BunyanDbContext(options);
            Show(await DatabaseBootstrapper.VerifyAsync(db));
        }
        catch (DatabaseStartupException failure)
        {
            StatusBox.Text = $"{failure.Title}\n{failure.Detail}";
        }
        catch (Exception exception)
        {
            StatusBox.Text = DatabaseStartupException.FromUnexpected(exception).Detail;
        }
    }
}
