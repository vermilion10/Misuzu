using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Misuzu.Server;

public static class LocalTokens
{
    public const int LifetimeSeconds = 3600;

    public static string Opaque(string prefix)
    {
        return $"{prefix}.{Convert.ToHexString(RandomNumberGenerator.GetBytes(24)).ToLowerInvariant()}";
    }

    public static string IdToken(string userId)
    {
        var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var header = new { alg = "none", typ = "JWT" };
        var payload = new Dictionary<string, object>
        {
            ["iss"] = "misuzu",
            ["aud"] = "misuzu",
            ["sub"] = userId,
            ["user_id"] = userId,
            ["iat"] = now,
            ["auth_time"] = now,
            ["exp"] = now + LifetimeSeconds,
            ["firebase"] = new Dictionary<string, object> { ["sign_in_provider"] = "custom", ["identities"] = new { } },
        };
        return $"{Base64Url(JsonSerializer.SerializeToUtf8Bytes(header))}.{Base64Url(JsonSerializer.SerializeToUtf8Bytes(payload))}.";
    }

    private static string Base64Url(byte[] data)
    {
        return Convert.ToBase64String(data).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    }

    public static string Describe(string token)
    {
        return $"{token.Length} chars, sha256 {Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token)))[..12]}";
    }
}
