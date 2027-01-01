using System.Text;

namespace Bunyan.Application;

/// <summary>
/// CSV بسيط يفتحه Excel مباشرة: UTF-8 مع BOM، فاصل فاصلة، واقتباس للحقول التي تحتوي فاصلة أو سطرًا.
/// </summary>
public static class Csv
{
    public static readonly Encoding Encoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: true);

    public static string Field(string? value)
    {
        var text = value ?? "";
        if (text.Contains(',') || text.Contains('"') || text.Contains('\n') || text.Contains('\r'))
            return "\"" + text.Replace("\"", "\"\"") + "\"";
        return text;
    }

    public static string Line(params string?[] fields) => string.Join(",", fields.Select(Field));

    /// <summary>يقرأ CSV مع الاقتباس؛ يعيد الصفوف مع رقم السطر الأصلي (١ = أول صف بعد العنوان).</summary>
    public static IReadOnlyList<(int Line, string[] Fields)> Parse(string content)
    {
        var rows = new List<(int, string[])>();
        var fields = new List<string>();
        var current = new StringBuilder();
        var line = 1;
        var inQuotes = false;
        var rowStartLine = 1;

        for (var i = 0; i < content.Length; i++)
        {
            var c = content[i];

            if (inQuotes)
            {
                if (c == '"')
                {
                    if (i + 1 < content.Length && content[i + 1] == '"')
                    {
                        current.Append('"');
                        i++;
                    }
                    else
                    {
                        inQuotes = false;
                    }
                }
                else
                {
                    if (c == '\n') line++;
                    current.Append(c);
                }

                continue;
            }

            switch (c)
            {
                case '"':
                    inQuotes = true;
                    break;
                case ',':
                    fields.Add(current.ToString());
                    current.Clear();
                    break;
                case '\r':
                    break;
                case '\n':
                    fields.Add(current.ToString());
                    current.Clear();
                    rows.Add((rowStartLine, fields.ToArray()));
                    fields.Clear();
                    line++;
                    rowStartLine = line;
                    break;
                default:
                    current.Append(c);
                    break;
            }
        }

        if (current.Length > 0 || fields.Count > 0)
        {
            fields.Add(current.ToString());
            rows.Add((rowStartLine, fields.ToArray()));
        }

        return rows;
    }
}
