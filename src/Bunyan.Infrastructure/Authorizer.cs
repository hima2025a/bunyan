using Bunyan.Application;
using Bunyan.Domain;

namespace Bunyan.Infrastructure;

/// <summary>فرض الصلاحية في طبقة Application قبل تنفيذ أي عملية.</summary>
public sealed class Authorizer(IUserContext user) : IAuthorizer
{
    public void Ensure(Permission permission)
    {
        if (!user.IsAuthenticated)
            throw new BunyanException(BunyanError.NotAuthenticated, "يجب تسجيل الدخول أولًا.");

        if (!user.Has(permission))
            throw new BunyanException(BunyanError.NotAuthorized, "لا تملك الصلاحية اللازمة لهذه العملية.");
    }
}
