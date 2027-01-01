using System.Globalization;
using System.Windows;
using Bunyan.Application;
using Bunyan.Domain;

namespace Bunyan.Desktop;

/// <summary>المشروعات: المشروع هو مركز النظام، وكل أمر يمر عبر IProjectService الذي يفرض الصلاحية.</summary>
public partial class ProjectsWindow : Window
{
    private readonly IProjectService _projects;

    public ProjectsWindow(IProjectService projects)
    {
        InitializeComponent();
        _projects = projects;
        Loaded += async (_, _) => await ReloadAsync();
        Closed += (_, _) => UiLog.Write("أُغلقت نافذة ProjectsWindow");
    }

    private async Task ReloadAsync()
    {
        try
        {
            ProjectsGrid.ItemsSource = await _projects.ListAsync();
        }
        catch (BunyanException failure)
        {
            MessageText.Text = failure.Message;
        }
        catch (Exception exception)
        {
            UiLog.Write("فشل تحميل المشروعات", exception);
            MessageText.Text = "تعذّر تحميل البيانات: " + exception.Message;
        }
    }

    private ProjectSummary? Selected => ProjectsGrid.SelectedItem as ProjectSummary;

    private async void OnCreateClick(object sender, RoutedEventArgs e)
    {
        if (!long.TryParse(ValueBox.Text.Trim(), NumberStyles.Number, CultureInfo.InvariantCulture, out var value))
        {
            MessageText.Text = "قيمة العقد يجب أن تكون رقمًا صحيحًا بالوحدة الصغرى (مثال: 1200000000).";
            return;
        }

        if (!TryDate(StartBox.Text, out var start))
            return;

        await RunAsync(async () =>
        {
            await _projects.CreateAsync(new CreateProjectRequest(
                CodeBox.Text, NameBox.Text, ClientBox.Text, ContractBox.Text,
                null, value, start, null, null));
            CodeBox.Clear();
            NameBox.Clear();
            ClientBox.Clear();
            ContractBox.Clear();
            ValueBox.Clear();
            StartBox.Clear();
        });
    }

    private void OnStartClick(object sender, RoutedEventArgs e) => Move(ProjectStatus.Running);

    private void OnSuspendClick(object sender, RoutedEventArgs e) => Move(ProjectStatus.Suspended);

    private void OnCloseClick(object sender, RoutedEventArgs e) => Move(ProjectStatus.Closed);

    private void Move(ProjectStatus status)
    {
        if (Selected is not { } project)
        {
            MessageText.Text = "اختر مشروعًا أولًا.";
            return;
        }

        _ = RunAsync(() => _projects.SetStatusAsync(project.Id, status));
    }

    private void OnRefreshClick(object sender, RoutedEventArgs e) => _ = ReloadAsync();

    private bool TryDate(string text, out DateOnly? date)
    {
        date = null;
        if (string.IsNullOrWhiteSpace(text))
            return true;

        if (DateOnly.TryParseExact(text.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed))
        {
            date = parsed;
            return true;
        }

        MessageText.Text = "التاريخ بصيغة سنة-شهر-يوم، مثال 2027-02-01.";
        return false;
    }

    private async Task RunAsync(Func<Task> action)
    {
        try
        {
            await action();
            MessageText.Text = "";
            await ReloadAsync();
        }
        catch (BunyanException failure)
        {
            MessageText.Text = failure.Message;
        }
        catch (Exception exception)
        {
            UiLog.Write("فشل تنفيذ أمر على المشروعات", exception);
            MessageText.Text = "تعذّر تنفيذ الأمر: " + exception.Message;
        }
    }
}
