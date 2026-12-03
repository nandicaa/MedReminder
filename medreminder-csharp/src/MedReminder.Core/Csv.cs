using System.Text;

namespace MedReminder.Core;

/// <summary>Ekspor riwayat dosis ke CSV (dibuka dengan Excel; BOM supaya huruf terbaca benar).</summary>
public static class Csv
{
    public static string History(IEnumerable<DoseDto> doses, TimeZoneInfo tz)
    {
        var sb = new StringBuilder("﻿");
        Row(sb, "tanggal", "jam_jadwal", "obat", "dosis", "status", "dikonfirmasi", "diterima_server", "tantangan_pose", "analisis_obat", "keyakinan_analisis", "catatan");
        foreach (var d in doses.OrderBy(d => d.ScheduledAt))
        {
            var local = Schedule.ToLocal(d.ScheduledAt, tz);
            Row(sb,
                local.ToString("yyyy-MM-dd"),
                local.ToString("HH:mm"),
                d.Medication,
                $"{Schedule.Qty(d.QtyPerDose)} {d.Unit}",
                d.Status,
                Iso(d.DeviceTime),
                Iso(d.ServerTime),
                d.Pose ?? "",
                d.Analysis ?? "",
                d.AnalysisConfidence?.ToString() ?? "",
                d.Warning ?? "");
        }
        return sb.ToString();
    }

    static string Iso(DateTime? t) => t is null ? "" : DateTime.SpecifyKind(t.Value, DateTimeKind.Utc).ToString("yyyy-MM-dd'T'HH:mm:ss'Z'");

    static void Row(StringBuilder sb, params string[] cells)
    {
        for (var i = 0; i < cells.Length; i++)
        {
            if (i > 0) sb.Append(',');
            var v = cells[i];
            // Sel yang diawali = + - @ bisa dijalankan sebagai rumus oleh Excel
            if (v.Length > 0 && "=+-@".Contains(v[0])) v = "'" + v;
            sb.Append('"').Append(v.Replace("\"", "\"\"")).Append('"');
        }
        sb.Append("\r\n");
    }
}
