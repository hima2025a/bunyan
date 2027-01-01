using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using FlaUI.Core;
using FlaUI.Core.AutomationElements;
using FlaUI.UIA3;

namespace Bunyan.UiTests;

/// <summary>نافذة عليا بمقبض Win32 الخاص بها: المقبض هو المرجع، لا شجرة UIAutomation.</summary>
public sealed class UiWindow(IntPtr handle, string title, Window element)
{
    public IntPtr Handle { get; } = handle;
    public string Title { get; } = title;
    public Window Element { get; } = element;

    public override string ToString() => $"«{Title}» (مقبض {Handle.ToInt64()})";
}

/// <summary>
/// يشغّل تطبيق BUNYAN على قاعدة SQLite مؤقتة فارغة، ويقود واجهته عبر UIAutomation.
/// النوافذ تُبحث بمقبض Win32 (EnumWindows) لأن UIAutomation تسرد النافذة المملوكة داخل شجرة مالكها،
/// فتظهر نافذة الإدارة كأنها نافذة المالك. EnumWindows يرى كل نافذة عليا حقيقية.
/// </summary>
public sealed class UiDriver : IDisposable
{
    private const uint WmClose = 0x0010;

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

    // ---------- Win32: سرد النوافذ العليا الحقيقية ----------

    private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool EnumWindows(EnumWindowsProc callback, IntPtr lParam);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowTextW(IntPtr hWnd, StringBuilder text, int maxCount);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint processId);

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool IsWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool PostMessageW(IntPtr hWnd, uint message, IntPtr wParam, IntPtr lParam);

    private static string TitleOf(IntPtr handle)
    {
        var buffer = new StringBuilder(512);
        return GetWindowTextW(handle, buffer, buffer.Capacity) > 0 ? buffer.ToString() : "";
    }

    /// <summary>كل نوافذ العملية العليا: النوافذ المملوكة نوافذ عليا حقيقية ويراها EnumWindows.</summary>
    public List<(IntPtr Handle, string Title)> ListWindows()
    {
        var result = new List<(IntPtr, string)>();
        var processId = (uint)_application.ProcessId;

        EnumWindows((handle, _) =>
        {
            GetWindowThreadProcessId(handle, out var owner);
            if (owner != processId || !IsWindowVisible(handle))
                return true;

            result.Add((handle, TitleOf(handle)));
            return true;
        }, IntPtr.Zero);

        return result;
    }

    /// <summary>
    /// بحث جديد في كل نداء عن نافذة بعنوانها، بمقبضها هي. لا يُعاد استخدام عنصر قديم،
    /// ولا يُعتمد على شجرة UIAutomation في تحديد النافذة.
    /// </summary>
    public UiWindow FindWindow(string titleContains, string? notContains = null, int seconds = 30)
    {
        var deadline = DateTime.UtcNow.AddSeconds(seconds);
        while (DateTime.UtcNow < deadline)
        {
            foreach (var (handle, title) in ListWindows())
            {
                if (!title.Contains(titleContains, StringComparison.Ordinal))
                    continue;
                if (notContains is not null && title.Contains(notContains, StringComparison.Ordinal))
                    continue;

                var element = _automation.FromHandle(handle).AsWindow();
                return new UiWindow(handle, title, element);
            }

            Thread.Sleep(300);
        }

        throw new TimeoutException(
            $"لم توجد نافذة تحمل «{titleContains}» خلال {seconds} ثانية." + Environment.NewLine + DescribeWindows());
    }

    /// <summary>نافذة تطابق عنوانها أو تحتوي عنصرًا بمعرّف معيّن، أيهما ظهر أولًا.</summary>
    public Window WaitForWindowOrElement(string titleContains, string automationId, int seconds = 30)
    {
        var deadline = DateTime.UtcNow.AddSeconds(seconds);
        while (DateTime.UtcNow < deadline)
        {
            try
            {
                foreach (var (handle, title) in ListWindows())
                {
                    var window = _automation.FromHandle(handle).AsWindow();
                    if (title.Contains(titleContains, StringComparison.Ordinal))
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
            Environment.NewLine + DescribeWindows());
    }

    public Window WaitForWindow(string titleContains, int seconds = 30) =>
        FindWindow(titleContains, seconds: seconds).Element;

    /// <summary>ملفات تشخيصية تُرفع مع نتائج CI: صورة الشاشة وسجل التطبيق.</summary>
    public string CollectDiagnostics()
    {
        var text = new StringBuilder();
        try
        {
            text.AppendLine($"التطبيق ما زال يعمل: {!_application.HasExited}");
            text.AppendLine(DescribeWindows());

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

    public string DescribeWindows()
    {
        var text = new StringBuilder();
        text.AppendLine("النوافذ العليا للعملية:");
        foreach (var (handle, title) in ListWindows())
            text.AppendLine($"      مقبض {handle.ToInt64()} | «{title}»");
        return text.ToString();
    }

    public void LogWindows(string label)
    {
        Console.WriteLine($"[ui] النوافذ العليا {label}:");
        foreach (var (handle, title) in ListWindows())
            Console.WriteLine($"      مقبض {handle.ToInt64()} | «{title}»");
    }

    /// <summary>يفشل برسالة تسمّي النافذتين لو كان لهما المقبض نفسه.</summary>
    public static void AssertDifferentWindow(UiWindow first, UiWindow second, string firstName, string secondName)
    {
        if (first.Handle == second.Handle)
            throw new InvalidOperationException(
                $"{firstName} و{secondName} لهما نفس المقبض {first.Handle.ToInt64()}: الطلب يستهدف نافذة واحدة.");
    }

    public AutomationElement WaitForElement(Window window, string automationId, int seconds = 30)
    {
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
            Environment.NewLine + DescribeWindows());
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

    public bool ElementExists(Window window, string automationId) => TryFind(window, automationId) is not null;

    public void Type(Window window, string automationId, string text) =>
        WaitForElement(window, automationId).AsTextBox().Text = text;

    public void Click(Window window, string automationId) =>
        WaitForElement(window, automationId).AsButton().Invoke();

    /// <summary>
    /// يغلق نافذة بعينها بإرسال WM_CLOSE إلى مقبضها هي، ويتحقق أنها أُغلقت وأن التطبيق ما زال يعمل.
    /// لا يمر الإغلاق عبر شجرة UIAutomation ولا عبر زر شريط العنوان.
    /// </summary>
    public void Close(UiWindow window)
    {
        Console.WriteLine($"[ui] على وشك إغلاق: {window}");
        PostMessageW(window.Handle, WmClose, IntPtr.Zero, IntPtr.Zero);

        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (DateTime.UtcNow < deadline && IsWindow(window.Handle))
            Thread.Sleep(100);

        if (_application.HasExited)
            throw new InvalidOperationException(
                $"إغلاق النافذة {window} أنهى التطبيق كله." + Environment.NewLine + CollectDiagnostics());

        if (IsWindow(window.Handle))
            throw new InvalidOperationException(
                $"النافذة {window} ما زالت مفتوحة بعد طلب الإغلاق." + Environment.NewLine + CollectDiagnostics());

        Console.WriteLine($"[ui] أُغلقت النافذة {window}");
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
