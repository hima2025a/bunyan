using Bunyan.Domain;

namespace Bunyan.Application;

public sealed record PartyView(
    Guid Id, PartyKind Kind, string Code, string Name,
    string? Phone, string? TaxNumber, string? Address, bool IsActive);

public sealed record SavePartyRequest(
    PartyKind Kind, string Code, string Name, string? Phone, string? TaxNumber, string? Address);

/// <summary>سطر في كشف حساب طرف: تاريخ، مستند، مدين، دائن، والرصيد الجاري.</summary>
public sealed record PartyStatementLine(
    DateOnly Date, string Document, string Reference, long Debit, long Credit, long Balance);

/// <summary>
/// رصيد حساب من حسابات الطرف: مدين موجب ودائن سالب، والرصيد = مدين − دائن.
/// </summary>
public sealed record PartyAccountBalance(string Code, string Name, long Debit, long Credit, long Balance);

/// <summary>
/// كشف حساب عميل أو مقاول باطن. <see cref="Accounts"/> تكوين الموقف حسابًا حسابًا
/// (مدينون/دائنون، المحتجز، الدفعات المقدمة)، و<see cref="NetPosition"/> صافيها بالموجب المدين:
/// موجب = مستحق لنا على الطرف، سالب = مستحق للطرف علينا.
/// <see cref="Lines"/> حركة الحساب الأساسي وحدها (١٢١٠ للعميل و٢١١٠ للمقاول)،
/// و<see cref="ClosingBalance"/> رصيده هو.
/// </summary>
public sealed record PartyStatementView(
    Guid PartyId, PartyKind Kind, string Code, string Name,
    long ClosingBalance, IReadOnlyList<PartyStatementLine> Lines, string Note,
    IReadOnlyList<PartyAccountBalance> Accounts, long NetPosition);

public interface IPartyService
{
    Task<IReadOnlyList<PartyView>> ListAsync(PartyKind? kind = null, CancellationToken ct = default);
    Task<PartyView> CreateAsync(SavePartyRequest request, CancellationToken ct = default);
    Task<PartyView> UpdateAsync(Guid partyId, SavePartyRequest request, CancellationToken ct = default);
    Task<PartyView> SetActiveAsync(Guid partyId, bool active, CancellationToken ct = default);

    /// <summary>كشف حساب الطرف من المستندات المرحّلة، بالربط أولًا ثم بالاسم النصي.</summary>
    Task<PartyStatementView> StatementAsync(Guid partyId, CancellationToken ct = default);

    /// <summary>
    /// كشف بالاسم لجهة قد لا يكون لها سجل في الدليل. يستخدم نفس الحساب،
    /// فلا يختلف رقم ورقة الطباعة عن رقم الشاشة.
    /// </summary>
    Task<PartyStatementView> StatementForNameAsync(string partyName, CancellationToken ct = default);
}

/// <summary>نتيجة استيراد ملف: إما نجح كله، أو فشل بلا كتابة مع أسطر الأخطاء.</summary>
public sealed record ImportResult(int RowsRead, int Created, IReadOnlyList<string> Errors);

public interface IPartyImportExport
{
    /// <summary>يُصدّر دليل الأطراف كـCSV يفتحه Excel (UTF-8 مع BOM).</summary>
    Task<byte[]> ExportAsync(PartyKind? kind = null, CancellationToken ct = default);

    /// <summary>
    /// يستورد أطرافًا من CSV: يفحص **كل الصفوف أولًا**؛ أي صف غير صالح يرفض الملف كله بلا أي كتابة.
    /// الأعمدة: kind,code,name,phone,taxNumber,address — والعنوان صف أول يُتجاهل.
    /// </summary>
    Task<ImportResult> ImportAsync(Stream csv, CancellationToken ct = default);
}
