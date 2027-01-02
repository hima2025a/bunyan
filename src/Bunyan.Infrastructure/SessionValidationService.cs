using Bunyan.Application;
using Bunyan.Domain;
using Microsoft.EntityFrameworkCore;

namespace Bunyan.Infrastructure;

/// <summary>
/// يتحقق من الجلسة القائمة أمام القاعدة في كل طلب:
/// المستخدم موجود ونشط، وبصمة الأمان في الكوكي هي نفسها في القاعدة، وغير مقفول،
/// والصلاحيات تُقرأ من دوره الحالي لا من الكوكي.
/// النتيجة: تعطيل مستخدم، أو تغيير كلمة مروره، أو تغيير دوره أو صلاحيات دوره،
/// يُبطل جلساته القائمة فورًا ولا يعمل بصلاحية قديمة.
/// </summary>
public sealed class SessionValidationService(BunyanDbContext db) : ISessionValidator
{
    public async Task<SessionCheck?> ValidateAsync(
        Guid userId, Guid companyId, Guid securityStamp, CancellationToken ct = default)
    {
        var user = await db.Users.AsNoTracking()
            .Include(u => u.Role)
            .SingleOrDefaultAsync(u => u.Id == userId && u.CompanyId == companyId, ct);

        if (user is null || !user.IsActive)
            return null;

        if (user.SecurityStamp != securityStamp)
            return null;

        if (user.LockoutEndUtc is { } lockedUntil && lockedUntil > DateTime.UtcNow)
            return null;

        return new SessionCheck(user.Id, user.CompanyId, user.Role?.Permissions ?? Permission.None,
            user.DisplayName, user.MustChangePassword);
    }

    /// <summary>
    /// الخروج يُبطل بصمة الأمان، فتنتهي كل جلسات هذا المستخدم على كل الأجهزة —
    /// نسخة مسروقة من الكوكي لا تعمل بعد خروجه.
    /// </summary>
    public Task RevokeAllAsync(Guid userId, CancellationToken ct = default)
    {
        var stamp = Guid.CreateVersion7();
        return db.Users
            .Where(u => u.Id == userId)
            .ExecuteUpdateAsync(s => s.SetProperty(u => u.SecurityStamp, stamp), ct);
    }
}
