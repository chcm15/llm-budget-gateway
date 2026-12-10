using System.Security.Cryptography;
using System.Text;

namespace LlmBudgetGateway.Budgets;

public static class KeyHasher
{
    /// <summary>Lowercase hex SHA-256 of the UTF-8 bytes. Virtual keys should be long random strings, so no salt is needed.</summary>
    public static string Sha256Hex(string value) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(value)));

    /// <summary>Compares two secrets without leaking their length or common prefix through timing.</summary>
    public static bool SecretEquals(string a, string b) =>
        CryptographicOperations.FixedTimeEquals(
            SHA256.HashData(Encoding.UTF8.GetBytes(a)),
            SHA256.HashData(Encoding.UTF8.GetBytes(b)));
}
