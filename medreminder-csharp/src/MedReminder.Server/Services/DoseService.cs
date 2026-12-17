using System.Text;
using MedReminder.Core;
using MedReminder.Server.Data;
using MySqlConnector;

namespace MedReminder.Server.Services;

/// <summary>Satu baris tabel medications.</summary>
public sealed class MedRow
{
    public long Id { get; init; }
    public long PatientId { get; init; }
    public string Name { get; init; } = "";
    public string Type { get; init; } = MedTypes.Pill;
    public string Unit { get; init; } = "";
    public string? Note { get; init; }
    public int TimesPerDay { get; init; }
    public decimal QtyPerDose { get; init; }
    public string FirstTime { get; init; } = "";
    public string ScheduleTimes { get; init; } = "";
    public bool CustomTimes { get; init; }
    public int EveryDays { get; init; } = 1;
    public int DurationDays { get; init; }
    public DateOnly StartDate { get; init; }
    public decimal Stock { get; init; }
    public decimal MinStock { get; init; }
    public bool Active { get; init; }

    public const string Select = "SELECT * FROM medications";

    public static MedRow Read(System.Data.Common.DbDataReader r) => new()
    {
        Id = r.L("id"),
        PatientId = r.L("patient_id"),
        Name = r.S("name"),
        Type = r.S("type"),
        Unit = r.S("unit"),
        Note = r.SN("note"),
        TimesPerDay = r.I("times_per_day"),
        QtyPerDose = r.D("qty_per_dose"),
        FirstTime = r.S("first_time"),
        ScheduleTimes = r.S("schedule_times"),
        CustomTimes = r.B("custom_times"),
        EveryDays = Math.Max(1, r.I("every_days")),
        DurationDays = r.I("duration_days"),
        StartDate = DateOnly.FromDateTime(Convert.ToDateTime(r["start_date"])),
        Stock = r.D("stock"),
        MinStock = r.D("min_stock"),
        Active = r.B("active"),
    };

    public MedicationDto ToDto()
    {
        var perDay = TimesPerDay * QtyPerDose / EveryDays;
        return new MedicationDto
        {
            Id = Id,
            Name = Name,
            Type = Type,
            Unit = Unit,
            Note = Note,
            Rule = Schedule.RuleText(TimesPerDay, QtyPerDose),
            TimesPerDay = TimesPerDay,
            QtyPerDose = QtyPerDose,
            Interval = CustomTimes ? "jam diatur sendiri" : Schedule.IntervalText(TimesPerDay),
            FirstTime = FirstTime,
            ScheduleTimes = ScheduleTimes.Split(',', StringSplitOptions.RemoveEmptyEntries),
            CustomTimes = CustomTimes,
            EveryDays = EveryDays,
            DurationDays = DurationDays,
            StartDate = Schedule.Ymd(StartDate),
            EndDate = Schedule.Ymd(StartDate.AddDays(DurationDays - 1)),
            Stock = Stock,
            MinStock = MinStock,
            LowStock = Stock <= MinStock,
            DaysLeft = perDay > 0 ? (int)Math.Floor(Stock / perDay) : null,
        };
    }

    /// <summary>Menit dosis dalam sehari: jam yang diatur sendiri, atau dibagi rata dari jam pertama.</summary>
    public int[] Offsets() => CustomTimes
        ? Schedule.TimeOffsets(ScheduleTimes.Split(',', StringSplitOptions.RemoveEmptyEntries))
        : Schedule.RuleOffsets(TimesPerDay, FirstTime);
}

public sealed class DoseService(Db db, Mailer mailer, ILogger<DoseService> log)
{
    /// <summary>
    /// Buat ulang dosis mendatang untuk satu obat.
    /// Dosis yang sudah lewat tidak diubah, supaya riwayat tetap utuh.
    /// Dosis yang sedang jatuh tempo (jadwal sudah lewat, belum 30 menit) juga tidak dihapus, supaya
    /// swafoto yang sedang diambil dan alarm di HP tetap cocok dengan ID dosisnya.
    /// Dosis baru yang jadwalnya baru lewat kurang dari 30 menit ikut dibuat agar masih bisa dikonfirmasi.
    /// </summary>
    public static async Task<int> RegenerateAsync(MySqlConnection c, MySqlTransaction tx, MedRow med, TimeZoneInfo tz)
    {
        var now = DateTime.UtcNow;
        await Sql.Exec(c, "DELETE FROM doses WHERE medication_id = @m AND status = 'terjadwal' AND scheduled_at > @now", tx,
            ("@m", med.Id), ("@now", now));
        if (!med.Active) return 0;
        var times = Schedule.DoseTimes(med.StartDate, med.Offsets(), med.DurationDays, med.EveryDays, tz)
            .Where(t => t > now - Schedule.Window)
            .ToList();
        for (var i = 0; i < times.Count; i += 500)
        {
            var chunk = times.Skip(i).Take(500).ToList();
            var sb = new StringBuilder("INSERT IGNORE INTO doses (patient_id, medication_id, scheduled_at) VALUES ");
            var ps = new List<(string, object?)> { ("@p", med.PatientId), ("@m", med.Id) };
            for (var k = 0; k < chunk.Count; k++)
            {
                if (k > 0) sb.Append(',');
                sb.Append($"(@p, @m, @t{k})");
                ps.Add(($"@t{k}", chunk[k]));
            }
            await Sql.Exec(c, sb.ToString(), tx, [.. ps]);
        }
        return times.Count;
    }

    /// <summary>Tandai dosis yang lewat 30 menit tanpa konfirmasi sebagai terlewat.</summary>
    public async Task<int> MarkMissedAsync()
    {
        await using var c = await db.OpenAsync();
        return await Sql.Exec(c,
            "UPDATE doses SET status = 'terlewat', server_time = UTC_TIMESTAMP() WHERE status = 'terjadwal' AND scheduled_at < @limit",
            null, ("@limit", DateTime.UtcNow - Schedule.Window));
    }

    public async Task MarkMissedQuietlyAsync()
    {
        try
        {
            await MarkMissedAsync();
            await NotifyMissedAsync();
        }
        catch (Exception e) { log.LogDebug(e, "Penanda dosis terlewat belum bisa berjalan"); }
    }

    private sealed record MissedRow(long Id, long PatientId, string Patient, string Timezone, DateTime Scheduled, string Medication);

    /// <summary>
    /// Antrekan email untuk pengawas tentang dosis yang baru terlewat (satu email per pasien per pengawas setiap putaran).
    /// Hanya dosis terlewat dalam 6 jam terakhir yang dikirim; yang lebih lama hanya ditandai, supaya tidak ada banjir email.
    /// </summary>
    public async Task<int> NotifyMissedAsync()
    {
        if (!mailer.Enabled) return 0;
        await using var c = await db.OpenAsync();
        var since = DateTime.UtcNow.AddHours(-6);
        await Sql.Exec(c, "UPDATE doses SET notified = 1 WHERE status = 'terlewat' AND notified = 0 AND scheduled_at < @since", null, ("@since", since));
        var rows = await Sql.Query(c,
            @"SELECT d.id, d.patient_id, d.scheduled_at, m.name AS medication, u.name AS patient, u.timezone
              FROM doses d JOIN medications m ON m.id = d.medication_id JOIN users u ON u.id = d.patient_id
              WHERE d.status = 'terlewat' AND d.notified = 0 AND d.scheduled_at >= @since ORDER BY d.scheduled_at LIMIT 500",
            r => new MissedRow(r.L("id"), r.L("patient_id"), r.S("patient"), r.S("timezone"), r.T("scheduled_at"), r.S("medication")),
            null, ("@since", since));
        if (rows.Count == 0) return 0;

        var url = mailer.PublicUrl();
        var sent = 0;
        await using var tx = await c.BeginTransactionAsync();
        foreach (var group in rows.GroupBy(r => r.PatientId))
        {
            var first = group.First();
            var tz = Schedule.Zone(first.Timezone);
            var supervisors = await Sql.Query(c,
                @"SELECT u.name, u.email FROM supervisor_links l JOIN users u ON u.id = l.supervisor_id
                  WHERE l.patient_id = @p AND u.notify_email = 1",
                r => (Name: r.S("name"), Email: r.S("email")), tx, ("@p", group.Key));
            var lines = group.Select(d => $"- {d.Medication}, jadwal pukul {Schedule.ToLocal(d.Scheduled, tz):HH.mm}").ToList();
            foreach (var s in supervisors)
            {
                var body =
                    $"Halo {s.Name},\n\n" +
                    $"{first.Patient} belum mengonfirmasi minum obat berikut dalam 30 menit setelah jadwalnya:\n\n" +
                    string.Join("\n", lines) + "\n\n" +
                    "Coba hubungi untuk memastikan obatnya sudah diminum." +
                    (url is null ? "" : $"\n\nLihat riwayatnya di website pengawas:\n{url}/pengawas/pasien/{group.Key}") +
                    "\n\nEmail ini dikirim otomatis oleh MedReminder. Pengiriman bisa dimatikan di website pengawas, menu Pengaturan email.";
                var subject = group.Count() == 1
                    ? $"{first.Patient} belum minum {first.Medication}"
                    : $"{first.Patient} belum minum {group.Count()} dosis obat";
                await mailer.Enqueue(c, tx, s.Email, subject, body);
                sent++;
            }
            var (marks, ps) = Sql.InList("d", group.Select(d => d.Id).ToList());
            await Sql.Exec(c, $"UPDATE doses SET notified = 1 WHERE id IN ({marks})", tx, ps);
        }
        await tx.CommitAsync();
        return sent;
    }
}

/// <summary>Tandai dosis terlewat setiap menit, supaya pengawas melihatnya walau aplikasi pasien tidak dibuka.</summary>
public sealed class MissedDoseWorker(DoseService doses) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(1));
        while (await timer.WaitForNextTickAsync(stoppingToken)) await doses.MarkMissedQuietlyAsync();
    }
}
