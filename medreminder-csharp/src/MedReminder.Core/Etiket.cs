using System.Globalization;
using System.Text.RegularExpressions;

namespace MedReminder.Core;

/// <summary>Hasil membaca etiket apotek. Kolom yang tidak terbaca bernilai null.</summary>
public sealed record EtiketResult(string? Name, string? Rule, string? Unit, string? Type, string? Note)
{
    public bool Empty => Name is null && Rule is null && Unit is null && Note is null;
}

/// <summary>
/// Menafsirkan teks hasil OCR dari foto etiket apotek, misalnya:
///   "3 x sehari 1 kapsul", "3x1 tab", "2 dd 1", "sehari 2 kali 1/2 tablet", "3 x sehari 1 sendok teh",
///   "sesudah makan", "Habiskan", "Obat: Amoksisilin 500 mg".
/// Tulisan tangan sering salah terbaca, jadi hasilnya hanya mengisi formulir; pengguna tetap memeriksa sebelum menyimpan.
/// </summary>
public static partial class Etiket
{
    // "3 x sehari 1", "3x1", "3 dd 1", "3 kali sehari 1/2", "3 x 1 hari" (o dan l sering terbaca sebagai 0 dan 1)
    [GeneratedRegex(@"\b([1-6])\s*(?:x|×|\*|kali|dd)\s*(?:se\s*hari|sehari|perhari|per\s*hari|1\s*hari|hari)?\s*[,:]?\s*(½|1\s*/\s*2|\d+(?:[.,]\d+)?)(?!\s*(?:mg|ml|gr|g|mcg)\b)", RegexOptions.IgnoreCase)]
    private static partial Regex RuleRegex();

    // "sehari 3 x 1", "sehari 2 kali 1/2"
    [GeneratedRegex(@"se\s*hari\s*([1-6])\s*(?:x|×|\*|kali)\s*(½|1\s*/\s*2|\d+(?:[.,]\d+)?)", RegexOptions.IgnoreCase)]
    private static partial Regex RuleRegex2();

    [GeneratedRegex(@"\b(tablet|tab|kaplet|kapsul|caps?|pil|bungkus|puyer|sachet|sendok\s*(?:makan|teh|takar)?|sdm|sdt|cth|c\.?\s*th|ml|tetes|gtt|oles|semprot|hisap|supp(?:ositoria)?)\b", RegexOptions.IgnoreCase)]
    private static partial Regex UnitRegex();

    [GeneratedRegex(@"\b\d+(?:[.,]\d+)?\s*(?:mg|mcg|ml|g|gr|iu)\b", RegexOptions.IgnoreCase)]
    private static partial Regex StrengthRegex();

    [GeneratedRegex(@"^\s*(?:nama\s*)?obat\s*[:.\-]?\s*(.+)$", RegexOptions.IgnoreCase)]
    private static partial Regex NameLabelRegex();

    [GeneratedRegex(@"[^\p{L}\p{N}\s/.,½×\-:]")]
    private static partial Regex JunkRegex();

    [GeneratedRegex(@"\s+")]
    private static partial Regex SpaceRegex();

    private static readonly (string Pattern, string Text)[] Notes =
    [
        (@"sebelum\s*makan|a\.?\s*c\b", "sebelum makan"),
        (@"(?:sesudah|setelah|sehabis)\s*makan|p\.?\s*c\b", "sesudah makan"),
        (@"(?:saat|sambil|bersama)\s*makan|d\.?\s*c\b", "saat makan"),
        (@"sebelum\s*tidur|malam\s*hari", "sebelum tidur"),
        (@"bila\s*perlu|jika\s*perlu|k/?p\b|p\.?r\.?n", "bila perlu"),
        (@"habiskan", "habiskan"),
        (@"kocok\s*dahulu|kocok\s*dulu", "kocok dahulu"),
    ];

    // Kata pada etiket yang bukan nama obat
    private static readonly string[] NotName =
    [
        "apotek", "apotik", "etiket", "obat dalam", "obat luar", "no", "tgl", "tanggal", "nama", "sehari", "kali", "makan",
        "habiskan", "dokter", "dr.", "apoteker", "sipa", "telp", "jl", "jalan", "alamat", "kocok", "tidur", "perlu", "pagi", "siang", "sore", "malam",
    ];

    public static EtiketResult Parse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return new EtiketResult(null, null, null, null, null);
        var lines = text.Replace('\r', '\n').Split('\n')
            .Select(l => SpaceRegex().Replace(JunkRegex().Replace(l, " "), " ").Trim())
            .Where(l => l.Length > 0)
            .ToList();
        var all = string.Join(" \n ", lines);
        var flat = Normalize(all);

        var rule = FindRule(flat);
        var unit = FindUnit(flat);
        var notes = Notes.Where(n => Regex.IsMatch(flat, n.Pattern, RegexOptions.IgnoreCase)).Select(n => n.Text).Distinct().ToList();
        // "sebelum makan" dan "sesudah makan" sama-sama tercetak di etiket: yang tercentang tidak bisa dibedakan dari teks
        if (notes.Contains("sebelum makan") && notes.Contains("sesudah makan"))
            notes.RemoveAll(n => n is "sebelum makan" or "sesudah makan");
        var note = notes.Count == 0 ? null : Capitalize(string.Join(", ", notes));
        var name = FindName(lines);
        var type = TypeFor(unit, flat);
        return new EtiketResult(name, rule, unit, type, note);
    }

    /// <summary>Huruf yang sering tertukar oleh OCR di sekitar angka: "3xl" -> "3x1", "3 x I" -> "3 x 1", "O" -> "0".</summary>
    private static string Normalize(string s)
    {
        s = s.Replace('×', 'x');
        s = Regex.Replace(s, @"(?<=\d\s*[xX]\s*)[lI|](?=\b|\s|$)", "1");
        s = Regex.Replace(s, @"(?<=\d\s*[xX]\s*(?:se\s*hari|sehari)\s*)[lI|](?=\b|\s|$)", "1");
        s = Regex.Replace(s, @"\b[lI](?=\s*[xX]\s*(?:se\s*hari|sehari)?\s*\d)", "1");
        return s;
    }

    private static string? FindRule(string s)
    {
        var m = RuleRegex2().Match(s);
        if (!m.Success) m = RuleRegex().Match(s);
        if (!m.Success) return null;
        var n = int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
        var qs = Regex.Replace(m.Groups[2].Value, @"\s", "").Replace(',', '.');
        string q;
        if (qs is "½" or "1/2") q = "½";
        else if (decimal.TryParse(qs, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var d) && d > 0 && d <= 20)
            q = Schedule.Qty(d);
        else return null;
        var rule = $"{n}x{q}";
        return Schedule.ParseRule(rule) is null ? null : rule;
    }

    private static string? FindUnit(string s)
    {
        var m = UnitRegex().Match(s);
        if (!m.Success) return null;
        var u = SpaceRegex().Replace(m.Groups[1].Value.ToLowerInvariant().Replace(".", ""), " ");
        return u switch
        {
            "tab" => "tablet",
            "cap" or "caps" => "kapsul",
            "sdm" => "sendok makan",
            "sdt" or "cth" or "c th" => "sendok teh",
            "gtt" => "tetes",
            "supp" => "suppositoria",
            "sendok" => "sendok takar",
            _ => u,
        };
    }

    private static string TypeFor(string? unit, string s)
    {
        if (unit is null) return Regex.IsMatch(s, @"\b(sirup|syrup|syr|suspensi|botol)\b", RegexOptions.IgnoreCase) ? MedTypes.Bottle : MedTypes.Pill;
        if (unit.StartsWith("sendok") || unit is "ml") return MedTypes.Bottle;
        if (unit is "tetes" or "oles" or "semprot" or "hisap" or "suppositoria" or "bungkus" or "puyer" or "sachet") return MedTypes.Other;
        return MedTypes.Pill;
    }

    private static string? FindName(List<string> lines)
    {
        // 1. Baris berlabel "Obat: ..." atau "Nama obat: ..."
        foreach (var l in lines)
        {
            var m = NameLabelRegex().Match(l);
            if (m.Success && Clean(m.Groups[1].Value) is { } n) return n;
        }
        // 2. Baris dengan kekuatan obat, mis. "Amoksisilin 500 mg"
        foreach (var l in lines)
        {
            var m = StrengthRegex().Match(l);
            if (!m.Success) continue;
            var before = l[..(m.Index + m.Length)];
            if (Clean(before) is { } n) return n;
        }
        // 3. Baris yang diawali bentuk obat, mis. "Sirup OBH" atau "Salep Gentamisin"
        foreach (var l in lines)
        {
            if (Regex.IsMatch(l, @"^(sirup|syrup|syr|salep|krim|tetes|obat\s+tetes|suspensi|drops?)\s+\S", RegexOptions.IgnoreCase) && Clean(l) is { } n) return n;
        }
        return null;
    }

    private static string? Clean(string v)
    {
        v = SpaceRegex().Replace(v, " ").Trim(' ', ':', '.', ',', '-');
        var letters = v.Count(char.IsLetter);
        if (letters < 3 || v.Length > 60) return null;
        var low = v.ToLowerInvariant();
        if (NotName.Any(w => low == w || low.StartsWith(w + " "))) return null;
        if (RuleRegex().IsMatch(low)) return null;
        // "AMOKSISILIN 500 MG" -> "Amoksisilin 500 mg"
        if (v.Where(char.IsLetter).All(char.IsUpper))
            v = string.Join(' ', v.Split(' ').Select(w => w.Length == 0 ? w : char.ToUpperInvariant(w[0]) + w[1..].ToLowerInvariant()));
        // Satuan kekuatan selalu huruf kecil: "10 MG" -> "10 mg"
        v = Regex.Replace(v, @"(?<=\d\s*)(mg|mcg|ml|gr|g|iu)\b", m => m.Value.ToLowerInvariant(), RegexOptions.IgnoreCase);
        return v;
    }

    private static string Capitalize(string s) => s.Length == 0 ? s : char.ToUpperInvariant(s[0]) + s[1..];
}
