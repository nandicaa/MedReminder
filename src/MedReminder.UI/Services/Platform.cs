namespace MedReminder.UI.Services;

/// <summary>Satu alarm yang dijadwalkan di HP.</summary>
public sealed record AlarmItem(long Id, DateTime At, string Title, string Body, string Until);

/// <summary>
/// Kemampuan yang berbeda antara browser dan aplikasi Android.
/// Browser: WebPlatform (alarm hanya berbunyi saat halaman terbuka).
/// Android: AndroidPlatform di MedReminder.Mobile (AlarmManager, notifikasi layar penuh).
/// </summary>
public interface IAppPlatform
{
    /// <summary>true di aplikasi Android.</summary>
    bool IsNative { get; }

    /// <summary>Ganti semua alarm di HP dengan daftar ini (7 hari ke depan).</summary>
    Task ScheduleDosesAsync(IReadOnlyList<AlarmItem> alarms);
    Task CancelDoseAsync(long doseId);
    Task CancelAllAsync();
    /// <summary>Alarm uji 3 detik kemudian.</summary>
    Task TestAlarmAsync();

    /// <summary>false bila notifikasi aplikasi dimatikan.</summary>
    bool CanNotify { get; }
    /// <summary>false bila izin alarm tepat waktu (Android 12 ke atas) belum diberikan.</summary>
    bool CanScheduleExactAlarms { get; }
    Task RequestAlarmPermissionsAsync();

    /// <summary>true di Android: nada dering dipilih dari daftar nada HP.</summary>
    bool CanPickRingtone { get; }
    /// <summary>Nama nada yang dipakai alarm HP; "Nada alarm bawaan HP" bila belum memilih.</summary>
    string RingtoneName { get; }
    /// <summary>Buka pemilih nada HP. true bila pengguna memilih nada baru.</summary>
    Task<bool> PickRingtoneAsync();
    /// <summary>Kembali memakai nada alarm bawaan HP.</summary>
    Task ResetRingtoneAsync();
    /// <summary>Getar saat alarm HP berbunyi.</summary>
    Task SetVibrateAsync(bool on);

    Task OpenExternalAsync(string url);
    Task SaveTextFileAsync(string fileName, string mime, string content);

    /// <summary>Notifikasi alarm diketuk: buka kamera untuk dosis ini.</summary>
    event Action<long>? DoseOpened;
    /// <summary>Aplikasi dibuka kembali: ambil data terbaru.</summary>
    event Action? Resumed;
    /// <summary>Dosis dari notifikasi yang diketuk sebelum halaman siap.</summary>
    long? TakePendingDose();
}

/// <summary>Browser biasa: tidak ada alarm di HP; suara dan notifikasi dari halaman (mr.js).</summary>
public sealed class WebPlatform(Mr mr) : IAppPlatform
{
    public bool IsNative => false;
    public Task ScheduleDosesAsync(IReadOnlyList<AlarmItem> alarms) => Task.CompletedTask;
    public Task CancelDoseAsync(long doseId) => Task.CompletedTask;
    public Task CancelAllAsync() => Task.CompletedTask;
    public Task TestAlarmAsync() => Task.CompletedTask;
    public bool CanNotify => true;
    public bool CanScheduleExactAlarms => true;
    public Task RequestAlarmPermissionsAsync() => Task.CompletedTask;
    public bool CanPickRingtone => false;
    public string RingtoneName => "";
    public Task<bool> PickRingtoneAsync() => Task.FromResult(false);
    public Task ResetRingtoneAsync() => Task.CompletedTask;
    public Task SetVibrateAsync(bool on) => Task.CompletedTask;
    public Task OpenExternalAsync(string url) => mr.OpenUrl(url);
    public Task SaveTextFileAsync(string fileName, string mime, string content) => mr.Download(fileName, mime, content);
#pragma warning disable CS0067 // tidak dipakai di browser
    public event Action<long>? DoseOpened;
    public event Action? Resumed;
#pragma warning restore CS0067
    public long? TakePendingDose() => null;
}
