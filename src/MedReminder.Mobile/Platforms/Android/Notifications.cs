using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.Graphics.Drawables;
using Android.Media;

namespace MedReminder.Mobile;

/// <summary>
/// Pilihan dering di HP ini (nada dan getar). Disimpan di SharedPreferences biasa supaya bisa dibaca
/// juga saat alarm membangunkan aplikasi sebelum MAUI siap.
/// </summary>
public static class RingPrefs
{
    private static ISharedPreferences Prefs(Context ctx) => ctx.GetSharedPreferences("medreminder_ring", FileCreationMode.Private)!;
    public static string? Uri(Context ctx) { var u = Prefs(ctx).GetString("uri", null); return string.IsNullOrEmpty(u) ? null : u; }
    public static string? Name(Context ctx) => Prefs(ctx).GetString("name", null);
    public static bool Vibrate(Context ctx) => Prefs(ctx).GetBoolean("vibrate", true);
    public static int Generation(Context ctx) => Prefs(ctx).GetInt("gen", 0);
    public static void SetRingtone(Context ctx, string? uri, string? name) => Prefs(ctx).Edit()!.PutString("uri", uri)!.PutString("name", name)!.Apply();
    public static void SetVibrate(Context ctx, bool on) => Prefs(ctx).Edit()!.PutBoolean("vibrate", on)!.Apply();
    public static int NextGeneration(Context ctx) { var g = Generation(ctx) + 1; Prefs(ctx).Edit()!.PutInt("gen", g)!.Commit(); return g; }
}

/// <summary>Notifikasi alarm minum obat: suara alarm, getar, dan layar penuh saat HP terkunci.</summary>
public static class Notifications
{
    private const string BaseChannel = "alarm_minum_obat";

    /// <summary>
    /// Android tidak mengizinkan nada dan getar kanal diubah setelah dibuat, jadi tiap pilihan baru
    /// membuat kanal baru dengan nomor generasi berikutnya (generasi 0 memakai nama lama).
    /// </summary>
    private static string Channel(Context ctx)
    {
        var g = RingPrefs.Generation(ctx);
        return g == 0 ? BaseChannel : $"{BaseChannel}_{g}";
    }

    private static NotificationManager Manager(Context ctx) => (NotificationManager)ctx.GetSystemService(Context.NotificationService)!;

    public static void CreateChannel(Context ctx)
    {
        var nm = Manager(ctx);
        var id = Channel(ctx);
        if (nm.GetNotificationChannel(id) is not null) return;
        var channel = new NotificationChannel(id, "Alarm minum obat", NotificationImportance.High)
        {
            Description = "Pengingat saat jam minum obat tiba",
            LockscreenVisibility = NotificationVisibility.Public,
        };
        var vibrate = RingPrefs.Vibrate(ctx);
        channel.EnableVibration(vibrate);
        if (vibrate) channel.SetVibrationPattern([0, 600, 300, 600, 300, 600]);
        var saved = RingPrefs.Uri(ctx);
        var sound = saved is null ? RingtoneManager.GetDefaultUri(RingtoneType.Alarm) : Android.Net.Uri.Parse(saved);
        channel.SetSound(sound,
            new AudioAttributes.Builder()
                .SetUsage(AudioUsageKind.Alarm)!
                .SetContentType(AudioContentType.Sonification)!
                .Build());
        nm.CreateNotificationChannel(channel);
    }

    /// <summary>Nada atau getar berubah: hapus kanal lama dan buat yang baru.</summary>
    public static void RebuildChannel(Context ctx)
    {
        var nm = Manager(ctx);
        foreach (var c in nm.NotificationChannels ?? [])
            if (c.Id is not null && c.Id.StartsWith(BaseChannel, StringComparison.Ordinal)) nm.DeleteNotificationChannel(c.Id);
        RingPrefs.NextGeneration(ctx);
        CreateChannel(ctx);
    }

    public static bool Enabled(Context ctx) => Manager(ctx).AreNotificationsEnabled();

    public static bool CanUseFullScreen(Context ctx) =>
        !OperatingSystem.IsAndroidVersionAtLeast(34) || Manager(ctx).CanUseFullScreenIntent();

    public static void ShowDose(Context ctx, long id, int repeat, string title, string body, string until)
    {
        if (OperatingSystem.IsAndroidVersionAtLeast(33) &&
            ctx.CheckSelfPermission(Android.Manifest.Permission.PostNotifications) != Permission.Granted)
            return;
        CreateChannel(ctx);

        var open = new Intent(ctx, typeof(MainActivity))
            .AddFlags(ActivityFlags.NewTask | ActivityFlags.SingleTop)
            .PutExtra(MainActivity.ExtraDoseId, id);
        var pi = PendingIntent.GetActivity(ctx, NotificationId(id), open, PendingIntentFlags.UpdateCurrent | PendingIntentFlags.Immutable)!;

        var text = body;
        if (until.Length > 0) text += (text.Length == 0 ? "" : " · ") + "Konfirmasi sebelum " + until;
        if (repeat > 0) text += $" · Pengingat ke-{repeat + 1}";

        var action = new Notification.Action.Builder(Icon.CreateWithResource(ctx, Resource.Drawable.ic_notification), "Ambil foto", pi).Build();
        var notification = new Notification.Builder(ctx, Channel(ctx))
            .SetSmallIcon(Resource.Drawable.ic_notification)!
            .SetColor(unchecked((int)0xFF0B6FC2))!
            .SetContentTitle(title)!
            .SetContentText(text)!
            .SetStyle(new Notification.BigTextStyle().BigText(text))!
            .SetCategory(Notification.CategoryAlarm)!
            .SetVisibility(NotificationVisibility.Public)!
            .SetAutoCancel(true)!
            .SetContentIntent(pi)!
            .SetFullScreenIntent(pi, true)!
            .AddAction(action)!
            .Build();
        Manager(ctx).Notify(NotificationId(id), notification);
    }

    public static void Cancel(Context ctx, long id) => Manager(ctx).Cancel(NotificationId(id));

    private static int NotificationId(long id) => (int)(id % 1_000_000_000L) + 1000;
}
