namespace Bunyan.Infrastructure;

public enum CrossOriginVerdict
{
    Allowed = 0,
    BlockedCrossSite = 1,
    BlockedOrigin = 2,
}

/// <summary>
/// حماية من CSRF للطلبات المتغيّرة: تُقارن هوية المصدر (Origin ثم Referer) بهوية الطلب،
/// وتُرفض أي إشارة Sec-Fetch-Site: cross-site. الطلبات بلا Origin (تطبيقات سطح المكتب والاختبارات)
/// تُقبل لأن المتصفحات لا تُسقط Origin من طلبات POST.
/// </summary>
public static class CrossOriginGuard
{
    private static readonly string[] MutatingMethods = ["POST", "PUT", "PATCH", "DELETE"];

    public static bool IsMutating(string? method) =>
        method is not null && MutatingMethods.Contains(method.ToUpperInvariant());

    public static CrossOriginVerdict Check(string? method, string? origin, string? referer, string? fetchSite, string? host)
    {
        if (!IsMutating(method))
            return CrossOriginVerdict.Allowed;

        if (string.Equals(fetchSite, "cross-site", StringComparison.OrdinalIgnoreCase))
            return CrossOriginVerdict.BlockedCrossSite;

        if (!string.IsNullOrWhiteSpace(origin))
            return SameAuthority(origin, host) ? CrossOriginVerdict.Allowed : CrossOriginVerdict.BlockedOrigin;

        if (!string.IsNullOrWhiteSpace(referer))
            return SameAuthority(referer, host) ? CrossOriginVerdict.Allowed : CrossOriginVerdict.BlockedOrigin;

        return CrossOriginVerdict.Allowed;
    }

    private static bool SameAuthority(string value, string? host)
    {
        if (string.IsNullOrWhiteSpace(host))
            return false;

        // "null" هو مصدر صفحات محلية أو sandbox: يُرفض دائمًا.
        if (string.Equals(value.Trim(), "null", StringComparison.OrdinalIgnoreCase))
            return false;

        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri))
            return false;

        return string.Equals(uri.Authority, host.Trim(), StringComparison.OrdinalIgnoreCase);
    }
}
