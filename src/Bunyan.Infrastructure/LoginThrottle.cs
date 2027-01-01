using System.Collections.Concurrent;

namespace Bunyan.Infrastructure;

/// <summary>
/// تقييد محاولات الدخول الفاشلة لكل مصدر (IP) في نافذة زمنية، فوق قفل الحساب نفسه.
/// في الذاكرة داخل العملية: يكفي لجهاز واحد أو خدمة واحدة، ويُصفَّر بإعادة التشغيل.
/// </summary>
public sealed class LoginThrottle
{
    public const int MaxFailures = 20;
    public static readonly TimeSpan Window = TimeSpan.FromMinutes(10);

    private readonly ConcurrentDictionary<string, List<DateTime>> _failures = new(StringComparer.OrdinalIgnoreCase);

    public bool IsBlocked(string key, DateTime nowUtc) => Count(key, nowUtc) >= MaxFailures;

    public int Count(string key, DateTime nowUtc)
    {
        if (!_failures.TryGetValue(key, out var times))
            return 0;

        lock (times)
        {
            times.RemoveAll(t => nowUtc - t >= Window);
            return times.Count;
        }
    }

    public void RecordFailure(string key, DateTime nowUtc)
    {
        var times = _failures.GetOrAdd(key, _ => []);
        lock (times)
        {
            times.RemoveAll(t => nowUtc - t >= Window);
            times.Add(nowUtc);
        }
    }

    public void Reset(string key) => _failures.TryRemove(key, out _);
}
