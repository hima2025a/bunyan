using Bunyan.Infrastructure;

namespace Bunyan.Infrastructure.Tests;

public sealed class PasswordHasherTests
{
    private readonly PasswordHasher _hasher = new(iterations: 10_000);

    [Fact]
    public void Hash_never_contains_the_password_and_is_verifiable()
    {
        const string password = "Bunyan-Strong-2027";

        var hash = _hasher.Hash(password);

        Assert.DoesNotContain(password, hash);
        Assert.StartsWith("pbkdf2-sha256$10000$", hash);
        Assert.True(_hasher.Verify(hash, password));
        Assert.False(_hasher.Verify(hash, password + "x"));
    }

    [Fact]
    public void Same_password_gets_a_different_hash_each_time()
    {
        var first = _hasher.Hash("Same-Password-1");
        var second = _hasher.Hash("Same-Password-1");

        Assert.NotEqual(first, second);
        Assert.True(_hasher.Verify(first, "Same-Password-1"));
        Assert.True(_hasher.Verify(second, "Same-Password-1"));
    }

    [Fact]
    public void Malformed_hashes_are_rejected_instead_of_throwing()
    {
        foreach (var bad in new[] { "", "plaintext", "pbkdf2-sha256$abc$x$y", "pbkdf2-sha256$1000$!!!$!!!", "md5$1$a$b" })
            Assert.False(_hasher.Verify(bad, "Same-Password-1"));
    }

    [Fact]
    public void Old_iteration_counts_are_flagged_for_rehash()
    {
        var weak = new PasswordHasher(iterations: 1_000).Hash("Same-Password-1");

        Assert.True(new PasswordHasher().NeedsRehash(weak));
        Assert.False(_hasher.NeedsRehash(_hasher.Hash("Same-Password-1")));
    }
}
