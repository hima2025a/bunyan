using Bunyan.Application;
using Bunyan.Domain;
using Microsoft.EntityFrameworkCore;

namespace Bunyan.Infrastructure;

/// <summary>إدارة دليل الحسابات: كود فريد لكل شركة، وتعديل الاسم وإيقاف الترحيل، بلا حذف.</summary>
public sealed class AccountService(BunyanDbContext db, IUserContext session, IAuthorizer authorizer, IAuditLog audit)
    : IAccountService
{
    private Guid CompanyId => session.CompanyId
        ?? throw new BunyanException(BunyanError.NotAuthenticated, "لا توجد شركة في الجلسة.");

    public async Task<IReadOnlyList<AccountView>> ListAsync(CancellationToken ct = default)
    {
        authorizer.Ensure(Permission.ViewAccounting);

        return await db.Accounts.AsNoTracking()
            .Where(a => a.CompanyId == CompanyId)
            .OrderBy(a => a.Code)
            .Select(a => new AccountView(a.Id, a.Code, a.Name, a.IsPostable))
            .ToListAsync(ct);
    }

    public async Task<AccountView> CreateAsync(SaveAccountRequest request, CancellationToken ct = default)
    {
        authorizer.Ensure(Permission.ManageMasterData);
        var (code, name) = Validate(request);

        if (await db.Accounts.AnyAsync(a => a.CompanyId == CompanyId && a.Code == code, ct))
            throw new BunyanException(BunyanError.InvalidRequest, "يوجد حساب بنفس الكود.");

        var account = new Account
        {
            CompanyId = CompanyId, Code = code, Name = name, IsPostable = request.IsPostable,
        };

        db.Accounts.Add(account);
        await db.SaveChangesAsync(ct);
        await audit.RecordAsync(new AuditEvent(AuditAction.AccountCreated, "Account", account.Id,
            $"{account.Code} — {account.Name}"), ct);

        return new AccountView(account.Id, account.Code, account.Name, account.IsPostable);
    }

    public async Task<AccountView> UpdateAsync(Guid accountId, SaveAccountRequest request, CancellationToken ct = default)
    {
        authorizer.Ensure(Permission.ManageMasterData);
        var (code, name) = Validate(request);

        var account = await db.Accounts.SingleOrDefaultAsync(a => a.CompanyId == CompanyId && a.Id == accountId, ct)
            ?? throw new BunyanException(BunyanError.NotFound, "الحساب غير موجود.");

        if (await db.Accounts.AnyAsync(a => a.CompanyId == CompanyId && a.Code == code && a.Id != accountId, ct))
            throw new BunyanException(BunyanError.InvalidRequest, "يوجد حساب بنفس الكود.");

        account.Code = code;
        account.Name = name;
        account.IsPostable = request.IsPostable;

        await db.SaveChangesAsync(ct);
        await audit.RecordAsync(new AuditEvent(AuditAction.AccountUpdated, "Account", account.Id,
            $"{account.Code} — {account.Name}{(account.IsPostable ? "" : " (غير قابل للترحيل)")}"), ct);

        return new AccountView(account.Id, account.Code, account.Name, account.IsPostable);
    }

    private static (string Code, string Name) Validate(SaveAccountRequest request)
    {
        var code = (request.Code ?? "").Trim();
        var name = (request.Name ?? "").Trim();

        if (code.Length == 0)
            throw new BunyanException(BunyanError.InvalidRequest, "كود الحساب مطلوب.");
        if (code.Length > 16 || !code.All(char.IsDigit))
            throw new BunyanException(BunyanError.InvalidRequest, "كود الحساب أرقام فقط، بحد أقصى ١٦ رقمًا.");
        if (name.Length == 0)
            throw new BunyanException(BunyanError.InvalidRequest, "اسم الحساب مطلوب.");
        if (name.Length > 128)
            throw new BunyanException(BunyanError.InvalidRequest, "اسم الحساب أطول من المسموح.");

        return (code, name);
    }
}
