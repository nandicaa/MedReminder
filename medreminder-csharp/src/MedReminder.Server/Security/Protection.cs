using System.Collections.Concurrent;
using System.Security.Cryptography;
using Microsoft.AspNetCore.Identity;

namespace MedReminder.Server.Security;

/// <summary>
/// Hash password dengan PBKDF2 (HMAC-SHA512, 100.000 putaran, garam acak) dari ASP.NET Core Identity.
/// Password asli tidak pernah disimpan.
/// </summary>
public static class Passwords
{
    private sealed class Account;
    private static readonly PasswordHasher<Account> Hasher = new();
    private static readonly Account A = new();

    // Hash pengganti agar jawaban untuk email yang tidak terdaftar sama lamanya dengan password salah
    public static readonly string DummyHash = Hash("medreminder-bukan-password");

    public static string Hash(string password) => Hasher.HashPassword(A, password);

    public static bool Verify(string hash, string password)
    {
        try { return Hasher.VerifyHashedPassword(A, hash, password) != PasswordVerificationResult.Failed; }
        catch (FormatException) { return false; }
    }
}

/// <summary>Batas percobaan sederhana di memori (cukup untuk satu server).</summary>
public sealed class Limiter(int max, TimeSpan window)
{
    private sealed class Entry { public int Count; public DateTime Reset; }
    private readonly ConcurrentDictionary<string, Entry> _hits = new();

    /// <summary>Sisa menit kalau sudah melewati batas, atau 0 kalau masih boleh.</summary>
    public int Blocked(string key)
    {
        if (!_hits.TryGetValue(key, out var e)) return 0;
        lock (e)
        {
            var now = DateTime.UtcNow;
            if (e.Reset <= now) return 0;
            return e.Count >= max ? (int)Math.Ceiling((e.Reset - now).TotalMinutes) : 0;
        }
    }

    public void Hit(string key)
    {
        var now = DateTime.UtcNow;
        var e = _hits.GetOrAdd(key, _ => new Entry { Count = 0, Reset = now + window });
        lock (e)
        {
            if (e.Reset <= now) { e.Count = 0; e.Reset = now + window; }
            e.Count++;
        }
        if (_hits.Count > 10_000) Cleanup();
    }

    public void Clear(string key) => _hits.TryRemove(key, out _);

    public void Cleanup()
    {
        var now = DateTime.UtcNow;
        foreach (var (k, v) in _hits) if (v.Reset <= now) _hits.TryRemove(k, out _);
    }
}

public sealed class Limiters
{
    // 8 kali salah password per 15 menit untuk satu email dari satu alamat
    public Limiter Login { get; } = new(8, TimeSpan.FromMinutes(15));
    // 10 pendaftaran per jam dari satu alamat
    public Limiter Register { get; } = new(10, TimeSpan.FromHours(1));
    /// <summary>Permintaan lupa password: 5 per jam per alamat IP dan per email.</summary>
    public Limiter Forgot { get; } = new(5, TimeSpan.FromHours(1));
}

/// <summary>
/// Alamat IP pengguna untuk batas percobaan. Aplikasi pasien/pengawas versi browser berjalan di server
/// (Blazor) dan memanggil API dari server itu sendiri, jadi alamat IP browser diteruskan lewat header
/// X-MR-Client-IP yang hanya dipercaya bila disertai kunci internal acak (berubah tiap server dinyalakan).
/// </summary>
public sealed class InternalKey
{
    public string Value { get; } = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
    public const string KeyHeader = "X-MR-Internal";
    public const string IpHeader = "X-MR-Client-IP";

    public string ClientIp(HttpContext ctx)
    {
        var h = ctx.Request.Headers;
        if (h.TryGetValue(KeyHeader, out var k) &&
            CryptographicOperations.FixedTimeEquals(System.Text.Encoding.ASCII.GetBytes(k.ToString()), System.Text.Encoding.ASCII.GetBytes(Value)) &&
            h.TryGetValue(IpHeader, out var ip) && ip.ToString().Length is > 0 and <= 64)
            return ip.ToString();
        return ctx.Connection.RemoteIpAddress?.ToString() ?? "unknown";
    }
}
