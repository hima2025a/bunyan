namespace Bunyan.Application;

public sealed record AttachmentView(
    Guid Id, string EntityType, Guid EntityId, string FileName, string ContentType,
    long ByteSize, string? Notes, DateTime UploadedAtUtc);

/// <summary>بيانات ملف مرفوع، يقرأها المخزن من الدفق دون المرور على الشبكة.</summary>
public sealed record AttachmentContent(string FileName, string ContentType, byte[] Bytes);

/// <summary>
/// المرفقات: تُحفظ على القرص داخل مجلد المرفقات المعلن، وسجلها في قاعدة البيانات.
/// الرفع والحذف بصلاحية إدارة البيانات الأساسية، والقراءة بصلاحية عرض الحسابات.
/// </summary>
public interface IAttachmentService
{
    /// <summary>مجلد المرفقات الفعلي على هذا الجهاز (يُعرض للمستخدم).</summary>
    string Folder { get; }

    /// <summary>
    /// يرفع مرفقًا. تمرير <paramref name="operationId"/> يجعل إعادة إرسال الطلب تُعيد المرفق القائم
    /// بدل كتابة ملف وسجل ثانيين.
    /// </summary>
    Task<AttachmentView> UploadAsync(string entityType, Guid entityId, string fileName, string contentType,
        Stream content, string? notes = null, Guid? operationId = null, CancellationToken ct = default);

    Task<IReadOnlyList<AttachmentView>> ListAsync(string entityType, Guid entityId, CancellationToken ct = default);

    Task<AttachmentContent> ReadAsync(Guid attachmentId, CancellationToken ct = default);

    Task DeleteAsync(Guid attachmentId, CancellationToken ct = default);
}
