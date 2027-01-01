using System.IO;

namespace Bunyan.Desktop;

/// <summary>
/// سجل بسيط بجانب التطبيق: يسجّل خطوات الإقلاع والأخطاء غير المعالجة،
/// حتى يمكن تشخيص فشل الواجهة من ملف بدل تخمينه.
/// </summary>
internal static class UiLog
{
    private static readonly object Gate = new();

    public static string FilePath { get; } = ResolvePath();

    public static void Write(string message)
    {
        try
        {
            lock (Gate)
                File.AppendAllText(FilePath, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} {message}{Environment.NewLine}");
        }
        catch (IOException)
        {
            // السجل ليس أهم من التطبيق.
        }
        catch (UnauthorizedAccessException)
        {
            // مجلد غير قابل للكتابة.
        }
    }

    public static void Write(string message, Exception exception) =>
        Write($"{message}: {exception.GetType().Name}: {exception.Message}{Environment.NewLine}{exception}");

    private static string ResolvePath()
    {
        var nextToApp = Path.Combine(AppContext.BaseDirectory, "bunyan-ui.log");
        try
        {
            File.AppendAllText(nextToApp, "");
            return nextToApp;
        }
        catch (Exception)
        {
            return Path.Combine(Path.GetTempPath(), "bunyan-ui.log");
        }
    }
}
