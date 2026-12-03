using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using MedReminder.Core;
using MedReminder.Server.Data;
using MySqlConnector;
using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;

namespace MedReminder.Server.Services;

/// <summary>
/// Tautan laporan PDF yang berlaku 10 menit. Dibuat setelah login (pasien, atau pengawas yang ditautkan),
/// lalu bisa dibuka di browser HP tanpa token login, sehingga PDF bisa langsung diunduh atau dibagikan.
/// </summary>
public sealed class ReportLinks(IConfiguration config)
{
    public static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(10);
    private readonly byte[] _key = SHA256.HashData(Encoding.UTF8.GetBytes("laporan-pdf|" + (config["Jwt:Secret"] ?? "")));

    public string Create(long patientId, int days)
    {
        var exp = DateTimeOffset.UtcNow.Add(Lifetime).ToUnixTimeSeconds();
        var payload = $"{patientId}.{days}.{exp}";
        return payload + "." + B64(HMACSHA256.HashData(_key, Encoding.ASCII.GetBytes(payload)));
    }

    /// <summary>(pasien, hari) bila tautan sah dan belum kedaluwarsa.</summary>
    public (long PatientId, int Days)? Verify(string? token)
    {
        var p = (token ?? "").Split('.');
        if (p.Length != 4 || !long.TryParse(p[0], out var id) || !int.TryParse(p[1], out var days) || !long.TryParse(p[2], out var exp)) return null;
        var expected = B64(HMACSHA256.HashData(_key, Encoding.ASCII.GetBytes($"{p[0]}.{p[1]}.{p[2]}")));
        if (!CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(expected), Encoding.ASCII.GetBytes(p[3]))) return null;
        if (exp < DateTimeOffset.UtcNow.ToUnixTimeSeconds()) return null;
        return (id, Math.Clamp(days, 7, 90));
    }

    private static string B64(byte[] b) => Convert.ToBase64String(b).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}

/// <summary>Laporan minum obat satu halaman (atau lebih) untuk dibawa saat kontrol ke dokter.</summary>
public static class ReportPdf
{
    private static readonly CultureInfo Id = CultureInfo.GetCultureInfo("id-ID");
    private const string Green = "#0E6E5C", Ink = "#12332D", Muted = "#4F6B64", Line = "#CFDCD7", Miss = "#CF3F35", Sun = "#F4B400";

    static ReportPdf()
    {
        // QuestPDF gratis (lisensi Community) untuk perorangan dan usaha dengan pendapatan di bawah USD 1 juta per tahun
        QuestPDF.Settings.License = LicenseType.Community;
    }

    private sealed record DoseRow(long MedId, string Medication, DateTime Scheduled, string Status, bool Flagged, bool Companion);

    public static async Task<(byte[] Pdf, string FileName)?> Build(MySqlConnection c, long patientId, int days)
    {
        var patient = await Sql.One(c, "SELECT name, timezone FROM users WHERE id = @id AND role = 'pasien'",
            r => new { Name = r.S("name"), Tz = r.S("timezone") }, null, ("@id", patientId));
        if (patient is null) return null;
        var tz = Schedule.Zone(patient.Tz);
        var now = DateTime.UtcNow;
        var today = Schedule.LocalDate(now, tz);
        var firstDay = today.AddDays(-(days - 1));
        var from = Schedule.LocalToUtc(firstDay, "00:00", tz);

        var doses = await Sql.Query(c,
            @"SELECT d.medication_id, m.name, d.scheduled_at, d.status, d.pose_check, d.med_check, d.confirmed_by
              FROM doses d JOIN medications m ON m.id = d.medication_id
              WHERE d.patient_id = @p AND d.scheduled_at >= @from AND d.scheduled_at <= @now AND d.status <> 'terjadwal'
              ORDER BY d.scheduled_at",
            r => new DoseRow(r.L("medication_id"), r.S("name"), r.T("scheduled_at"), r.S("status"),
                r.SN("pose_check") == PoseChecks.Mismatch || r.SN("med_check") == MedChecks.NotFound, r["confirmed_by"] is not DBNull),
            null, ("@p", patientId), ("@from", from), ("@now", now));
        var meds = await Sql.Query(c, MedRow.Select + " WHERE patient_id = @p AND (active = 1 OR id IN (SELECT DISTINCT medication_id FROM doses WHERE patient_id = @p AND scheduled_at >= @from)) ORDER BY active DESC, name",
            MedRow.Read, null, ("@p", patientId), ("@from", from));

        var all = Schedule.Summarize(doses.Select(d => d.Status));
        var flagged = doses.Count(d => d.Flagged);
        var companion = doses.Count(d => d.Companion);
        var missed = doses.Where(d => d.Status == DoseStatus.Missed).OrderByDescending(d => d.Scheduled).ToList();
        string Date(DateOnly d) => d.ToString("d MMM yyyy", Id);
        string Local(DateTime utc, string f) => Schedule.ToLocal(utc, tz).ToString(f, Id);

        var pdf = Document.Create(doc => doc.Page(page =>
        {
            page.Size(PageSizes.A4);
            page.Margin(36);
            page.DefaultTextStyle(t => t.FontSize(10).FontColor(Ink));

            page.Header().PaddingBottom(14).Column(h =>
            {
                h.Item().Row(r =>
                {
                    r.RelativeItem().Column(col =>
                    {
                        col.Item().Text("Laporan minum obat").FontSize(20).Bold().FontColor(Green);
                        col.Item().Text(patient.Name).FontSize(13).SemiBold();
                        col.Item().Text($"{Date(firstDay)} sampai {Date(today)} ({days} hari)").FontColor(Muted);
                    });
                    r.ConstantItem(150).AlignRight().Text($"Dibuat {Local(now, "d MMM yyyy HH.mm")}\nMedReminder").FontSize(8).FontColor(Muted);
                });
                h.Item().PaddingTop(8).LineHorizontal(1.5f).LineColor(Green);
            });

            page.Content().Column(col =>
            {
                col.Spacing(14);

                // Ringkasan
                col.Item().Row(r =>
                {
                    r.Spacing(8);
                    void Stat(string value, string label, string color) => r.RelativeItem().Border(1).BorderColor(Line).Padding(8).Column(s =>
                    {
                        s.Item().Text(value).FontSize(18).Bold().FontColor(color);
                        s.Item().Text(label).FontSize(8.5f).FontColor(Muted);
                    });
                    Stat(all.Adherence is null ? "-" : all.Adherence + "%", "Kepatuhan (dosis diminum dari semua dosis yang sudah lewat)", Green);
                    Stat(all.Taken.ToString(Id), "Dosis diminum", Ink);
                    Stat(all.Missed.ToString(Id), "Dosis terlewat (tanpa konfirmasi 30 menit)", all.Missed > 0 ? Miss : Ink);
                    Stat(flagged.ToString(Id), "Dicatat dengan tanda (pose atau obat tidak terlihat di swafoto)", flagged > 0 ? "#B07F00" : Ink);
                });

                // Per obat
                col.Item().Text("Per obat").FontSize(12).Bold();
                col.Item().Table(t =>
                {
                    t.ColumnsDefinition(cd =>
                    {
                        cd.RelativeColumn(3); cd.RelativeColumn(2); cd.RelativeColumn(3);
                        cd.RelativeColumn(1.3f); cd.RelativeColumn(1.3f); cd.RelativeColumn(1.4f);
                    });
                    t.Header(hd =>
                    {
                        foreach (var x in new[] { "Obat", "Aturan", "Jam minum", "Diminum", "Terlewat", "Kepatuhan" })
                            hd.Cell().BorderBottom(1).BorderColor(Green).PaddingVertical(4).Text(x).SemiBold().FontColor(Green);
                    });
                    foreach (var m in meds)
                    {
                        var mine = doses.Where(d => d.MedId == m.Id).ToList();
                        var s = Schedule.Summarize(mine.Select(d => d.Status));
                        var dto = m.ToDto();
                        var rule = $"{m.TimesPerDay} x sehari {Schedule.Qty(m.QtyPerDose)} {m.Unit}" + (m.EveryDays > 1 ? $", {Schedule.EveryDaysText(m.EveryDays)}" : "");
                        IContainer Cell() => t.Cell().BorderBottom(0.5f).BorderColor(Line).PaddingVertical(4);
                        Cell().Text(m.Name + (m.Active ? "" : " (dihentikan)")).SemiBold();
                        Cell().Text(rule).FontSize(9);
                        Cell().Text(string.Join(", ", dto.ScheduleTimes.Select(x => x.Replace(':', '.')))).FontSize(9);
                        Cell().Text(s.Taken.ToString(Id));
                        Cell().Text(s.Missed.ToString(Id)).FontColor(s.Missed > 0 ? Miss : Ink);
                        Cell().Text(s.Adherence is null ? "-" : s.Adherence + "%").SemiBold();
                    }
                });

                // Per hari
                col.Item().Text("Per hari").FontSize(12).Bold();
                col.Item().Text("Hijau: semua dosis diminum. Kuning: sebagian terlewat. Merah: semua terlewat. Abu-abu: tidak ada jadwal.").FontSize(8).FontColor(Muted);
                var dayList = Enumerable.Range(0, days).Select(i => firstDay.AddDays(i)).ToList();
                foreach (var chunk in dayList.Chunk(15))
                {
                    col.Item().Row(r =>
                    {
                        r.Spacing(3);
                        foreach (var day in chunk)
                        {
                            var s = Schedule.Summarize(doses.Where(d => Schedule.LocalDate(d.Scheduled, tz) == day).Select(d => d.Status));
                            var color = s.Total == 0 ? "#E3EBE8" : s.Taken == s.Total ? "#1E9E7A" : s.Taken == 0 ? Miss : Sun;
                            var ink = s.Total == 0 || color == Sun ? Ink : "#FFFFFF";
                            r.RelativeItem().Background(color).PaddingVertical(4).AlignCenter().Column(x =>
                            {
                                x.Item().AlignCenter().Text(day.ToString("d/M", Id)).FontSize(7.5f).FontColor(ink);
                                x.Item().AlignCenter().Text(s.Total == 0 ? "-" : $"{s.Taken}/{s.Total}").FontSize(8.5f).Bold().FontColor(ink);
                            });
                        }
                        for (var k = chunk.Length; k < 15; k++) r.RelativeItem();
                    });
                }

                // Dosis terlewat
                col.Item().Text($"Dosis terlewat ({missed.Count})").FontSize(12).Bold();
                if (missed.Count == 0)
                    col.Item().Text("Tidak ada dosis terlewat dalam periode ini.").FontColor(Muted);
                else
                    col.Item().Table(t =>
                    {
                        t.ColumnsDefinition(cd => { cd.RelativeColumn(2); cd.RelativeColumn(1); cd.RelativeColumn(3); });
                        foreach (var d in missed.Take(40))
                        {
                            t.Cell().BorderBottom(0.5f).BorderColor(Line).PaddingVertical(3).Text(Local(d.Scheduled, "dddd, d MMM"));
                            t.Cell().BorderBottom(0.5f).BorderColor(Line).PaddingVertical(3).Text(Local(d.Scheduled, "HH.mm"));
                            t.Cell().BorderBottom(0.5f).BorderColor(Line).PaddingVertical(3).Text(d.Medication);
                        }
                    });
                if (missed.Count > 40) col.Item().Text($"Dan {missed.Count - 40} dosis terlewat lainnya.").FontColor(Muted);
                if (companion > 0)
                    col.Item().Text($"{companion} dosis dikonfirmasi oleh pendamping (keluarga atau perawat), bukan dengan swafoto pasien.").FontColor(Muted);
            });

            page.Footer().Column(f =>
            {
                f.Item().PaddingBottom(4).Text("Setiap dosis dikonfirmasi pasien dengan swafoto sambil memegang obat. Pemeriksaan foto membantu, tetapi tidak membuktikan obat benar-benar ditelan. Laporan ini bukan pengganti penilaian dokter.")
                    .FontSize(7.5f).FontColor(Muted);
                f.Item().AlignRight().Text(x =>
                {
                    x.DefaultTextStyle(s => s.FontSize(8).FontColor(Muted));
                    x.Span("Halaman ");
                    x.CurrentPageNumber();
                    x.Span(" dari ");
                    x.TotalPages();
                });
            });
        })).GeneratePdf();

        var safe = new string(patient.Name.Where(ch => char.IsLetterOrDigit(ch) || ch == ' ').ToArray()).Trim().Replace(' ', '-');
        return (pdf, $"Laporan-obat-{(safe.Length > 0 ? safe : "pasien")}-{today:yyyy-MM-dd}.pdf");
    }
}
