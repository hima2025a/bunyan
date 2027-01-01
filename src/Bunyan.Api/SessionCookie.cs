using System.Text.Json;
using Bunyan.Application;
using Microsoft.AspNetCore.DataProtection;

namespace Bunyan.Api;

/// <summary>
/// كوكي الجلسة: القيم التي أنتجها AuthenticationService تُحفظ موقّعة، وتُقرأ في كل طلب
/// لبناء IUserContext. لا توجد مصادقة ثانية ولا كلمات مرور في الكوكي.
/// </summary>
public sealed record SessionPayload(Guid UserId, Guid CompanyId, int Permissions, string DisplayName);

public sealed class SessionCookie(IDataProtectionProvider provider)
{
    public const string CookieName = "bunyan_session";
    private readonly IDataProtector _protector = provider.CreateProtector("Bunyan.Session.v1");

    public void Write(HttpContext context, AuthResult auth)
    {
        if (auth.UserId is not { } userId || auth.CompanyId is not { } companyId)
            throw new InvalidOperationException("نتيجة دخول ناجحة بلا مستخدم أو شركة.");

        var json = JsonSerializer.SerializeToUtf8Bytes(new SessionPayload(userId, companyId, (int)auth.Permissions, auth.DisplayName));
        var value = _protector.Protect(Convert.ToBase64String(json));

        context.Response.Cookies.Append(CookieName, value, new CookieOptions
        {
            HttpOnly = true,
            SameSite = SameSiteMode.Lax,
            IsEssential = true,
            Path = "/",
            Secure = context.Request.IsHttps,
        });
    }

    public void Clear(HttpContext context) => context.Response.Cookies.Delete(CookieName);

    public bool TryRead(HttpContext context, out SessionPayload? payload)
    {
        payload = null;
        if (!context.Request.Cookies.TryGetValue(CookieName, out var value) || string.IsNullOrEmpty(value))
            return false;

        try
        {
            var json = _protector.Unprotect(value);
            payload = JsonSerializer.Deserialize<SessionPayload>(Convert.FromBase64String(json));
            return payload is not null;
        }
        catch (Exception)
        {
            // كوكي قديم أو معدَّل: يُعامل كغير مسجّل دخول.
            return false;
        }
    }
}
