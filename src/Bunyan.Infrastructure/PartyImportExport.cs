using System.Text;
using Bunyan.Application;
using Bunyan.Domain;
using Microsoft.EntityFrameworkCore;

namespace Bunyan.Infrastructure;

/// <summary>
/// تصدير واستيراد دليل الأطراف بصيغة CSV يفتحها Excel.
/// الاستيراد يفحص كل الصفوف قبل أي كتابة: صف واحد غير صالح يرفض الملف كله ويذكر رقم السطر.
/// </summary>
public sealed class PartyImportExport(
    BunyanDbContext db, IUserContext session, IAuthorizer authorizer, IAuditLog audit) : IPartyImportExport
{
    private static readonly string[] Header = ["kind", "code", "name", "phone", "taxNumber", "address"];

    private Guid CompanyId => session.CompanyId
        ?? throw new BunyanException(BunyanError.NotAuthenticated, "لا توجد شركة في الجلسة.");

    public async Task<byte[]> ExportAsync(PartyKind? kind = null, CancellationToken ct = default)
    {
        authorizer.Ensure(Permission.ViewAccounting);

        var query = db.Parties.AsNoTracking().Where(p => p.CompanyId == CompanyId);
        if (kind is { } wanted)
            query = query.Where(p => p.Kind == wanted);

        var parties = await query.OrderBy(p => p.Kind).ThenBy(p => p.Code).ToListAsync(ct);

        var builder = new StringBuilder();
        builder.AppendLine(Csv.Line(Header));
        foreach (var party in parties)
        {
            builder.AppendLine(Csv.Line(
                party.Kind == PartyKind.Customer ? "Customer" : "Subcontractor",
                party.Code, party.Name, party.Phone, party.TaxNumber, party.Address));
        }

        // BOM مطلوب ليفتح Excel الملف بترميز UTF-8 صحيح؛ GetBytes وحده لا يكتبه.
        var body = Csv.Encoding.GetBytes(builder.ToString());
        var preamble = Csv.Encoding.GetPreamble();
        var bytes = new byte[preamble.Length + body.Length];
        preamble.CopyTo(bytes, 0);
        body.CopyTo(bytes, preamble.Length);
        return bytes;
    }

    public async Task<ImportResult> ImportAsync(Stream csv, CancellationToken ct = default)
    {
        authorizer.Ensure(Permission.ManageMasterData);

        using var reader = new StreamReader(csv, Encoding.UTF8, detectEncodingFromByteOrderMarks: true, leaveOpen: true);
        var content = await reader.ReadToEndAsync(ct);
        var rows = Csv.Parse(content);

        if (rows.Count == 0)
            throw new BunyanException(BunyanError.InvalidRequest, "الملف فارغ.");

        // تخطّي صف العنوان إن وُجد.
        var dataRows = rows.Where(r => !(r.Fields.Length > 0 && r.Fields[0].Trim().Equals("kind", StringComparison.OrdinalIgnoreCase)))
            .Where(r => r.Fields.Any(f => !string.IsNullOrWhiteSpace(f)))
            .ToList();

        var errors = new List<string>();
        var pending = new List<Party>();

        var existing = await db.Parties.AsNoTracking()
            .Where(p => p.CompanyId == CompanyId)
            .Select(p => new { p.Kind, p.Code })
            .ToListAsync(ct);
        var seen = new HashSet<string>(existing.Select(p => $"{p.Kind}|{p.Code}"), StringComparer.OrdinalIgnoreCase);

        foreach (var (line, fields) in dataRows)
        {
            if (fields.Length < 3)
            {
                errors.Add($"سطر {line}: عدد الأعمدة أقل من المطلوب (kind,code,name).");
                continue;
            }

            var kindText = fields[0].Trim();
            PartyKind kind;
            if (kindText.Equals("Customer", StringComparison.OrdinalIgnoreCase) || kindText == "عميل")
                kind = PartyKind.Customer;
            else if (kindText.Equals("Subcontractor", StringComparison.OrdinalIgnoreCase) || kindText == "مقاول")
                kind = PartyKind.Subcontractor;
            else
            {
                errors.Add($"سطر {line}: النوع «{kindText}» غير معروف (Customer أو Subcontractor).");
                continue;
            }

            var code = fields[1].Trim();
            var name = fields[2].Trim();
            var problems = PartyRules.Check(code, name);
            if (problems.Count > 0)
            {
                errors.Add($"سطر {line}: {string.Join(" ", problems)}");
                continue;
            }

            if (!seen.Add($"{kind}|{code}"))
            {
                errors.Add($"سطر {line}: الكود {code} مكرر داخل نفس النوع (في الملف أو في الدليل).");
                continue;
            }

            pending.Add(new Party
            {
                CompanyId = CompanyId,
                Kind = kind,
                Code = code,
                Name = name,
                Phone = Value(fields, 3),
                TaxNumber = Value(fields, 4),
                Address = Value(fields, 5),
            });
        }

        if (errors.Count > 0)
            return new ImportResult(dataRows.Count, 0, errors);

        if (pending.Count == 0)
            throw new BunyanException(BunyanError.InvalidRequest, "لا توجد صفوف للاستيراد.");

        db.Parties.AddRange(pending);
        await db.SaveChangesAsync(ct);

        await audit.RecordAsync(new AuditEvent(AuditAction.PartyImported, "Party", null,
            $"استيراد {pending.Count} طرفًا من ملف"), ct);

        return new ImportResult(dataRows.Count, pending.Count, []);
    }

    private static string? Value(string[] fields, int index) =>
        fields.Length > index && !string.IsNullOrWhiteSpace(fields[index]) ? fields[index].Trim() : null;
}
