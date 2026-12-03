using Android.Content;
using Android.Provider;
using MedReminder.UI.Services;
using AndroidApp = Android.App.Application;
using AndroidUri = Android.Net.Uri;

namespace MedReminder.Mobile;

/// <summary>Kejadian dari MainActivity (notifikasi diketuk, aplikasi dibuka kembali) untuk halaman Blazor.</summary>
public static class AndroidEvents
{
    private static long? _pending;
    public static event Action<long>? DoseOpened;
    public static event Action? Resumed;

    public static void OpenDose(long id)
    {
        if (DoseOpened is null) _pending = id;
        else DoseOpened(id);
    }

    public static void Resume() => Resumed?.Invoke();

    /// <summary>Simpan dosis sampai halaman pasien siap membukanya.</summary>
    public static void SetPending(long id) => _pending = id;

    public static long? TakePending()
    {
        var p = _pending;
        _pending = null;
        return p;
    }
}

/// <summary>Kemampuan Android untuk aplikasi pasien: alarm di HP, notifikasi, izin, berbagi berkas.</summary>
public sealed class AndroidPlatform : IAppPlatform, IDisposable
{
    private static Context Ctx => AndroidApp.Context;

    public AndroidPlatform()
    {
        AndroidEvents.DoseOpened += OnDose;
        AndroidEvents.Resumed += OnResume;
    }

    public bool IsNative => true;

    public Task ScheduleDosesAsync(IReadOnlyList<AlarmItem> alarms)
    {
        var list = alarms.Select(a => new AlarmDose(a.Id, new DateTimeOffset(DateTime.SpecifyKind(a.At, DateTimeKind.Utc)).ToUnixTimeMilliseconds(),
            a.Title, a.Body, a.Until, a.Speech)).ToList();
        return Task.Run(() => AlarmScheduler.ReplaceAll(Ctx, list));
    }

    public Task CancelDoseAsync(long doseId)
    {
        AlarmScheduler.CancelDose(Ctx, doseId);
        Notifications.Cancel(Ctx, doseId);
        return Task.CompletedTask;
    }

    public Task CancelAllAsync()
    {
        AlarmScheduler.CancelAll(Ctx);
        return Task.CompletedTask;
    }

    public Task TestAlarmAsync()
    {
        Notifications.CreateChannel(Ctx);
        AlarmScheduler.ScheduleTest(Ctx);
        return Task.CompletedTask;
    }

    public bool CanNotify => Notifications.Enabled(Ctx);
    public bool CanScheduleExactAlarms => AlarmScheduler.CanExact(Ctx);

    /// <summary>Izin notifikasi, lalu alarm tepat waktu (Android 12+), lalu layar penuh (Android 14+), satu per satu.</summary>
    public async Task RequestAlarmPermissionsAsync()
    {
        if (!Notifications.Enabled(Ctx))
        {
            var prefs = Preferences.Default;
            var askedBefore = prefs.Get("asked_notifications", false);
            if (OperatingSystem.IsAndroidVersionAtLeast(33) && !askedBefore)
            {
                prefs.Set("asked_notifications", true);
                await MainThread.InvokeOnMainThreadAsync(() => Permissions.RequestAsync<Permissions.PostNotifications>());
            }
            else
            {
                // Sudah pernah ditolak: dialog izin tidak muncul lagi, jadi buka pengaturan notifikasi aplikasi
                Open(new Intent(Settings.ActionAppNotificationSettings).PutExtra(Settings.ExtraAppPackage, Ctx.PackageName));
            }
            return;
        }
        if (!AlarmScheduler.CanExact(Ctx) && OperatingSystem.IsAndroidVersionAtLeast(31))
        {
            Open(new Intent(Settings.ActionRequestScheduleExactAlarm, AndroidUri.Parse("package:" + Ctx.PackageName)));
            return;
        }
        if (!Notifications.CanUseFullScreen(Ctx) && OperatingSystem.IsAndroidVersionAtLeast(34))
            Open(new Intent(Settings.ActionManageAppUseFullScreenIntent, AndroidUri.Parse("package:" + Ctx.PackageName)));
    }

    private static void Open(Intent intent)
    {
        intent.AddFlags(ActivityFlags.NewTask);
        try { Ctx.StartActivity(intent); }
        catch (ActivityNotFoundException) { }
    }

    /// <summary>Di Android ucapan alarm datang dari AlarmReceiver; ini untuk tombol coba suara di aplikasi.</summary>
    public Task SpeakAsync(string text)
    {
        Speaker.Say(Ctx, text, delayMs: 0);
        return Task.CompletedTask;
    }

    public async Task OpenExternalAsync(string url) => await Launcher.Default.OpenAsync(new Uri(url));

    /// <summary>CSV disimpan sementara lalu dibagikan (simpan ke Files, kirim lewat WhatsApp, email, dan lainnya).</summary>
    public async Task SaveTextFileAsync(string fileName, string mime, string content)
    {
        var path = Path.Combine(FileSystem.CacheDirectory, fileName);
        await File.WriteAllTextAsync(path, content);
        await Share.Default.RequestAsync(new ShareFileRequest { Title = fileName, File = new ShareFile(path, mime.Split(';')[0]) });
    }

    public event Action<long>? DoseOpened;
    public event Action? Resumed;
    public long? TakePendingDose() => AndroidEvents.TakePending();

    private void OnDose(long id)
    {
        // Halaman pasien belum siap: simpan dulu, diambil lewat TakePendingDose saat halaman dibuka
        if (DoseOpened is null) AndroidEvents.SetPending(id);
        else DoseOpened(id);
    }
    private void OnResume() => Resumed?.Invoke();

    public void Dispose()
    {
        AndroidEvents.DoseOpened -= OnDose;
        AndroidEvents.Resumed -= OnResume;
    }
}
