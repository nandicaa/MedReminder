using MedReminder.Server.Security;
using MedReminder.UI.Services;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;

namespace MedReminder.Server;

/// <summary>
/// Di website, halaman Blazor berjalan di server ini dan memanggil API server ini sendiri lewat alamat lokal
/// (tidak keluar ke internet). Alamat IP browser diteruskan dengan kunci internal untuk batas percobaan masuk.
/// </summary>
public sealed class ServerApiEndpoint(IServer server, InternalKey key, ClientContext client) : IApiEndpoint
{
    private static Uri? _base;

    public Uri? BaseUri => _base ??= FindLocalAddress(server);
    public bool Configurable => false;
    public string DisplayAddress => BaseUri?.GetLeftPart(UriPartial.Authority) ?? "";
    public Uri? SetAddress(string input) => BaseUri;

    public void Prepare(HttpRequestMessage request)
    {
        request.Headers.TryAddWithoutValidation(InternalKey.KeyHeader, key.Value);
        if (client.Ip is { Length: > 0 } ip) request.Headers.TryAddWithoutValidation(InternalKey.IpHeader, ip);
    }

    private static Uri? FindLocalAddress(IServer server)
    {
        var addresses = server.Features.Get<IServerAddressesFeature>()?.Addresses ?? [];
        // Utamakan http (tanpa sertifikat) bila ada
        var list = addresses.OrderBy(a => a.StartsWith("https", StringComparison.OrdinalIgnoreCase) ? 1 : 0);
        foreach (var a in list)
        {
            var s = a.Replace("://0.0.0.0", "://127.0.0.1").Replace("://[::]", "://127.0.0.1").Replace("://+", "://127.0.0.1").Replace("://*", "://127.0.0.1");
            if (Uri.TryCreate(s.TrimEnd('/') + "/api/", UriKind.Absolute, out var u)) return u;
        }
        return null;
    }
}

/// <summary>HttpClient untuk memanggil API sendiri; sertifikat lokal (buatan sendiri) diterima hanya untuk 127.0.0.1.</summary>
public static class LocalHttp
{
    public static HttpMessageHandler Handler() => new SocketsHttpHandler
    {
        PooledConnectionLifetime = TimeSpan.FromMinutes(5),
        SslOptions = new System.Net.Security.SslClientAuthenticationOptions
        {
            RemoteCertificateValidationCallback = (sender, cert, chain, errors) =>
                errors == System.Net.Security.SslPolicyErrors.None ||
                (sender is System.Net.Security.SslStream s && s.TargetHostName is "127.0.0.1" or "localhost"),
        },
    };
}
