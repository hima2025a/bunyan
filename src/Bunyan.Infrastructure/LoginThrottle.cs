using System.Collections.Concurrent;

namespace Bunyan.Infrastructure;

/// <summary>
/// تقييد محاولات الدخول الفاشلة لكل مصدر (IP) في نافذة زمنية، فوق قفل الحساب نفسه.
/// في الذاكرة داخل العملية: يكفي لجهاز واحد أو خدمة واحدة، ويُصفَّر بإعادة التشغيل.
/// المفاتيح القديمة تُنظَّف دوريًا، فلا تنمو الذاكرة بلا حدّ مع كل IP جديد.
/// </summary>
public sealed class LoginThrottle
{
    public const int MaxFailures = 20;
    public static readonly TimeSpan Window = TimeSpan.FromMinutes(10);

    /// <summary>حجم القاموس الذي يبدأ عنده التنظيف، فلا ينتظر حتى تمتلئ الذاكرة.</summary>
    public const int SweepThreshold = 512;

    private readonly ConcurrentDictionary<string, List<DateTime>> _failures = new(StringComparer.OrdinalIgnoreCase);
    private readonly object _sweep = new();
    private int _writes;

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

        SweepIfDue(nowUtc);
    }

    public void Reset(string key) => _failures.TryRemove(key, out _);

    /// <summary>عدد المفاتيح المحفوظة الآن (للفحص والاختبار).</summary>
    public int TrackedKeys => _failures.Count;

    /// <summary>يحذف كل مفتاح انتهت نافذته، فلا يبقى في الذاكرة أثر لعناوين لم تعد تحاول.</summary>
    public void Sweep(DateTime nowUtc)
    {
        foreach (var pair in _failures)
        {
            var expired = false;
            lock (pair.Value)
            {
                pair.Value.RemoveAll(t => nowUtc - t >= Window);
                expired = pair.Value.Count == 0;
            }

            if (expired)
                _failures.TryRemove(pair.Key, out _);
        }
    }

    private void SweepIfDue(DateTime nowUtc)
    {
        // التنظيف كل 64 كتابة، أو حين يتجاوز القاموس حده — بلا قفل على المسار السريع.
        var writes = Interlocked.Increment(ref _writes);
        if (writes % 64 != 0 && _failures.Count < SweepThreshold)
            return;

        lock (_sweep)
            Sweep(nowUtc);
    }
}
