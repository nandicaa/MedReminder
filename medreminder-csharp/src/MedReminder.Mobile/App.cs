using MedReminder.UI;
using Microsoft.AspNetCore.Components.WebView;
using Microsoft.AspNetCore.Components.WebView.Maui;

namespace MedReminder.Mobile;

public sealed class App : Application
{
    protected override Window CreateWindow(IActivationState? activationState) =>
        new(new MainPage()) { Title = "MedReminder" };
}

/// <summary>Satu layar: halaman Blazor MedReminder.UI (aplikasi pasien) di dalam BlazorWebView.</summary>
public sealed class MainPage : ContentPage
{
    public MainPage()
    {
        BackgroundColor = Color.FromArgb("#F4F6FB");
        var web = new BlazorWebView { HostPage = "wwwroot/index.html", StartPath = "/pasien" };
        web.RootComponents.Add(new RootComponent { Selector = "#app", ComponentType = typeof(Routes) });
        web.BlazorWebViewInitialized += OnWebViewInitialized;
        // Tautan ke luar aplikasi (mis. website pengawas) dibuka di browser HP
        web.UrlLoading += (_, e) =>
        {
            if (e.Url.Host != "0.0.0.1" && e.Url.Host != "0.0.0.0" && e.Url.Host != "localhost")
                e.UrlLoadingStrategy = UrlLoadingStrategy.OpenExternally;
        };
        Content = web;
    }

    private void OnWebViewInitialized(object? sender, BlazorWebViewInitializedEventArgs e)
    {
#if ANDROID
        // Kamera untuk swafoto: izin kamera Android diteruskan ke halaman (getUserMedia)
        e.WebView.Settings.MediaPlaybackRequiresUserGesture = false;
        e.WebView.Settings.DomStorageEnabled = true;
        e.WebView.SetWebChromeClient(new PermissionChromeClient(e.WebView.WebChromeClient));
#endif
    }
}
