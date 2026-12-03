using MedReminder.Core;
using MedReminder.Server.Data;
using MedReminder.Server.Services;
using MySqlConnector;

namespace MedReminder.Server.Endpoints;

public static class MedicationEndpoints
{
    private sealed record FormValues(string Name, string Type, string Unit, string? Note, Rule Rule, string FirstTime,
        string ScheduleTimes, bool CustomTimes, int EveryDays, int DurationDays, DateOnly StartDate, decimal Stock, decimal MinStock);

    /// <summary>Validasi isi formulir obat; mengembalikan pesan kesalahan atau nilai yang sudah bersih.</summary>
    private static (string? Error, FormValues? Values) ReadForm(MedicationForm? b)
    {
        b ??= new();
        var name = Api.Clean(b.Name, 120);
        var unit = Api.Clean(b.Unit, 80);
        var rule = Schedule.ParseRule(b.Rule);
        var days = b.DurationDays ?? 0;
        if (name.Length == 0 || unit.Length == 0) return ("Isi nama obat dan satuannya.", null);
        if (rule is null) return ("Aturan minum belum benar. Tulis seperti 3x1 (maksimal 6 kali sehari).", null);
        // Jam diatur sendiri: jumlah jam harus sama dengan kali minum sehari; jam pertama = jam paling awal
        string[]? custom = null;
        if (b.CustomTimes is { Length: > 0 })
        {
            custom = Schedule.ParseCustomTimes(b.CustomTimes, rule.Value.TimesPerDay);
            if (custom is null) return ($"Isi {rule.Value.TimesPerDay} jam minum yang berbeda, sesuai aturan {Schedule.RuleText(rule.Value.TimesPerDay, rule.Value.QtyPerDose)}.", null);
        }
        var firstTime = custom?[0] ?? b.FirstTime;
        if (!Schedule.IsTime(firstTime)) return ("Pilih jam minum pertama.", null);
        var every = b.EveryDays ?? 1;
        if (!Schedule.EveryDaysOptions.Contains(every)) return ("Pilihan ulang tidak dikenal. Pilih setiap hari, selang sehari, tiap 3 hari, atau seminggu sekali.", null);
        if (days is < 1 or > 365) return ("Lama minum antara 1 sampai 365 hari.", null);
        if (!Schedule.IsDate(b.StartDate)) return ("Tanggal mulai tidak valid. Pilih tanggal dari kalender.", null);
        if (b.Stock is not >= 0 || b.MinStock is not >= 0 || b.Stock > 99999 || b.MinStock > 99999)
            return ("Stok harus berupa angka 0 atau lebih.", null);
        var note = Api.Clean(b.Note, 255);
        return (null, new FormValues(
            name,
            b.Type is not null && MedTypes.All.Contains(b.Type) ? b.Type : MedTypes.Pill,
            unit,
            note.Length > 0 ? note : null,
            rule.Value,
            firstTime!,
            string.Join(",", custom ?? Schedule.RuleTimes(rule.Value.TimesPerDay, firstTime!)),
            custom is not null,
            every,
            days,
            Schedule.ParseDate(b.StartDate!),
            Math.Round(b.Stock!.Value, 2),
            Math.Round(b.MinStock!.Value, 2)));
    }

    public static async Task<string> TimezoneOf(MySqlConnection c, long userId)
    {
        var tz = await Sql.Query(c, "SELECT timezone FROM users WHERE id = @id", r => r.S("timezone"), null, ("@id", userId));
        return tz.Count > 0 ? tz[0] : Schedule.DefaultTimezone;
    }

    private static Task<MedRow?> GetMed(MySqlConnection c, MySqlTransaction? tx, long id, long patientId) =>
        Sql.One(c, MedRow.Select + " WHERE id = @id AND patient_id = @p AND active = 1", MedRow.Read, tx, ("@id", id), ("@p", patientId));

    private static (string, object?)[] FormParams(FormValues v) =>
    [
        ("@name", v.Name), ("@type", v.Type), ("@unit", v.Unit), ("@note", v.Note), ("@tpd", v.Rule.TimesPerDay),
        ("@qty", v.Rule.QtyPerDose), ("@first", v.FirstTime), ("@times", v.ScheduleTimes), ("@custom", v.CustomTimes), ("@every", v.EveryDays), ("@days", v.DurationDays),
        ("@start", v.StartDate.ToDateTime(TimeOnly.MinValue)), ("@stock", v.Stock), ("@min", v.MinStock),
    ];

    public static void Map(RouteGroupBuilder api)
    {
        var g = api.MapGroup("/medications").RequireRole(Roles.Patient);

        // GET /api/medications  -> obat aktif milik pasien
        g.MapGet("", async (HttpContext ctx, Db db) =>
        {
            await using var c = await db.OpenAsync();
            var meds = await Sql.Query(c, MedRow.Select + " WHERE patient_id = @p AND active = 1 ORDER BY name", MedRow.Read, null, ("@p", ctx.Me().Id));
            return Api.Ok(new MedicationsResponse { Medications = meds.Select(m => m.ToDto()).ToList() });
        });

        // POST /api/medications  -> tambah obat dan buat jadwal dosisnya
        g.MapPost("", async (MedicationForm? body, HttpContext ctx, Db db) =>
        {
            var (error, v) = ReadForm(body);
            if (error is not null) return Api.Error(400, error);
            var me = ctx.Me().Id;
            await using var c = await db.OpenAsync();
            var tz = Schedule.Zone(await TimezoneOf(c, me));
            await using var tx = await c.BeginTransactionAsync();
            await using var cmd = Sql.Cmd(c,
                @"INSERT INTO medications (patient_id, name, type, unit, note, times_per_day, qty_per_dose, first_time, schedule_times, custom_times, every_days, duration_days, start_date, stock, min_stock)
                  VALUES (@p, @name, @type, @unit, @note, @tpd, @qty, @first, @times, @custom, @every, @days, @start, @stock, @min)", tx,
                [("@p", me), .. FormParams(v!)]);
            await cmd.ExecuteNonQueryAsync();
            var med = (await GetMed(c, tx, cmd.LastInsertedId, me))!;
            var count = await DoseService.RegenerateAsync(c, tx, med, tz);
            await tx.CommitAsync();
            return Api.Ok(new MedicationResponse { Medication = med.ToDto(), DosesCreated = count }, 201);
        });

        // PUT /api/medications/{id}  -> ubah obat; jadwal mendatang dibuat ulang, riwayat tidak berubah
        g.MapPut("/{id:long}", async (long id, MedicationForm? body, HttpContext ctx, Db db) =>
        {
            var (error, v) = ReadForm(body);
            if (error is not null) return Api.Error(400, error);
            var me = ctx.Me().Id;
            await using var c = await db.OpenAsync();
            var tz = Schedule.Zone(await TimezoneOf(c, me));
            await using var tx = await c.BeginTransactionAsync();
            var old = await GetMed(c, tx, id, me);
            if (old is null) return Api.Error(404, "Obat tidak ditemukan.");
            await Sql.Exec(c,
                @"UPDATE medications SET name = @name, type = @type, unit = @unit, note = @note, times_per_day = @tpd, qty_per_dose = @qty,
                    first_time = @first, schedule_times = @times, custom_times = @custom, every_days = @every, duration_days = @days, start_date = @start, stock = @stock, min_stock = @min
                  WHERE id = @id", tx, [("@id", old.Id), .. FormParams(v!)]);
            var med = (await GetMed(c, tx, old.Id, me))!;
            var changed = old.TimesPerDay != med.TimesPerDay || old.FirstTime != med.FirstTime || old.ScheduleTimes != med.ScheduleTimes ||
                          old.CustomTimes != med.CustomTimes || old.EveryDays != med.EveryDays ||
                          old.DurationDays != med.DurationDays || old.StartDate != med.StartDate;
            if (changed) await DoseService.RegenerateAsync(c, tx, med, tz);
            await tx.CommitAsync();
            return Api.Ok(new MedicationResponse { Medication = med.ToDto(), ScheduleChanged = changed });
        });

        // POST /api/medications/{id}/refill  { amount }  -> tambah stok setelah membeli obat
        g.MapPost("/{id:long}/refill", async (long id, RefillRequest? body, HttpContext ctx, Db db) =>
        {
            var amount = body?.Amount ?? 0;
            if (amount <= 0 || amount > 10000) return Api.Error(400, "Jumlah isi ulang harus lebih dari 0.");
            var me = ctx.Me().Id;
            await using var c = await db.OpenAsync();
            var n = await Sql.Exec(c, "UPDATE medications SET stock = LEAST(stock + @a, 99999) WHERE id = @id AND patient_id = @p AND active = 1", null,
                ("@a", Math.Round(amount, 2)), ("@id", id), ("@p", me));
            if (n == 0) return Api.Error(404, "Obat tidak ditemukan.");
            var med = (await GetMed(c, null, id, me))!;
            return Api.Ok(new MedicationResponse { Medication = med.ToDto() });
        });

        // DELETE /api/medications/{id}  -> obat dinonaktifkan, jadwal mendatang dihapus, riwayat tetap ada
        g.MapDelete("/{id:long}", async (long id, HttpContext ctx, Db db) =>
        {
            await using var c = await db.OpenAsync();
            var n = await Sql.Exec(c, "UPDATE medications SET active = 0 WHERE id = @id AND patient_id = @p AND active = 1", null,
                ("@id", id), ("@p", ctx.Me().Id));
            if (n == 0) return Api.Error(404, "Obat tidak ditemukan.");
            await Sql.Exec(c, "DELETE FROM doses WHERE medication_id = @id AND status = 'terjadwal' AND scheduled_at > UTC_TIMESTAMP()", null, ("@id", id));
            return Api.Ok(new OkResponse());
        });
    }
}
