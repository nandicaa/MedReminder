using System.Globalization;
using System.Text.RegularExpressions;

namespace MedReminder.Core;

/// <summary>Aturan minum seperti "3x1": 3 kali sehari, 1 tiap minum.</summary>
public readonly record struct Rule(int TimesPerDay, decimal QtyPerDose);

/// <summary>
/// Perhitungan jadwal minum obat. Dosis pertama jatuh pada jam minum pertama di tanggal mulai,
/// lalu berulang tiap (24 jam / kali sehari), menurut zona waktu pasien.
/// </summary>
public static partial class Schedule
{
    public const int WindowMinutes = 30;   // jendela minum sejak jadwal
    public const int RepeatMinutes = 5;    // alarm diulang tiap 5 menit
    public static readonly TimeSpan Window = TimeSpan.FromMinutes(WindowMinutes);
    public static readonly TimeSpan Repeat = TimeSpan.FromMinutes(RepeatMinutes);
    public const string DefaultTimezone = "Asia/Jakarta";

    [GeneratedRegex(@"^(\d+)\s*[x×*]\s*(\d+(?:\.\d+)?|½|1/2)$")]
    private static partial Regex RuleRegex();

    [GeneratedRegex(@"^([01]\d|2[0-3]):[0-5]\d$")]
    private static partial Regex TimeRegex();

    [GeneratedRegex(@"^\d{4}-\d{2}-\d{2}$")]
    private static partial Regex DateRegex();

    /// <summary>"3x1" -> (3, 1). "2x½", "2x0,5", "2x1/2" -> (2, 0.5). Null bila tidak valid.</summary>
    public static Rule? ParseRule(string? value)
    {
        var s = (value ?? "").Trim().ToLowerInvariant().Replace(',', '.');
        var m = RuleRegex().Match(s);
        if (!m.Success) return null;
        if (!int.TryParse(m.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var n)) return null;
        var qs = m.Groups[2].Value;
        decimal q;
        if (qs is "½" or "1/2") q = 0.5m;
        else if (!decimal.TryParse(qs, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out q)) return null;
        if (n < 1 || n > 6) return null;
        if (q <= 0 || q > 20) return null;
        return new Rule(n, q);
    }

    public static bool IsTime(string? v) => v is not null && TimeRegex().IsMatch(v);

    /// <summary>Tanggal YYYY-MM-DD yang benar-benar ada (menolak mis. 2026-02-30).</summary>
    public static bool IsDate(string? v) =>
        v is not null && DateRegex().IsMatch(v) &&
        DateOnly.TryParseExact(v, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _);

    public static DateOnly ParseDate(string v) => DateOnly.ParseExact(v, "yyyy-MM-dd", CultureInfo.InvariantCulture);
    public static string Ymd(DateOnly d) => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    /// <summary>Zona waktu IANA (mis. "Asia/Jakarta"), atau null bila tidak dikenal.</summary>
    public static TimeZoneInfo? FindZone(string? tz)
    {
        if (string.IsNullOrWhiteSpace(tz) || tz.Length > 64) return null;
        try { return TimeZoneInfo.FindSystemTimeZoneById(tz); }
        catch (Exception) { return null; }
    }

    public static TimeZoneInfo Zone(string? tz) =>
        FindZone(tz) ?? FindZone(DefaultTimezone) ?? TimeZoneInfo.CreateCustomTimeZone("WIB", TimeSpan.FromHours(7), "WIB", "WIB");

    /// <summary>RuleTimes(3, "06:00") -> ["06:00", "14:00", "22:00"] (diurutkan menurut jam).</summary>
    public static string[] RuleTimes(int timesPerDay, string firstTime)
    {
        var parts = firstTime.Split(':');
        var start = int.Parse(parts[0], CultureInfo.InvariantCulture) * 60 + int.Parse(parts[1], CultureInfo.InvariantCulture);
        var step = 1440.0 / timesPerDay;
        var list = new List<string>();
        for (var i = 0; i < timesPerDay; i++)
        {
            var t = (int)Math.Round(start + i * step, MidpointRounding.AwayFromZero) % 1440;
            list.Add($"{t / 60:00}:{t % 60:00}");
        }
        list.Sort(StringComparer.Ordinal);
        return [.. list];
    }

    /// <summary>3 -> "8 jam", 5 -> "4 jam 48 menit".</summary>
    public static string IntervalText(int timesPerDay)
    {
        var mins = 1440.0 / timesPerDay;
        var h = (int)Math.Floor(mins / 60);
        var m = (int)Math.Round(mins % 60, MidpointRounding.AwayFromZero);
        return h + " jam" + (m > 0 ? " " + m + " menit" : "");
    }

    /// <summary>Jam dinding lokal di zona tz -> waktu UTC.</summary>
    public static DateTime LocalToUtc(DateOnly date, string time, TimeZoneInfo tz)
    {
        var p = time.Split(':');
        var local = date.ToDateTime(new TimeOnly(int.Parse(p[0], CultureInfo.InvariantCulture), int.Parse(p[1], CultureInfo.InvariantCulture)), DateTimeKind.Unspecified);
        // Jam yang "hilang" saat pergantian musim panas digeser satu jam
        if (tz.IsInvalidTime(local)) local = local.AddHours(1);
        return TimeZoneInfo.ConvertTimeToUtc(local, tz);
    }

    public static DateTime ToLocal(DateTime utc, TimeZoneInfo tz) =>
        TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(utc, DateTimeKind.Utc), tz);

    /// <summary>Tanggal lokal di zona tz untuk saat tertentu.</summary>
    public static DateOnly LocalDate(DateTime utc, TimeZoneInfo tz) => DateOnly.FromDateTime(ToLocal(utc, tz));

    /// <summary>Semua waktu dosis (UTC) untuk satu obat.</summary>
    public static List<DateTime> DoseTimes(DateOnly startDate, string firstTime, int timesPerDay, int durationDays, TimeZoneInfo tz)
    {
        var first = LocalToUtc(startDate, firstTime, tz);
        var stepMs = 86_400_000.0 / timesPerDay;
        var total = timesPerDay * durationDays;
        var list = new List<DateTime>(total);
        for (var i = 0; i < total; i++)
            list.Add(first.AddMilliseconds(Math.Round(i * stepMs, MidpointRounding.AwayFromZero)));
        return list;
    }

    /// <summary>Jumlah dalam gaya Indonesia: 0.5 -> "0,5", 2 -> "2".</summary>
    public static string Qty(decimal q) => q.ToString("0.##", CultureInfo.InvariantCulture).Replace('.', ',');

    /// <summary>Aturan untuk ditampilkan: 3 dan 1 -> "3x1", 2 dan 0.5 -> "2x0,5".</summary>
    public static string RuleText(int timesPerDay, decimal qty) => $"{timesPerDay}x{Qty(qty)}";

    /// <summary>Ringkasan kepatuhan dari daftar status dosis (dosis 'terjadwal' tidak dihitung).</summary>
    public static Summary Summarize(IEnumerable<string> statuses)
    {
        int total = 0, taken = 0, skipped = 0, missed = 0;
        foreach (var s in statuses)
        {
            if (s == DoseStatus.Scheduled) continue;
            total++;
            if (s == DoseStatus.Taken) taken++;
            else if (s == DoseStatus.Skipped) skipped++;
            else if (s == DoseStatus.Missed) missed++;
        }
        return new Summary
        {
            Total = total,
            Taken = taken,
            Skipped = skipped,
            Missed = missed,
            Adherence = total > 0 ? (int)Math.Round(taken * 100.0 / total, MidpointRounding.AwayFromZero) : null,
        };
    }
}
