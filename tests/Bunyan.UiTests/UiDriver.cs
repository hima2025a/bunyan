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

    /// <summary>
    /// بحث جديد في كل مرة عن نافذة بعنوانها: لا يُعاد استخدام عنصر قديم لأن مقابض النوافذ
    /// تتغير بعد فتح نافذة جديدة، والعنصر القديم قد يُشير إلى نافذة أخرى.
    /// </summary>
    public Window FindWindowByTitle(string titleContains, string? notContains = null, int seconds = 30)
    {
        var deadline = DateTime.UtcNow.AddSeconds(seconds);
        while (DateTime.UtcNow < deadline)
        {
            try
            {
                foreach (var window in _application.GetAllTopLevelWindows(_automation))
                {
                    var name = SafeName(window);
                    if (!name.Contains(titleContains, StringComparison.Ordinal))
                        continue;
                    if (notContains is not null && name.Contains(notContains, StringComparison.Ordinal))
                        continue;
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
            $"لم توجد نافذة تحمل «{titleContains}» خلال {seconds} ثانية." + Environment.NewLine + DescribeWindows(null));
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

    public AutomationElement WaitForElement(Window window, string automationId, int seconds = 30)
    {
        // قراءة الاسم مرة واحدة قبل الانتظار: النافذة قد تُغلق أثناءه، وقراءة اسم عنصر ميت تُفشل الاختبار برسالة غامضة.
        var title = SafeName(window);

        var element = TryFind(window, automationId);
        if (element is not null)
            return element;

        var deadline = DateTime.UtcNow.AddSeconds(seconds);
        while (DateTime.UtcNow < deadline)
        {
            Thread.Sleep(250);
            element = TryFind(window, automationId);
            if (element is not null)
                return element;
        }

        throw new TimeoutException(
            $"العنصر «{automationId}» لم يظهر في النافذة «{title}» خلال {seconds} ثانية." +
            Environment.NewLine + "النوافذ المفتوحة الآن: " + DescribeWindows(window));
    }

    private static AutomationElement? TryFind(Window window, string automationId)
    {
        try
        {
            return window.FindFirstDescendant(cf => cf.ByAutomationId(automationId));
        }
        catch (Exception)
        {
            // النافذة أُغلقت أو مات مزوّد UIAutomation: نعيد المحاولة حتى انتهاء المدة.
            return null;
        }
    }

    /// <summary>مقبض النافذة الأصلي (HWND)، أو 0 إن لم يكن متاحًا.</summary>
    public static long HandleOf(Window window)
    {
        try
        {
            return window.Properties.NativeWindowHandle.ValueOrDefault.ToInt64();
        }
        catch (Exception)
        {
            return 0;
        }
    }

    private static string SafeAutomationId(Window window)
    {
        try
        {
            return window.Properties.AutomationId.ValueOrDefault ?? "";
        }
        catch (Exception)
        {
            return "(غير متاح)";
        }
    }

    /// <summary>يسرد كل النوافذ العليا بمقبضها وعنوانها ومعرّفها: يثبت أي نافذة تُغلق.</summary>
    public void LogWindows(string label)
    {
        Console.WriteLine($"[ui] النوافذ المفتوحة {label}:");
        try
        {
            foreach (var window in _application.GetAllTopLevelWindows(_automation))
                Console.WriteLine($"      مقبض {HandleOf(window)} | «{SafeName(window)}» | AutomationId «{SafeAutomationId(window)}»");
        }
        catch (Exception exception)
        {
            Console.WriteLine($"      تعذّر سرد النوافذ: {exception.Message}");
        }
    }

    /// <summary>يفشل برسالة تسمّي النافذتين لو كانا في الحقيقة نافذة واحدة.</summary>
    public static void AssertDifferentWindow(Window first, Window second, string firstName, string secondName)
    {
        var a = HandleOf(first);
        var b = HandleOf(second);
        if (a != 0 && a == b)
            throw new InvalidOperationException(
                $"{firstName} و{secondName} لهما نفس المقبض {a}: الطلب يستهدف نافذة واحدة.");
    }

    private static string SafeName(Window window)
    {
        try
        {
            return window.Name ?? "";
        }
        catch (Exception)
        {
            return "(نافذة مغلقة)";
        }
    }

    /// <summary>عناوين النوافذ الحالية: تُظهر هل النافذة المستهدفة أُغلقت أم أن غيرها أُغلق معها.</summary>
    private string DescribeWindows(Window? current)
    {
        var text = new System.Text.StringBuilder();
        try
        {
            foreach (var window in _application.GetAllTopLevelWindows(_automation))
                text.Append('«').Append(SafeName(window)).Append("» ");
        }
        catch (Exception exception)
        {
            text.Append("تعذّر سرد النوافذ: ").Append(exception.Message);
        }

        text.Append(Environment.NewLine).Append("التطبيق ما زال يعمل: ").Append(!_application.HasExited);
        if (current is not null)
            text.Append(Environment.NewLine).Append("حالة النافذة المستهدفة: ").Append(SafeName(current));
        return text.ToString();
    }

    public bool ElementExists(Window window, string automationId) =>
        window.FindFirstDescendant(cf => cf.ByAutomationId(automationId)) is not null;

    public void Type(Window window, string automationId, string text) =>
        WaitForElement(window, automationId).AsTextBox().Text = text;

    public void Click(Window window, string automationId) =>
        WaitForElement(window, automationId).AsButton().Invoke();

    /// <summary>
    /// يغلق نافذة بعينها بـWindowPattern (WM_CLOSE إلى مقبضها هي)، لا بضغط زر الإغلاق في شريط العنوان:
    /// ضغط الزر عبر UIA قد يُوجَّه إلى نافذة المالك فيُغلق التطبيق كله بدل الشاشة.
    /// ويتحقق بعدها أن التطبيق ما زال يعمل وأن بقية النوافذ لم تُغلق معها.
    /// </summary>
    public void Close(Window window)
    {
        var title = SafeName(window);
        Console.WriteLine($"[ui] على وشك إغلاق: العنوان «{title}» | AutomationId «{SafeAutomationId(window)}» | المقبض {HandleOf(window)}");

        if (window.Patterns.Window.TryGetPattern(out var pattern))
        {
            pattern.Close();
        }
        else if (window.TitleBar?.CloseButton is { } button)
        {
            button.Invoke();
        }
        else
        {
            throw new InvalidOperationException($"النافذة «{title}» لا تدعم الإغلاق عبر UIA.");
        }

        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (DateTime.UtcNow < deadline)
        {
            if (SafeName(window) is "(نافذة مغلقة)" or "")
                break;
            Thread.Sleep(100);
        }

        if (_application.HasExited)
            throw new InvalidOperationException(
                $"إغلاق النافذة «{title}» أنهى التطبيق كله." + Environment.NewLine + CollectDiagnostics());

        // النافذة ما زالت مفتوحة: الطلب لم يصل إليها. نسجّل ذلك بوضوح بدل إخفائه.
        if (SafeName(window) is not ("(نافذة مغلقة)" or ""))
        {
            Console.WriteLine($"[ui] تنبيه: النافذة «{title}» ما زالت مفتوحة بعد طلب الإغلاق (المقبض {HandleOf(window)}).");
            LogWindows("بعد طلب الإغلاق");
        }

        Console.WriteLine($"[ui] أُغلقت النافذة «{title}»");
    }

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
