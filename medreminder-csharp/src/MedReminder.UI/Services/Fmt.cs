using System.Globalization;
using MedReminder.Core;

namespace MedReminder.UI.Services;

/// <summary>Format waktu dan angka dalam bahasa Indonesia, menurut zona waktu tertentu.</summary>
public sealed class Fmt(TimeZoneInfo tz)
{
    public static readonly CultureInfo Id = CreateCulture();

    private static CultureInfo CreateCulture()
    {
        try { return CultureInfo.GetCultureInfo("id-ID"); }
        catch (CultureNotFoundException) { return CultureInfo.InvariantCulture; }
    }

    public TimeZoneInfo Zone => tz;
    public static Fmt For(string? timezone) => new(Schedule.Zone(timezone));

    public DateTime Local(DateTime utc) => Schedule.ToLocal(utc, tz);
    public DateOnly Day(DateTime utc) => Schedule.LocalDate(utc, tz);
    public DateOnly Today => Day(DateTime.UtcNow);

    /// <summary>"08.00"</summary>
    public string Hm(DateTime? utc) => utc is null ? "–" : Local(utc.Value).ToString("HH.mm", CultureInfo.InvariantCulture);
    /// <summary>"14 Nov 2026"</summary>
    public string Date(DateTime? utc) => utc is null ? "–" : Local(utc.Value).ToString("d MMM yyyy", Id);
    public static string Date(DateOnly d) => d.ToString("d MMM yyyy", Id);
    /// <summary>"Sabtu, 14 November"</summary>
    public string DayName(DateTime utc) => Local(utc).ToString("dddd, d MMMM", Id);
    /// <summary>"14 Nov 2026, 08.00"</summary>
    public string Dt(DateTime? utc) => utc is null ? "–" : Date(utc) + ", " + Hm(utc);
    public string Ymd(DateTime utc) => Schedule.Ymd(Day(utc));
    public int Hour => Local(DateTime.UtcNow).Hour;

    public static string Ago(DateTime? utc)
    {
        if (utc is null) return "belum pernah";
        var m = (int)Math.Round((DateTime.UtcNow - utc.Value).TotalMinutes, MidpointRounding.AwayFromZero);
        if (m < 1) return "baru saja";
        if (m < 60) return m + " menit lalu";
        if (m < 1440) return (int)Math.Round(m / 60.0, MidpointRounding.AwayFromZero) + " jam lalu";
        return (int)Math.Round(m / 1440.0, MidpointRounding.AwayFromZero) + " hari lalu";
    }

    public static string Until(DateTime utc)
    {
        var m = Math.Max(0, (int)Math.Round((utc - DateTime.UtcNow).TotalMinutes, MidpointRounding.AwayFromZero));
        if (m < 1) return "sebentar lagi";
        if (m < 60) return "dalam " + m + " menit";
        int h = m / 60, r = m % 60;
        return "dalam " + h + " jam" + (r > 0 ? " " + r + " menit" : "");
    }

    public static string Q(decimal q) => Schedule.Qty(q);
    public static string Clock(string hhmm) => hhmm.Replace(':', '.');
}
