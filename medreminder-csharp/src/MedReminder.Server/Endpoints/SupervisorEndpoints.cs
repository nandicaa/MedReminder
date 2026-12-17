using MedReminder.Core;
using MedReminder.Server.Data;
using MedReminder.Server.Services;
using MySqlConnector;

namespace MedReminder.Server.Endpoints;

public static class SupervisorEndpoints
{
    private static PatientInfo ReadPatient(System.Data.Common.DbDataReader r) => new()
    {
        Id = r.L("id"), Name = r.S("name"), Email = r.S("email"), Timezone = r.S("timezone"),
    };

    private static Task<PatientInfo?> LinkedPatient(MySqlConnection c, long supervisorId, long patientId) =>
        Sql.One(c,
            @"SELECT u.id, u.name, u.email, u.timezone FROM supervisor_links l JOIN users u ON u.id = l.patient_id
              WHERE l.supervisor_id = @s AND l.patient_id = @p", ReadPatient, null, ("@s", supervisorId), ("@p", patientId));

    public static void Map(RouteGroupBuilder api)
    {
        /* ---------- Untuk pasien: menautkan pengawas ---------- */
        var links = api.MapGroup("/links").RequireRole(Roles.Patient);

        // GET /api/links
        links.MapGet("", async (HttpContext ctx, Db db) =>
        {
            await using var c = await db.OpenAsync();
            var rows = await Sql.Query(c,
                @"SELECT u.id, u.name, u.email, l.created_at, l.can_confirm FROM supervisor_links l JOIN users u ON u.id = l.supervisor_id
                  WHERE l.patient_id = @p ORDER BY l.created_at",
                r => new LinkedSupervisor { Id = r.L("id"), Name = r.S("name"), Email = r.S("email"), CreatedAt = r.TN("created_at"), CanConfirm = r.B("can_confirm") },
                null, ("@p", ctx.Me().Id));
            return Api.Ok(new LinksResponse { Supervisors = rows });
        });

        // POST /api/links  { email }
        links.MapPost("", async (LinkRequest? body, HttpContext ctx, Db db) =>
        {
            var email = (body?.Email ?? "").Trim().ToLowerInvariant();
            await using var c = await db.OpenAsync();
            var sup = await Sql.One(c, "SELECT id, name, email FROM users WHERE email = @e AND role = 'pengawas'",
                r => new LinkedSupervisor { Id = r.L("id"), Name = r.S("name"), Email = r.S("email") }, null, ("@e", email));
            if (sup is null)
                return Api.Error(404, "Email ini belum terdaftar sebagai pengawas. Minta pengawas mendaftar di website pengawas dulu.");
            var n = await Sql.Exec(c, "INSERT IGNORE INTO supervisor_links (patient_id, supervisor_id, created_at) VALUES (@p, @s, UTC_TIMESTAMP())", null,
                ("@p", ctx.Me().Id), ("@s", sup.Id));
            if (n == 0) return Api.Error(409, "Pengawas ini sudah tertaut.");
            sup.CreatedAt = DateTime.UtcNow;
            return Api.Ok(new LinkResponse { Supervisor = sup }, 201);
        });

        // PUT /api/links/{supervisorId}  { can_confirm }  -> izinkan pengawas ini mengonfirmasi dosis sebagai pendamping
        links.MapPut("/{supervisorId:long}", async (long supervisorId, LinkUpdateRequest? body, HttpContext ctx, Db db) =>
        {
            if (body?.CanConfirm is not bool allow) return Api.Error(400, "Pilih diizinkan atau tidak.");
            await using var c = await db.OpenAsync();
            var n = await Sql.Exec(c, "UPDATE supervisor_links SET can_confirm = @a WHERE patient_id = @p AND supervisor_id = @s", null,
                ("@a", allow), ("@p", ctx.Me().Id), ("@s", supervisorId));
            if (n == 0)
            {
                var exists = await Sql.Query(c, "SELECT 1 AS x FROM supervisor_links WHERE patient_id = @p AND supervisor_id = @s", r => 1, null,
                    ("@p", ctx.Me().Id), ("@s", supervisorId));
                if (exists.Count == 0) return Api.Error(404, "Pengawas ini tidak tertaut.");
            }
            return Api.Ok(new OkResponse());
        });

        // DELETE /api/links/{supervisorId}
        links.MapDelete("/{supervisorId:long}", async (long supervisorId, HttpContext ctx, Db db) =>
        {
            await using var c = await db.OpenAsync();
            await Sql.Exec(c, "DELETE FROM supervisor_links WHERE patient_id = @p AND supervisor_id = @s", null,
                ("@p", ctx.Me().Id), ("@s", supervisorId));
            return Api.Ok(new OkResponse());
        });

        /* ---------- Untuk pengawas ---------- */
        var sup = api.MapGroup("/supervisor").RequireRole(Roles.Supervisor).MarkMissedBeforeRead();

        // GET /api/supervisor/settings  -> pengaturan email dosis terlewat
        sup.MapGet("/settings", async (HttpContext ctx, Db db, Mailer mailer) =>
        {
            await using var c = await db.OpenAsync();
            var on = await Sql.Query(c, "SELECT notify_email FROM users WHERE id = @id", r => r.B("notify_email"), null, ("@id", ctx.Me().Id));
            return Api.Ok(new SupervisorSettings { NotifyEmail = on.Count > 0 && on[0], EmailAvailable = mailer.Enabled });
        });

        // PUT /api/supervisor/settings  { notify_email }
        sup.MapPut("/settings", async (SupervisorSettingsRequest? body, HttpContext ctx, Db db, Mailer mailer) =>
        {
            if (body?.NotifyEmail is not bool on) return Api.Error(400, "Pilih nyala atau mati.");
            await using var c = await db.OpenAsync();
            await Sql.Exec(c, "UPDATE users SET notify_email = @n WHERE id = @id", null, ("@n", on), ("@id", ctx.Me().Id));
            return Api.Ok(new SupervisorSettings { NotifyEmail = on, EmailAvailable = mailer.Enabled });
        });

        // POST /api/supervisor/patients/{id}/doses/{doseId}/confirm  -> mode pendamping: pengawas mencatat dosis sudah diminum
        // Hanya bila pasien mengizinkan pengawas ini, dan hanya di dalam jendela minum (5 menit sebelum sampai 30 menit sesudah jadwal).
        sup.MapPost("/patients/{id:long}/doses/{doseId:long}/confirm", async (long id, long doseId, HttpContext ctx, Db db) =>
        {
            var me = ctx.Me().Id;
            await using var c = await db.OpenAsync();
            var allowed = await Sql.Query(c, "SELECT can_confirm FROM supervisor_links WHERE patient_id = @p AND supervisor_id = @s",
                r => r.B("can_confirm"), null, ("@p", id), ("@s", me));
            if (allowed.Count == 0) return Api.Error(404, "Pasien tidak ditemukan atau belum menautkan akun ini.");
            if (!allowed[0]) return Api.Error(403, "Pasien belum mengizinkan kamu mengonfirmasi dosis. Izin diberikan pasien di menu Pengawas pada aplikasinya.");
            var name = await Sql.Query(c, "SELECT name FROM users WHERE id = @id", r => r.S("name"), null, ("@id", me));
            await using var tx = await c.BeginTransactionAsync();
            var dose = await Sql.One(c, "SELECT status, scheduled_at FROM doses WHERE id = @d AND patient_id = @p FOR UPDATE",
                r => new { Status = r.S("status"), Scheduled = r.T("scheduled_at") }, tx, ("@d", doseId), ("@p", id));
            if (dose is null) return Api.Error(404, "Dosis tidak ditemukan.");
            if (dose.Status == DoseStatus.Taken) return Api.Error(409, "Dosis ini sudah tercatat diminum.");
            var now = DateTime.UtcNow;
            if (now < dose.Scheduled - TimeSpan.FromMinutes(5) || now > dose.Scheduled + Schedule.Window)
                return Api.Error(400, "Dosis hanya bisa dikonfirmasi mulai 5 menit sebelum sampai 30 menit sesudah jadwalnya.");
            await Sql.Exec(c,
                @"UPDATE doses SET status = 'diminum', device_time = @t, server_time = @t, warning = NULL, pose = 'Didampingi pengawas',
                    face_check = 'tidak_diverifikasi', pose_check = 'tidak_diverifikasi', med_check = NULL,
                    analysis = @a, analysis_confidence = NULL, confirmed_by = @s WHERE id = @d", tx,
                ("@t", now), ("@a", $"Dikonfirmasi oleh pendamping {(name.Count > 0 ? name[0] : "")}".Trim()), ("@s", me), ("@d", doseId));
            await Sql.Exec(c,
                "UPDATE medications m JOIN doses d ON d.medication_id = m.id SET m.stock = GREATEST(m.stock - m.qty_per_dose, 0) WHERE d.id = @d",
                tx, ("@d", doseId));
            var row = (await Sql.One(c,
                $@"SELECT {DoseEndpoints.Columns} FROM doses d JOIN medications m ON m.id = d.medication_id WHERE d.id = @d",
                DoseEndpoints.Read, tx, ("@d", doseId)))!;
            await tx.CommitAsync();
            return Api.Ok(new CompanionConfirmResponse { Dose = row });
        });

        // GET /api/supervisor/patients/{id}/report-link?days=30  -> tautan laporan PDF pasien (berlaku 10 menit)
        sup.MapGet("/patients/{id:long}/report-link", async (long id, int? days, HttpContext ctx, Db db, ReportLinks reports) =>
        {
            await using var c = await db.OpenAsync();
            if (await LinkedPatient(c, ctx.Me().Id, id) is null) return Api.Error(404, "Pasien tidak ditemukan atau belum menautkan akun ini.");
            return Api.Ok(new ReportLinkResponse { Path = "reports/" + reports.Create(id, Math.Clamp(days ?? 30, 7, 90)) });
        });

        // GET /api/supervisor/overview  -> hal yang perlu perhatian + ringkasan tiap pasien
        sup.MapGet("/overview", async (HttpContext ctx, Db db) =>
        {
            await using var c = await db.OpenAsync();
            var patients = await Sql.Query(c,
                @"SELECT u.id, u.name, u.email, u.timezone FROM supervisor_links l JOIN users u ON u.id = l.patient_id
                  WHERE l.supervisor_id = @s ORDER BY u.name", ReadPatient, null, ("@s", ctx.Me().Id));
            var res = new OverviewResponse();
            if (patients.Count == 0) return Api.Ok(res);

            var (marks, ps) = Sql.InList("id", patients.Select(p => p.Id).ToList());
            var now = DateTime.UtcNow;
            var doses = await Sql.Query(c,
                $@"SELECT d.patient_id, d.scheduled_at, d.status, d.server_time, d.warning, d.pose_check, d.med_check, m.name AS medication
                   FROM doses d JOIN medications m ON m.id = d.medication_id
                   WHERE d.patient_id IN ({marks}) AND d.scheduled_at >= @from AND d.scheduled_at < @to",
                r => new
                {
                    PatientId = r.L("patient_id"), Scheduled = r.T("scheduled_at"), Status = r.S("status"),
                    ServerTime = r.TN("server_time"), Warning = r.SN("warning"), Medication = r.S("medication"),
                    Flagged = r.SN("pose_check") == PoseChecks.Mismatch || r.SN("med_check") == MedChecks.NotFound,
                },
                null, [.. ps, ("@from", now.AddDays(-30)), ("@to", now.AddDays(2))]);
            var meds = await Sql.Query(c, MedRow.Select + $" WHERE patient_id IN ({marks}) AND active = 1 ORDER BY name", MedRow.Read, null, ps);

            foreach (var p in patients)
            {
                var mine = doses.Where(d => d.PatientId == p.Id).ToList();
                IEnumerable<string> Past(int days) => mine.Where(d => d.Scheduled >= now.AddDays(-days) && d.Scheduled <= now).Select(d => d.Status);
                var missed24 = mine.Where(d => d.Scheduled >= now.AddDays(-1) && d.Scheduled <= now && d.Status == DoseStatus.Missed).ToList();
                var flagged7 = mine.Where(d => d.Scheduled >= now.AddDays(-7) && d.Flagged).ToList();
                var warn7 = mine.Count(d => d.Scheduled >= now.AddDays(-7) && d.Scheduled <= now && d.Warning is not null);
                var myMeds = meds.Where(m => m.PatientId == p.Id).Select(m => m.ToDto()).ToList();
                var low = myMeds.Where(m => m.LowStock).ToList();
                var next = mine.Where(d => d.Status == DoseStatus.Scheduled && d.Scheduled > now).OrderBy(d => d.Scheduled).FirstOrDefault();
                var lastReport = mine.Where(d => d.Status is DoseStatus.Taken or DoseStatus.Skipped && d.ServerTime is not null)
                    .Select(d => d.ServerTime).Max();

                if (missed24.Count > 0)
                    res.Alerts.Add(new Alert
                    {
                        Level = "tinggi", PatientId = p.Id, Patient = p.Name,
                        Text = $"{missed24.Count} dosis terlewat dalam 24 jam terakhir ({string.Join(", ", missed24.Select(d => d.Medication).Distinct())})",
                    });
                if (flagged7.Count > 0)
                    res.Alerts.Add(new Alert
                    {
                        Level = "sedang", PatientId = p.Id, Patient = p.Name,
                        Text = $"{flagged7.Count} dosis dicatat walau pose atau obat tidak terlihat di swafoto dalam 7 hari ({string.Join(", ", flagged7.Select(d => d.Medication).Distinct())})",
                    });
                foreach (var m in low)
                    res.Alerts.Add(new Alert
                    {
                        Level = "sedang", PatientId = p.Id, Patient = p.Name,
                        Text = m.Stock <= 0 ? $"Stok {m.Name} habis" : $"Stok {m.Name} tinggal {Schedule.Qty(m.Stock)} (cukup {m.DaysLeft} hari)",
                    });
                if (warn7 > 0)
                    res.Alerts.Add(new Alert
                    {
                        Level = "rendah", PatientId = p.Id, Patient = p.Name,
                        Text = $"{warn7} konfirmasi dengan jam perangkat yang tidak sesuai dalam 7 hari",
                    });

                res.Patients.Add(new PatientCard
                {
                    Id = p.Id, Name = p.Name, Email = p.Email, Timezone = p.Timezone,
                    Week = Schedule.Summarize(Past(7)),
                    Month = Schedule.Summarize(Past(30)),
                    ActiveMeds = myMeds.Count,
                    LowStock = low.Count,
                    Warnings7d = warn7,
                    NextDose = next is null ? null : new NextDose { ScheduledAt = next.Scheduled, Medication = next.Medication },
                    LastReport = lastReport,
                });
            }
            var order = new Dictionary<string, int> { ["tinggi"] = 0, ["sedang"] = 1, ["rendah"] = 2 };
            res.Alerts = res.Alerts.OrderBy(a => order[a.Level]).ToList();
            return Api.Ok(res);
        });

        // GET /api/supervisor/patients/{id}  -> ringkasan, jadwal hari ini, obat, kepatuhan 14 hari
        sup.MapGet("/patients/{id:long}", async (long id, HttpContext ctx, Db db) =>
        {
            await using var c = await db.OpenAsync();
            var p = await LinkedPatient(c, ctx.Me().Id, id);
            if (p is null) return Api.Error(404, "Pasien tidak ditemukan atau belum menautkan akun ini.");
            var tz = Schedule.Zone(p.Timezone);
            var now = DateTime.UtcNow;
            var today = Schedule.LocalDate(now, tz);
            var start = Schedule.LocalToUtc(today, "00:00", tz);
            var end = Schedule.LocalToUtc(today.AddDays(1), "00:00", tz);

            var rows = await Sql.Query(c,
                $@"SELECT {DoseEndpoints.Columns} FROM doses d JOIN medications m ON m.id = d.medication_id
                   WHERE d.patient_id = @p AND d.scheduled_at >= @from AND d.scheduled_at < @end ORDER BY d.scheduled_at, m.name",
                DoseEndpoints.Read, null, ("@p", p.Id), ("@from", now.AddDays(-30)), ("@end", end));
            IEnumerable<string> Past(int days) => rows.Where(d => d.ScheduledAt >= now.AddDays(-days) && d.ScheduledAt <= now).Select(d => d.Status);

            // Kepatuhan per hari (14 hari terakhir), dikelompokkan menurut tanggal lokal pasien
            var daily = new List<DailySummary>();
            for (var i = 13; i >= 0; i--)
            {
                var day = today.AddDays(-i);
                var s = Schedule.Summarize(rows.Where(d => d.ScheduledAt <= now && Schedule.LocalDate(d.ScheduledAt, tz) == day).Select(d => d.Status));
                daily.Add(new DailySummary { Date = Schedule.Ymd(day), Total = s.Total, Taken = s.Taken, Skipped = s.Skipped, Missed = s.Missed, Adherence = s.Adherence });
            }
            var meds = await Sql.Query(c, MedRow.Select + " WHERE patient_id = @p AND active = 1 ORDER BY name", MedRow.Read, null, ("@p", p.Id));
            var canConfirm = await Sql.Query(c, "SELECT can_confirm FROM supervisor_links WHERE patient_id = @p AND supervisor_id = @s",
                r => r.B("can_confirm"), null, ("@p", p.Id), ("@s", ctx.Me().Id));
            return Api.Ok(new PatientDetailResponse
            {
                CanConfirm = canConfirm.Count > 0 && canConfirm[0],
                Patient = p,
                Week = Schedule.Summarize(Past(7)),
                Month = Schedule.Summarize(Past(30)),
                Daily = daily,
                Today = rows.Where(d => d.ScheduledAt >= start).ToList(),
                Medications = meds.Select(m => m.ToDto()).ToList(),
            });
        });

        // GET /api/supervisor/patients/{id}/doses?days=30&status=terlewat&medication_id=3&warning=1  -> riwayat (maks. 100 baris)
        sup.MapGet("/patients/{id:long}/doses", async (long id, int? days, string? status, string? medication_id, string? warning, HttpContext ctx, Db db) =>
        {
            await using var c = await db.OpenAsync();
            var p = await LinkedPatient(c, ctx.Me().Id, id);
            if (p is null) return Api.Error(404, "Pasien tidak ditemukan atau belum menautkan akun ini.");
            var d = Math.Clamp(days ?? 30, 1, 365);
            var where = new List<string> { "d.patient_id = @p", "d.status <> 'terjadwal'", "d.scheduled_at >= @from", "d.scheduled_at <= UTC_TIMESTAMP()" };
            var ps = new List<(string, object?)> { ("@p", p.Id), ("@from", DateTime.UtcNow.AddDays(-d)) };
            if (status is DoseStatus.Taken or DoseStatus.Missed) { where.Add("d.status = @st"); ps.Add(("@st", status)); }
            if (warning == "1") where.Add("d.warning IS NOT NULL");
            if (long.TryParse(medication_id, out var medId) && medId > 0) { where.Add("d.medication_id = @m"); ps.Add(("@m", medId)); }

            var rows = await Sql.Query(c,
                $@"SELECT {DoseEndpoints.Columns} FROM doses d JOIN medications m ON m.id = d.medication_id
                   WHERE {string.Join(" AND ", where)} ORDER BY d.scheduled_at DESC LIMIT 100",
                DoseEndpoints.Read, null, [.. ps]);
            // Semua obat pasien (termasuk yang sudah dihapus) untuk pilihan filter
            var options = await Sql.Query(c, "SELECT id, name, active FROM medications WHERE patient_id = @p ORDER BY active DESC, name",
                r => new MedOption { Id = r.L("id"), Name = r.S("name"), Active = r.B("active") }, null, ("@p", p.Id));
            return Api.Ok(new PatientDosesResponse { Patient = p, Doses = rows, Medications = options });
        });
    }
}
