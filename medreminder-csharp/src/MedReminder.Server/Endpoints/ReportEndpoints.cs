using MedReminder.Core;
using MedReminder.Server.Data;
using MedReminder.Server.Services;

namespace MedReminder.Server.Endpoints;

/// <summary>Laporan PDF untuk kontrol ke dokter.</summary>
public static class ReportEndpoints
{
    public static void Map(RouteGroupBuilder api)
    {
        // GET /api/reports/link?days=30  (pasien) -> { path: "reports/<tautan>" }, berlaku 10 menit
        var mine = api.MapGroup("/reports/link").RequireRole(Roles.Patient).MarkMissedBeforeRead();
        mine.MapGet("", (int? days, HttpContext ctx, ReportLinks reports) =>
            Api.Ok(new ReportLinkResponse { Path = "reports/" + reports.Create(ctx.Me().Id, Math.Clamp(days ?? 30, 7, 90)) }));

        // GET /api/reports/{tautan}  -> berkas PDF (tanpa login; tautan sendiri yang membuktikan izinnya)
        api.MapGet("/reports/{token}", async (string token, HttpContext ctx, Db db, ReportLinks reports, DoseService doses) =>
        {
            var link = reports.Verify(token);
            if (link is null) return Api.Error(404, "Tautan laporan sudah tidak berlaku. Buat laporan baru dari aplikasi.");
            await doses.MarkMissedAsync();
            await using var c = await db.OpenAsync();
            var pdf = await ReportPdf.Build(c, link.Value.PatientId, link.Value.Days);
            if (pdf is null) return Api.Error(404, "Pasien tidak ditemukan.");
            // Dibuka langsung di browser (bisa dicetak atau disimpan); nama berkas dipakai saat disimpan
            ctx.Response.Headers.ContentDisposition = $"inline; filename=\"{pdf.Value.FileName}\"";
            ctx.Response.Headers.CacheControl = "no-store";
            return Results.Bytes(pdf.Value.Pdf, "application/pdf");
        });
    }
}
