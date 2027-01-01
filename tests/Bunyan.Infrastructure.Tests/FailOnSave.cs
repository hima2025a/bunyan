using Microsoft.EntityFrameworkCore.Diagnostics;

namespace Bunyan.Infrastructure.Tests;

/// <summary>
/// يُفشل الحفظ رقم N بعد التسليح، لمحاكاة خطأ في منتصف معاملة.
/// الفشل يقع قبل تنفيذ الأمر، فما حُفظ قبله داخل المعاملة يبقى داخل المعاملة.
/// </summary>
public sealed class FailOnSave : SaveChangesInterceptor
{
    private int? _countdown;

    public void FailOnSaveNumber(int n) => _countdown = n;

    public override ValueTask<InterceptionResult<int>> SavingChangesAsync(
        DbContextEventData eventData, InterceptionResult<int> result, CancellationToken ct = default)
    {
        if (_countdown is { } left)
        {
            if (left <= 1)
            {
                _countdown = null;
                throw new InvalidOperationException("فشل مُحاكى في منتصف العملية.");
            }

            _countdown = left - 1;
        }

        return base.SavingChangesAsync(eventData, result, ct);
    }
}
