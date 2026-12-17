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
        DurationDays = r.I("duration_days"),
        StartDate = DateOnly.FromDateTime(Convert.ToDateTime(r["start_date"])),
        Stock = r.D("stock"),
        MinStock = r.D("min_stock"),
        Active = r.B("active"),
    };

    public MedicationDto ToDto()
    {
        var perDay = TimesPerDay * QtyPerDose;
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
            Interval = Schedule.IntervalText(TimesPerDay),
            FirstTime = FirstTime,
            ScheduleTimes = ScheduleTimes.Split(',', StringSplitOptions.RemoveEmptyEntries),
            DurationDays = DurationDays,
            StartDate = Schedule.Ymd(StartDate),
            EndDate = Schedule.Ymd(StartDate.AddDays(DurationDays - 1)),
            Stock = Stock,
            MinStock = MinStock,
            LowStock = Stock <= MinStock,
            DaysLeft = perDay > 0 ? (int)Math.Floor(Stock / perDay) : null,
        };
    }
}

public sealed class DoseService(Db db, ILogger<DoseService> log)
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
        var times = Schedule.DoseTimes(med.StartDate, med.FirstTime, med.TimesPerDay, med.DurationDays, tz)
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
        try { await MarkMissedAsync(); }
        catch (Exception e) { log.LogDebug(e, "Penanda dosis terlewat belum bisa berjalan"); }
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
