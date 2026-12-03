using MedReminder.Core;
using MedReminder.UI.Services;
using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;

namespace MedReminder.UI.Pages.Patient;

public enum ModalKind { None, Alarm, Camera, Success, MedForm, Refill, Photo, Server, Confirm }

/// <summary>
/// Aplikasi pasien. Jadwal dosis dibuat server. Halaman ini membunyikan alarm dan meminta swafoto (wajib) sebagai bukti.
/// Dipakai di browser (Blazor di server) dan di aplikasi Android (.NET MAUI).
/// </summary>
public partial class PatientPage
{
    [Inject] public PatientState S { get; set; } = default!;
    [Inject] public Toasts Toasts { get; set; } = default!;
    [Inject] public Mr Mr { get; set; } = default!;
    [Inject] public NavigationManager Nav { get; set; } = default!;

    public Fmt F => S.Fmt;
    public bool Native => S.Platform.IsNative;
    public string Tab { get; private set; } = "hari";
    public bool AudioOk { get; private set; }

    private static readonly (string, string, string)[] Tabs =
        [("hari", "Hari ini", "home"), ("obat", "Obat", "pill"), ("riwayat", "Riwayat", "chart"), ("pengawas", "Pengawas", "users")];

    private static readonly (string, string)[] AuthPoints =
        [("bell", "Alarm di setiap jam minum obat"), ("camera", "Swafoto sebagai bukti sudah minum"), ("users", "Keluarga ikut memantau dari jauh")];

    private bool booted;
    private ModalKind modal;
    private DoseDto? alarmDose;
    private DoseDto? cameraDose;
    private PoseDef cameraPose = Poses.All[0];
    private MedicationDto? editMed;
    private MedicationDto? refillMed;
    private long? photoId;
    private long? pendingDose;

    private sealed class SuccessInfo
    {
        public required DoseDto Dose { get; init; }
        public required string Type { get; init; }
        public DateTime At { get; init; } = DateTime.UtcNow;
        public bool FaceOk { get; init; }
        public string PoseCheck { get; init; } = PoseChecks.Unverified;
        public AnalysisResult? Result { get; init; }
    }
    private SuccessInfo? success;

    private sealed record ConfirmInfo(string Title, string Text, string Ok, bool Danger, TaskCompletionSource<bool> Answer);
    private ConfirmInfo? confirm;

    private readonly Dictionary<long, DateTime> rung = [];
    private readonly Dictionary<long, int> ringCount = [];
    private Timer? tickTimer, refreshTimer;
    private DotNetObjectReference<PatientPage>? self;
    private bool disposed;

    /* ---------- Mulai ---------- */

    protected override async Task OnInitializedAsync()
    {
        S.Api.Unauthorized += OnUnauthorized;
        S.Platform.DoseOpened += OnDoseOpened;
        S.Platform.Resumed += OnResumed;
        await S.Boot();
        booted = true;
        pendingDose ??= S.Platform.TakePendingDose();
        tickTimer = new Timer(_ => _ = InvokeAsync(Tick), null, TimeSpan.FromMilliseconds(600), TimeSpan.FromSeconds(10));
        refreshTimer = new Timer(_ => _ = InvokeAsync(RefreshQuietly), null, TimeSpan.FromSeconds(60), TimeSpan.FromSeconds(60));
    }

    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        if (firstRender)
        {
            self = DotNetObjectReference.Create(this);
            await Mr.Quiet(() => Mr.Watch(self));
        }
        if (booted && pendingDose is long id && S.User is not null)
        {
            pendingDose = null;
            await OpenDose(id);
        }
    }

    public async ValueTask DisposeAsync()
    {
        disposed = true;
        S.Api.Unauthorized -= OnUnauthorized;
        S.Platform.DoseOpened -= OnDoseOpened;
        S.Platform.Resumed -= OnResumed;
        tickTimer?.Dispose();
        refreshTimer?.Dispose();
        if (self is not null)
        {
            await Mr.Quiet(() => Mr.Unwatch(self));
            self.Dispose();
        }
        await Mr.Quiet(() => Mr.CamStop());
    }

    private void OnUnauthorized(string role)
    {
        if (role != PatientState.Role) return;
        _ = InvokeAsync(() =>
        {
            S.Expired();
            modal = ModalKind.None;
            Toasts.Show("Sesi berakhir. Silakan masuk lagi.", true);
            StateHasChanged();
        });
    }

    // Notifikasi alarm di HP diketuk
    private void OnDoseOpened(long id) => _ = InvokeAsync(async () =>
    {
        if (!booted || S.User is null) { pendingDose = id; return; }
        await OpenDose(id);
        StateHasChanged();
    });

    // Aplikasi Android dibuka kembali
    private void OnResumed() => _ = InvokeAsync(async () => { await RefreshQuietly(); await Tick(); });

    [JSInvokable]
    public async Task OnVisible()
    {
        if (S.User is null) return;
        await S.Refresh();
        await Tick();
    }

    [JSInvokable]
    public Task OnEscape()
    {
        if (modal is ModalKind.Alarm or ModalKind.Photo or ModalKind.MedForm or ModalKind.Refill or ModalKind.Server) CloseModal();
        else if (modal == ModalKind.Confirm) AnswerConfirm(false);
        else if (modal == ModalKind.Camera) CameraClosed();
        StateHasChanged();
        return Task.CompletedTask;
    }

    private async Task RefreshQuietly()
    {
        if (disposed || S.User is null) return;
        await S.Refresh();
        StateHasChanged();
    }

    private async Task SignedIn((AuthResponse Response, bool Registered) r)
    {
        try { await S.SignIn(r.Response); }
        catch (ApiException e) { Toasts.Show(e.Message, true); }
        Tab = "hari";
        if (r.Registered) Toasts.Show("Akun dibuat. Ikuti langkah awal di layar ini.");
    }

    /* ---------- Alarm ---------- */

    private async Task Tick()
    {
        if (disposed || S.User is null) return;
        if (!Native) AudioOk = await Mr.AudioReady().ConfigureAwait(true);
        var now = DateTime.UtcNow;
        var due = S.DueNow();
        // Alarm ditunda (bukan dilewati) selama kamera, formulir, atau layar berhasil sedang terbuka
        var busy = modal is ModalKind.Camera or ModalKind.MedForm or ModalKind.Refill or ModalKind.Success or ModalKind.Confirm or ModalKind.Server;
        if (!busy)
        {
            foreach (var d in due)
            {
                if (!rung.TryGetValue(d.Id, out var last) || now - last >= Schedule.Repeat)
                {
                    rung[d.Id] = now;
                    await SoundAlarm(d);
                    break;
                }
            }
        }
        if (modal == ModalKind.Alarm && alarmDose is not null && !due.Any(d => d.Id == alarmDose.Id)) CloseModal();
        StateHasChanged();
    }

    private async Task SoundAlarm(DoseDto d)
    {
        ringCount[d.Id] = ringCount.GetValueOrDefault(d.Id) + 1;
        if (!Native)
        {
            // Di Android bunyi dan getar datang dari alarm HP
            await Mr.Quiet(async () =>
            {
                await Mr.Beep();
                await Mr.Vibrate();
                await Mr.Notify("Saatnya minum " + d.Medication,
                    $"{PatientState.DoseLabel(d)} (jadwal {F.Hm(d.ScheduledAt)}). Buka MedReminder untuk berswafoto.", "dose-" + d.Id);
            });
            // Nama obat diucapkan setelah bunyi alarm (bisa dimatikan di tab Akun)
            if (S.SpeechFor(d) is { } speech) await Mr.Quiet(() => S.Platform.SpeakAsync(speech));
        }
        alarmDose = d;
        modal = ModalKind.Alarm;
    }

    /* ---------- Tindakan dari tab ---------- */

    // Tombol di komponen anak memakai P.On(...) supaya halaman ini (beserta jendela) ikut digambar ulang
    public EventCallback On(Func<Task> f) => EventCallback.Factory.Create(this, f);
    public EventCallback On(Action f) => EventCallback.Factory.Create(this, f);

    public async Task SetTab(string tab)
    {
        Tab = tab;
        if (tab == "riwayat") S.ResetHistory();
        modal = ModalKind.None;
        await Mr.Quiet(() => Mr.ScrollTop());
    }

    public void CloseModal()
    {
        modal = ModalKind.None;
        alarmDose = null;
        success = null;
        _ = InvokeAsync(async () => { await Task.Delay(300); await Tick(); });
    }

    public Task<bool> Confirm(string title, string text, string ok, bool danger = false)
    {
        var tcs = new TaskCompletionSource<bool>();
        confirm = new ConfirmInfo(title, text, ok, danger, tcs);
        modal = ModalKind.Confirm;
        StateHasChanged();
        return tcs.Task;
    }

    private void AnswerConfirm(bool yes)
    {
        var c = confirm;
        confirm = null;
        modal = ModalKind.None;
        c?.Answer.TrySetResult(yes);
    }

    public async Task Retry()
    {
        await S.LoadAll();
        await S.FlushQueue();
        Toasts.Show(S.Online ? "Tersambung kembali" : "Server masih belum dapat dihubungi", !S.Online);
    }

    public void OpenServer() => modal = ModalKind.Server;

    /// <summary>Website pengawas: di browser halaman /pengawas; di aplikasi Android dibuka di browser HP.</summary>
    public async Task OpenSupervisorSite()
    {
        if (!Native) { Nav.NavigateTo("pengawas"); return; }
        if (S.Api.Endpoint.BaseUri is null) { Toasts.Show("Isi alamat server terlebih dahulu.", true); return; }
        await S.Platform.OpenExternalAsync(S.Api.Endpoint.DisplayAddress + "/pengawas");
    }

    public void OpenMedForm(MedicationDto? med)
    {
        if (!S.Online) { Toasts.Show("Menambah atau mengubah obat butuh koneksi ke server.", true); return; }
        editMed = med;
        modal = ModalKind.MedForm;
    }

    private async Task MedSaved((MedicationResponse R, bool Edited) e)
    {
        modal = ModalKind.None;
        editMed = null;
        Toasts.Show(e.Edited
            ? $"{e.R.Medication.Name} diperbarui{(e.R.ScheduleChanged == true ? ", jadwal mendatang dibuat ulang" : "")}"
            : $"{e.R.Medication.Name} disimpan. Alarm tiap {e.R.Medication.Interval}.");
        await Task.CompletedTask;
    }

    public void OpenRefill(MedicationDto med)
    {
        if (!S.Online) { Toasts.Show("Isi ulang stok butuh koneksi ke server.", true); return; }
        refillMed = med;
        modal = ModalKind.Refill;
    }

    private void Refilled(MedicationDto m)
    {
        modal = ModalKind.None;
        refillMed = null;
        Toasts.Show($"Stok {m.Name} sekarang {Fmt.Q(m.Stock)}");
    }

    public async Task DeleteMed(MedicationDto m)
    {
        if (!await Confirm($"Hapus {m.Name}?", "Jadwal mendatang ikut dihapus. Riwayat yang sudah lewat tetap tersimpan.", "Hapus", true)) return;
        try
        {
            await S.DeleteMedication(m.Id);
            Toasts.Show($"{m.Name} dihapus");
        }
        catch (ApiException e) { Toasts.Show(e.Message, true); }
    }

    public void ViewPhoto(long id)
    {
        if (!S.PhotoIds.Contains(id)) { Toasts.Show("Foto bukti sudah dihapus."); return; }
        photoId = id;
        modal = ModalKind.Photo;
    }

    public async Task DeletePhotos()
    {
        if (!await Confirm("Hapus semua foto bukti?", "Foto di perangkat ini dihapus permanen. Status dosis di server tidak berubah.", "Hapus foto", true)) return;
        await S.DeletePhotos();
        Toasts.Show("Semua foto bukti dihapus");
    }

    public async Task Unlink(LinkedSupervisor l)
    {
        if (!await Confirm($"Lepas {l.Name}?", "Pengawas ini tidak bisa lagi melihat data dosismu.", "Lepas", true)) return;
        try { await S.Unlink(l.Id); }
        catch (ApiException e) { Toasts.Show(e.Message, true); }
    }

    public async Task Logout()
    {
        var n = S.Queue.Count;
        if (n > 0 && !await Confirm("Keluar sekarang?",
                $"{n} konfirmasi belum terkirim. Konfirmasi itu tetap tersimpan di perangkat ini dan dikirim saat kamu masuk lagi.", "Keluar"))
            return;
        await S.SignOut();
        Tab = "hari";
    }

    /* ---------- Suara dan notifikasi ---------- */

    public async Task SetupSound()
    {
        if (Native)
        {
            // Minta izin notifikasi dan alarm tepat waktu, lalu bunyikan alarm uji dalam 3 detik
            await S.Platform.RequestAlarmPermissionsAsync();
            await S.Platform.TestAlarmAsync();
            await S.SaveSetup(s => s.Sound = true);
            Toasts.Show("Alarm uji akan berbunyi dalam 3 detik.");
            return;
        }
        // Tombol ini memakai data-mr-gesture="notify": mr.js menyalakan suara dan meminta izin notifikasi langsung dari ketukan
        await Task.Delay(250);
        await Mr.Quiet(async () =>
        {
            AudioOk = await Mr.Beep();
            await Mr.Notify("MedReminder", "Notifikasi aktif. Seperti inilah pengingat minum obat.", "test");
        });
        await S.SaveSetup(s => s.Sound = true);
        Toasts.Show(AudioOk ? "Suara aktif. Kamu seharusnya mendengar bunyi alarm." : "Ketuk sekali lagi untuk menyalakan suara.", !AudioOk);
    }

    public async Task TestSound()
    {
        if (Native)
        {
            await S.Platform.TestAlarmAsync();
            Toasts.Show("Alarm uji akan berbunyi dalam 3 detik.");
            return;
        }
        await Task.Delay(150);
        await Mr.Quiet(async () => { AudioOk = await Mr.Beep(); await Mr.Notify("MedReminder", "Uji notifikasi.", "test"); });
        if (S.Speak) await Mr.Quiet(() => Mr.Speak("Uji alarm MedReminder. Seperti inilah pengingat minum obat."));
    }

    public async Task RequestPermissions() => await S.Platform.RequestAlarmPermissionsAsync();

    private List<RenderFragment> Banners()
    {
        var list = new List<RenderFragment>();
        if (!Native && !AudioOk)
            list.Add(Banner("info", "volume", "Ketuk <strong>Aktifkan suara</strong> agar alarm bisa berbunyi di halaman ini.", "Aktifkan suara", SetupSound, primary: true, gesture: true));
        if (Native && (!S.Platform.CanNotify || !S.Platform.CanScheduleExactAlarms))
            list.Add(Banner("miss", "bell", !S.Platform.CanNotify
                ? "Notifikasi MedReminder dimatikan, jadi alarm tidak akan terdengar."
                : "Izin alarm tepat waktu belum diberikan, jadi alarm bisa terlambat.", "Atur izin", RequestPermissions));
        if (!S.Online)
            list.Add(Banner("miss", "wifiOff", "Tidak tersambung ke server. Jadwal tetap berjalan, foto konfirmasi dikirim otomatis saat tersambung lagi.", "Coba lagi", Retry));
        return list;
    }

    private RenderFragment Banner(string kind, string icon, string html, string button, Func<Task> act, bool primary = false, bool gesture = false) => b =>
    {
        b.OpenElement(0, "div");
        b.AddAttribute(1, "class", "banner " + kind);
        b.OpenElement(2, "div");
        b.AddAttribute(3, "class", "msg");
        b.AddContent(4, Ui.Icon(icon));
        b.OpenElement(5, "span");
        b.AddContent(6, new MarkupString(html));
        b.CloseElement();
        b.CloseElement();
        b.OpenElement(7, "button");
        b.AddAttribute(8, "class", primary ? "btn sm primary" : "btn sm");
        if (gesture) b.AddAttribute(9, "data-mr-gesture", "notify");
        b.AddAttribute(10, "onclick", EventCallback.Factory.Create(this, act));
        b.AddContent(11, button);
        b.CloseElement();
        b.CloseElement();
    };

    /* ---------- Kamera dan swafoto (wajib) ---------- */

    /// <summary>Buka kamera untuk dosis (id) atau untuk mencoba kamera (null).</summary>
    public async Task OpenCamera(long? id)
    {
        var d = id is null ? null : S.Doses.FirstOrDefault(x => x.Id == id);
        if (id is not null && (d is null || !S.IsDue(d)))
        {
            Toasts.Show("Dosis ini sudah tidak bisa dikonfirmasi.");
            modal = ModalKind.None;
            return;
        }
        cameraDose = d;
        cameraPose = Poses.Random();
        alarmDose = null;
        modal = ModalKind.Camera;
        await Mr.Quiet(() => Mr.Preload(d is null ? null : S.MedOf(d)?.Type));
    }

    // Dari notifikasi alarm di HP
    private async Task OpenDose(long id)
    {
        var d = S.Doses.FirstOrDefault(x => x.Id == id);
        Tab = "hari";
        if (d is not null && S.IsDue(d)) { await OpenCamera(id); return; }
        modal = ModalKind.None;
        if (d is not null && d.Status != DoseStatus.Scheduled)
            Toasts.Show($"{d.Medication} sudah tercatat {Ui.StatusText[d.Status].ToLowerInvariant()}.");
        else if (d is not null)
            Toasts.Show("Batas konfirmasi dosis ini sudah lewat.", true);
    }

    private void CameraClosed()
    {
        modal = ModalKind.None;
        cameraDose = null;
        _ = Mr.Quiet(() => Mr.CamStop());
        _ = InvokeAsync(async () => { await Task.Delay(300); await Tick(); });
    }

    private async Task CameraTested(bool faceOk)
    {
        modal = ModalKind.None;
        await S.SaveSetup(s => s.Camera = true);
        Toasts.Show(faceOk ? "Kamera dan pemeriksaan wajah berfungsi." : "Kamera berfungsi. Pemeriksaan wajah tidak tersedia di perangkat ini, foto tetap diterima.");
    }

    // Swafoto tersimpan dan dosis masuk antrean beserta hasil pemeriksaan pose dan obat
    private async Task PhotoRecorded(CameraModal.Recorded r)
    {
        var type = S.MedOf(r.Dose)?.Type ?? MedTypes.Pill;
        success = new SuccessInfo { Dose = r.Dose, Type = type, FaceOk = r.FaceOk, PoseCheck = r.PoseCheck, Result = r.Analysis };
        modal = ModalKind.Success;
        rung.Remove(r.Dose.Id);
        await Mr.Quiet(() => Mr.CamForget());
        StateHasChanged();
        await S.FlushQueue();
        StateHasChanged();
    }
}
