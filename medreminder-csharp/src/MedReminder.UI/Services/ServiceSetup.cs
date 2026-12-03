using Microsoft.Extensions.DependencyInjection;

namespace MedReminder.UI.Services;

/// <summary>Info tentang pengguna yang membuka halaman (diisi server saat halaman dibuka).</summary>
public sealed class ClientContext
{
    public string? Ip { get; set; }
}

public static class ServiceSetup
{
    /// <summary>
    /// Daftarkan layanan tampilan MedReminder. TPlatform: WebPlatform (browser) atau AndroidPlatform (aplikasi).
    /// Host juga harus mendaftarkan HttpClient dan IApiEndpoint.
    /// </summary>
    public static IServiceCollection AddMedReminderUI<TPlatform>(this IServiceCollection s) where TPlatform : class, IAppPlatform
    {
        s.AddScoped<Mr>();
        s.AddScoped<Toasts>();
        s.AddScoped<ClientContext>();
        s.AddScoped<IAppPlatform, TPlatform>();
        s.AddScoped<ApiClient>();
        s.AddScoped<PatientState>();
        return s;
    }
}
