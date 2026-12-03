using System.Text.Json;
using System.Text.Json.Serialization;

namespace MedReminder.Core;

// Model data yang dikirim antara server dan aplikasi (JSON dengan nama snake_case, mis. "scheduled_at").

public static class Json
{
    public static readonly JsonSerializerOptions Options = Create();

    public static JsonSerializerOptions Create()
    {
        var o = new JsonSerializerOptions(JsonSerializerDefaults.Web)
        {
            PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
            DictionaryKeyPolicy = JsonNamingPolicy.SnakeCaseLower,
            DefaultIgnoreCondition = JsonIgnoreCondition.Never,
        };
        o.Converters.Add(new UtcDateTimeConverter());
        return o;
    }

    public static void Configure(JsonSerializerOptions o)
    {
        o.PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower;
        o.DictionaryKeyPolicy = JsonNamingPolicy.SnakeCaseLower;
        o.Converters.Add(new UtcDateTimeConverter());
    }
}

/// <summary>Semua waktu dikirim sebagai UTC ("2026-11-14T03:00:00.000Z").</summary>
public sealed class UtcDateTimeConverter : JsonConverter<DateTime>
{
    public override DateTime Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType != JsonTokenType.String || !DateTimeOffset.TryParse(reader.GetString(), System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.AssumeUniversal, out var dto))
            throw new JsonException("Waktu tidak valid");
        return dto.UtcDateTime;
    }

    public override void Write(Utf8JsonWriter writer, DateTime value, JsonSerializerOptions options)
    {
        var utc = value.Kind == DateTimeKind.Local ? value.ToUniversalTime() : DateTime.SpecifyKind(value, DateTimeKind.Utc);
        writer.WriteStringValue(utc.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", System.Globalization.CultureInfo.InvariantCulture));
    }
}

public static class Roles
{
    public const string Patient = "pasien";
    public const string Supervisor = "pengawas";
    public static bool IsValid(string? r) => r is Patient or Supervisor;
}

public static class DoseStatus
{
    public const string Scheduled = "terjadwal";
    public const string Taken = "diminum";
    public const string Skipped = "dilewati";
    public const string Missed = "terlewat";
}

public static class MedTypes
{
    public const string Pill = "pil";
    public const string Bottle = "botol";
    public const string Other = "lain";
    public static readonly string[] All = [Pill, Bottle, Other];
    public static readonly IReadOnlyDictionary<string, string> Labels = new Dictionary<string, string>
    {
        [Pill] = "Pil, tablet, kapsul",
        [Bottle] = "Sirup / botol",
        [Other] = "Lainnya (salep, inhaler, racikan)",
    };
}

public sealed class ErrorResponse { public string Error { get; set; } = ""; }

public sealed class UserDto
{
    public long Id { get; set; }
    public string Name { get; set; } = "";
    public string Email { get; set; } = "";
    public string Role { get; set; } = "";
    public string Timezone { get; set; } = Schedule.DefaultTimezone;
}

public sealed class RegisterRequest
{
    public string? Name { get; set; }
    public string? Email { get; set; }
    public string? Password { get; set; }
    public string? Role { get; set; }
    public bool? Consent { get; set; }
    public string? Timezone { get; set; }
}

public sealed class LoginRequest
{
    public string? Email { get; set; }
    public string? Password { get; set; }
    public string? Role { get; set; }
}

public sealed class AuthResponse
{
    public string Token { get; set; } = "";
    public UserDto User { get; set; } = new();
}

public sealed class MeResponse { public UserDto User { get; set; } = new(); }

public sealed class HealthResponse
{
    public bool Ok { get; set; }
    public string? Error { get; set; }
    public DateTime? ServerTime { get; set; }
}

public sealed class MedicationDto
{
    public long Id { get; set; }
    public string Name { get; set; } = "";
    public string Type { get; set; } = MedTypes.Pill;
    public string Unit { get; set; } = "";
    public string? Note { get; set; }
    public string Rule { get; set; } = "";
    public int TimesPerDay { get; set; }
    public decimal QtyPerDose { get; set; }
    public string Interval { get; set; } = "";
    public string FirstTime { get; set; } = "";
    public string[] ScheduleTimes { get; set; } = [];
    /// <summary>true bila jam minum diatur sendiri oleh pasien (bukan dibagi rata dari jam pertama).</summary>
    public bool CustomTimes { get; set; }
    /// <summary>1 = setiap hari, 2 = selang sehari, 7 = seminggu sekali.</summary>
    public int EveryDays { get; set; } = 1;
    public int DurationDays { get; set; }
    public string StartDate { get; set; } = "";
    public string EndDate { get; set; } = "";
    public decimal Stock { get; set; }
    public decimal MinStock { get; set; }
    public bool LowStock { get; set; }
    /// <summary>Stok cukup untuk berapa hari.</summary>
    public int? DaysLeft { get; set; }
}

/// <summary>Isi formulir tambah / ubah obat.</summary>
public sealed class MedicationForm
{
    public string? Name { get; set; }
    public string? Type { get; set; }
    public string? Unit { get; set; }
    public string? Note { get; set; }
    public string? Rule { get; set; }
    public string? FirstTime { get; set; }
    /// <summary>Jam yang diatur sendiri, mis. ["07:00", "12:00", "19:00"]; kosong = dibagi rata dari jam pertama.</summary>
    public string[]? CustomTimes { get; set; }
    /// <summary>1 = setiap hari (bawaan), 2 = selang sehari, 3 = tiap 3 hari, 7 = seminggu sekali.</summary>
    public int? EveryDays { get; set; }
    public string? StartDate { get; set; }
    public int? DurationDays { get; set; }
    public decimal? Stock { get; set; }
    public decimal? MinStock { get; set; }
}

public sealed class MedicationsResponse { public List<MedicationDto> Medications { get; set; } = []; }

public sealed class MedicationResponse
{
    public MedicationDto Medication { get; set; } = new();
    public int? DosesCreated { get; set; }
    public bool? ScheduleChanged { get; set; }
}

public sealed class RefillRequest { public decimal? Amount { get; set; } }

public sealed class DoseDto
{
    public long Id { get; set; }
    public long MedicationId { get; set; }
    public DateTime ScheduledAt { get; set; }
    public string Status { get; set; } = DoseStatus.Scheduled;
    public DateTime? DeviceTime { get; set; }
    public DateTime? ServerTime { get; set; }
    public string? Warning { get; set; }
    public string? Pose { get; set; }
    public string? FaceCheck { get; set; }
    /// <summary>Pemeriksaan pose: <see cref="PoseChecks"/>.</summary>
    public string? PoseCheck { get; set; }
    /// <summary>Pemeriksaan obat di foto: <see cref="MedChecks"/>.</summary>
    public string? MedCheck { get; set; }
    public string? Analysis { get; set; }
    public int? AnalysisConfidence { get; set; }
    /// <summary>Nama pengawas bila dosis dikonfirmasi lewat mode pendamping.</summary>
    public string? ConfirmedBy { get; set; }
    /// <summary>Nama obat.</summary>
    public string Medication { get; set; } = "";
    public string Unit { get; set; } = "";
    public decimal QtyPerDose { get; set; }
    public string? Note { get; set; }
}

public sealed class DosesResponse
{
    public DateTime ServerTime { get; set; }
    public int WindowMinutes { get; set; } = Schedule.WindowMinutes;
    public List<DoseDto> Doses { get; set; } = [];
}

public sealed class Summary
{
    public int Total { get; set; }
    public int Taken { get; set; }
    public int Skipped { get; set; }
    public int Missed { get; set; }
    /// <summary>Persen diminum dari dosis yang sudah selesai; null bila belum ada.</summary>
    public int? Adherence { get; set; }
}

public sealed class HistorySummary
{
    public int Days { get; set; }
    public int Total { get; set; }
    public int Taken { get; set; }
    public int Skipped { get; set; }
    public int Missed { get; set; }
    public int? Adherence { get; set; }
}

public sealed class HistoryResponse
{
    public HistorySummary Summary { get; set; } = new();
    public List<DoseDto> Doses { get; set; } = [];
}

public sealed class SyncUpdate
{
    [JsonConverter(typeof(LenientLongConverter))] public long DoseId { get; set; }
    [JsonConverter(typeof(LenientStringConverter))] public string? Status { get; set; }
    [JsonConverter(typeof(LenientDateTimeConverter))] public DateTime? DeviceTime { get; set; }
    [JsonConverter(typeof(LenientStringConverter))] public string? Pose { get; set; }
    [JsonConverter(typeof(LenientStringConverter))] public string? FaceCheck { get; set; }
    [JsonConverter(typeof(LenientStringConverter))] public string? PoseCheck { get; set; }
    [JsonConverter(typeof(LenientStringConverter))] public string? MedCheck { get; set; }
    [JsonConverter(typeof(LenientStringConverter))] public string? Analysis { get; set; }
    [JsonConverter(typeof(LenientIntConverter))] public int? AnalysisConfidence { get; set; }
}

public sealed class SyncRequest
{
    [JsonConverter(typeof(LenientDateTimeConverter))] public DateTime? SentAt { get; set; }
    public List<SyncUpdate>? Updates { get; set; }
}

public sealed class SyncResult
{
    public long DoseId { get; set; }
    public string? Status { get; set; }
    public string? Error { get; set; }
}

public sealed class SyncResponse
{
    public DateTime ServerTime { get; set; }
    public string? Warning { get; set; }
    public List<SyncResult> Results { get; set; } = [];
}

public sealed class LinkedSupervisor
{
    public long Id { get; set; }
    public string Name { get; set; } = "";
    public string Email { get; set; } = "";
    public DateTime? CreatedAt { get; set; }
    /// <summary>Pasien mengizinkan pengawas ini mengonfirmasi dosis sebagai pendamping.</summary>
    public bool CanConfirm { get; set; }
}

public sealed class LinkUpdateRequest { public bool? CanConfirm { get; set; } }

public sealed class LinksResponse { public List<LinkedSupervisor> Supervisors { get; set; } = []; }
public sealed class LinkRequest { public string? Email { get; set; } }
public sealed class LinkResponse { public LinkedSupervisor Supervisor { get; set; } = new(); }

public sealed class Alert
{
    /// <summary>tinggi, sedang, rendah</summary>
    public string Level { get; set; } = "";
    public long PatientId { get; set; }
    public string Patient { get; set; } = "";
    public string Text { get; set; } = "";
}

public sealed class NextDose
{
    public DateTime ScheduledAt { get; set; }
    public string Medication { get; set; } = "";
}

public sealed class PatientInfo
{
    public long Id { get; set; }
    public string Name { get; set; } = "";
    public string Email { get; set; } = "";
    public string Timezone { get; set; } = Schedule.DefaultTimezone;
}

public sealed class PatientCard
{
    public long Id { get; set; }
    public string Name { get; set; } = "";
    public string Email { get; set; } = "";
    public string Timezone { get; set; } = Schedule.DefaultTimezone;
    public Summary Week { get; set; } = new();
    public Summary Month { get; set; } = new();
    public int ActiveMeds { get; set; }
    public int LowStock { get; set; }
    public int Warnings7d { get; set; }
    public NextDose? NextDose { get; set; }
    public DateTime? LastReport { get; set; }
}

public sealed class OverviewResponse
{
    public List<Alert> Alerts { get; set; } = [];
    public List<PatientCard> Patients { get; set; } = [];
}

public sealed class DailySummary
{
    public string Date { get; set; } = "";
    public int Total { get; set; }
    public int Taken { get; set; }
    public int Skipped { get; set; }
    public int Missed { get; set; }
    public int? Adherence { get; set; }
}

public sealed class PatientDetailResponse
{
    public PatientInfo Patient { get; set; } = new();
    public Summary Week { get; set; } = new();
    public Summary Month { get; set; } = new();
    public List<DailySummary> Daily { get; set; } = [];
    public List<DoseDto> Today { get; set; } = [];
    public List<MedicationDto> Medications { get; set; } = [];
    /// <summary>Pasien mengizinkan pengawas ini mengonfirmasi dosis (mode pendamping).</summary>
    public bool CanConfirm { get; set; }
}

public sealed class SupervisorSettings
{
    /// <summary>Kirim email saat dosis pasien terlewat.</summary>
    public bool NotifyEmail { get; set; } = true;
    /// <summary>false bila server belum diatur untuk mengirim email.</summary>
    public bool EmailAvailable { get; set; }
}

public sealed class SupervisorSettingsRequest { public bool? NotifyEmail { get; set; } }

public sealed class CompanionConfirmResponse { public DoseDto Dose { get; set; } = new(); }

public sealed class ForgotRequest
{
    public string? Email { get; set; }
    public string? Role { get; set; }
}

public sealed class ResetRequest
{
    public string? Token { get; set; }
    public string? Password { get; set; }
}

public sealed class MessageResponse { public string Message { get; set; } = ""; }

/// <summary>Tautan sekali pakai (berlaku 10 menit) untuk membuka laporan PDF.</summary>
public sealed class ReportLinkResponse { public string Path { get; set; } = ""; }

public sealed class MedOption
{
    public long Id { get; set; }
    public string Name { get; set; } = "";
    public bool Active { get; set; }
}

public sealed class PatientDosesResponse
{
    public PatientInfo Patient { get; set; } = new();
    public List<DoseDto> Doses { get; set; } = [];
    public List<MedOption> Medications { get; set; } = [];
}

public sealed class OkResponse { public bool Ok { get; set; } = true; }

/// <summary>Angka yang salah format (mis. "abc") dibaca sebagai 0, supaya satu isian rusak tidak menggagalkan seluruh kiriman.</summary>
public sealed class LenientLongConverter : JsonConverter<long>
{
    public override long Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.Number && reader.TryGetInt64(out var n)) return n;
        if (reader.TokenType == JsonTokenType.String && long.TryParse(reader.GetString(), out var s)) return s;
        reader.Skip();
        return 0;
    }

    public override void Write(Utf8JsonWriter writer, long value, JsonSerializerOptions options) => writer.WriteNumberValue(value);
}

/// <summary>Waktu yang salah format dibaca sebagai kosong (null).</summary>
public sealed class LenientDateTimeConverter : JsonConverter<DateTime?>
{
    public override DateTime? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.String && DateTimeOffset.TryParse(reader.GetString(), System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.AssumeUniversal, out var dto))
            return dto.UtcDateTime;
        reader.Skip();
        return null;
    }

    public override void Write(Utf8JsonWriter writer, DateTime? value, JsonSerializerOptions options)
    {
        if (value is null) writer.WriteNullValue();
        else new UtcDateTimeConverter().Write(writer, value.Value, options);
    }
}

/// <summary>Teks; nilai selain teks (angka, objek) dibaca sebagai kosong.</summary>
public sealed class LenientStringConverter : JsonConverter<string?>
{
    public override string? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.String) return reader.GetString();
        reader.Skip();
        return null;
    }

    public override void Write(Utf8JsonWriter writer, string? value, JsonSerializerOptions options)
    {
        if (value is null) writer.WriteNullValue(); else writer.WriteStringValue(value);
    }
}

/// <summary>Bilangan bulat; nilai lain (teks, pecahan) dibaca sebagai kosong.</summary>
public sealed class LenientIntConverter : JsonConverter<int?>
{
    public override int? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.Number && reader.TryGetInt32(out var n)) return n;
        reader.Skip();
        return null;
    }

    public override void Write(Utf8JsonWriter writer, int? value, JsonSerializerOptions options)
    {
        if (value is null) writer.WriteNullValue(); else writer.WriteNumberValue(value.Value);
    }
}
