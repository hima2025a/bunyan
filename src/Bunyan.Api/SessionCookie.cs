using System.Text.Json;
using Bunyan.Application;
using Bunyan.Infrastructure;
using Microsoft.AspNetCore.DataProtection;

namespace Bunyan.Api;

/// <summary>
/// كوكي الجلسة: القيم التي أنتجها AuthenticationService تُحفظ موقّعة، وتُقرأ في كل طلب
/// لبناء IUserContext. لا توجد مصادقة ثانية ولا كلمات مرور في الكوكي.
/// </summary>
public sealed record SessionPayload(Guid UserId, Guid CompanyId, int Permissions, string DisplayName);

/// <summary>
/// محتوى الكوكي كاملًا: هوية الجلسة + بصمة الأمان وقت الدخول + وقت الإصدار + آخر نشاط.
/// البصمة تُقارن بالقاعدة في كل طلب، فتعطيل المستخدم أو تغيير كلمة مروره أو دوره يُبطل الكوكي.
/// </summary>
public sealed record SessionTicket(
    Guid UserId, Guid CompanyId, int Permissions, string DisplayName,
    DateTime IssuedAtUtc, DateTime LastSeenUtc, Guid SecurityStamp = default);

public sealed class SessionCookie(IDataProtectionProvider provider, SessionLifetime lifetime)
{
    public const string CookieName = "bunyan_session";
    public const string ExpiredItemKey = "Bunyan.SessionExpired";
    private readonly IDataProtector _protector = provider.CreateProtector("Bunyan.Session.v1");

    public void Write(HttpContext context, AuthResult auth, DateTime? nowUtc = null)
    {
        if (auth.UserId is not { } userId || auth.CompanyId is not { } companyId)
            throw new InvalidOperationException("نتيجة دخول ناجحة بلا مستخدم أو شركة.");

        var now = nowUtc ?? DateTime.UtcNow;
        Write(context, new SessionTicket(userId, companyId, (int)auth.Permissions, auth.DisplayName, now, now,
            auth.SecurityStamp));
    }

    public void Write(HttpContext context, SessionTicket ticket)
    {
        var json = JsonSerializer.SerializeToUtf8Bytes(ticket);
        var value = _protector.Protect(Convert.ToBase64String(json));

        context.Response.Cookies.Append(CookieName, value, new CookieOptions
        {
            HttpOnly = true,
            SameSite = SameSiteMode.Lax,
            IsEssential = true,
            Path = "/",
            Secure = context.Request.IsHttps,
            // حد أقصى مطلق في المتصفح نفسه، فلا تبقى الكوكي بعد انتهاء عمرها.
            Expires = new DateTimeOffset(ticket.IssuedAtUtc, TimeSpan.Zero).Add(lifetime.Absolute),
        });
    }

    public void Clear(HttpContext context) => context.Response.Cookies.Delete(CookieName);

    /// <summary>
    /// يقرأ الكوكي ويتحقق من عمرها. الكوكي المنتهية تُمسح وتُعلَّم في الطلب
    /// (<see cref="ExpiredItemKey"/>) ليُخبر المستخدم بأن الجلسة انتهت لا أن البيانات خطأ.
    /// </summary>
    public bool TryRead(HttpContext context, out SessionTicket? ticket, DateTime? nowUtc = null)
    {
        ticket = null;
        if (!context.Request.Cookies.TryGetValue(CookieName, out var value) || string.IsNullOrEmpty(value))
            return false;

        SessionTicket? parsed;
        try
        {
            var json = _protector.Unprotect(value);
            parsed = JsonSerializer.Deserialize<SessionTicket>(Convert.FromBase64String(json));
        }
        catch (Exception)
        {
            // كوكي قديم أو معدَّل: يُعامل كغير مسجّل دخول.
            return false;
        }

        if (parsed is null)
            return false;

        var now = nowUtc ?? DateTime.UtcNow;
        if (lifetime.IsExpired(parsed.IssuedAtUtc, parsed.LastSeenUtc, now))
        {
            Clear(context);
            context.Items[ExpiredItemKey] = true;
            return false;
        }

        ticket = parsed;
        return true;
    }

    /// <summary>تجديد انزلاقي: تحديث آخر نشاط وإعادة كتابة الكوكي عند الحاجة.</summary>
    public void Touch(HttpContext context, SessionTicket ticket, DateTime? nowUtc = null, bool force = false)
    {
        var now = nowUtc ?? DateTime.UtcNow;
        if (!force && !lifetime.ShouldRenew(ticket.LastSeenUtc, now))
            return;

        Write(context, ticket with { LastSeenUtc = now });
    }
}
