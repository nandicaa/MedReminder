using System.Globalization;
using System.Net;
using MedReminder.Core;
using Microsoft.AspNetCore.Components;

namespace MedReminder.UI.Services;

/// <summary>Ikon, ilustrasi, dan potongan tampilan kecil yang dipakai di banyak halaman.</summary>
public static class Ui
{
    public static readonly IReadOnlyDictionary<string, string> StatusText = new Dictionary<string, string>
    {
        ["terjadwal"] = "Terjadwal", ["due"] = "Minum sekarang", ["diminum"] = "Diminum",
        ["dilewati"] = "Dilewati", ["terlewat"] = "Terlewat", ["antre"] = "Sedang dikirim",
    };

    /// <summary>Alasan dosis ditandai untuk pengawas, mis. "pose tidak terlihat dan obat tidak terlihat".</summary>
    public static string FlagText(string? poseCheck, string? medCheck)
    {
        var parts = new List<string>();
        if (poseCheck == PoseChecks.Mismatch) parts.Add("pose tidak terlihat");
        if (medCheck == MedChecks.NotFound) parts.Add("obat tidak terlihat");
        return string.Join(" dan ", parts);
    }

    public static bool Flagged(DoseDto d) => d.PoseCheck == PoseChecks.Mismatch || d.MedCheck == MedChecks.NotFound;

    /// <summary>Ringkasan pemeriksaan swafoto untuk riwayat: wajah, pose, dan obat.</summary>
    public static string CheckSummary(DoseDto d)
    {
        var face = d.FaceCheck == "ok" ? "Wajah terdeteksi" : "Wajah tidak diverifikasi";
        var pose = d.PoseCheck switch
        {
            PoseChecks.Ok => "pose sesuai",
            PoseChecks.Mismatch => "pose tidak terlihat",
            _ => "pose tidak diverifikasi",
        };
        var med = d.MedCheck switch
        {
            MedChecks.Ok => ", obat terlihat",
            MedChecks.NotFound => ", obat tidak terlihat",
            _ => "",
        };
        return $"{face}, {pose}{med}";
    }

    public static readonly IReadOnlyDictionary<string, string> ChipIcon = new Dictionary<string, string>
    {
        ["due"] = "bell", ["diminum"] = "check", ["terlewat"] = "x", ["antre"] = "refresh", ["terjadwal"] = "clock", ["dilewati"] = "x",
    };

    // Ikon garis sederhana (24x24)
    private static readonly Dictionary<string, string> Icons = new()
    {
        ["home"] = "<path d=\"M3 10.5 12 3l9 7.5V20a1 1 0 0 1-1 1h-5v-6H9v6H4a1 1 0 0 1-1-1z\"/>",
        ["pill"] = "<path d=\"M10.5 3.5a5 5 0 0 1 7 7l-7 7a5 5 0 0 1-7-7z\"/><path d=\"m7 7 7 7\"/>",
        ["bottle"] = "<path d=\"M9 3h6v3l2 3v11a1 1 0 0 1-1 1H8a1 1 0 0 1-1-1V9l2-3z\"/><path d=\"M7 13h10\"/>",
        ["drop"] = "<path d=\"M12 3s6 6.5 6 11a6 6 0 0 1-12 0c0-4.5 6-11 6-11z\"/>",
        ["chart"] = "<path d=\"M3 20h18\"/><path d=\"M6 16v-5M11 16V6M16 16v-8\"/>",
        ["users"] = "<circle cx=\"9\" cy=\"8\" r=\"3.5\"/><path d=\"M2.5 20a6.5 6.5 0 0 1 13 0\"/><path d=\"M16 4.5a3.5 3.5 0 0 1 0 7M21.5 20a6.5 6.5 0 0 0-4-6\"/>",
        ["user"] = "<circle cx=\"12\" cy=\"8\" r=\"4\"/><path d=\"M4 21a8 8 0 0 1 16 0\"/>",
        ["camera"] = "<path d=\"M4 7h3l2-3h6l2 3h3a1 1 0 0 1 1 1v11a1 1 0 0 1-1 1H4a1 1 0 0 1-1-1V8a1 1 0 0 1 1-1z\"/><circle cx=\"12\" cy=\"13\" r=\"4\"/>",
        ["check"] = "<path d=\"m5 12.5 4.5 4.5L19 7.5\"/>",
        ["clock"] = "<circle cx=\"12\" cy=\"12\" r=\"9\"/><path d=\"M12 7v5l3 2\"/>",
        ["x"] = "<path d=\"M6 6l12 12M18 6 6 18\"/>",
        ["bell"] = "<path d=\"M6 16v-5a6 6 0 0 1 12 0v5l1.5 2h-15z\"/><path d=\"M10 20.5a2 2 0 0 0 4 0\"/>",
        ["plus"] = "<path d=\"M12 5v14M5 12h14\"/>",
        ["box"] = "<path d=\"M3 7.5 12 3l9 4.5v9L12 21l-9-4.5z\"/><path d=\"M3 7.5 12 12l9-4.5M12 12v9\"/>",
        ["edit"] = "<path d=\"M4 20h4L19 9l-4-4L4 16z\"/><path d=\"m14 6 4 4\"/>",
        ["trash"] = "<path d=\"M4 7h16M9 7V4h6v3M6 7l1 13h10l1-13\"/>",
        ["logout"] = "<path d=\"M15 4h4a1 1 0 0 1 1 1v14a1 1 0 0 1-1 1h-4M10 17l5-5-5-5M15 12H3\"/>",
        ["alert"] = "<path d=\"M12 3.5 2.5 20h19z\"/><path d=\"M12 10v4M12 17.2v.1\"/>",
        ["wifiOff"] = "<path d=\"M2 8.5a15 15 0 0 1 20 0M5 12a10 10 0 0 1 14 0M8.5 15.5a5 5 0 0 1 7 0M12 19.5v.01M3 3l18 18\"/>",
        ["play"] = "<path d=\"M8 5.5v13l11-6.5z\"/>",
        ["music"] = "<path d=\"M9 18V6l11-2v12\"/><circle cx=\"6.5\" cy=\"18\" r=\"2.5\"/><circle cx=\"17.5\" cy=\"16\" r=\"2.5\"/>",
        ["vibrate"] = "<rect x=\"8\" y=\"4\" width=\"8\" height=\"16\" rx=\"1.5\"/><path d=\"M4 8v8M20 8v8M2 10.5v3M22 10.5v3\"/>",
        ["volume"] = "<path d=\"M4 9h4l5-4v14l-5-4H4z\"/><path d=\"M16.5 8.5a5 5 0 0 1 0 7M19 6a8.5 8.5 0 0 1 0 12\"/>",
        ["link"] = "<path d=\"M10 14a4 4 0 0 0 5.7 0l3-3a4 4 0 0 0-5.7-5.7l-1 1\"/><path d=\"M14 10a4 4 0 0 0-5.7 0l-3 3a4 4 0 0 0 5.7 5.7l1-1\"/>",
        ["download"] = "<path d=\"M12 3v12M7 10l5 5 5-5M4 20h16\"/>",
        ["image"] = "<rect x=\"3\" y=\"4\" width=\"18\" height=\"16\" rx=\"2\"/><circle cx=\"9\" cy=\"10\" r=\"2\"/><path d=\"m21 16-5-5-9 9\"/>",
        ["hand"] = "<path d=\"M18 11V6a2 2 0 0 0-4 0v5M14 10V4a2 2 0 0 0-4 0v6M10 10.5V6a2 2 0 0 0-4 0v8\"/><path d=\"M18 8a2 2 0 1 1 4 0v6a8 8 0 0 1-8 8h-2c-2.8 0-4.5-.86-5.99-2.34l-3.6-3.6a2 2 0 0 1 2.83-2.82L7 15\"/>",
        ["smile"] = "<circle cx=\"12\" cy=\"12\" r=\"9\"/><path d=\"M8.5 14.5a4.5 4.5 0 0 0 7 0M9 9.5v.01M15 9.5v.01\"/>",
        ["back"] = "<path d=\"M19 12H5M11 6l-6 6 6 6\"/>",
        ["calendar"] = "<rect x=\"3\" y=\"5\" width=\"18\" height=\"16\" rx=\"2\"/><path d=\"M3 10h18M8 3v4M16 3v4\"/>",
        ["refresh"] = "<path d=\"M20 11a8 8 0 1 0-2.3 5.7M20 4v7h-7\"/>",
        ["shield"] = "<path d=\"M12 3 4 6v6c0 5 3.5 8 8 9 4.5-1 8-4 8-9V6z\"/><path d=\"m9 12 2 2 4-4\"/>",
        ["server"] = "<rect x=\"3\" y=\"4\" width=\"18\" height=\"7\" rx=\"2\"/><rect x=\"3\" y=\"13\" width=\"18\" height=\"7\" rx=\"2\"/><path d=\"M7 7.5h.01M7 16.5h.01\"/>",
    };

    public static MarkupString Icon(string name) =>
        new($"<svg class=\"i\" viewBox=\"0 0 24 24\" fill=\"none\" stroke=\"currentColor\" stroke-width=\"2\" stroke-linecap=\"round\" stroke-linejoin=\"round\" aria-hidden=\"true\">{Icons.GetValueOrDefault(name, "")}</svg>");

    public static MarkupString MedIcon(string? type) => Icon(type == MedTypes.Bottle ? "bottle" : type == MedTypes.Other ? "drop" : "pill");

    public static MarkupString Chip(string status, string? label = null) =>
        new($"<span class=\"chip {status}\">{Icon(ChipIcon.GetValueOrDefault(status, "clock"))}{WebUtility.HtmlEncode(label ?? StatusText.GetValueOrDefault(status, status))}</span>");

    public static string Initials(string? name) =>
        string.Concat((name ?? "?").Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries).Take(2).Select(w => char.ToUpperInvariant(w[0])));

    /// <summary>Warna tetap per nama obat / orang (tone-0 sampai tone-5).</summary>
    public static string Tone(string? name)
    {
        uint h = 0;
        foreach (var ch in name ?? "") h = unchecked(h * 31 + ch);
        return "tone-" + (h % 6);
    }

    public static string FirstName(string? name) => (name ?? "").Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? "";

    public static string Greeting(int hour) => hour < 11 ? "Selamat pagi" : hour < 15 ? "Selamat siang" : hour < 18 ? "Selamat sore" : "Selamat malam";

    private static string F(double v) => v.ToString("0.##", CultureInfo.InvariantCulture);

    /// <summary>Cincin persentase (SVG).</summary>
    public static MarkupString Ring(int? pct, int size = 104, int stroke = 11)
    {
        double r = (size - stroke) / 2.0, c = 2 * Math.PI * r;
        var v = pct is null ? 0 : Math.Clamp(pct.Value, 0, 100);
        var color = pct is null ? "var(--line)" : v >= 80 ? "var(--ok)" : v >= 50 ? "var(--sun)" : "var(--miss)";
        var half = F(size / 2.0);
        return new($"""
            <div class="ring" style="width:{size}px;height:{size}px">
              <svg width="{size}" height="{size}" viewBox="0 0 {size} {size}" aria-hidden="true">
                <circle cx="{half}" cy="{half}" r="{F(r)}" fill="none" stroke="var(--surface2)" stroke-width="{stroke}"/>
                <circle cx="{half}" cy="{half}" r="{F(r)}" fill="none" stroke="{color}" stroke-width="{stroke}" stroke-linecap="round" stroke-dasharray="{F(c * v / 100)} {F(c)}"/>
              </svg><span class="v" style="font-size:{(int)Math.Round(size / 4.2)}px">{(pct is null ? "–" : v + "%")}</span></div>
            """);
    }

    private static string Capsule(string a, string b) =>
        $"<svg viewBox=\"0 0 100 40\" aria-hidden=\"true\"><path d=\"M20 0H50V40H20A20 20 0 0 1 20 0Z\" fill=\"{a}\"/><path d=\"M50 0H80A20 20 0 0 1 80 40H50Z\" fill=\"{b}\"/><rect x=\"13\" y=\"8\" width=\"28\" height=\"6\" rx=\"3\" fill=\"#fff\" opacity=\".55\"/></svg>";

    private static string Tablet(string c, string line) =>
        $"<svg viewBox=\"0 0 40 40\" aria-hidden=\"true\"><circle cx=\"20\" cy=\"20\" r=\"18\" fill=\"{c}\"/><path d=\"M9 20h22\" stroke=\"{line}\" stroke-width=\"3\" stroke-linecap=\"round\"/></svg>";

    /// <summary>Hiasan kapsul dan tablet di pita berwarna.</summary>
    public static readonly MarkupString Deco = new("<div class=\"deco\" aria-hidden=\"true\">" + string.Concat(new[]
    {
        (74, -14, 130, -32, ".95", Capsule("#ffffff", "#ffcf5a")),
        (88, 46, 84, 28, ".55", Capsule("#ffffff", "#9ec5ff")),
        (63, 64, 44, 0, ".35", Tablet("#ffffff", "#c9d6ff")),
        (93, 6, 26, 0, ".5", Tablet("#ffcf5a", "#f5a524")),
        (55, 8, 18, 0, ".3", Tablet("#ffffff", "#ffffff")),
    }.Select(d => $"<span style=\"position:absolute;left:{d.Item1}%;top:{d.Item2}%;width:{d.Item3}px;transform:rotate({d.Item4}deg);opacity:{d.Item5}\">{d.Item6}</span>")) + "</div>");

    public static MarkupString NowArt(bool due) => new($"""
        <div class="art" aria-hidden="true">
          <span style="position:absolute;right:10px;top:22px;width:118px;transform:rotate(-35deg)">{Capsule(due ? "#2a1a00" : "#ffffff", due ? "#fff4db" : "#ffcf5a")}</span>
          <span style="position:absolute;right:76px;top:86px;width:40px;opacity:.85">{Tablet(due ? "#fff4db" : "#ffffff", due ? "#f5a524" : "#c9d6ff")}</span>
          <span style="position:absolute;right:18px;top:104px;width:56px;transform:rotate(25deg);opacity:.6">{Capsule("#ffffff", due ? "#ff9a3d" : "#9ec5ff")}</span></div>
        """);

    /// <summary>Ilustrasi untuk halaman kosong: botol obat, atau dua orang (pengawas).</summary>
    public static MarkupString Illus(string? kind = null) => kind == "users"
        ? new("""
            <svg class="illus" viewBox="0 0 150 120" aria-hidden="true">
              <circle cx="75" cy="62" r="50" fill="var(--primary-soft)"/>
              <circle cx="58" cy="52" r="14" fill="#7c4dff"/><path d="M34 92a24 24 0 0 1 48 0z" fill="#7c4dff"/>
              <circle cx="94" cy="56" r="12" fill="#2f5bea"/><path d="M74 94a20 20 0 0 1 40 0z" fill="#2f5bea"/>
              <g transform="translate(104 20) rotate(-30)"><path d="M10 0H22V20H10A10 10 0 0 1 10 0Z" fill="#fff"/><path d="M22 0H34A10 10 0 0 1 34 20H22Z" fill="#ffcf5a"/></g></svg>
            """)
        : new("""
            <svg class="illus" viewBox="0 0 150 120" aria-hidden="true">
              <defs><linearGradient id="mrg" x1="0" y1="0" x2="1" y2="1"><stop offset="0" stop-color="#2f5bea"/><stop offset="1" stop-color="#8a4dff"/></linearGradient></defs>
              <circle cx="75" cy="64" r="50" fill="var(--primary-soft)"/>
              <rect x="52" y="22" width="46" height="14" rx="5" fill="#101a33" opacity=".85"/>
              <rect x="47" y="34" width="56" height="70" rx="14" fill="url(#mrg)"/>
              <rect x="55" y="52" width="40" height="32" rx="7" fill="#fff"/>
              <path d="M75 59v18M66 68h18" stroke="#2f5bea" stroke-width="5" stroke-linecap="round"/>
              <g transform="translate(104 78) rotate(-35)"><path d="M10 0H21V20H10A10 10 0 0 1 10 0Z" fill="#fff" stroke="#e1e6f0"/><path d="M21 0H32A10 10 0 0 1 32 20H21Z" fill="#ffcf5a"/></g>
              <circle cx="30" cy="92" r="9" fill="#fff" stroke="#e1e6f0"/><path d="M24 92h12" stroke="#c9d6ff" stroke-width="2.5" stroke-linecap="round"/>
            </svg>
            """);

    /// <summary>Lebar batang stok obat (persen).</summary>
    public static int StockPct(MedicationDto m)
    {
        var full = Math.Max(Math.Max(m.QtyPerDose * m.TimesPerDay * m.DurationDays, m.Stock), 1);
        return (int)Math.Min(100, Math.Round(m.Stock / full * 100));
    }

    public static string MeterClass(MedicationDto m) => m.Stock <= 0 ? "empty" : m.LowStock ? "low" : "";
}
