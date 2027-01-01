using Bunyan.Application;
using Bunyan.Domain;
using Microsoft.EntityFrameworkCore;

namespace Bunyan.Infrastructure.Tests;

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

    [Fact]
    public async Task Second_cancel_is_rejected()
    {
        await using var t = await TestDb.CreateAsync();
        var document = await t.PostAsync(t.Request());
        await t.CancelAsync(document.Id);

        var error = await Assert.ThrowsAsync<BunyanException>(() => t.CancelAsync(document.Id));

        Assert.Equal(BunyanError.AlreadyCancelled, error.Error);
    }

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
        Assert.Equal(BunyanError.NotFound, other.Error);
        await using var db = t.NewContext();
        Assert.Equal(1, await db.JournalEntries.CountAsync());
    }
}
