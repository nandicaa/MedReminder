using System.Net.Http.Json;
using MedReminder.Core;

namespace MedReminder.UI.Services;

/// <summary>
/// Alamat server API. Di website: server itu sendiri. Di aplikasi Android: alamat yang diisi pengguna
/// (misalnya https://medreminder.contoh.com atau 192.168.1.5:3000).
/// </summary>
public interface IApiEndpoint
{
    /// <summary>Alamat dasar API, berakhiran "/api/"; null bila belum diisi.</summary>
    Uri? BaseUri { get; }
    /// <summary>true bila pengguna bisa mengubah alamat server (aplikasi Android).</summary>
    bool Configurable { get; }
    /// <summary>Simpan alamat dari isian pengguna; mengembalikan alamat yang dipakai atau null bila kosong / salah.</summary>
    Uri? SetAddress(string input);
    /// <summary>Alamat yang ditampilkan ke pengguna, mis. "https://medreminder.contoh.com".</summary>
    string DisplayAddress { get; }
    /// <summary>Tambahan header untuk setiap permintaan (dipakai server untuk meneruskan IP browser).</summary>
    void Prepare(HttpRequestMessage request);

    /// <summary>"192.168.1.5:3000" -> http://192.168.1.5:3000/api/; "contoh.com" -> https://contoh.com/api/</summary>
    static Uri? Normalize(string? input)
    {
        var v = (input ?? "").Trim().TrimEnd('/');
        if (v.Length == 0) return null;
        if (!v.StartsWith("http://", StringComparison.OrdinalIgnoreCase) && !v.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            // Alamat IP atau nama dengan port (jaringan lokal) memakai http; nama domain hosting memakai https
            var host = v.Split('/', ':')[0];
            var local = System.Net.IPAddress.TryParse(host, out _) || host == "localhost" || v.Contains(':');
            v = (local ? "http://" : "https://") + v;
        }
        if (v.EndsWith("/api", StringComparison.OrdinalIgnoreCase)) v = v[..^4];
        return Uri.TryCreate(v + "/api/", UriKind.Absolute, out var u) && (u.Scheme == "http" || u.Scheme == "https") ? u : null;
    }
}

public sealed class ApiException(string message, int status = 0, bool offline = false) : Exception(message)
{
    public int Status { get; } = status;
    /// <summary>Server tidak dapat dihubungi (bukan ditolak server).</summary>
    public bool Offline { get; } = offline;
}

/// <summary>Klien API MedReminder dengan token login per peran (pasien / pengawas).</summary>
public sealed class ApiClient(HttpClient http, IApiEndpoint endpoint, Mr mr, IAppPlatform platform)
{
    public const string HttpClientName = "medreminder-api";
    private readonly Dictionary<string, string?> _tokens = [];

    /// <summary>Dipanggil saat server menolak token (sesi berakhir).</summary>
    public event Action<string>? Unauthorized;

    public IApiEndpoint Endpoint => endpoint;

    private static string Key(string role) => "mr_token_" + role;

    public async Task<string?> LoadToken(string role)
    {
        if (!_tokens.TryGetValue(role, out var t)) _tokens[role] = t = await mr.Get<string>(Key(role));
        return t;
    }

    public async Task SetToken(string role, string? token)
    {
        _tokens[role] = token;
        if (token is null) await mr.Del(Key(role));
        else await mr.Set(Key(role), token);
    }

    public bool HasToken(string role) => _tokens.TryGetValue(role, out var t) && t is not null;

    public Task<T> Get<T>(string role, string path) => Send<T>(role, HttpMethod.Get, path, null);
    public Task<T> Post<T>(string role, string path, object? body) => Send<T>(role, HttpMethod.Post, path, body);
    public Task<T> Put<T>(string role, string path, object? body) => Send<T>(role, HttpMethod.Put, path, body);
    public Task<T> Delete<T>(string role, string path) => Send<T>(role, HttpMethod.Delete, path, null);

    public async Task<HealthResponse> Health(Uri? baseUri = null)
    {
        var b = baseUri ?? endpoint.BaseUri ?? throw new ApiException(NoServerMessage, 0, true);
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, new Uri(b, "health"));
            endpoint.Prepare(req);
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(8));
            using var res = await http.SendAsync(req, cts.Token);
            return await res.Content.ReadFromJsonAsync<HealthResponse>(Json.Options, cts.Token) ?? new HealthResponse { Error = "Server tidak merespons dengan benar." };
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException or NotSupportedException)
        {
            throw new ApiException(OfflineMessage, 0, true);
        }
    }

    private string NoServerMessage => "Isi alamat server terlebih dahulu.";
    private string OfflineMessage => platform.IsNative
        ? "Server tidak dapat dihubungi. Periksa alamat server dan koneksi internet."
        : "Server MedReminder tidak dapat dihubungi.";

    private async Task<T> Send<T>(string role, HttpMethod method, string path, object? body)
    {
        var b = endpoint.BaseUri ?? throw new ApiException(NoServerMessage, 0, true);
        var token = await LoadToken(role);
        HttpResponseMessage res;
        try
        {
            using var req = new HttpRequestMessage(method, new Uri(b, path.TrimStart('/')));
            if (body is not null) req.Content = JsonContent.Create(body, body.GetType(), options: Json.Options);
            if (token is not null) req.Headers.Authorization = new("Bearer", token);
            endpoint.Prepare(req);
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            res = await http.SendAsync(req, cts.Token);
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException)
        {
            throw new ApiException(OfflineMessage, 0, true);
        }
        using (res)
        {
            var text = await res.Content.ReadAsStringAsync();
            if ((int)res.StatusCode == 401 && token is not null)
            {
                await SetToken(role, null);
                Unauthorized?.Invoke(role);
            }
            if (!res.IsSuccessStatusCode)
            {
                string? msg = null;
                try { msg = System.Text.Json.JsonSerializer.Deserialize<ErrorResponse>(text, Json.Options)?.Error; }
                catch (System.Text.Json.JsonException) { }
                throw new ApiException(string.IsNullOrEmpty(msg) ? "Server tidak merespons dengan benar." : msg, (int)res.StatusCode);
            }
            try
            {
                return System.Text.Json.JsonSerializer.Deserialize<T>(text, Json.Options) ?? throw new ApiException("Server tidak merespons dengan benar.", (int)res.StatusCode);
            }
            catch (System.Text.Json.JsonException)
            {
                throw new ApiException("Server tidak merespons dengan benar.", (int)res.StatusCode);
            }
        }
    }
}
