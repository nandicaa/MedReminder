using Android.Content;
using Android.Media;
using Android.OS;
using Android.Speech.Tts;
using Java.Util;

namespace MedReminder.Mobile;

/// <summary>
/// Mengucapkan nama obat saat alarm berbunyi, mis. "Siti, waktunya minum Amoksisilin. 1 kapsul, sesudah makan."
/// Memakai mesin suara (TextToSpeech) bawaan HP dengan bahasa Indonesia bila terpasang, lewat volume alarm.
/// Tidak perlu internet. Satu objek dipakai untuk satu ucapan, lalu ditutup.
/// </summary>
public sealed class Speaker : UtteranceProgressListener, TextToSpeech.IOnInitListener
{
    private const string UtteranceId = "medreminder-ucapan";
    private readonly string _text;
    private readonly long _delayMs;
    private readonly Action? _done;
    private readonly Handler _main = new(Looper.MainLooper!);
    private TextToSpeech? _tts;
    private bool _finished;

    private Speaker(string text, long delayMs, Action? done)
    {
        _text = text;
        _delayMs = delayMs;
        _done = done;
    }

    /// <summary>
    /// Ucapkan teks setelah jeda (supaya bunyi alarm terdengar dulu). done dipanggil sekali saat selesai, gagal,
    /// atau paling lambat setelah maxMs, untuk menutup BroadcastReceiver.GoAsync.
    /// </summary>
    public static void Say(Context ctx, string text, long delayMs = 2500, long maxMs = 9000, Action? done = null)
    {
        if (string.IsNullOrWhiteSpace(text)) { done?.Invoke(); return; }
        var s = new Speaker(text, delayMs, done);
        try
        {
            s._tts = new TextToSpeech(ctx.ApplicationContext, s);
            s._main.PostDelayed(s.Finish, maxMs);
        }
        catch (Exception)
        {
            s.Finish();
        }
    }

    public void OnInit(OperationResult status)
    {
        var tts = _tts;
        if (status != OperationResult.Success || tts is null) { Finish(); return; }
        try
        {
            var id = Locale.ForLanguageTag("id-ID")!;
            if (tts.IsLanguageAvailable(id) >= LanguageAvailableResult.Available) tts.SetLanguage(id);
            tts.SetAudioAttributes(new AudioAttributes.Builder()
                .SetUsage(AudioUsageKind.Alarm)!
                .SetContentType(AudioContentType.Speech)!
                .Build()!);
            tts.SetSpeechRate(0.9f);
            tts.SetOnUtteranceProgressListener(this);
            tts.PlaySilentUtterance(_delayMs, QueueMode.Flush, "jeda");
            tts.Speak(_text, QueueMode.Add, null, UtteranceId);
        }
        catch (Exception)
        {
            Finish();
        }
    }

    public override void OnStart(string? utteranceId) { }

    public override void OnDone(string? utteranceId)
    {
        if (utteranceId == UtteranceId) _main.Post(Finish);
    }

#pragma warning disable CS0672, CS0618 // OnError(string) wajib ditimpa walau sudah usang
    public override void OnError(string? utteranceId) => _main.Post(Finish);
#pragma warning restore CS0672, CS0618

    private void Finish()
    {
        if (_finished) return;
        _finished = true;
        try { _tts?.Stop(); _tts?.Shutdown(); } catch (Exception) { }
        _tts = null;
        _done?.Invoke();
    }
}
