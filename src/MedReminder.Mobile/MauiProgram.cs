using MedReminder.UI.Services;
using Microsoft.Extensions.Logging;

namespace MedReminder.Mobile;

public static class MauiProgram
{
    public static MauiApp CreateMauiApp()
    {
        var builder = MauiApp.CreateBuilder();
        builder.UseMauiApp<App>();

        builder.Services.AddMauiBlazorWebView();
#if DEBUG
        builder.Services.AddBlazorWebViewDeveloperTools();
        builder.Logging.AddDebug();
#endif

        // Tampilan dan logika pasien dari MedReminder.UI; kemampuan Android dari Platforms/Android/AndroidPlatform.cs
        builder.Services.AddMedReminderUI<AndroidPlatform>();
        builder.Services.AddSingleton(new HttpClient { Timeout = TimeSpan.FromSeconds(30) });
        builder.Services.AddSingleton<IApiEndpoint, MobileApiEndpoint>();

        return builder.Build();
    }
}
