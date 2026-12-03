using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.OS;
using Android.Views;
using Android.Webkit;

namespace MedReminder.Mobile;

[Activity(Theme = "@style/Maui.SplashTheme", MainLauncher = true, LaunchMode = LaunchMode.SingleTop, Exported = true,
    ConfigurationChanges = ConfigChanges.ScreenSize | ConfigChanges.Orientation | ConfigChanges.UiMode | ConfigChanges.ScreenLayout |
                           ConfigChanges.SmallestScreenSize | ConfigChanges.Density | ConfigChanges.KeyboardHidden,
    WindowSoftInputMode = SoftInput.AdjustResize)]
public class MainActivity : MauiAppCompatActivity
{
    public const string ExtraDoseId = "dose_id";

    protected override void OnCreate(Bundle? savedInstanceState)
    {
        base.OnCreate(savedInstanceState);
        Notifications.CreateChannel(this);
        Deliver(Intent);
    }

    protected override void OnNewIntent(Intent? intent)
    {
        base.OnNewIntent(intent);
        if (intent is not null) Intent = intent;
        Deliver(intent);
    }

    protected override void OnResume()
    {
        base.OnResume();
        AndroidEvents.Resume();
    }

    /// <summary>Notifikasi alarm diketuk: tampil di atas layar kunci, lalu buka kamera untuk dosis itu.</summary>
    private void Deliver(Intent? i)
    {
        var id = i?.GetLongExtra(ExtraDoseId, -1) ?? -1;
        if (id <= 0) return;
        i!.RemoveExtra(ExtraDoseId);
        if (OperatingSystem.IsAndroidVersionAtLeast(27))
        {
            SetShowWhenLocked(true);
            SetTurnScreenOn(true);
        }
        else
        {
#pragma warning disable CA1422 // hanya untuk Android 8.0
            Window?.AddFlags(WindowManagerFlags.ShowWhenLocked | WindowManagerFlags.TurnScreenOn);
#pragma warning restore CA1422
        }
        Notifications.Cancel(this, id);
        AndroidEvents.OpenDose(id);
    }
}

/// <summary>
/// Meneruskan permintaan kamera dari halaman (getUserMedia) ke izin kamera Android.
/// Fungsi lain diteruskan ke WebChromeClient bawaan BlazorWebView.
/// </summary>
public sealed class PermissionChromeClient(WebChromeClient? inner) : WebChromeClient
{
    public override void OnPermissionRequest(PermissionRequest? request)
    {
        if (request is null) return;
        var res = request.GetResources() ?? [];
        if (!res.Contains(PermissionRequest.ResourceVideoCapture))
        {
            request.Deny();
            return;
        }
        MainThread.BeginInvokeOnMainThread(async () =>
        {
            var status = await Permissions.RequestAsync<Permissions.Camera>();
            if (status == PermissionStatus.Granted) request.Grant([PermissionRequest.ResourceVideoCapture]);
            else request.Deny();
        });
    }

    public override bool OnCreateWindow(WebView? view, bool isDialog, bool isUserGesture, Message? resultMsg) =>
        inner?.OnCreateWindow(view, isDialog, isUserGesture, resultMsg) ?? false;

    public override void OnCloseWindow(WebView? window) => inner?.OnCloseWindow(window);

    public override bool OnShowFileChooser(WebView? webView, IValueCallback? filePathCallback, FileChooserParams? fileChooserParams) =>
        inner?.OnShowFileChooser(webView, filePathCallback, fileChooserParams) ?? false;

    public override bool OnConsoleMessage(ConsoleMessage? consoleMessage) =>
        inner?.OnConsoleMessage(consoleMessage) ?? base.OnConsoleMessage(consoleMessage);
}
