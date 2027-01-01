using Bunyan.Application;
using Bunyan.Domain;
using Microsoft.EntityFrameworkCore;

namespace Bunyan.Infrastructure.Tests;

/// <summary>شروط الإلغاء السبعة: كل واحد يُشغَّل فعلًا على المزود الحالي.</summary>
public sealed class CancellationTests
{
    [Fact]
    public async Task Cancel_creates_a_mirror_entry()
    {
        await using var t = await TestDb.CreateAsync();
        var document = await t.PostAsync(t.Request(500));

        var cancelled = await t.CancelAsync(document.Id);

        Assert.Equal(DocumentStatus.Cancelled, cancelled.Status);
        await using var db = t.NewContext();
        var lines = await db.JournalLines.ToListAsync();
        Assert.Equal(4, lines.Count);
        Assert.All(lines.GroupBy(l => l.AccountId),
            g => Assert.Equal(g.Sum(l => l.Debit), g.Sum(l => l.Credit)));
        Assert.Equal(2, await db.JournalEntries.CountAsync(e => e.IsSealed));
    }

    /// <summary>القيد العكسي سطر بسطر: نفس الحساب ونفس المشروع والمبلغ على الجهة المقابلة.</summary>
    [Fact]
    public async Task Reversal_lines_are_the_original_with_sides_swapped()
    {
        await using var t = await TestDb.CreateAsync();
        var document = await t.PostAsync(t.Request(12_345));

        await t.CancelAsync(document.Id);

        await using var db = t.NewContext();
        var entries = await db.JournalEntries.AsNoTracking().Include(e => e.Lines)
            .Where(e => e.DocumentId == document.Id).ToListAsync();
        var original = entries.Single(e => e.EntryPurpose == "Post");
        var reversal = entries.Single(e => e.EntryPurpose == "Reversal");

        Assert.Equal(original.Id, reversal.ReversesEntryId);
        Assert.Equal(new DateOnly(2027, 2, 1), reversal.EntryDate);
        Assert.True(reversal.IsSealed);
        Assert.Equal(original.Lines.Count, reversal.Lines.Count);

        foreach (var line in original.Lines)
        {
            var mirror = reversal.Lines.Single(l => l.AccountId == line.AccountId);
            Assert.Equal(line.Debit, mirror.Credit);
            Assert.Equal(line.Credit, mirror.Debit);
            Assert.Equal(line.ProjectId, mirror.ProjectId);
            Assert.Equal(line.CompanyId, mirror.CompanyId);
        }
    }

    /// <summary>مجموع المدين يساوي مجموع الدائن بعد الإلغاء، على مستوى المستند والقاعدة.</summary>
    [Fact]
    public async Task Debits_equal_credits_after_cancellation()
    {
        await using var t = await TestDb.CreateAsync();
        var document = await t.PostAsync(t.Request(7_777));

        await t.CancelAsync(document.Id);

        await using var db = t.NewContext();
        var entryIds = await db.JournalEntries.AsNoTracking()
            .Where(e => e.DocumentId == document.Id).Select(e => e.Id).ToListAsync();
        var lines = await db.JournalLines.AsNoTracking()
            .Where(l => entryIds.Contains(l.EntryId)).ToListAsync();

        Assert.Equal(4, lines.Count);
        Assert.Equal(lines.Sum(l => l.Debit), lines.Sum(l => l.Credit));
        // الأصل مدين 7777، والعكس دائن 7777، فمجموع المدين على المستند 15554.
        Assert.Equal(15_554L, lines.Sum(l => l.Debit));
    }

    [Fact]
    public async Task Second_cancel_is_rejected()
    {
        await using var t = await TestDb.CreateAsync();
        var document = await t.PostAsync(t.Request());
        await t.CancelAsync(document.Id);

        var error = await Assert.ThrowsAsync<BunyanException>(() => t.CancelAsync(document.Id));

        Assert.Equal(BunyanError.AlreadyCancelled, error.Error);
    }

    /// <summary>إلغاءان في نفس اللحظة: واحد ينجح، والباقي يُرفض، وقيد عكسي واحد فقط.</summary>
    [Fact]
    public async Task Parallel_cancels_create_one_reversal()
    {
        await using var t = await TestDb.CreateAsync();
        var document = await t.PostAsync(t.Request());

        var attempts = Enumerable.Range(0, 5).Select(_ => Task.Run(async () =>
        {
            try { await t.CancelAsync(document.Id); return true; }
            catch (BunyanException e) when (e.Error == BunyanError.AlreadyCancelled) { return false; }
        }));

        Assert.Single(await Task.WhenAll(attempts), ok => ok);
        await using var db = t.NewContext();
        Assert.Equal(2, await db.JournalEntries.CountAsync());
        Assert.Equal(4, await db.JournalLines.CountAsync());
    }

    [Fact]
    public async Task Reversal_needs_an_open_period_a_reason_and_the_same_company()
    {
        await using var t = await TestDb.CreateAsync();
        var document = await t.PostAsync(t.Request());

        var closed = await Assert.ThrowsAsync<BunyanException>(
            () => t.CancelAsync(document.Id, new DateOnly(2027, 3, 1)));
        var reason = await Assert.ThrowsAsync<BunyanException>(
            () => t.CancelAsync(document.Id, reason: "  "));
        var other = await Assert.ThrowsAsync<BunyanException>(
            () => t.CancelAsync(document.Id, company: t.CompanyB));

        Assert.Equal(BunyanError.PeriodNotOpen, closed.Error);
        Assert.Equal(BunyanError.InvalidRequest, reason.Error);
        // جلسة الشركة A مع طلب باسم الشركة B: يُرفض قبل الوصول إلى المستند.
        Assert.Equal(BunyanError.CompanyMismatch, other.Error);
        await using var db = t.NewContext();
        Assert.Equal(1, await db.JournalEntries.CountAsync());
    }

    /// <summary>القيد الأصلي لا يتغير بعد الترحيل، لا بالخدمة ولا بـSQL مباشر.</summary>
    [Fact]
    public async Task Original_entry_cannot_be_modified_after_posting()
    {
        await using var t = await TestDb.CreateAsync();
        var document = await t.PostAsync(t.Request());
        await t.CancelAsync(document.Id);

        await using var db = t.NewContext();
        var original = await db.JournalEntries.AsNoTracking()
            .SingleAsync(e => e.DocumentId == document.Id && e.EntryPurpose == "Post");
        var line = await db.JournalLines.AsNoTracking().FirstAsync(l => l.EntryId == original.Id);

        await Assert.ThrowsAnyAsync<System.Data.Common.DbException>(() => db.Database.ExecuteSqlRawAsync(
            "UPDATE \"JournalLines\" SET \"Debit\" = \"Debit\" + 1 WHERE \"Id\" = {0}", line.Id));
        await Assert.ThrowsAnyAsync<System.Data.Common.DbException>(() => db.Database.ExecuteSqlRawAsync(
            "UPDATE \"JournalEntries\" SET \"EntryDate\" = {0} WHERE \"Id\" = {1}",
            new DateOnly(2027, 2, 2), original.Id));

        db.ChangeTracker.Clear();
        var reloaded = await db.JournalLines.AsNoTracking().SingleAsync(l => l.Id == line.Id);
        Assert.Equal(line.Debit, reloaded.Debit);
        Assert.Equal(line.Credit, reloaded.Credit);
    }

    /// <summary>
    /// فشل في منتصف الإلغاء (بعد حفظ القيد العكسي وقبل قفله) يلغي كل شيء:
    /// لا قيد عكسي، ولا تغيير حالة، ولا سبب إلغاء. ثم الإلغاء العادي ينجح.
    /// </summary>
    [Fact]
    public async Task Failure_midway_rolls_back_the_whole_cancellation()
    {
        var fail = new FailOnSave();
        await using var t = await TestDb.CreateAsync(fail);
        var document = await t.PostAsync(t.Request(4_200));

        // الحفظ الثاني هو قفل القيد العكسي: الأول (إدراج القيد وسطوره) تم بالفعل.
        fail.FailOnSaveNumber(2);
        await Assert.ThrowsAsync<InvalidOperationException>(() => t.CancelAsync(document.Id));

        await using (var db = t.NewContext())
        {
            var stored = await db.Documents.AsNoTracking().SingleAsync(d => d.Id == document.Id);
            Assert.Equal(DocumentStatus.Posted, stored.Status);
            Assert.Null(stored.CancelReason);
            Assert.Null(stored.CancelledAtUtc);
            Assert.Equal(1, await db.JournalEntries.CountAsync());
            Assert.Equal(2, await db.JournalLines.CountAsync());
            Assert.Equal(0, await db.JournalEntries.CountAsync(e => e.EntryPurpose == "Reversal"));
        }

        var cancelled = await t.CancelAsync(document.Id);
        Assert.Equal(DocumentStatus.Cancelled, cancelled.Status);
    }
}
