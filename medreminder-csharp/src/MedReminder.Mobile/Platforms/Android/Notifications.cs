using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.Graphics.Drawables;
using Android.Media;

namespace MedReminder.Mobile;

/// <summary>Notifikasi alarm minum obat: suara alarm, getar, dan layar penuh saat HP terkunci.</summary>
public static class Notifications
{
    private const string Channel = "alarm_minum_obat";

    private static NotificationManager Manager(Context ctx) => (NotificationManager)ctx.GetSystemService(Context.NotificationService)!;

    public static void CreateChannel(Context ctx)
    {
        var nm = Manager(ctx);
        if (nm.GetNotificationChannel(Channel) is not null) return;
        var channel = new NotificationChannel(Channel, "Alarm minum obat", NotificationImportance.High)
        {
            Description = "Pengingat saat jam minum obat tiba",
            LockscreenVisibility = NotificationVisibility.Public,
        };
        channel.EnableVibration(true);
        channel.SetVibrationPattern([0, 600, 300, 600, 300, 600]);
        channel.SetSound(RingtoneManager.GetDefaultUri(RingtoneType.Alarm),
            new AudioAttributes.Builder()
                .SetUsage(AudioUsageKind.Alarm)!
                .SetContentType(AudioContentType.Sonification)!
                .Build());
        nm.CreateNotificationChannel(channel);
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
        var notification = new Notification.Builder(ctx, Channel)
            .SetSmallIcon(Resource.Drawable.ic_notification)!
            .SetColor(unchecked((int)0xFF2F5BEA))!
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
