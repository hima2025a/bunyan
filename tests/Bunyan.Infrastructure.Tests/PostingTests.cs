using Bunyan.Application;
using Bunyan.Domain;
using Microsoft.EntityFrameworkCore;

namespace Bunyan.Infrastructure.Tests;

public sealed class PostingTests
{
    [Fact]
    public async Task Retry_returns_the_same_document()
    {
        await using var t = await TestDb.CreateAsync();
        var request = t.Request();

        var first = await t.PostAsync(request);
        var second = await t.PostAsync(request);

        Assert.Equal(first.Id, second.Id);
        await using var db = t.NewContext();
        Assert.Equal(2, await db.JournalLines.CountAsync());
    }

    [Fact]
    public async Task Same_operation_with_other_data_is_rejected()
    {
        await using var t = await TestDb.CreateAsync();
        var operation = Guid.CreateVersion7();
        await t.PostAsync(t.Request(100, operation));

        var error = await Assert.ThrowsAsync<BunyanException>(() => t.PostAsync(t.Request(200, operation)));

        Assert.Equal(BunyanError.DuplicateOperation, error.Error);
    }

    [Fact]
    public async Task Parallel_retries_create_one_document()
    {
        await using var t = await TestDb.CreateAsync();
        var request = t.Request();

        var results = await Task.WhenAll(
            Enumerable.Range(0, 10).Select(_ => Task.Run(() => t.PostAsync(request))));

        Assert.Single(results.Select(d => d.Id).Distinct());
        Assert.Equal(2, (await t.PostAsync(t.Request())).Number);
    }

    [Fact]
    public async Task Closed_period_is_rejected()
    {
        await using var t = await TestDb.CreateAsync();

        var error = await Assert.ThrowsAsync<BunyanException>(
            () => t.PostAsync(t.Request() with { DocDate = new DateOnly(2026, 12, 31) }));

        Assert.Equal(BunyanError.PeriodNotOpen, error.Error);
    }

    [Fact]
    public async Task Line_project_must_match_document_project()
    {
        await using var t = await TestDb.CreateAsync();
        var request = t.Request(projectId: Guid.CreateVersion7()) with
        {
            Lines = [new JournalLine { AccountId = t.CashA, Debit = 1, ProjectId = t.ProjectB },
                     new JournalLine { AccountId = t.RevenueA, Credit = 1 }],
        };

        var error = await Assert.ThrowsAsync<BunyanException>(() => t.PostAsync(request));

        Assert.Equal(BunyanError.ProjectMismatch, error.Error);
    }

    [Fact]
    public async Task Line_of_another_company_is_rejected()
    {
        await using var t = await TestDb.CreateAsync();
        var request = t.Request() with
        {
            Lines = [new JournalLine { AccountId = t.CashA, Debit = 1, CompanyId = t.CompanyB },
                     new JournalLine { AccountId = t.RevenueA, Credit = 1 }],
        };

        var error = await Assert.ThrowsAsync<BunyanException>(() => t.PostAsync(request));

        Assert.Equal(BunyanError.CompanyMismatch, error.Error);
    }
}
