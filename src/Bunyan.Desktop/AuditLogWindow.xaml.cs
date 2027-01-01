using System.Globalization;
using System.Windows;
using Bunyan.Application;
using Bunyan.Domain;

namespace Bunyan.Desktop;

/// <summary>عرض سجل التدقيق بصلاحية ViewAuditLog فقط، وبفلاتر زمنية ونوع واسم مستخدم.</summary>
public partial class AuditLogWindow : Window
{
    private readonly IAuditLog _audit;

    public AuditLogWindow(IAuditLog audit)
    {
        InitializeComponent();
        _audit = audit;

        var actions = new List<object> { "الكل" };
        actions.AddRange(Enum.GetValues<AuditAction>().Cast<object>());
        ActionCombo.ItemsSource = actions;
        ActionCombo.SelectedIndex = 0;

        FromBox.Text = DateTime.UtcNow.AddDays(-7).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        ToBox.Text = DateTime.UtcNow.AddDays(1).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

        Loaded += async (_, _) => await SearchAsync();

        Closed += (_, _) => UiLog.Write("أُغلقت نافذة AuditLogWindow");
    }

    private async void OnSearchClick(object sender, RoutedEventArgs e) => await SearchAsync();

    private async Task SearchAsync()
    {
        try
        {
            var query = new AuditQuery(
                ParseDate(FromBox.Text),
                ParseDate(ToBox.Text)?.AddDays(1).AddTicks(-1),
                ActionCombo.SelectedItem is AuditAction action ? action : null,
                string.IsNullOrWhiteSpace(UserBox.Text) ? null : UserBox.Text,
                500);

            EntriesGrid.ItemsSource = await _audit.QueryAsync(query);
            MessageText.Text = "";
        }
        catch (BunyanException failure)
        {
            MessageText.Text = failure.Message;
        }
        catch (Exception exception)
        {
            MessageText.Text = "تعذّر قراءة السجل: " + exception.Message;
        }
    }

    private static DateTime? ParseDate(string? text) =>
        DateTime.TryParseExact(text?.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture,
            DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var value)
            ? value
            : null;
}
