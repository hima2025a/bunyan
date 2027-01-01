using System.Diagnostics;
using FlaUI.Core;
using FlaUI.Core.AutomationElements;
using Application = FlaUI.Core.Application;
using FlaUI.UIA3;

namespace Bunyan.UiTests;

/// <summary>
/// يشغّل تطبيق BUNYAN على قاعدة SQLite مؤقتة فارغة، ويقود واجهته عبر UIAutomation.
/// كل خطوة تنتظر ظهور العنصر بحد زمني واضح، وفشل الانتظار يعني أن الخطوة لم تحدث فعلًا.
/// </summary>
public sealed class UiDriver : IDisposable
{
    private static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(30);

    private readonly FlaUI.Core.Application _application;
    private readonly UIA3Automation _automation = new();

    public UiDriver(string databasePath)
    {
        // على Windows ينتج المشروع Bunyan.Desktop.exe؛ الاسم بلا امتداد يبقى احتياطًا.
        var exe = new[] { "Bunyan.Desktop.exe", "Bunyan.Desktop" }
            .Select(name => Path.Combine(AppContext.BaseDirectory, name))
            .FirstOrDefault(File.Exists)
            ?? throw new FileNotFoundException(
                $"لم يُعثر على التطبيق بجانب الاختبار في {AppContext.BaseDirectory}");

        var startInfo = new ProcessStartInfo(exe)
        {
            UseShellExecute = false,
            WorkingDirectory = Path.GetDirectoryName(exe)!,
        };
        startInfo.Environment["BUNYAN_PROVIDER"] = "Sqlite";
        startInfo.Environment["BUNYAN_CONNECTION"] = $"Data Source={databasePath};Foreign Keys=True";

        _application = FlaUI.Core.Application.Launch(startInfo);
    }

    /// <summary>نافذة تطابق عنوانها أو تحتوي عنصرًا بمعرّف معيّن، أيهما ظهر أولًا.</summary>
    public Window WaitForWindowOrElement(string titleContains, string automationId, int seconds = 30)
    {
        var deadline = DateTime.UtcNow.AddSeconds(seconds);
        while (DateTime.UtcNow < deadline)
        {
            try
            {
                foreach (var window in _application.GetAllTopLevelWindows(_automation))
                {
                    if (window.Name?.Contains(titleContains, StringComparison.Ordinal) == true)
                        return window;
                    if (window.FindFirstDescendant(cf => cf.ByAutomationId(automationId)) is not null)
                        return window;
                }
            }
            catch (Exception)
            {
                // إعادة المحاولة حتى انتهاء المدة.
            }

            Thread.Sleep(300);
        }

        throw new TimeoutException(
            $"لم تظهر نافذة «{titleContains}» ولا العنصر «{automationId}» خلال {seconds} ثانية." +
            Environment.NewLine + CollectDiagnostics());
    }

    /// <summary>ملفات تشخيصية تُرفع مع نتائج CI: صورة الشاشة وسجل التطبيق.</summary>
    public string CollectDiagnostics()
    {
        var text = new System.Text.StringBuilder();
        try
        {
            text.AppendLine($"التطبيق ما زال يعمل: {!_application.HasExited}");
            var log = Path.Combine(AppContext.BaseDirectory, "bunyan-ui.log");
            if (File.Exists(log))
            {
                text.AppendLine("--- سجل التطبيق ---");
                text.AppendLine(File.ReadAllText(log));
            }

            var artifacts = Environment.GetEnvironmentVariable("BUNYAN_UI_ARTIFACTS");
            if (!string.IsNullOrWhiteSpace(artifacts) && Directory.Exists(artifacts))
            {
                var image = Path.Combine(artifacts, $"ui-failure-{DateTime.Now:HHmmss}.png");
                FlaUI.Core.Capturing.Capture.Screen().ToFile(image);
                text.AppendLine($"صورة الشاشة: {image}");
                if (File.Exists(log))
                    File.Copy(log, Path.Combine(artifacts, "bunyan-ui.log"), overwrite: true);
            }
        }
        catch (Exception exception)
        {
            text.AppendLine($"تعذّر جمع التشخيص: {exception.Message}");
        }

        return text.ToString();
    }

    public Window WaitForWindow(string titleContains, int seconds = 30)
    {
        var deadline = DateTime.UtcNow.AddSeconds(seconds);
        Exception? last = null;

        while (DateTime.UtcNow < deadline)
        {
            try
            {
                var window = _application.GetAllTopLevelWindows(_automation)
                    .FirstOrDefault(w => w.Name?.Contains(titleContains, StringComparison.Ordinal) == true);
                if (window is not null)
                    return window;
            }
            catch (Exception exception)
            {
                last = exception;
            }

            Thread.Sleep(300);
        }

        throw new TimeoutException($"لم تظهر نافذة تحمل «{titleContains}» خلال {seconds} ثانية." +
                                   (last is null ? "" : $" آخر خطأ: {last.Message}"));
    }

    public static AutomationElement WaitForElement(Window window, string automationId, int seconds = 30)
    {
        var element = window.FindFirstDescendant(cf => cf.ByAutomationId(automationId));
        if (element is not null)
            return element;

        var deadline = DateTime.UtcNow.AddSeconds(seconds);
        while (DateTime.UtcNow < deadline)
        {
            Thread.Sleep(250);
            element = window.FindFirstDescendant(cf => cf.ByAutomationId(automationId));
            if (element is not null)
                return element;
        }

        throw new TimeoutException($"العنصر «{automationId}» لم يظهر في النافذة «{window.Name}».");
    }

    public static bool ElementExists(Window window, string automationId) =>
        window.FindFirstDescendant(cf => cf.ByAutomationId(automationId)) is not null;

    public static void Type(Window window, string automationId, string text) =>
        WaitForElement(window, automationId).AsTextBox().Text = text;

    public static void Click(Window window, string automationId) =>
        WaitForElement(window, automationId).AsButton().Invoke();

    public static void Close(Window window) => window.Close();

    public void Dispose()
    {
        try
        {
            if (!_application.HasExited)
                _application.Close();
        }
        catch (Exception)
        {
            // التطبيق قد يكون أغلق نفسه بالفعل.
        }
        finally
        {
            _application.Dispose();
            _automation.Dispose();
        }
    }
}
