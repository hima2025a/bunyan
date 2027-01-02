using System.Security.Cryptography;
using System.Text;

namespace Bunyan.Infrastructure;

/// <summary>
/// ترحيل مسودة (مستخلص، فاتورة مشتريات، مسير رواتب، مستند مخزن) أو تسوية شيك يحدث مرة واحدة لكل سجل،
/// فمفتاح العملية يُشتق من السجل نفسه لا من معرّف يرسله العميل.
/// نتيجته: طلبان متزامنان، أو إعادة إرسال بعد انقطاع، لا ينتجان قيدين ولا مستندين.
/// </summary>
public static class PostingKeys
{
    public static Guid Once(string kind, Guid entityId) =>
        new(SHA256.HashData(Encoding.UTF8.GetBytes($"{kind}:{entityId:N}")).AsSpan(0, 16));
}
