using System.Data.Common;
using System.Text.RegularExpressions;
using MedReminder.Core;
using MedReminder.Server.Data;

namespace MedReminder.Server.Endpoints;

public static partial class DoseEndpoints
{
    private static readonly TimeSpan MaxSkew = TimeSpan.FromMinutes(5);

    public const string Columns =
        @"d.id, d.medication_id, d.scheduled_at, d.status, d.device_time, d.server_time, d.warning, d.pose, d.face_check, d.pose_check, d.med_check,
          d.analysis, d.analysis_confidence, (SELECT cb.name FROM users cb WHERE cb.id = d.confirmed_by) AS confirmed_by,
          m.name AS medication, m.unit, m.qty_per_dose, m.note";

    public static DoseDto Read(DbDataReader r) => new()
    {
        Id = r.L("id"),
        MedicationId = r.L("medication_id"),
        ScheduledAt = r.T("scheduled_at"),
        Status = r.S("status"),
        DeviceTime = r.TN("device_time"),
        ServerTime = r.TN("server_time"),
        Warning = r.SN("warning"),
        Pose = r.SN("pose"),
        FaceCheck = r.SN("face_check"),
        PoseCheck = r.SN("pose_check"),
        MedCheck = r.SN("med_check"),
        Analysis = r.SN("analysis"),
        AnalysisConfidence = r.IN("analysis_confidence"),
        ConfirmedBy = r.SN("confirmed_by"),
        Medication = r.S("medication"),
        Unit = r.S("unit"),
        QtyPerDose = r.D("qty_per_dose"),
        Note = r.SN("note"),
    };

    [GeneratedRegex(@"[\u0000-\u001f]")]
    private static partial Regex ControlChars();

    private static DateTime? ParseTime(string? v) =>
        DateTimeOffset.TryParse(v, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AssumeUniversal, out var d)
            ? d.UtcDateTime : null;

    public static void Map(RouteGroupBuilder api)
    {
        var g = api.MapGroup("/doses").RequireRole(Roles.Patient).MarkMissedBeforeRead();

        // GET /api/doses?from=ISO&to=ISO  -> jadwal dosis (maks. 14 hari), untuk alarm dan layar Hari ini
        g.MapGet("", async (string? from, string? to, HttpContext ctx, Db db) =>
        {
            var now = DateTime.UtcNow;
            var f = ParseTime(from) ?? now.AddDays(-1);
            var t = ParseTime(to) ?? now.AddDays(2);
            if (t - f > TimeSpan.FromDays(14) || t <= f) return Api.Error(400, "Rentang waktu maksimal 14 hari.");
            await using var c = await db.OpenAsync();
            var doses = await Sql.Query(c,
                $@"SELECT {Columns} FROM doses d JOIN medications m ON m.id = d.medication_id
                   WHERE d.patient_id = @p AND d.scheduled_at >= @f AND d.scheduled_at < @t ORDER BY d.scheduled_at, m.name",
                Read, null, ("@p", ctx.Me().Id), ("@f", f), ("@t", t));
            return Api.Ok(new DosesResponse { ServerTime = DateTime.UtcNow, Doses = doses });
        });

        // GET /api/doses/history?days=30  -> dosis yang sudah selesai + ringkasan kepatuhan
        g.MapGet("/history", async (int? days, HttpContext ctx, Db db) =>
        {
            var d = Math.Clamp(days ?? 30, 1, 365);
            await using var c = await db.OpenAsync();
            var doses = await Sql.Query(c,
                $@"SELECT {Columns} FROM doses d JOIN medications m ON m.id = d.medication_id
                   WHERE d.patient_id = @p AND d.status <> 'terjadwal' AND d.scheduled_at >= UTC_TIMESTAMP() - INTERVAL @days DAY
                   ORDER BY d.scheduled_at DESC",
                Read, null, ("@p", ctx.Me().Id), ("@days", d));
            var s = Schedule.Summarize(doses.Select(x => x.Status));
            return Api.Ok(new HistoryResponse
            {
                Summary = new HistorySummary { Days = d, Total = s.Total, Taken = s.Taken, Skipped = s.Skipped, Missed = s.Missed, Adherence = s.Adherence },
                Doses = doses,
            });
        });

        // POST /api/doses/sync
        // Perangkat mengirim konfirmasi dosis. Kalau sedang offline, perangkat menyimpannya dan mengirim ulang nanti.
        // { "sent_at": "...", "updates": [{ "dose_id": 12, "status": "diminum", "device_time": "...", "pose": "Acungkan jempol",
        //   "face_check": "ok", "pose_check": "ok", "med_check": "ok", "analysis": "Botol terdeteksi (82%), label mirip Sirup OBH (76%)", "analysis_confidence": 79 }] }
        // - status hanya "diminum". Swafoto wajib: setiap konfirmasi harus menyertakan tantangan pose dari kamera.
        //   Status "terlewat" ditentukan server bila 30 menit lewat tanpa konfirmasi.
        // - Konfirmasi tetap diterima walau server sudah menandai terlewat, asalkan waktu konfirmasi di perangkat
        //   masih di dalam 30 menit jendela minum (berguna saat perangkat offline).
        // - Server memberi stempel waktunya sendiri dan catatan bila jam perangkat selisih lebih dari 5 menit.
        g.MapPost("/sync", async (SyncRequest? body, HttpContext ctx, Db db) =>
        {
            var updates = (body?.Updates ?? []).Take(200).ToList();
            if (updates.Count == 0) return Api.Error(400, "Tidak ada dosis yang dikirim.");

            var serverNow = DateTime.UtcNow;
            var skew = body!.SentAt is { } sent ? serverNow - sent : TimeSpan.Zero;
            string? warning = skew.Duration() > MaxSkew
                ? $"Jam perangkat {(skew > TimeSpan.Zero ? "terlambat" : "lebih cepat")} {Math.Round(skew.Duration().TotalMinutes, MidpointRounding.AwayFromZero)} menit dari jam server"
                : null;

            var me = ctx.Me().Id;
            await using var c = await db.OpenAsync();
            await using var tx = await c.BeginTransactionAsync();
            var results = new List<SyncResult>();
            foreach (var u in updates)
            {
                var result = new SyncResult { DoseId = u?.DoseId ?? 0 };
                results.Add(result);
                if (u is null || u.DoseId <= 0) { result.Error = "Dosis tidak ditemukan."; continue; }
                if (u.Status != DoseStatus.Taken) { result.Error = "Dosis hanya bisa dikonfirmasi dengan swafoto."; continue; }
                var pose = (u.Pose ?? "").Trim();
                if (u.DeviceTime is null || pose.Length == 0)
                {
                    result.Error = "Konfirmasi harus disertai swafoto dengan tantangan pose.";
                    continue;
                }
                var dose = await Sql.One(c, "SELECT id, status, scheduled_at FROM doses WHERE id = @id AND patient_id = @p FOR UPDATE",
                    r => new { Status = r.S("status"), Scheduled = r.T("scheduled_at") }, tx, ("@id", u.DoseId), ("@p", me));
                if (dose is null) { result.Error = "Dosis tidak ditemukan."; continue; }
                if (dose.Status is DoseStatus.Taken or DoseStatus.Skipped)
                {
                    result.Status = dose.Status; // sudah tercatat sebelumnya; kiriman ulang diabaikan
                    continue;
                }
                // Waktu konfirmasi dihitung dengan jam perangkat yang dikoreksi selisihnya terhadap jam server
                var corrected = u.DeviceTime.Value + skew;
                if (corrected < dose.Scheduled - TimeSpan.FromMinutes(5) || corrected > dose.Scheduled + Schedule.Window + TimeSpan.FromMinutes(1))
                {
                    result.Status = dose.Status;
                    result.Error = "Konfirmasi di luar 30 menit jendela minum.";
                    continue;
                }
                var analysis = u.Analysis is null ? null : Api.Clean(ControlChars().Replace(u.Analysis, " "), 255);
                await Sql.Exec(c,
                    @"UPDATE doses SET status = 'diminum', device_time = @dt, server_time = @st, warning = @w, pose = @pose, face_check = @face,
                        pose_check = @pc, med_check = @mc, analysis = @a, analysis_confidence = @ac WHERE id = @id", tx,
                    ("@dt", u.DeviceTime.Value), ("@st", serverNow), ("@w", warning), ("@pose", Api.Clean(pose, 80)),
                    ("@face", u.FaceCheck == "ok" ? "ok" : "tidak_diverifikasi"),
                    // Versi aplikasi lama tidak mengirim pose_check: dicatat sebagai tidak diverifikasi
                    ("@pc", PoseChecks.All.Contains(u.PoseCheck) ? u.PoseCheck : PoseChecks.Unverified),
                    ("@mc", MedChecks.All.Contains(u.MedCheck) ? u.MedCheck : null),
                    ("@a", string.IsNullOrEmpty(analysis) ? null : analysis),
                    ("@ac", u.AnalysisConfidence is >= 0 and <= 100 ? u.AnalysisConfidence : null),
                    ("@id", u.DoseId));
                await Sql.Exec(c,
                    "UPDATE medications m JOIN doses d ON d.medication_id = m.id SET m.stock = GREATEST(m.stock - m.qty_per_dose, 0) WHERE d.id = @id",
                    tx, ("@id", u.DoseId));
                result.Status = DoseStatus.Taken;
            }
            await tx.CommitAsync();
            return Api.Ok(new SyncResponse { ServerTime = serverNow, Warning = warning, Results = results });
        });
    }
}
