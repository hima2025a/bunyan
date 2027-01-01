namespace Bunyan.Infrastructure;

/// <summary>
/// عمر الجلسة: حد أقصى مطلق من لحظة الدخول، وحد خمول من آخر نشاط، وتجديد انزلاقي للكوكي.
/// القيم الافتراضية: ١٢ ساعة كحد أقصى، ٦٠ دقيقة خمول، تجديد الكوكي بعد ٥ دقائق نشاط.
/// </summary>
public sealed record SessionLifetime(TimeSpan Absolute, TimeSpan Idle, TimeSpan RenewAfter)
{
    public static SessionLifetime Default { get; } =
        new(TimeSpan.FromHours(12), TimeSpan.FromMinutes(60), TimeSpan.FromMinutes(5));

    /// <summary>جلسة منتهية إذا تجاوزت الحد المطلق أو حد الخمول.</summary>
    public bool IsExpired(DateTime issuedAtUtc, DateTime lastSeenUtc, DateTime nowUtc) =>
        nowUtc - issuedAtUtc >= Absolute || nowUtc - lastSeenUtc >= Idle;

    /// <summary>يُعاد كتابة الكوكي فقط بعد فترة نشاط، لا في كل طلب.</summary>
    public bool ShouldRenew(DateTime lastSeenUtc, DateTime nowUtc) => nowUtc - lastSeenUtc >= RenewAfter;
}
