using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace MedReminder.Server.Security;

/// <summary>Isi token login.</summary>
public sealed class TokenUser
{
    [JsonPropertyName("id")] public long Id { get; set; }
    [JsonPropertyName("role")] public string Role { get; set; } = "";
    [JsonPropertyName("email")] public string Email { get; set; } = "";
    [JsonPropertyName("iat")] public long IssuedAt { get; set; }
    [JsonPropertyName("exp")] public long Expires { get; set; }
}

/// <summary>
/// Token login JWT (HS256) tanpa pustaka tambahan: header.payload.tanda-tangan,
/// ditandatangani HMAC-SHA256 dengan rahasia dari pengaturan Jwt:Secret.
/// </summary>
public sealed class Jwt
{
    private readonly byte[] _key;
    private readonly TimeSpan _lifetime;
    private static readonly string Header = B64(Encoding.UTF8.GetBytes("{\"alg\":\"HS256\",\"typ\":\"JWT\"}"));

    public Jwt(string secret, TimeSpan lifetime)
    {
        if (string.IsNullOrWhiteSpace(secret) || secret.Length < 32)
            throw new InvalidOperationException("Jwt:Secret minimal 32 karakter.");
        _key = Encoding.UTF8.GetBytes(secret);
        _lifetime = lifetime;
    }

    public string Sign(long id, string role, string email)
    {
        var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var payload = new TokenUser { Id = id, Role = role, Email = email, IssuedAt = now, Expires = now + (long)_lifetime.TotalSeconds };
        var body = Header + "." + B64(JsonSerializer.SerializeToUtf8Bytes(payload));
        return body + "." + B64(HMACSHA256.HashData(_key, Encoding.ASCII.GetBytes(body)));
    }

    /// <summary>Isi token bila tanda tangan benar dan belum kedaluwarsa; selain itu null.</summary>
    public TokenUser? Verify(string? token)
    {
        if (string.IsNullOrEmpty(token) || token.Length > 2048) return null;
        var parts = token.Split('.');
        if (parts.Length != 3 || parts[0] != Header) return null;
        try
        {
            var expected = HMACSHA256.HashData(_key, Encoding.ASCII.GetBytes(parts[0] + "." + parts[1]));
            if (!CryptographicOperations.FixedTimeEquals(expected, FromB64(parts[2]))) return null;
            var user = JsonSerializer.Deserialize<TokenUser>(FromB64(parts[1]));
            if (user is null || user.Id <= 0 || user.Expires < DateTimeOffset.UtcNow.ToUnixTimeSeconds()) return null;
            return user;
        }
        catch (Exception e) when (e is FormatException or JsonException)
        {
            return null;
        }
    }

    private static string B64(byte[] b) => Convert.ToBase64String(b).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private static byte[] FromB64(string s)
    {
        s = s.Replace('-', '+').Replace('_', '/');
        return Convert.FromBase64String(s.PadRight(s.Length + (4 - s.Length % 4) % 4, '='));
    }
}
