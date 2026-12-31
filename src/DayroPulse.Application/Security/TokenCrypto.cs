using System.Security.Cryptography;
using System.Text;

namespace DayroPulse.Application.Security;

/// <summary>
/// PBKDF2-HMAC-SHA256 password hashing, SHA-256 PAT hashing, and readable Group Join Code generation.
/// </summary>
public static class TokenCrypto
{
    private const int SaltSize = 16;
    private const int KeySize = 32;
    private const int Iterations = 100_000;
    private const string JoinCodeAlphabet = "ABCDEFGHJKLMNPQRSTUVWXYZ23456789"; // Ambiguous 0/O/1/I excluded

    public static string GenerateSecureToken(string? prefix = null)
    {
        var bytes = RandomNumberGenerator.GetBytes(32);
        var encoded = Convert.ToBase64String(bytes)
            .Replace("+", "-")
            .Replace("/", "_")
            .TrimEnd('=');
        return string.IsNullOrEmpty(prefix) ? encoded : $"{prefix}{encoded}";
    }

    /// <summary>Generates a clean, human-shareable group code like DP-7K4M9Q.</summary>
    public static string GenerateGroupJoinCode()
    {
        Span<char> chars = stackalloc char[6];
        for (var i = 0; i < chars.Length; i++)
        {
            chars[i] = JoinCodeAlphabet[RandomNumberGenerator.GetInt32(JoinCodeAlphabet.Length)];
        }
        return $"DP-{new string(chars)}";
    }

    /// <summary>
    /// Extracts the code suffix (without "DP-"), handling bare codes ("7K4M9Q"),
    /// full codes ("DP-7K4M9Q"), or pasted invite links ("https://.../join/DP-7K4M9Q").
    /// </summary>
    public static string StripJoinCodePrefix(string? rawInput)
    {
        if (string.IsNullOrWhiteSpace(rawInput)) return string.Empty;
        var s = rawInput.Trim();

        // Allow pasting a full shareable /join/{code} link directly into the code field
        var joinIdx = s.LastIndexOf("/join/", StringComparison.OrdinalIgnoreCase);
        if (joinIdx >= 0)
        {
            s = s[(joinIdx + 6)..];
            var qIdx = s.IndexOfAny(['?', '#', '/']);
            if (qIdx >= 0) s = s[..qIdx];
        }

        s = s.Trim().ToUpperInvariant().Replace(" ", string.Empty);

        if (s.StartsWith("DP-", StringComparison.Ordinal))
            s = s[3..];
        else if (s.StartsWith("DP", StringComparison.Ordinal) && s.Length > 6)
            s = s[2..].TrimStart('-');

        return s.TrimStart('-');
    }

    /// <summary>
    /// Normalizes user-entered join code input into canonical "DP-XXXXXX" format.
    /// Returns empty string if no code characters were entered.
    /// </summary>
    public static string NormalizeJoinCode(string? rawInput)
    {
        var suffix = StripJoinCodePrefix(rawInput);
        return string.IsNullOrWhiteSpace(suffix) ? string.Empty : $"DP-{suffix}";
    }

    /// <summary>Verifies that a code matches the system-generated DP-XXXXXX alphabet and length.</summary>
    public static bool IsValidGeneratedJoinCode(string? code)
    {
        if (string.IsNullOrWhiteSpace(code)) return false;
        var normalized = code.Trim().ToUpperInvariant();
        if (normalized.Length != 9 || !normalized.StartsWith("DP-", StringComparison.Ordinal))
            return false;

        for (var i = 3; i < normalized.Length; i++)
        {
            if (!JoinCodeAlphabet.Contains(normalized[i]))
                return false;
        }
        return true;
    }

    public static string HashToken(string rawToken)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(rawToken));
        return Convert.ToHexStringLower(hash);
    }

    public static string HashPassword(string password)
    {
        var salt = RandomNumberGenerator.GetBytes(SaltSize);
        var key = Rfc2898DeriveBytes.Pbkdf2(password, salt, Iterations, HashAlgorithmName.SHA256, KeySize);
        return $"v1.{Iterations}.{Convert.ToBase64String(salt)}.{Convert.ToBase64String(key)}";
    }

    public static bool VerifyPassword(string password, string storedHash)
    {
        if (string.IsNullOrWhiteSpace(password) || string.IsNullOrWhiteSpace(storedHash)) return false;
        var parts = storedHash.Split('.');
        if (parts.Length != 4 || parts[0] != "v1" || !int.TryParse(parts[1], out var iterations)) return false;
        try
        {
            var salt = Convert.FromBase64String(parts[2]);
            var expectedKey = Convert.FromBase64String(parts[3]);
            var actualKey = Rfc2898DeriveBytes.Pbkdf2(password, salt, iterations, HashAlgorithmName.SHA256, expectedKey.Length);
            return CryptographicOperations.FixedTimeEquals(actualKey, expectedKey);
        }
        catch
        {
            return false;
        }
    }
}
