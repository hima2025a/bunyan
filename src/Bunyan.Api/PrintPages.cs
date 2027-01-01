using System.Globalization;
using System.Net;
using System.Text;

namespace Bunyan.Api;

/// <summary>
/// صفحات طباعة عربية RTL للمستندات. HTML عادي بلا مكتبات إضافية، والطباعة أو الحفظ PDF من المتصفح.
/// </summary>
public static class PrintPages
{
    private static readonly CultureInfo Money = CultureInfo.GetCultureInfo("ar-EG");

    public static string Money0(long minor) => (minor / 100m).ToString("N2", Money);

    public static string Text(string? value) => WebUtility.HtmlEncode(value ?? "");

    public static string Page(string companyName, string title, string subtitle, string body) => $$"""
<!doctype html>
<html lang="ar" dir="rtl">
<head>
<meta charset="utf-8" />
<title>{{Text(title)}} — {{Text(companyName)}}</title>
<style>
  @page { size: A4; margin: 14mm; }
  body { font-family: "Segoe UI", Tahoma, sans-serif; color: #0b1f3a; margin: 0; }
  header { display: flex; justify-content: space-between; align-items: flex-start; border-bottom: 2px solid #0b1f3a; padding-bottom: 8px; margin-bottom: 16px; }
  h1 { font-size: 20px; margin: 0; }
  h2 { font-size: 16px; margin: 0 0 4px; }
  .muted { color: #5b6b80; font-size: 12px; }
  table { width: 100%; border-collapse: collapse; margin-top: 10px; }
  th, td { border: 1px solid #b9c4d2; padding: 6px 8px; font-size: 13px; text-align: right; }
  th { background: #eef2f7; }
  .totals { margin-top: 14px; width: 320px; margin-inline-start: auto; }
  .totals td { border: none; padding: 4px 8px; font-size: 13px; }
  .totals tr:last-child td { border-top: 1px solid #0b1f3a; font-weight: bold; }
  .signatures { display: flex; justify-content: space-between; margin-top: 48px; font-size: 13px; }
  .signatures div { width: 30%; border-top: 1px solid #0b1f3a; padding-top: 6px; text-align: center; }
  .stamp { margin-top: 24px; font-size: 12px; color: #5b6b80; }
  @media print { .no-print { display: none; } }
</style>
</head>
<body>
<header>
  <div>
    <h1>{{Text(companyName)}}</h1>
    <div class="muted">{{Text(subtitle)}}</div>
  </div>
  <div style="text-align:left">
    <h2>{{Text(title)}}</h2>
  </div>
</header>
{{body}}
<div class="signatures">
  <div>المُعِد</div>
  <div>المدير المالي</div>
  <div>المدير العام</div>
</div>
<div class="stamp">طُبع من نظام BUNYAN — بُنيان</div>
</body>
</html>
""";
}
