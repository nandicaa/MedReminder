using System.Text.Json;
using Android.App;
using Android.Content;
using Android.OS;

namespace MedReminder.Mobile;

/// <summary>Satu dosis yang dijadwalkan di HP. At = waktu jadwal dalam milidetik sejak 1970 (UTC).
/// Speech = kalimat yang diucapkan saat alarm berbunyi (null = tanpa ucapan).</summary>
public sealed record AlarmDose(long Id, long At, string Title, string Body, string Until, string? Speech = null);

/// <summary>
/// Menjadwalkan alarm minum obat di HP dengan AlarmManager.
/// Setiap dosis berbunyi pada jamnya, lalu diulang tiap 5 menit selama 30 menit (6 kali).
/// Alarm tetap berbunyi walau aplikasi ditutup dan tanpa internet.
/// Daftar dosis disimpan di SharedPreferences supaya bisa dijadwalkan ulang setelah HP dinyalakan ulang.
/// </summary>
public static class AlarmScheduler
{
    public const string Action = "id.medreminder.app.ALARM";
    public const int RepeatCount = 6;
    public const long RepeatMs = 5 * 60 * 1000L;
    public const long TestId = 0;

    private const string Prefs = "medreminder_alarms";
    private const string Key = "doses";
    private static readonly object Gate = new();

    public static void ReplaceAll(Context ctx, IReadOnlyList<AlarmDose> doses)
    {
        lock (Gate)
        {
            foreach (var d in Load(ctx)) CancelAlarms(ctx, d.Id);
            Save(ctx, doses);
            foreach (var d in doses) Schedule(ctx, d);
        }
    }

    public static void CancelDose(Context ctx, long id)
    {
        lock (Gate)
        {
            CancelAlarms(ctx, id);
            Save(ctx, Load(ctx).Where(d => d.Id != id).ToList());
        }
    }

    public static void CancelAll(Context ctx)
    {
        lock (Gate)
        {
            foreach (var d in Load(ctx)) CancelAlarms(ctx, d.Id);
            Save(ctx, []);
        }
    }

    /// <summary>Setelah HP dinyalakan ulang, jam diubah, atau izin alarm berubah.</summary>
    public static void RescheduleAll(Context ctx)
    {
        lock (Gate)
        {
            foreach (var d in Load(ctx)) Schedule(ctx, d);
        }
    }

    public static bool IsScheduled(Context ctx, long id)
    {
        lock (Gate) return Load(ctx).Any(d => d.Id == id);
    }

    public static void ScheduleTest(Context ctx)
    {
        var d = new AlarmDose(TestId, Now() + 3000, "Uji alarm MedReminder", "Seperti inilah pengingat minum obat.", "",
            "Uji alarm MedReminder. Seperti inilah pengingat minum obat.");
        SetAlarm(ctx, d, 0, d.At);
    }

    public static bool CanExact(Context ctx)
    {
        if (!OperatingSystem.IsAndroidVersionAtLeast(31)) return true;
        var am = (AlarmManager)ctx.GetSystemService(Context.AlarmService)!;
        return am.CanScheduleExactAlarms();
    }

    private static long Now() => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

    private static void Schedule(Context ctx, AlarmDose d)
    {
        var now = Now();
        for (var k = 0; k < RepeatCount; k++)
        {
            var t = d.At + k * RepeatMs;
            if (t > now) SetAlarm(ctx, d, k, t);
        }
    }

    private static void SetAlarm(Context ctx, AlarmDose d, int k, long t)
    {
        var am = (AlarmManager)ctx.GetSystemService(Context.AlarmService)!;
        var intent = new Intent(ctx, typeof(AlarmReceiver))
            .SetAction(Action)
            .PutExtra("id", d.Id)
            .PutExtra("k", k)
            .PutExtra("title", d.Title)
            .PutExtra("body", d.Body)
            .PutExtra("until", d.Until)
            .PutExtra("speak", d.Speech);
        var pi = PendingIntent.GetBroadcast(ctx, RequestCode(d.Id, k), intent, PendingIntentFlags.UpdateCurrent | PendingIntentFlags.Immutable)!;
        if (CanExact(ctx))
            am.SetExactAndAllowWhileIdle(AlarmType.RtcWakeup, t, pi);
        else
            // Tanpa izin alarm tepat waktu, Android bisa menunda alarm beberapa menit
            am.SetAndAllowWhileIdle(AlarmType.RtcWakeup, t, pi);
    }

    private static void CancelAlarms(Context ctx, long id)
    {
        var am = (AlarmManager)ctx.GetSystemService(Context.AlarmService)!;
        for (var k = 0; k < RepeatCount; k++)
        {
            var intent = new Intent(ctx, typeof(AlarmReceiver)).SetAction(Action);
            var pi = PendingIntent.GetBroadcast(ctx, RequestCode(id, k), intent, PendingIntentFlags.NoCreate | PendingIntentFlags.Immutable);
            if (pi is null) continue;
            am.Cancel(pi);
            pi.Cancel();
        }
    }

    /// <summary>Kode unik per dosis dan per ulangan; tetap di bawah batas int.</summary>
    private static int RequestCode(long id, int k) => (int)((id % 100_000_000L) * 10L + k);

    private static ISharedPreferences P(Context ctx) => ctx.GetSharedPreferences(Prefs, FileCreationMode.Private)!;

    private static List<AlarmDose> Load(Context ctx)
    {
        try { return JsonSerializer.Deserialize<List<AlarmDose>>(P(ctx).GetString(Key, "[]") ?? "[]") ?? []; }
        catch (JsonException) { return []; }
    }

    private static void Save(Context ctx, IReadOnlyList<AlarmDose> doses) =>
        P(ctx).Edit()!.PutString(Key, JsonSerializer.Serialize(doses))!.Apply();
}

/// <summary>Dipanggil AlarmManager saat jam minum obat (atau ulangan 5 menitnya) tiba.</summary>
[BroadcastReceiver(Enabled = true, Exported = false)]
public sealed class AlarmReceiver : BroadcastReceiver
{
    public override void OnReceive(Context? context, Intent? intent)
    {
        if (context is null || intent is null) return;
        var id = intent.GetLongExtra("id", -1);
        if (id < 0) return;
        // Dosis yang sudah dikonfirmasi dengan swafoto tidak dibunyikan lagi
        if (id != AlarmScheduler.TestId && !AlarmScheduler.IsScheduled(context, id)) return;
        Notifications.ShowDose(context, id, intent.GetIntExtra("k", 0),
            intent.GetStringExtra("title") ?? "Saatnya minum obat",
            intent.GetStringExtra("body") ?? "",
            intent.GetStringExtra("until") ?? "");
        // Ucapkan nama obat setelah bunyi alarm. GoAsync menahan receiver tetap hidup sampai ucapan selesai.
        var speech = intent.GetStringExtra("speak");
        if (string.IsNullOrWhiteSpace(speech)) return;
        var pending = GoAsync();
        Speaker.Say(context, speech, done: () => pending?.Finish());
    }
}

/// <summary>Alarm Android hilang saat HP dimatikan; jadwalkan ulang setelah HP menyala atau jam berubah.</summary>
[BroadcastReceiver(Enabled = true, Exported = true)]
[IntentFilter([
    Intent.ActionBootCompleted, Intent.ActionMyPackageReplaced, Intent.ActionTimeChanged, Intent.ActionTimezoneChanged,
    "android.app.action.SCHEDULE_EXACT_ALARM_PERMISSION_STATE_CHANGED"])]
public sealed class BootReceiver : BroadcastReceiver
{
    public override void OnReceive(Context? context, Intent? intent)
    {
        if (context is not null) AlarmScheduler.RescheduleAll(context);
    }
}
