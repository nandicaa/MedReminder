using MedReminder.Core;

namespace MedReminder.UI.Services;

/// <summary>Konfirmasi swafoto yang belum terkirim ke server (antrean offline).</summary>
public sealed class QueueItem
{
    public long DoseId { get; set; }
    public string Status { get; set; } = DoseStatus.Taken;
    public DateTime DeviceTime { get; set; }
    public string Medication { get; set; } = "";
    public string Pose { get; set; } = "";
    public string FaceCheck { get; set; } = "tidak_diverifikasi";
    public string PoseCheck { get; set; } = PoseChecks.Unverified;
    public string? MedCheck { get; set; }
    public string? Analysis { get; set; }
    public int? AnalysisConfidence { get; set; }
    /// <summary>Analisis foto masih berjalan; ditunggu paling lama 60 detik sebelum dikirim.</summary>
    public bool Analyzing { get; set; }
}

public sealed class SetupFlags
{
    public bool Sound { get; set; }
    public bool Camera { get; set; }
    public bool Dismissed { get; set; }
    /// <summary>true = alarm tidak mengucapkan nama obat (bawaan: diucapkan).</summary>
    public bool NoSpeech { get; set; }
}

public sealed class PatientCache
{
    public List<MedicationDto> Meds { get; set; } = [];
    public List<DoseDto> Doses { get; set; } = [];
    public List<LinkedSupervisor> Links { get; set; } = [];
    public DateTime At { get; set; }
}

/// <summary>
/// Data dan logika aplikasi pasien: jadwal, antrean konfirmasi offline, alarm di HP, riwayat.
/// Jadwal dosis dibuat server. Konfirmasi yang dibuat saat offline disimpan di perangkat dan dikirim ulang otomatis.
/// </summary>
public sealed class PatientState(ApiClient api, Mr mr, IAppPlatform platform, Toasts toasts)
{
    public const string Role = Roles.Patient;
    public UserDto? User { get; private set; }
    public List<MedicationDto> Meds { get; private set; } = [];
    public List<DoseDto> Doses { get; private set; } = [];
    public List<LinkedSupervisor> Links { get; private set; } = [];
    public HistoryResponse? History { get; private set; }
    public string? HistoryError { get; private set; }
    public bool Online { get; private set; } = true;
    public List<QueueItem> Queue { get; private set; } = [];
    public SetupFlags Setup { get; private set; } = new();
    public HashSet<long> PhotoIds { get; private set; } = [];
    public Dictionary<long, AnalysisResult> AnalysisCache { get; private set; } = [];
    public Fmt Fmt { get; private set; } = Fmt.For(null);

    public ApiClient Api => api;
    public IAppPlatform Platform => platform;

    private string Key(string name) => $"mr_{name}_{User!.Id}";
    public string PhotoKey => Key("photos");

    /* ---------- Status dosis ---------- */
    public bool Queued(long id) => Queue.Any(q => q.DoseId == id);

    public bool IsDue(DoseDto d, DateTime? at = null)
    {
        var now = at ?? DateTime.UtcNow;
        return d.Status == DoseStatus.Scheduled && !Queued(d.Id) && now >= d.ScheduledAt && now < d.ScheduledAt + Schedule.Window;
    }

    /// <summary>Status yang ditampilkan: antre, due (saatnya minum), terlewat, atau status dari server.</summary>
/// <summary>Satu hari di kartu tujuh hari: jumlah dosis yang sudah selesai dan yang diminum.</summary>
    public sealed record DayTally(DateOnly Day, int Total, int Taken);

    /// <summary>
    /// Hitungan hari berturut-turut tanpa dosis terlewat (mundur dari hari ini; hari tanpa jadwal dilompati)
    /// dan rekap tujuh hari terakhir. Hari ini hanya menghitung dosis yang sudah selesai.
    /// </summary>
    public (int Streak, List<DayTally> Week) Streak()
    {
        var today = Fmt.Today;
        var past = History?.Doses ?? [];
        DayTally Count(DateOnly day)
        {
            if (day == today)
            {
                var fin = Doses.Where(d => Fmt.Day(d.ScheduledAt) == today).Select(ShownStatus)
                    .Where(st => st is "diminum" or "antre" or "terlewat").ToList();
                return new(day, fin.Count, fin.Count(st => st != "terlewat"));
            }
            var list = past.Where(d => Fmt.Day(d.ScheduledAt) == day).ToList();
            return new(day, list.Count, list.Count(d => d.Status == DoseStatus.Taken));
        }
        var week = Enumerable.Range(0, 7).Select(i => Count(today.AddDays(i - 6))).ToList();
        var streak = 0;
        for (var day = today; day >= today.AddDays(-29); day = day.AddDays(-1))
        {
            var c = Count(day);
            if (c.Total == 0) continue;
            if (c.Taken < c.Total) break;
            streak++;
        }
        return (streak, week);
    }

    public string ShownStatus(DoseDto d)
    {
        if (Queued(d.Id)) return "antre";
        if (IsDue(d)) return "due";
        if (d.Status == DoseStatus.Scheduled && DateTime.UtcNow >= d.ScheduledAt + Schedule.Window) return DoseStatus.Missed;
        return d.Status;
    }

    public List<DoseDto> DueNow() => Doses.Where(d => IsDue(d)).OrderBy(d => d.ScheduledAt).ToList();
    public MedicationDto? MedOf(DoseDto d) => Meds.FirstOrDefault(m => m.Id == d.MedicationId);
    public static string DoseLabel(DoseDto d) => $"{Fmt.Q(d.QtyPerDose)} {d.Unit}";

    /* ---------- Masuk, daftar, keluar ---------- */

    /// <summary>Saat aplikasi dibuka: pakai sesi tersimpan bila ada.</summary>
    public async Task Boot()
    {
        if (await api.LoadToken(Role) is null) return;
        try
        {
            SetUser((await api.Get<MeResponse>(Role, "auth/me")).User);
            await mr.Set("mr_last_user_pasien", User);
        }
        catch (ApiException e) when (e.Offline)
        {
            var last = await mr.Get<UserDto>("mr_last_user_pasien");
            if (last is not null) SetUser(last);
        }
        catch (ApiException) { User = null; }
        if (User is null) return;
        await LoadLocal();
        try { await LoadAll(); }
        catch (ApiException e) { toasts.Show(e.Message, true); }
        await FlushQueue();
    }

    private void SetUser(UserDto u)
    {
        User = u;
        Fmt = Fmt.For(u.Timezone);
    }

    public async Task SignIn(AuthResponse r)
    {
        await api.SetToken(Role, r.Token);
        SetUser(r.User);
        await mr.Set("mr_last_user_pasien", User);
        History = null;
        await LoadLocal();
        await LoadAll();
        await FlushQueue();
    }

    public async Task SignOut()
    {
        await api.SetToken(Role, null);
        await platform.CancelAllAsync();
        _lastAlarmSig = "";
        User = null;
        Meds = []; Doses = []; Links = []; History = null; Queue = [];
    }

    /// <summary>Server menolak token: sesi berakhir.</summary>
    public void Expired()
    {
        User = null;
        _lastAlarmSig = "";
    }

    private async Task LoadLocal()
    {
        Queue = await mr.Get<List<QueueItem>>(Key("queue")) ?? [];
        Setup = await mr.Get<SetupFlags>(Key("setup")) ?? new();
        AnalysisCache = await mr.Get<Dictionary<long, AnalysisResult>>(Key("analysis")) ?? [];
        PhotoIds = [.. await mr.PhotoIds(PhotoKey)];
    }

    public async Task SaveSetup(Action<SetupFlags> change)
    {
        change(Setup);
        await mr.Set(Key("setup"), Setup);
    }

    private Task SaveQueue() => mr.Set(Key("queue"), Queue);

    /* ---------- Muat data ---------- */

    public async Task LoadAll()
    {
        if (User is null) return;
        var now = DateTime.UtcNow;
        // 7 hari ke depan, supaya alarm di HP tetap berbunyi walau aplikasi beberapa hari tidak dibuka
        var from = Uri.EscapeDataString(now.AddDays(-1).ToString("o"));
        var to = Uri.EscapeDataString(now.AddDays(7).ToString("o"));
        try
        {
            var meds = api.Get<MedicationsResponse>(Role, "medications");
            var doses = api.Get<DosesResponse>(Role, $"doses?from={from}&to={to}");
            var links = api.Get<LinksResponse>(Role, "links");
            await Task.WhenAll(meds, doses, links);
            Meds = meds.Result.Medications;
            Doses = doses.Result.Doses;
            Links = links.Result.Supervisors;
            Online = true;
            await mr.Set(Key("cache"), new PatientCache { Meds = Meds, Doses = Doses, Links = Links, At = DateTime.UtcNow });
        }
        catch (ApiException e) when (e.Offline)
        {
            Online = false;
            var c = await mr.Get<PatientCache>(Key("cache"));
            if (c is not null) { Meds = c.Meds; Doses = c.Doses; Links = c.Links; }
        }
        await SyncAlarms();
    }

    /// <summary>Muat ulang tanpa memunculkan kesalahan (dipanggil berkala dan saat halaman terlihat lagi).</summary>
    public async Task Refresh()
    {
        if (User is null) return;
        try { await LoadAll(); } catch (ApiException) { }
        await FlushQueue();
    }

    // Android: alarm dijadwalkan di HP (AlarmManager) supaya tetap berbunyi saat aplikasi ditutup dan tanpa internet.
    private string _lastAlarmSig = "";
    public async Task SyncAlarms()
    {
        if (!platform.IsNative || User is null) return;
        var now = DateTime.UtcNow;
        var list = Doses
            .Where(d => d.Status == DoseStatus.Scheduled && !Queued(d.Id) && d.ScheduledAt + Schedule.Window > now && d.ScheduledAt < now.AddDays(7))
            .Select(d => new AlarmItem(d.Id, d.ScheduledAt, "Saatnya minum " + d.Medication,
                DoseLabel(d) + (d.Note is null ? "" : " · " + d.Note), Fmt.Hm(d.ScheduledAt + Schedule.Window), SpeechFor(d)))
            .ToList();
        var sig = string.Join("|", list.Select(a => $"{a.Id}@{a.At.Ticks}:{a.Title}:{a.Body}:{a.Speech}"));
        if (sig == _lastAlarmSig) return;
        _lastAlarmSig = sig;
        await platform.ScheduleDosesAsync(list);
    }

    /// <summary>Kirim antrean konfirmasi ke server.</summary>
    public async Task FlushQueue()
    {
        if (User is null) return;
        var now = DateTime.UtcNow;
        // Konfirmasi yang analisis fotonya masih berjalan ditunggu paling lama 60 detik
        var batch = Queue.Where(q => !q.Analyzing || now - q.DeviceTime > TimeSpan.FromSeconds(60)).ToList();
        if (batch.Count == 0) return;
        try
        {
            var r = await api.Post<SyncResponse>(Role, "doses/sync", new SyncRequest
            {
                SentAt = DateTime.UtcNow,
                Updates = batch.Select(q => new SyncUpdate
                {
                    DoseId = q.DoseId, Status = q.Status, DeviceTime = q.DeviceTime, Pose = q.Pose, FaceCheck = q.FaceCheck,
                    PoseCheck = q.PoseCheck, MedCheck = q.MedCheck,
                    Analysis = q.Analysis, AnalysisConfidence = q.AnalysisConfidence,
                }).ToList(),
            });
            Online = true;
            var sent = new HashSet<long>();
            foreach (var res in r.Results)
            {
                sent.Add(res.DoseId);
                var d = Doses.FirstOrDefault(x => x.Id == res.DoseId);
                if (d is not null && res.Status is not null) d.Status = res.Status;
                if (res.Error is not null)
                {
                    var item = batch.FirstOrDefault(x => x.DoseId == res.DoseId);
                    toasts.Show($"Konfirmasi {item?.Medication ?? "dosis"} tidak diterima: {res.Error}", true);
                }
            }
            Queue = Queue.Where(x => !sent.Contains(x.DoseId)).ToList();
            await SaveQueue();
            await SyncAlarms();
            var before = Meds.ToDictionary(m => m.Id, m => m.LowStock);
            Meds = (await api.Get<MedicationsResponse>(Role, "medications")).Medications;
            foreach (var m in Meds)
                if (m.LowStock && !before.GetValueOrDefault(m.Id))
                    toasts.Show($"Stok {m.Name} tinggal {Fmt.Q(m.Stock)}. Segera isi ulang.", true);
        }
        catch (ApiException e)
        {
            if (e.Offline) Online = false;
            else toasts.Show(e.Message, true);
        }
    }

    /* ---------- Swafoto ---------- */

    public async Task<bool> IsDuplicatePhoto(string hash)
    {
        var hashes = await mr.Get<List<string>>(Key("hashes")) ?? [];
        return Analysis.IsDuplicate(hash, hashes);
    }

    /// <summary>
    /// Simpan swafoto dan catat dosis di antrean beserta hasil pemeriksaan wajah, pose, dan obat.
    /// Mengembalikan pesan kesalahan, atau null bila berhasil.
    /// </summary>
    public async Task<string?> RecordPhoto(DoseDto d, string hash, string pose, string face, string poseCheck, AnalysisResult? analysis)
    {
        if (!await mr.PhotoCommit(PhotoKey, d.Id)) return "Penyimpanan foto penuh. Hapus foto lama di menu Riwayat.";
        PhotoIds.Add(d.Id);
        var hashes = await mr.Get<List<string>>(Key("hashes")) ?? [];
        hashes.Add(hash);
        await mr.Set(Key("hashes"), hashes.TakeLast(500).ToList());
        if (!Setup.Camera) await SaveSetup(s => s.Camera = true);

        Queue = Queue.Where(q => q.DoseId != d.Id).ToList();
        Queue.Add(new QueueItem
        {
            DoseId = d.Id, DeviceTime = DateTime.UtcNow, Medication = d.Medication, Pose = pose, FaceCheck = face,
            PoseCheck = poseCheck, MedCheck = analysis?.Check,
            Analysis = analysis?.Confidence is null ? null : analysis.Text, AnalysisConfidence = analysis?.Confidence,
        });
        await SaveQueue();
        if (analysis?.Confidence is not null)
        {
            AnalysisCache[d.Id] = analysis;
            await mr.Set(Key("analysis"), AnalysisCache);
        }
        await platform.CancelDoseAsync(d.Id);
        return null;
    }

    /// <summary>Hasil analisis: dari server bila sudah terkirim, atau dari perangkat ini.</summary>
    public AnalysisResult? AnalysisFor(long id)
    {
        var d = Doses.FirstOrDefault(x => x.Id == id) ?? History?.Doses.FirstOrDefault(x => x.Id == id);
        if (d?.Analysis is not null) return new AnalysisResult { Text = d.Analysis, Confidence = d.AnalysisConfidence };
        return AnalysisCache.GetValueOrDefault(id);
    }

    public DoseDto? FindDose(long id) => Doses.FirstOrDefault(x => x.Id == id) ?? History?.Doses.FirstOrDefault(x => x.Id == id);

    public async Task DeletePhotos()
    {
        await mr.PhotoClear(PhotoKey);
        await mr.Del(Key("hashes"));
        PhotoIds.Clear();
    }

    /* ---------- Obat, riwayat, pengawas ---------- */

    public async Task<MedicationResponse> SaveMedication(long? id, MedicationForm form)
    {
        var r = id is null
            ? await api.Post<MedicationResponse>(Role, "medications", form)
            : await api.Put<MedicationResponse>(Role, $"medications/{id}", form);
        await LoadAll();
        return r;
    }

    public async Task<MedicationDto> Refill(long id, decimal amount)
    {
        var r = await api.Post<MedicationResponse>(Role, $"medications/{id}/refill", new RefillRequest { Amount = amount });
        Meds = Meds.Select(m => m.Id == id ? r.Medication : m).ToList();
        return r.Medication;
    }

    public async Task DeleteMedication(long id)
    {
        await api.Delete<OkResponse>(Role, $"medications/{id}");
        await LoadAll();
    }

    public async Task LoadHistory()
    {
        HistoryError = null;
        try { History = await api.Get<HistoryResponse>(Role, "doses/history?days=30"); }
        catch (ApiException e) { History = null; HistoryError = e.Offline ? "Riwayat butuh koneksi ke server." : e.Message; }
    }

    public void ResetHistory() { History = null; HistoryError = null; }

    public async Task<LinkedSupervisor> Link(string email)
    {
        var r = await api.Post<LinkResponse>(Role, "links", new LinkRequest { Email = email });
        Links.Add(r.Supervisor);
        return r.Supervisor;
    }

    public async Task Unlink(long supervisorId)
    {
        await api.Delete<OkResponse>(Role, $"links/{supervisorId}");
        Links = Links.Where(l => l.Id != supervisorId).ToList();
    }

    /// <summary>Izinkan atau cabut izin pengawas mengonfirmasi dosis sebagai pendamping.</summary>
    public async Task SetCanConfirm(long supervisorId, bool allow)
    {
        await api.Put<OkResponse>(Role, $"links/{supervisorId}", new LinkUpdateRequest { CanConfirm = allow });
        foreach (var l in Links.Where(l => l.Id == supervisorId)) l.CanConfirm = allow;
    }

    /// <summary>Alarm mengucapkan nama obat (bisa dimatikan di menu Pengawas, bagian Akun).</summary>
    public bool Speak => !Setup.NoSpeech;

    /// <summary>Hidupkan atau matikan ucapan nama obat; alarm di HP dijadwalkan ulang dengan pengaturan baru.</summary>
    public async Task SetSpeech(bool on)
    {
        await SaveSetup(s => s.NoSpeech = !on);
        await SyncAlarms();
    }

    /// <summary>Kalimat yang diucapkan alarm, mis. "Siti, waktunya minum Amoksisilin. 1 kapsul, sesudah makan." Null bila suara dimatikan.</summary>
    public string? SpeechFor(DoseDto d)
    {
        if (!Speak) return null;
        var name = User is null ? "" : User.Name.Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? "";
        return $"{(name.Length > 0 ? name + ", " : "")}waktunya minum {d.Medication}. {DoseLabel(d)}{(d.Note is null ? "" : ", " + d.Note)}.";
    }

    /// <summary>Buka laporan PDF 30 hari di browser (bisa diunduh, dicetak, atau dibagikan ke dokter).</summary>
    public async Task OpenReport(int days = 30)
    {
        var r = await api.Get<ReportLinkResponse>(Role, $"reports/link?days={days}");
        await platform.OpenExternalAsync(ReportUrl(api, r.Path));
    }

    /// <summary>Alamat lengkap laporan: di aplikasi Android memakai alamat server; di website cukup alamat relatif.</summary>
    public static string ReportUrl(ApiClient api, string path) =>
        api.Endpoint.Configurable && api.Endpoint.BaseUri is { } b ? new Uri(b, path).ToString() : "/api/" + path;

    public async Task ExportCsv()
    {
        if (History is null) return;
        await platform.SaveTextFileAsync($"riwayat-medreminder-{Schedule.Ymd(Fmt.Today)}.csv", "text/csv;charset=utf-8", Csv.History(History.Doses, Fmt.Zone));
    }
}
