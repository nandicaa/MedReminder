using System.Globalization;
using System.Text;

namespace MedReminder.Core;

/// <summary>
/// Data mentah dari kamera dan model di perangkat (dikumpulkan oleh mr-camera.js):
/// wajah, skor botol, teks label hasil OCR, dan gambar kecil untuk perkiraan pil.
/// </summary>
public sealed class PhotoSignals
{
    /// <summary>Jumlah wajah besar di foto; null bila model wajah tidak tersedia.</summary>
    public int? Faces { get; set; }
    /// <summary>Skor deteksi botol 0..1; -1 bila model tidak tersedia; null bila tidak diperiksa.</summary>
    public double? Bottle { get; set; }
    /// <summary>Teks label hasil OCR; null bila tidak bisa dibaca.</summary>
    public string? Text { get; set; }
    /// <summary>Gambar kecil RGBA (base64) untuk perkiraan pil.</summary>
    public string? Grid { get; set; }
    public int GridWidth { get; set; }
    public int GridHeight { get; set; }
    /// <summary>Kotak wajah dalam koordinat gambar kecil: [x, y, lebar, tinggi].</summary>
    public List<double[]> FaceBoxes { get; set; } = [];
    /// <summary>Sidik foto 16x16 (256 karakter 0/1) untuk mendeteksi foto yang sama.</summary>
    public string? Hash { get; set; }
    /// <summary>Swafoto kecil (data URL JPEG, dicerminkan seperti pratinjau) untuk disimpan sebagai bukti.</summary>
    public string? Photo { get; set; }
}

public sealed class AnalysisResult
{
    public string Text { get; set; } = "";
    /// <summary>Keyakinan 0..100; null bila jenis obat tidak dianalisis.</summary>
    public int? Confidence { get; set; }
    /// <summary>Apakah obat terlihat di foto: lihat <see cref="MedChecks"/>.</summary>
    public string Check { get; set; } = MedChecks.NotChecked;
}

/// <summary>
/// Analisis obat di foto, dijalankan sebelum dosis dicatat.
///   botol : deteksi botol + label cocok dengan nama obat
///   pil   : nama obat di kemasan + perkiraan jumlah benda kecil mirip pil
///   lain  : tidak dianalisis; cukup wajah dan pose
/// Obat dianggap terlihat (Check = ok) bila salah satu tanda ditemukan. Bila tidak, kamera meminta foto ulang;
/// setelah beberapa kali gagal pasien boleh tetap mencatat dan dosis ditandai untuk pengawas.
/// Tingkat keyakinan tetap ditampilkan: hasil ini tidak membuktikan obat benar-benar ditelan.
/// </summary>
public static class Analysis
{
    /// <summary>Skor deteksi botol minimal agar botol dianggap terlihat.</summary>
    public const double MinBottle = 0.3;

    /// <summary>Pesan saat obat belum terlihat di foto.</summary>
    public static string NotFoundMessage(string type, string medName) => type == MedTypes.Bottle
        ? $"Botol {medName} belum terlihat. Pegang botolnya di samping wajah dengan label menghadap kamera."
        : $"{medName} belum terlihat. Letakkan pil atau kemasannya di telapak tangan, dekat wajah, menghadap kamera.";

    public static AnalysisResult Analyze(string type, string medName, PhotoSignals s)
    {
        if (type == MedTypes.Other)
            return new AnalysisResult { Text = "Jenis obat ini tidak dianalisis; wajah dan pose diperiksa.", Confidence = null, Check = MedChecks.NotChecked };

        var parts = new List<string>();
        double conf;
        bool seen, usable;
        var ns = s.Text is null ? 0 : NameScore(s.Text, medName);
        if (type == MedTypes.Bottle)
        {
            var bottle = s.Bottle ?? -1;
            if (bottle > 0) parts.Add($"Botol terdeteksi ({Pct(bottle)}%)");
            else if (bottle == 0) parts.Add("Botol tidak terdeteksi");
            else parts.Add("Deteksi botol tidak tersedia");
            if (s.Text is null) parts.Add("label tidak bisa dibaca");
            else if (ns >= 0.6) parts.Add($"label mirip {medName} ({Pct(ns)}%)");
            else parts.Add("label tidak cocok dengan nama obat");
            conf = Math.Max(0, bottle) * 0.5 + (ns >= 0.6 ? ns : 0) * 0.5;
            seen = bottle >= MinBottle || ns >= 0.6;
            usable = bottle >= 0 || s.Text is not null;
        }
        else
        {
            var n = s.Grid is null ? 0 : EstimatePills(Convert.FromBase64String(s.Grid), s.GridWidth, s.GridHeight, s.FaceBoxes);
            parts.Add(n > 0 ? $"Perkiraan {n} benda kecil mirip pil" : "Tidak ada benda mirip pil yang terlihat");
            if (ns >= 0.6) parts.Add($"kemasan mirip {medName} ({Pct(ns)}%)");
            // Banyak pil terlihat sama, jadi keyakinan perkiraan pil sengaja dibuat rendah
            conf = Math.Max(n > 0 ? 0.3 : 0, ns >= 0.6 ? ns * 0.8 : 0);
            seen = n > 0 || ns >= 0.6;
            usable = s.Grid is not null || s.Text is not null;
        }
        var text = string.Join(", ", parts);
        return new AnalysisResult
        {
            Text = char.ToUpperInvariant(text[0]) + text[1..],
            Confidence = Pct(conf),
            Check = seen ? MedChecks.Ok : usable ? MedChecks.NotFound : MedChecks.NotChecked,
        };
    }

    public static int Pct(double v) => (int)Math.Round(Math.Clamp(v, 0, 1) * 100, MidpointRounding.AwayFromZero);

    /* ---------- Pencocokan nama obat ---------- */

    /// <summary>Huruf kecil tanpa aksen; selain huruf dan angka menjadi spasi.</summary>
    public static string Normalize(string? s)
    {
        var d = (s ?? "").ToLowerInvariant().Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder(d.Length);
        var space = false;
        foreach (var ch in d)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(ch) == UnicodeCategory.NonSpacingMark) continue;
            if (ch is >= 'a' and <= 'z' or >= '0' and <= '9') { sb.Append(ch); space = false; }
            else if (!space && sb.Length > 0) { sb.Append(' '); space = true; }
        }
        return sb.ToString().Trim();
    }

    public static int Levenshtein(string a, string b)
    {
        if (a.Length == 0) return b.Length;
        if (b.Length == 0) return a.Length;
        var prev = new int[b.Length + 1];
        var cur = new int[b.Length + 1];
        for (var j = 0; j <= b.Length; j++) prev[j] = j;
        for (var i = 1; i <= a.Length; i++)
        {
            cur[0] = i;
            for (var j = 1; j <= b.Length; j++)
                cur[j] = Math.Min(Math.Min(prev[j] + 1, cur[j - 1] + 1), prev[j - 1] + (a[i - 1] == b[j - 1] ? 0 : 1));
            (prev, cur) = (cur, prev);
        }
        return prev[b.Length];
    }

    /// <summary>Seberapa mirip teks hasil OCR dengan nama obat (0 sampai 1).</summary>
    public static double NameScore(string text, string medName)
    {
        var words = Normalize(medName).Split(' ', StringSplitOptions.RemoveEmptyEntries).Where(w => w.Length >= 3).ToArray();
        if (words.Length == 0) return 0;
        var tokens = Normalize(text).Split(' ', StringSplitOptions.RemoveEmptyEntries).Where(t => t.Length >= 3).ToArray();
        if (tokens.Length == 0) return 0;
        var joined = string.Concat(tokens);
        double total = 0;
        foreach (var w in words)
        {
            double best = joined.Contains(w, StringComparison.Ordinal) ? 1 : 0;
            foreach (var t in tokens)
            {
                if (best >= 1) break;
                var sim = 1 - (double)Levenshtein(w, t) / Math.Max(w.Length, t.Length);
                if (sim > best) best = sim;
            }
            total += best;
        }
        return total / words.Length;
    }

    /* ---------- Perkiraan jumlah pil (heuristik, kurang andal) ---------- */

    /// <summary>
    /// Mencari gumpalan kecil berwarna terang dan pucat (warna umum tablet) di luar area wajah,
    /// yang dikelilingi warna sedang (mis. telapak tangan). Gambar berupa RGBA berukuran w x h.
    /// </summary>
    public static int EstimatePills(byte[] px, int w, int h, IReadOnlyList<double[]> faceBoxes)
    {
        if (w <= 0 || h <= 0 || px.Length < w * h * 4) return 0;
        bool InFace(int i, int j)
        {
            foreach (var b in faceBoxes)
                if (b.Length >= 4 && i >= b[0] && i <= b[0] + b[2] && j >= b[1] && j <= b[1] + b[3]) return true;
            return false;
        }
        var n = w * h;
        var mask = new bool[n];
        for (var j = 0; j < h; j++)
            for (var i = 0; i < w; i++)
            {
                var k = (j * w + i) * 4;
                int r = px[k], g = px[k + 1], bl = px[k + 2];
                var mx = Math.Max(r, Math.Max(g, bl));
                var mn = Math.Min(r, Math.Min(g, bl));
                var sat = mx > 0 ? (double)(mx - mn) / mx : 0;
                if (mx > 200 && sat < 0.18 && !InFace(i, j)) mask[j * w + i] = true;
            }

        var seen = new bool[n];
        double minA = n * 0.0004, maxA = n * 0.02;
        var count = 0;
        var stack = new Stack<int>();
        for (var s = 0; s < n; s++)
        {
            if (!mask[s] || seen[s]) continue;
            stack.Push(s);
            seen[s] = true;
            int area = 0, x0 = w, x1 = 0, y0 = h, y1 = 0;
            while (stack.Count > 0)
            {
                var p = stack.Pop();
                int pi = p % w, pj = p / w;
                area++;
                if (pi < x0) x0 = pi;
                if (pi > x1) x1 = pi;
                if (pj < y0) y0 = pj;
                if (pj > y1) y1 = pj;
                foreach (var q in new[] { p - 1, p + 1, p - w, p + w })
                {
                    if (q < 0 || q >= n || seen[q] || !mask[q]) continue;
                    if (Math.Abs(q % w - pi) > 1) continue;
                    seen[q] = true;
                    stack.Push(q);
                }
            }
            int bw = x1 - x0 + 1, bh = y1 - y0 + 1;
            var ratio = (double)Math.Max(bw, bh) / Math.Min(bw, bh);
            var fill = (double)area / (bw * bh);
            if (area < minA || area > maxA || ratio > 3 || fill < 0.45) continue;
            // Sekeliling benda harus berwarna sedang, bukan gelap.
            // Ini menyingkirkan lubang di dalam huruf pada label (dikelilingi tinta hitam).
            double sum = 0;
            var cnt = 0;
            for (var j = Math.Max(0, y0 - 2); j <= Math.Min(h - 1, y1 + 2); j++)
                for (var i = Math.Max(0, x0 - 2); i <= Math.Min(w - 1, x1 + 2); i++)
                {
                    if (mask[j * w + i]) continue;
                    var k = (j * w + i) * 4;
                    sum += px[k] * 0.3 + px[k + 1] * 0.59 + px[k + 2] * 0.11;
                    cnt++;
                }
            var ring = cnt > 0 ? sum / cnt : 0;
            if (ring is >= 70 and <= 190) count++;
        }
        return Math.Min(count, 20);
    }

    /* ---------- Foto duplikat ---------- */

    public static int Hamming(string a, string b)
    {
        var n = Math.Abs(a.Length - b.Length);
        for (var i = 0; i < Math.Min(a.Length, b.Length); i++) if (a[i] != b[i]) n++;
        return n;
    }

    /// <summary>Foto dianggap sama bila sidiknya berbeda paling banyak 3 dari 256 titik.</summary>
    public static bool IsDuplicate(string hash, IEnumerable<string> previous) => previous.Any(p => Hamming(p, hash) <= 3);
}
