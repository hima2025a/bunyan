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

        var user = services.GetRequiredService<IUserContext>();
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
        SignOutRequested = true;
        Close();
    }

    private void OnUsersClick(object sender, RoutedEventArgs e) => Open(new UsersWindow(
        _services.GetRequiredService<IUserManagementService>()));

    private void OnRolesClick(object sender, RoutedEventArgs e) => Open(new RolesWindow(
        _services.GetRequiredService<IRoleManagementService>()));

    private void OnAuditClick(object sender, RoutedEventArgs e) => Open(new AuditLogWindow(
        _services.GetRequiredService<IAuditLog>()));

    private void Open(Window window)
    {
        window.Owner = this;
        window.ShowDialog();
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
