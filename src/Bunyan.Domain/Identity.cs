namespace Bunyan.Domain;

/// <summary>صلاحيات النظام. تُخزَّن كأعلام (flags) في الدور.</summary>
[Flags]
public enum Permission
{
    None = 0,
    ViewAccounting = 1 << 0,
    PostDocuments = 1 << 1,
    CancelDocuments = 1 << 2,
    ManageMasterData = 1 << 3,
    ManageUsers = 1 << 4,
    ViewAuditLog = 1 << 5,
    /// <summary>اعتماد المستندات قبل الترحيل (فصل مهام اختياري).</summary>
    ApproveDocuments = 1 << 6,

    Administrator = ViewAccounting | PostDocuments | CancelDocuments | ManageMasterData | ManageUsers | ViewAuditLog
        | ApproveDocuments,
}

public sealed class Role : Entity
{
    public string Name { get; set; } = "";
    public Permission Permissions { get; set; }
    /// <summary>أدوار النظام لا تُحذف ولا تُعاد تسميتها.</summary>
    public bool IsSystem { get; set; }

    public static Role Administrator(Guid companyId) => new()
    {
        CompanyId = companyId, Name = "مدير النظام", Permissions = Permission.Administrator, IsSystem = true,
    };

    public static Role Accountant(Guid companyId) => new()
    {
        CompanyId = companyId, Name = "محاسب",
        Permissions = Permission.ViewAccounting | Permission.PostDocuments | Permission.CancelDocuments,
        IsSystem = true,
    };

    public static Role Viewer(Guid companyId) => new()
    {
        CompanyId = companyId, Name = "مطّلع", Permissions = Permission.ViewAccounting, IsSystem = true,
    };
}

public sealed class AppUser : Entity
{
    public string UserName { get; set; } = "";
    /// <summary>اسم المستخدم بحروف كبيرة للبحث والفهرس الفريد.</summary>
    public string NormalizedUserName { get; set; } = "";
    public string DisplayName { get; set; } = "";
    /// <summary>بصمة كلمة المرور بصيغة PBKDF2 مع ملح وإصدار الخوارزمية. لا تُخزَّن كلمة المرور نفسها.</summary>
    public string PasswordHash { get; set; } = "";
    /// <summary>يتغيّر مع كل تغيير لكلمة المرور، فيُبطل أي جلسة قديمة.</summary>
    public Guid SecurityStamp { get; set; }
    public bool IsActive { get; set; } = true;
    public bool MustChangePassword { get; set; }
    public int FailedAccessCount { get; set; }
    public DateTime? LockoutEndUtc { get; set; }
    public DateTime? LastSignInUtc { get; set; }
    public DateTime CreatedAtUtc { get; set; }
    public Guid RoleId { get; set; }
    public Role? Role { get; set; }

    public static string Normalize(string userName) => userName.Trim().ToUpperInvariant();
}

/// <summary>حالة التجهيز الأول. صف واحد (Id = 1) يجعل التجهيز قابلًا للاستكمال بعد انقطاع.</summary>
public sealed class Installation
{
    public const int SingletonKey = 1;

    public int Id { get; set; } = SingletonKey;
    public Guid? CompanyId { get; set; }
    public DateTime StartedAtUtc { get; set; }
    public DateTime? CompanyReadyAtUtc { get; set; }
    public DateTime? MasterDataReadyAtUtc { get; set; }
    public DateTime? AdministratorReadyAtUtc { get; set; }
    public DateTime? CompletedAtUtc { get; set; }

    public bool IsComplete => CompletedAtUtc is not null;
}

public static class PasswordPolicy
{
    public const int MinimumLength = 10;

    /// <summary>يعيد قائمة المشاكل؛ فارغة معناها كلمة مرور مقبولة.</summary>
    public static IReadOnlyList<string> Check(string? password, string? userName = null)
    {
        var problems = new List<string>();
        if (string.IsNullOrWhiteSpace(password))
        {
            problems.Add("كلمة المرور مطلوبة.");
            return problems;
        }

        if (password.Length < MinimumLength)
            problems.Add($"كلمة المرور يجب أن تكون {MinimumLength} حرفًا على الأقل.");
        if (!password.Any(char.IsLetter))
            problems.Add("كلمة المرور يجب أن تحتوي على حرف واحد على الأقل.");
        if (!password.Any(char.IsDigit))
            problems.Add("كلمة المرور يجب أن تحتوي على رقم واحد على الأقل.");
        if (userName is not null && password.Trim().Equals(userName.Trim(), StringComparison.OrdinalIgnoreCase))
            problems.Add("كلمة المرور لا تساوي اسم المستخدم.");

        return problems;
    }
}
