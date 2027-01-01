using System.Globalization;
using System.Security.Cryptography;
using Bunyan.Application;

namespace Bunyan.Infrastructure;

/// <summary>
/// PBKDF2-HMAC-SHA256: خوارزمية قياسية للتحقق من كلمات المرور، لا تُخزَّن كلمة المرور نفسها.
/// الصيغة المخزنة تحمل الخوارزمية وعدد التكرارات والملح، فترقية الخوارزمية لاحقًا ممكنة
/// دون كسر كلمات المرور القديمة (NeedsRehash).
/// </summary>
public sealed class PasswordHasher(int iterations = PasswordHasher.DefaultIterations) : IPasswordHasher
{
    public const int DefaultIterations = 210_000;
    private const string Scheme = "pbkdf2-sha256";
    private const int SaltBytes = 16;
    private const int KeyBytes = 32;

    public string Hash(string password)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(password);

        var salt = RandomNumberGenerator.GetBytes(SaltBytes);
        var key = Derive(password, salt, iterations);
        return string.Join('$', Scheme, iterations.ToString(CultureInfo.InvariantCulture),
            Convert.ToBase64String(salt), Convert.ToBase64String(key));
    }

    public bool Verify(string hash, string password)
    {
        if (string.IsNullOrWhiteSpace(hash) || string.IsNullOrEmpty(password))
            return false;

        var parts = hash.Split('$');
        if (parts.Length != 4 || parts[0] != Scheme)
            return false;

        if (!int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var rounds) || rounds <= 0)
            return false;

        byte[] salt, expected;
        try
        {
            salt = Convert.FromBase64String(parts[2]);
            expected = Convert.FromBase64String(parts[3]);
        }
        catch (FormatException)
        {
            return false;
        }

        var actual = Derive(password, salt, rounds, expected.Length);
        return CryptographicOperations.FixedTimeEquals(actual, expected);
    }

    public bool NeedsRehash(string hash)
    {
        var parts = hash.Split('$');
        if (parts.Length != 4 || parts[0] != Scheme)
            return true;

        return !int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var rounds)
               || rounds < iterations;
    }

    private static byte[] Derive(string password, byte[] salt, int rounds, int length = KeyBytes) =>
        Rfc2898DeriveBytes.Pbkdf2(password, salt, rounds, HashAlgorithmName.SHA256, length);
}
