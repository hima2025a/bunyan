using Bunyan.Domain;

namespace Bunyan.Application;

/// <summary>سطر في معاينة الرصيد الافتتاحي: الحساب وما سيُسجَّل عليه بالضبط.</summary>
public sealed record PartyOpeningLine(string AccountCode, string AccountName, long Debit, long Credit);

/// <summary>
/// معاينة قيد الرصيد الافتتاحي لطرف: تُعرض للمستخدم قبل الحفظ، وتُثبت أن القيد متوازن.
/// الرصيد موجب دائمًا؛ والاتجاه يحدده نوع الطرف (عميل: مدين / مقاول: دائن).
/// </summary>
public sealed record PartyOpeningPreview(
    Guid PartyId, string PartyCode, string PartyName, PartyKind Kind, DateOnly Date, long Amount,
    IReadOnlyList<PartyOpeningLine> Lines, long TotalDebit, long TotalCredit, string Summary);

public sealed record PostPartyOpeningRequest(
    Guid PartyId, long Amount, DateOnly Date, Guid CounterAccountId, string? Notes = null);

public interface IPartyOpeningService
{
    /// <summary>يعرض القيد الذي سيُسجَّل بلا أي حفظ.</summary>
    Task<PartyOpeningPreview> PreviewAsync(PostPartyOpeningRequest request, CancellationToken ct = default);

    /// <summary>يرحّل قيد الرصيد الافتتاحي (متوازن، مستقل، مسجّل في سجل التدقيق).</summary>
    Task<PartyOpeningPreview> PostAsync(PostPartyOpeningRequest request, Guid operationId, CancellationToken ct = default);
}
