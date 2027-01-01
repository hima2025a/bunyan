using System.Windows;
using Bunyan.Infrastructure;

namespace Bunyan.Desktop;

/// <summary>يعرض فشل الإقلاع في صورة مفهومة: النوع، ثم السطر الأول، ثم التفصيل التقني.</summary>
public partial class StartupErrorWindow : Window
{
    private readonly DatabaseStartupException _failure;

    public StartupErrorWindow(DatabaseStartupException failure)
    {
        InitializeComponent();
        _failure = failure;

        KindText.Text = failure.Failure switch
        {
            DatabaseFailure.Configuration => "خطأ في الإعدادات",
            DatabaseFailure.Connection => "تعذّر الاتصال بقاعدة البيانات",
            DatabaseFailure.Migration => "فشل تطبيق الترقية",
            _ => "قاعدة البيانات غير مطابقة",
        };
        TitleText.Text = failure.Title;

        var inner = failure.InnerException is { } nested
            ? $"\n\nالاستثناء الداخلي: {nested.GetType().Name}\n{nested.Message}"
            : "";
        DetailBox.Text = $"{failure.Detail}{inner}";
    }

    private void OnCopyClick(object sender, RoutedEventArgs e)
    {
        try
        {
            Clipboard.SetText($"{KindText.Text}\n{TitleText.Text}\n\n{DetailBox.Text}");
        }
        catch (Exception)
        {
            // الحافظة قد تكون مشغولة بتطبيق آخر؛ لا نُفشل الإقلاع بسببها.
        }
    }

    private void OnCloseClick(object sender, RoutedEventArgs e) => Close();
}
