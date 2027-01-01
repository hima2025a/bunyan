using System.Windows;
using Bunyan.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Bunyan.Desktop;

public partial class MainWindow : Window
{
    private readonly IServiceProvider _services;

    public MainWindow(DatabaseStatus status, IServiceProvider services)
    {
        InitializeComponent();
        _services = services;
        Show(status);
    }

    private void Show(DatabaseStatus status)
    {
        ProviderText.Text = status.Provider;
        DatabaseText.Text = status.Database;
        MigrationsText.Text = status.AppliedMigrations.ToString();
        GuardsText.Text = $"{status.InstalledGuards.Count} مركّبة، {status.MissingGuards.Count} ناقصة";
        FooterText.Text = $"المستندات: {status.Documents} | القيود: {status.JournalEntries}";
        StatusBox.Text = status.IsHealthy
            ? "القاعدة سليمة: كل الـMigrations مطبقة وكل الحمايات مركّبة."
            : $"مشاكل: migrations معلّقة ({status.PendingMigrations.Count})، حمايات ناقصة ({status.MissingGuards.Count}).";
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
