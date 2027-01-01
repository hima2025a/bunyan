namespace Bunyan.Infrastructure.Tests;

/// <summary>أمان الجلسات: عمر الجلسة، حماية CSRF، وتقييد محاولات الدخول — منطق خالص بلا HTTP.</summary>
public sealed class SessionSecurityTests
{
    private static readonly DateTime Now = new(2027, 2, 1, 9, 0, 0, DateTimeKind.Utc);

    // ---------- عمر الجلسة ----------
    [Fact]
    public void Fresh_session_is_not_expired()
    {
        var lifetime = SessionLifetime.Default;
        Assert.False(lifetime.IsExpired(Now.AddMinutes(-5), Now.AddMinutes(-1), Now));
    }

    [Fact]
    public void Idle_session_expires_after_idle_limit()
    {
        var lifetime = SessionLifetime.Default;
        Assert.True(lifetime.IsExpired(Now.AddHours(-2), Now.AddMinutes(-61), Now));
        Assert.False(lifetime.IsExpired(Now.AddHours(-2), Now.AddMinutes(-59), Now));
    }

    [Fact]
    public void Active_session_still_expires_at_absolute_limit()
    {
        var lifetime = SessionLifetime.Default;
        Assert.True(lifetime.IsExpired(Now.AddHours(-12), Now, Now));
        Assert.False(lifetime.IsExpired(Now.AddHours(-11), Now, Now));
    }

    [Fact]
    public void Cookie_is_renewed_only_after_renew_interval()
    {
        var lifetime = SessionLifetime.Default;
        Assert.False(lifetime.ShouldRenew(Now.AddMinutes(-4), Now));
        Assert.True(lifetime.ShouldRenew(Now.AddMinutes(-6), Now));
    }

    // ---------- حماية CSRF ----------
    [Fact]
    public void Same_origin_mutation_is_allowed()
    {
        Assert.Equal(CrossOriginVerdict.Allowed,
            CrossOriginGuard.Check("POST", "http://127.0.0.1:5096", null, "same-origin", "127.0.0.1:5096"));
    }

    [Fact]
    public void Foreign_origin_mutation_is_blocked()
    {
        // إشارة cross-site تُرفض أولًا، وبلا إشارة يُرفض المصدر الغريب.
        Assert.Equal(CrossOriginVerdict.BlockedCrossSite,
            CrossOriginGuard.Check("POST", "https://evil.example", null, "cross-site", "127.0.0.1:5096"));
        Assert.Equal(CrossOriginVerdict.BlockedOrigin,
            CrossOriginGuard.Check("DELETE", "https://evil.example", null, null, "127.0.0.1:5096"));
    }

    [Fact]
    public void Null_origin_is_blocked()
    {
        Assert.Equal(CrossOriginVerdict.BlockedOrigin,
            CrossOriginGuard.Check("PUT", "null", null, null, "127.0.0.1:5096"));
    }

    [Fact]
    public void Cross_site_fetch_metadata_is_blocked_even_without_origin()
    {
        Assert.Equal(CrossOriginVerdict.BlockedCrossSite,
            CrossOriginGuard.Check("POST", null, null, "cross-site", "127.0.0.1:5096"));
    }

    [Fact]
    public void Referer_is_checked_when_origin_is_absent()
    {
        Assert.Equal(CrossOriginVerdict.Allowed,
            CrossOriginGuard.Check("POST", null, "http://127.0.0.1:5096/certificates", null, "127.0.0.1:5096"));
        Assert.Equal(CrossOriginVerdict.BlockedOrigin,
            CrossOriginGuard.Check("POST", null, "https://evil.example/page", null, "127.0.0.1:5096"));
    }

    [Fact]
    public void Native_client_without_origin_or_referer_is_allowed()
    {
        Assert.Equal(CrossOriginVerdict.Allowed,
            CrossOriginGuard.Check("POST", null, null, null, "127.0.0.1:5096"));
    }

    [Fact]
    public void Reads_are_never_blocked()
    {
        Assert.Equal(CrossOriginVerdict.Allowed,
            CrossOriginGuard.Check("GET", "https://evil.example", null, "cross-site", "127.0.0.1:5096"));
    }

    // ---------- تقييد محاولات الدخول ----------
    [Fact]
    public void Throttle_blocks_after_max_failures()
    {
        var throttle = new LoginThrottle();
        for (var i = 0; i < LoginThrottle.MaxFailures; i++)
        {
            Assert.False(throttle.IsBlocked("10.0.0.1", Now));
            throttle.RecordFailure("10.0.0.1", Now);
        }

        Assert.True(throttle.IsBlocked("10.0.0.1", Now));
        Assert.False(throttle.IsBlocked("10.0.0.2", Now));
    }

    [Fact]
    public void Throttle_forgets_failures_after_the_window()
    {
        var throttle = new LoginThrottle();
        for (var i = 0; i < LoginThrottle.MaxFailures; i++)
            throttle.RecordFailure("10.0.0.1", Now);

        Assert.True(throttle.IsBlocked("10.0.0.1", Now));
        Assert.False(throttle.IsBlocked("10.0.0.1", Now.Add(LoginThrottle.Window).AddSeconds(1)));
    }

    [Fact]
    public void Successful_sign_in_clears_the_counter()
    {
        var throttle = new LoginThrottle();
        for (var i = 0; i < LoginThrottle.MaxFailures - 1; i++)
            throttle.RecordFailure("10.0.0.1", Now);

        throttle.Reset("10.0.0.1");

        Assert.Equal(0, throttle.Count("10.0.0.1", Now));
        Assert.False(throttle.IsBlocked("10.0.0.1", Now));
    }
}
