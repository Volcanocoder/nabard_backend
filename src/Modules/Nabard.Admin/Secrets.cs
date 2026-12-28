using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;

namespace Nabard.Admin;

/// <summary>Slow, salted password hashes: "iterations.salt.hash" with PBKDF2-HMAC-SHA512, so the cost can be raised later.</summary>
public static class Passwords
{
    private const int Iterations = 220_000;
    public const int MinLength = 12;
    private static readonly string Nobody = Hash("nobody has this password");

    public static string Hash(string password)
    {
        var salt = RandomNumberGenerator.GetBytes(16);
        return $"{Iterations}.{Convert.ToBase64String(salt)}.{Convert.ToBase64String(Derive(password, salt, Iterations))}";
    }

    /// <summary>Takes just as long when there is no such admin, so the answer time does not reveal who exists.</summary>
    public static bool Verify(string password, string? stored)
    {
        var parts = (stored ?? Nobody).Split('.');
        var same = CryptographicOperations.FixedTimeEquals(Derive(password, Convert.FromBase64String(parts[1]), int.Parse(parts[0])), Convert.FromBase64String(parts[2]));
        return same && stored is not null;
    }

    /// <summary>16 letters and digits that are not mistaken for each other: about 79 bits.</summary>
    public static string Temporary() => RandomNumberGenerator.GetString("abcdefghjkmnpqrstuvwxyz23456789", 16);

    private static byte[] Derive(string password, byte[] salt, int iterations) =>
        Rfc2898DeriveBytes.Pbkdf2(password.Normalize(NormalizationForm.FormKC), salt, iterations, HashAlgorithmName.SHA512, 32);
}

/// <summary>Codes of Google Authenticator and similar apps (RFC 6238: SHA-1, 6 digits, 30 seconds).</summary>
public static class Totp
{
    public static byte[] NewSecret() => RandomNumberGenerator.GetBytes(20);

    public static string Code(byte[] secret, long step)
    {
        Span<byte> counter = stackalloc byte[8];
        BinaryPrimitives.WriteInt64BigEndian(counter, step);
        var hash = HMACSHA1.HashData(secret, counter);
        var number = BinaryPrimitives.ReadInt32BigEndian(hash.AsSpan(hash[^1] & 15)) & 0x7fffffff;
        return (number % 1_000_000).ToString("D6");
    }

    public static long StepAt(DateTimeOffset now) => now.ToUnixTimeSeconds() / 30;

    /// <summary>The step this code belongs to, one step early or late allowed for a wrong clock; null when wrong.</summary>
    public static long? Match(byte[] secret, string code, DateTimeOffset now)
    {
        long? found = null;
        for (var step = StepAt(now) - 1; step <= StepAt(now) + 1; step++)
            if (CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(Code(secret, step)), Encoding.ASCII.GetBytes(code))) found = step;
        return found;
    }

    public static string Base32(byte[] data)
    {
        const string letters = "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567";
        var text = new StringBuilder();
        int buffer = 0, bits = 0;
        foreach (var b in data)
        {
            (buffer, bits) = ((buffer << 8) | b, bits + 8);
            while (bits >= 5) { text.Append(letters[(buffer >> (bits - 5)) & 31]); bits -= 5; }
            buffer &= (1 << bits) - 1;
        }
        if (bits > 0) text.Append(letters[(buffer << (5 - bits)) & 31]);
        return text.ToString();
    }
}
