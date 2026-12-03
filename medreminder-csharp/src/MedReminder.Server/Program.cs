using MedReminder.Core;
using MedReminder.Server;
using MedReminder.Server.Data;
using MedReminder.Server.Endpoints;
using MedReminder.Server.Security;
using MedReminder.Server.Services;
using MedReminder.UI.Services;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.HttpOverrides;
using MySqlConnector;

// "dotnet run -- make-cert": buat sertifikat HTTPS untuk dipakai di jaringan lokal (lihat README)
if (args.Length > 0 && args[0] == "make-cert")
{
    CertMaker.Run(args.Skip(1).ToArray());
    return;
}

var builder = WebApplication.CreateBuilder(args);

// Alamat server: dari launchSettings (VS Code), ASPNETCORE_URLS, atau variabel PORT yang diberi layanan hosting.
// Tanpa pengaturan apa pun: http://0.0.0.0:3000 (bisa dibuka dari HP di Wi-Fi yang sama).
if (string.IsNullOrEmpty(builder.Configuration["urls"]))
{
    var port = Environment.GetEnvironmentVariable("PORT");
    builder.WebHost.UseUrls($"http://0.0.0.0:{(string.IsNullOrEmpty(port) ? "3000" : port)}");
}

var secret = builder.Configuration["Jwt:Secret"] ?? "";
if (secret.Length < 32 || secret.StartsWith("GANTI", StringComparison.Ordinal))
{
    Console.Error.WriteLine("Jwt:Secret belum diisi (minimal 32 karakter). Isi di appsettings.json atau variabel lingkungan Jwt__Secret.");
    return;
}

builder.Services.ConfigureHttpJsonOptions(o =>
{
    Json.Configure(o.SerializerOptions);
    o.SerializerOptions.NumberHandling = System.Text.Json.Serialization.JsonNumberHandling.AllowReadingFromString;
});
builder.Services.AddSingleton<Db>();
builder.Services.AddSingleton(new Jwt(secret, TimeSpan.FromDays(builder.Configuration.GetValue("Jwt:ExpiresDays", 7))));
builder.Services.AddSingleton<Limiters>();
builder.Services.AddSingleton<InternalKey>();
builder.Services.AddSingleton<Mailer>();
builder.Services.AddSingleton<ReportLinks>();
builder.Services.AddSingleton<DoseService>();
builder.Services.AddHostedService<EmailWorker>();
builder.Services.AddHostedService<SchemaUpgrade>();
builder.Services.AddHostedService<MissedDoseWorker>();
builder.Services.AddHttpContextAccessor();
// Kunci rahasia halaman Blazor disimpan di folder, supaya pengguna tidak terputus setiap server dinyalakan ulang
builder.Services.AddDataProtection()
    .SetApplicationName("MedReminder")
    .PersistKeysToFileSystem(new DirectoryInfo(Path.Combine(builder.Environment.ContentRootPath, builder.Configuration["DataProtection:KeysPath"] ?? "keys")));

// Tampilan (aplikasi pasien versi browser dan website pengawas) berjalan di server dengan Blazor
builder.Services.AddRazorComponents()
    .AddInteractiveServerComponents()
    // Data foto kecil untuk analisis pil (sekitar 100 KB) dikirim dari browser ke server
    .AddHubOptions(o => o.MaximumReceiveMessageSize = 512 * 1024);
builder.Services.AddMedReminderUI<WebPlatform>();
builder.Services.AddHttpClient(ApiClient.HttpClientName).ConfigurePrimaryHttpMessageHandler(LocalHttp.Handler);
builder.Services.AddScoped(sp => sp.GetRequiredService<IHttpClientFactory>().CreateClient(ApiClient.HttpClientName));
builder.Services.AddScoped<IApiEndpoint, ServerApiEndpoint>();

if (builder.Configuration.GetValue("TrustProxy", false))
{
    // Server berada di belakang proxy/hosting (Nginx, IIS, layanan cloud): pakai alamat IP dan https asli pengguna
    builder.Services.Configure<ForwardedHeadersOptions>(o =>
    {
        o.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
        o.KnownIPNetworks.Clear();
        o.KnownProxies.Clear();
    });
}

var app = builder.Build();

if (app.Configuration.GetValue("TrustProxy", false)) app.UseForwardedHeaders();

// Kesalahan: JSON rusak -> 400, database bermasalah -> 503, lainnya -> 500
app.UseExceptionHandler(e => e.Run(async ctx =>
{
    var err = ctx.Features.Get<IExceptionHandlerFeature>()?.Error;
    var api = ctx.Request.Path.StartsWithSegments("/api");
    (int status, string msg) = err switch
    {
        BadHttpRequestException => (400, "Format JSON tidak valid."),
        MySqlException => (503, "Server tidak dapat membaca database. Buka /api/health untuk melihat penyebabnya."),
        _ => (500, "Terjadi kesalahan di server."),
    };
    if (err is MySqlException me) app.Logger.LogError("Masalah database: {Code} {Message}", me.ErrorCode, me.Message);
    else if (status == 500) app.Logger.LogError(err, "Kesalahan server");
    ctx.Response.StatusCode = status;
    if (api) await ctx.Response.WriteAsJsonAsync(new ErrorResponse { Error = msg }, Json.Options);
    else await ctx.Response.WriteAsync(msg);
}));

app.Use(async (ctx, next) =>
{
    // Header keamanan untuk semua jawaban server
    var h = ctx.Response.Headers;
    h["X-Content-Type-Options"] = "nosniff";
    h["X-Frame-Options"] = "DENY";
    h["Referrer-Policy"] = "no-referrer";
    h["Permissions-Policy"] = "camera=(self), microphone=(), geolocation=()";
    // Data API tidak disimpan di cache
    if (ctx.Request.Path.StartsWithSegments("/api")) h.CacheControl = "no-store";
    if (ctx.Request.IsHttps) h["Strict-Transport-Security"] = "max-age=15552000";
    await next();
});

app.MapStaticAssets();
app.UseAntiforgery();

// Berkas APK untuk tombol "Unduh untuk Android" di halaman awal.
// Salin id.medreminder.app-Signed.apk ke folder "unduh" di samping server dengan nama medreminder.apk.
app.MapMethods("/unduh/medreminder.apk", ["GET", "HEAD"], (IWebHostEnvironment env) =>
{
    var file = Path.Combine(env.ContentRootPath, "unduh", "medreminder.apk");
    return File.Exists(file)
        ? Results.File(file, "application/vnd.android.package-archive", "MedReminder.apk", enableRangeProcessing: true)
        : Results.NotFound();
});

var api = app.MapGroup("/api");

api.MapGet("/health", async (Db db) =>
{
    try
    {
        await using var c = await db.OpenAsync();
        await Sql.Exec(c, "SELECT analysis FROM doses LIMIT 1", null);
        return Api.Ok(new HealthResponse { Ok = true, ServerTime = DateTime.UtcNow });
    }
    catch (MySqlException e)
    {
        var msg = e.ErrorCode switch
        {
            MySqlErrorCode.BadFieldError => "Tabel doses belum lengkap. Impor ulang database/schema.sql lewat phpMyAdmin.",
            MySqlErrorCode.NoSuchTable or MySqlErrorCode.UnknownDatabase => "Database atau tabel belum dibuat. Impor database/schema.sql lewat phpMyAdmin.",
            MySqlErrorCode.AccessDenied => "MySQL menolak user atau password. Periksa ConnectionStrings:MedReminder di appsettings.json.",
            _ => "Database tidak dapat dihubungi. Pastikan MySQL (misalnya di XAMPP) sudah dinyalakan.",
        };
        return Api.Ok(new HealthResponse { Ok = false, Error = msg }, 503);
    }
});

AuthEndpoints.Map(api);
MedicationEndpoints.Map(api);
DoseEndpoints.Map(api);
SupervisorEndpoints.Map(api);
ReportEndpoints.Map(api);
api.MapFallback(() => Api.Error(404, "Alamat API tidak ditemukan."));

app.MapRazorComponents<MedReminder.Server.Components.App>()
    .AddInteractiveServerRenderMode()
    .AddAdditionalAssemblies(typeof(MedReminder.UI.Routes).Assembly);

app.Lifetime.ApplicationStarted.Register(() =>
{
    foreach (var url in app.Urls)
    {
        var u = url.Replace("0.0.0.0", "localhost").Replace("[::]", "localhost").Replace("+", "localhost");
        Console.WriteLine($"MedReminder berjalan di {u}");
        Console.WriteLine($"  Halaman awal      {u}/");
        Console.WriteLine($"  Aplikasi pasien   {u}/pasien");
        Console.WriteLine($"  Website pengawas  {u}/pengawas");
    }
    _ = Task.Run(async () =>
    {
        try
        {
            await using var c = await app.Services.GetRequiredService<Db>().OpenAsync();
            await Sql.Exec(c, "SELECT analysis FROM doses LIMIT 1", null);
            Console.WriteLine("Database tersambung.");
        }
        catch (Exception e)
        {
            Console.WriteLine($"Database belum siap: {e.Message} - buka /api/health");
        }
    });
});

app.Run();
