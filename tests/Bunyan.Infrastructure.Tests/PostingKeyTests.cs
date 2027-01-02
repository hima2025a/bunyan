using Bunyan.Application;
using Bunyan.Domain;
using Microsoft.EntityFrameworkCore;

namespace Bunyan.Infrastructure.Tests;

/// <summary>
/// مفتاح الترحيل يُشتق من السجل لا من الطلب: ترحيل المسودة حدث واحد لكل سجل،
/// فإرسالان متزامنان (أو إعادة بعد انقطاع) لا ينتجان مستندين ولا قيدين.
/// </summary>
public sealed class PostingKeyTests
{
    [Fact]
    public void The_key_is_stable_per_record_and_differs_by_kind()
    {
        var id = Guid.CreateVersion7();

        Assert.Equal(PostingKeys.Once("certificate-post", id), PostingKeys.Once("certificate-post", id));
        Assert.NotEqual(PostingKeys.Once("certificate-post", id), PostingKeys.Once("purchase-post", id));
        Assert.NotEqual(PostingKeys.Once("certificate-post", id), PostingKeys.Once("certificate-post", Guid.CreateVersion7()));
    }

    [Fact]
    public async Task Two_concurrent_posts_of_the_same_certificate_produce_one_document()
    {
        await using var t = await TestDb.CreateAsync();

        Guid certificateId;
        await using (var db = t.NewContext())
        {
            var project = await TestDb.Projects(db, t.Session).CreateAsync(new CreateProjectRequest(
                "PRJ-KEY", "مشروع المفتاح", "عميل", "C-K", new DateOnly(2027, 1, 1), 1_000_000_00L,
                new DateOnly(2027, 1, 1), new DateOnly(2027, 12, 31), null));

            var certificates = TestDb.Certificates(db, t.Session);
            var certificate = await certificates.CreateAsync(new CreateCertificateRequest(
                project.Id, CertificateKind.Client, "",
                new DateOnly(2027, 1, 1), new DateOnly(2027, 1, 31), 0, 0, null,
                [new CertificateLineInput("أعمال", "م3", 1, 10_000_00L)]));
            await certificates.ApproveAsync(certificate.Id);
            certificateId = certificate.Id;
        }

        // ترحيلان متزامنان لنفس المستخلص، كل واحد بجلسة سياق مستقلة.
        async Task<string> PostAsync()
        {
            await using var db = t.NewContext();
            try
            {
                await TestDb.Certificates(db, t.Session).PostAsync(certificateId, Guid.CreateVersion7());
                return "posted";
            }
            catch (BunyanException failure)
            {
                return failure.Error.ToString();
            }
            catch (Exception exception)
            {
                return exception.GetType().Name;
            }
        }

        var outcomes = await Task.WhenAll(
            Task.Run(PostAsync),
            Task.Run(PostAsync));

        await using var probe = t.NewContext();
        var stored = await probe.Certificates.AsNoTracking().SingleAsync(c => c.Id == certificateId);

        // القاعدة: مستند واحد وقيد واحد مهما كان ترتيب الفوز.
        Assert.Equal(CertificateStatus.Posted, stored.Status);
        Assert.Equal(1, await probe.Documents.CountAsync(d => d.Id == stored.DocumentId));
        Assert.Equal(1, await probe.JournalEntries.CountAsync());
        Assert.Contains("posted", outcomes);
    }
}
