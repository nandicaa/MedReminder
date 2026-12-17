namespace MedReminder.Core;

/// <summary>Hasil pemeriksaan pose di swafoto (kolom doses.pose_check).</summary>
public static class PoseChecks
{
    /// <summary>Pose terlihat sesuai permintaan.</summary>
    public const string Ok = "ok";
    /// <summary>Pose tidak terlihat; pasien memilih tetap mencatat dan dosis ditandai untuk pengawas.</summary>
    public const string Mismatch = "tidak_cocok";
    /// <summary>Model pose tidak bisa dimuat di perangkat ini.</summary>
    public const string Unverified = "tidak_diverifikasi";
    public static readonly string[] All = [Ok, Mismatch, Unverified];
}

/// <summary>Hasil pemeriksaan obat di swafoto (kolom doses.med_check).</summary>
public static class MedChecks
{
    /// <summary>Obat terlihat: botol atau benda mirip pil, atau tulisan kemasan cocok dengan nama obat.</summary>
    public const string Ok = "ok";
    /// <summary>Obat tidak terlihat; pasien memilih tetap mencatat dan dosis ditandai untuk pengawas.</summary>
    public const string NotFound = "tidak_terdeteksi";
    /// <summary>Tidak diperiksa: jenis obat "lainnya", atau model tidak bisa dimuat.</summary>
    public const string NotChecked = "tidak_diperiksa";
    public static readonly string[] All = [Ok, NotFound, NotChecked];
}

/// <summary>Isyarat mentah dari model di perangkat (analysis.js, poseSignals).</summary>
public sealed class PoseSignals
{
    /// <summary>Isyarat tangan dari Human, mis. "thumbs up", "victory", "point", "open palm", "index up".</summary>
    public List<string> Hands { get; set; } = [];
    /// <summary>Isyarat wajah utama, mis. "blink left eye", "mouth 34% open".</summary>
    public List<string> Face { get; set; } = [];
    /// <summary>Kemiringan kepala dalam derajat; null bila wajah tidak terbaca.</summary>
    public double? Roll { get; set; }
    public int HandCount { get; set; }
    public bool FaceFound { get; set; }
}

/// <param name="Id">Kode pose.</param>
/// <param name="Label">Nama pose yang ditampilkan dan disimpan (kolom doses.pose).</param>
/// <param name="Hint">Petunjuk singkat cara melakukannya.</param>
/// <param name="Hand">true bila pose memakai tangan (perlu tangan bebas yang terlihat).</param>
public sealed record PoseDef(string Id, string Label, string Hint, bool Hand);

public sealed record PoseResult(string Check, string? Problem);

/// <summary>
/// Tantangan pose untuk swafoto. Setiap pose bisa diperiksa model di perangkat:
/// pose tangan dengan HandTrack (bentuk jari), pose wajah dengan FaceMesh.
/// Pose dipilih acak supaya foto lama tidak bisa dipakai ulang.
/// </summary>
public static class Poses
{
    /// <summary>Kemiringan kepala minimal untuk pose "miring" (derajat).</summary>
    public const double MinRoll = 12;
    /// <summary>Bukaan mulut minimal untuk pose "mulut" (persen, menurut Human).</summary>
    public const int MinMouth = 30;

    public static readonly PoseDef[] All =
    [
        new("jempol", "Acungkan jempol 👍", "Kepalkan tangan, lalu acungkan jempol ke atas di samping wajah.", true),
        new("v", "Acungkan dua jari (✌️)", "Angkat jari telunjuk & tengah membentuk huruf V, jari lain ditekuk.", true),
        new("telunjuk", "Acungkan jari telunjuk ☝️", "Angkat satu jari telunjuk ke atas, jari lain ditekuk.", true),
        new("telapak", "Buka telapak tangan 🖐️", "Buka kelima jari menghadap kamera seperti melambaikan tangan.", true),
        new("mata", "Kedipkan satu mata 😉", "Pejamkan satu mata saja, mata satunya tetap terbuka.", false),
        new("mulut", "Buka mulut lebar 😮", "Buka mulut lebar seperti sedang mengucapkan \"aaa\".", false),
        new("miring", "Miringkan kepala", "Miringkan kepala ke kiri atau kanan (telinga mendekati bahu).", false),
    ];

    public static PoseDef Random() => All[System.Random.Shared.Next(All.Length)];

    public static PoseDef? Find(string? idOrLabel) =>
        All.FirstOrDefault(p => p.Id == idOrLabel || p.Label == idOrLabel);

    /// <summary>Periksa pose. Isyarat null berarti model tidak tersedia: tidak diverifikasi, tidak menghalangi.</summary>
    public static PoseResult Check(PoseDef pose, PoseSignals? s)
    {
        if (s is null) return new(PoseChecks.Unverified, null);
        var hands = s.Hands.Select(h => h.ToLowerInvariant()).ToHashSet();
        var ok = pose.Id switch
        {
            "jempol" => hands.Contains("thumbs up"),
            "v" => hands.Contains("victory"),
            "telunjuk" => hands.Contains("point") || hands.Contains("index up"),
            "telapak" => hands.Contains("open palm"),
            "mata" => s.Face.Contains("blink left eye") != s.Face.Contains("blink right eye"),
            "mulut" => MouthOpen(s.Face) >= MinMouth,
            "miring" => s.Roll is double r && Math.Abs(r) >= MinRoll,
            _ => false,
        };
        if (ok) return new(PoseChecks.Ok, null);

        string problem;
        if (pose.Hand && s.HandCount == 0)
            problem = "Tangan belum terlihat di kamera. Pastikan tangan terlihat penuh di layar (jangan terpotong), tidak terhalang obat, dan cukup terang.";
        else if (!pose.Hand && !s.FaceFound)
            problem = "Wajah kurang jelas. Hadapkan wajah ke kamera dan pastikan pencahayaan cukup terang.";
        else
            problem = pose.Id switch
            {
                "mata" when s.Face.Contains("blink left eye") && s.Face.Contains("blink right eye") =>
                    "Kedua mata terlihat tertutup. Pejamkan satu mata saja.",
                "mulut" => "Mulut belum terlihat terbuka lebar.",
                "miring" => "Kepala belum terlihat miring. Miringkan sedikit lebih jauh.",
                _ => $"Pose \"{pose.Label}\" belum terbaca. {pose.Hint} Pastikan pose tidak tertutup obat dan terlihat penuh di kamera.",
            };
        return new(PoseChecks.Mismatch, problem);
    }

    /// <summary>Bukaan mulut terbesar dari isyarat "mouth 34% open"; 0 bila tidak ada.</summary>
    public static int MouthOpen(IEnumerable<string> face)
    {
        var best = 0;
        foreach (var g in face)
        {
            if (!g.StartsWith("mouth ", StringComparison.Ordinal)) continue;
            var pct = g.AsSpan(6);
            var end = pct.IndexOf('%');
            if (end > 0 && int.TryParse(pct[..end], out var v) && v > best) best = v;
        }
        return best;
    }
}
