using Bunyan.Application;
using Bunyan.Domain;
using Microsoft.EntityFrameworkCore;

namespace Bunyan.Infrastructure;

/// <summary>
/// المرفقات: الملف على القرص في «BUNYAN Attachments» داخل مستندات المستخدم (أو BUNYAN_ATTACHMENTS_FOLDER)،
/// والسجل في قاعدة البيانات. الاسم على القرص مُشتق من معرّف السجل، فلا تصادم ولا كتابة فوق ملف قائم.
/// </summary>
public sealed class AttachmentService(
    BunyanDbContext db, IUserContext session, IAuthorizer authorizer, IAuditLog audit, string? folder = null)
    : IAttachmentService
{
    /// <summary>مجلد المرفقات لهذه الخدمة: يُمرَّر صريحًا في الاختبارات فلا يتشارك اختباران متغيّرًا عامًّا.</summary>
    public string Folder { get; } = folder ?? AttachmentsFolder();

    private Guid CompanyId => session.CompanyId
        ?? throw new BunyanException(BunyanError.NotAuthenticated, "لا توجد شركة في الجلسة.");

    public static string AttachmentsFolder()
    {
        var configured = Environment.GetEnvironmentVariable("BUNYAN_ATTACHMENTS_FOLDER");
        if (!string.IsNullOrWhiteSpace(configured))
            return configured;

        var documents = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        if (string.IsNullOrWhiteSpace(documents))
            documents = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (string.IsNullOrWhiteSpace(documents))
            documents = AppContext.BaseDirectory;

        return Path.Combine(documents, "BUNYAN Attachments");
    }

    public async Task<AttachmentView> UploadAsync(string entityType, Guid entityId, string fileName,
        string contentType, Stream content, string? notes = null, Guid? operationId = null,
        CancellationToken ct = default)
    {
        authorizer.Ensure(Permission.ManageMasterData);

        // نفس العملية أُرسلت قبل ذلك: تُعاد نتيجتها بلا ملف ولا سجل جديد.
        if (operationId is { } existingOperation)
        {
            var previous = await db.Attachments.AsNoTracking()
                .SingleOrDefaultAsync(a => a.CompanyId == CompanyId && a.OperationId == existingOperation, ct);
            if (previous is not null)
                return View(previous);
        }

        var safeName = Path.GetFileName(fileName ?? "");
        await using var buffer = new MemoryStream();
        await content.CopyToAsync(buffer, ct);

        var problems = AttachmentRules.Check(entityType, entityId, safeName, buffer.Length);
        if (problems.Count > 0)
            throw new BunyanException(BunyanError.InvalidRequest, string.Join(" ", problems));

        await EnsureEntityExistsAsync(entityType, entityId, ct);

        var attachment = new Attachment
        {
            CompanyId = CompanyId,
            EntityType = entityType,
            EntityId = entityId,
            FileName = safeName,
            ContentType = string.IsNullOrWhiteSpace(contentType) ? "application/octet-stream" : contentType,
            ByteSize = buffer.Length,
            Notes = string.IsNullOrWhiteSpace(notes) ? null : notes.Trim(),
            UploadedByUserId = session.UserId,
            OperationId = operationId,
        };

        var relative = Path.Combine(CompanyId.ToString("N"), DateTime.UtcNow.ToString("yyyyMM"),
            attachment.Id.ToString("N") + Path.GetExtension(safeName).ToLowerInvariant());
        var full = Path.Combine(Folder, relative);

        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        attachment.StorageKey = relative;

        await File.WriteAllBytesAsync(full, buffer.ToArray(), ct);

        db.Attachments.Add(attachment);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch
        {
            // فشل الحفظ: يُحذف الملف فورًا، فلا يبقى ملف يتيم على القرص بلا سجل في القاعدة.
            TryDeleteFile(full);
            db.ChangeTracker.Clear();
            throw;
        }

        await audit.RecordAsync(new AuditEvent(AuditAction.AttachmentUploaded, entityType, entityId,
            $"{safeName} ({buffer.Length} بايت)"), ct);

        return View(attachment);
    }

    public async Task<IReadOnlyList<AttachmentView>> ListAsync(string entityType, Guid entityId,
        CancellationToken ct = default)
    {
        authorizer.Ensure(Permission.ViewAccounting);

        return await db.Attachments.AsNoTracking()
            .Where(a => a.CompanyId == CompanyId && a.EntityType == entityType && a.EntityId == entityId)
            .OrderByDescending(a => a.UploadedAtUtc)
            .Select(a => new AttachmentView(a.Id, a.EntityType, a.EntityId, a.FileName, a.ContentType,
                a.ByteSize, a.Notes, a.UploadedAtUtc))
            .ToListAsync(ct);
    }

    public async Task<AttachmentContent> ReadAsync(Guid attachmentId, CancellationToken ct = default)
    {
        authorizer.Ensure(Permission.ViewAccounting);

        var attachment = await db.Attachments.AsNoTracking()
            .SingleOrDefaultAsync(a => a.CompanyId == CompanyId && a.Id == attachmentId, ct)
            ?? throw new BunyanException(BunyanError.NotFound, "المرفق غير موجود.");

        var full = Path.Combine(Folder, attachment.StorageKey);
        if (!File.Exists(full))
            throw new BunyanException(BunyanError.NotFound, "ملف المرفق غير موجود على القرص.");

        return new AttachmentContent(attachment.FileName, attachment.ContentType,
            await File.ReadAllBytesAsync(full, ct));
    }

    public async Task DeleteAsync(Guid attachmentId, CancellationToken ct = default)
    {
        authorizer.Ensure(Permission.ManageMasterData);

        var attachment = await db.Attachments
            .SingleOrDefaultAsync(a => a.CompanyId == CompanyId && a.Id == attachmentId, ct)
            ?? throw new BunyanException(BunyanError.NotFound, "المرفق غير موجود.");

        var full = Path.Combine(Folder, attachment.StorageKey);

        // الملف يُنقل جانبًا أولًا: لو فشل الحفظ أُعيد مكانه، فلا يبقى سجل بلا ملف ولا ملف بلا سجل.
        var parked = full + ".deleting";
        var parkedOk = false;
        if (File.Exists(full))
        {
            try
            {
                File.Move(full, parked, overwrite: true);
                parkedOk = true;
            }
            catch (IOException)
            {
                parkedOk = false;
            }
        }

        db.Attachments.Remove(attachment);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch
        {
            if (parkedOk && !File.Exists(full))
                File.Move(parked, full, overwrite: true);
            db.ChangeTracker.Clear();
            throw;
        }

        if (parkedOk)
            TryDeleteFile(parked);

        await audit.RecordAsync(new AuditEvent(AuditAction.AttachmentDeleted, attachment.EntityType,
            attachment.EntityId, attachment.FileName), ct);
    }

    private async Task EnsureEntityExistsAsync(string entityType, Guid entityId, CancellationToken ct)
    {
        var exists = entityType switch
        {
            "Certificate" => await db.Certificates.AnyAsync(c => c.CompanyId == CompanyId && c.Id == entityId, ct),
            "PurchaseInvoice" => await db.PurchaseInvoices.AnyAsync(i => i.CompanyId == CompanyId && i.Id == entityId, ct),
            "Payment" => await db.Payments.AnyAsync(p => p.CompanyId == CompanyId && p.Id == entityId, ct),
            _ => false,
        };

        if (!exists)
            throw new BunyanException(BunyanError.NotFound, "المستند المرفق به غير موجود.");
    }

    private static void TryDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path))
                File.Delete(path);
        }
        catch (IOException)
        {
            // ملف مقفول مؤقتًا: يبقى على القرص، لكن السجل لم يُحفظ فالمستخدم لا يراه.
        }
    }

    private static AttachmentView View(Attachment a) =>
        new(a.Id, a.EntityType, a.EntityId, a.FileName, a.ContentType, a.ByteSize, a.Notes, a.UploadedAtUtc);
}
