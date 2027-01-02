using Microsoft.EntityFrameworkCore;

namespace Bunyan.Infrastructure;

/// <summary>
/// معاملة واحدة للعملية الواحدة: المستند التشغيلي وقيده وسطر التدقيق يُحفظون معًا أو لا يُحفظ أي منهم.
/// لو كانت هناك معاملة مفتوحة بالفعل (مثل ترحيل ينادي PostingService) تُستكمل داخلها بلا معاملة ثانية.
/// </summary>
public static class DbTransactions
{
    public static async Task<T> InTransactionAsync<T>(
        this BunyanDbContext db, Func<Task<T>> work, CancellationToken ct = default)
    {
        if (db.Database.CurrentTransaction is not null)
            return await work();

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        try
        {
            var result = await work();
            await transaction.CommitAsync(ct);
            return result;
        }
        catch
        {
            try
            {
                await transaction.RollbackAsync(CancellationToken.None);
            }
            catch (Exception)
            {
                // الاتصال انقطع أثناء الفشل: القاعدة نفسها لم تُثبَّت المعاملة، فالتراجع مضمون من طرفها.
            }

            db.ChangeTracker.Clear();
            throw;
        }
    }

    public static Task InTransactionAsync(
        this BunyanDbContext db, Func<Task> work, CancellationToken ct = default) =>
        db.InTransactionAsync(async () =>
        {
            await work();
            return true;
        }, ct);
}
