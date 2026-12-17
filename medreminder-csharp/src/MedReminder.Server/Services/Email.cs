using MailKit;
using MailKit.Net.Smtp;
using MailKit.Security;
using MedReminder.Server.Data;
using MimeKit;
using MySqlConnector;

namespace MedReminder.Server.Services;

/// <summary>
/// Pengaturan email (bagian "Email" di appsettings.json, atau variabel lingkungan Email__Host, dan seterusnya).
///   Mode "off"  : tidak ada email (lupa password dan notifikasi pengawas tidak aktif)
///   Mode "log"  : email hanya ditulis ke log server, untuk mencoba di komputer sendiri
///   Mode "smtp" : dikirim lewat server SMTP (email hosting, Gmail dengan app password, Brevo, Mailgun, dan lain-lain)
/// </summary>
public sealed class EmailOptions
{
    public string Mode { get; set; } = "off";
    public string Host { get; set; } = "";
    public int Port { get; set; } = 587;
    /// <summary>auto, starttls, ssl, none</summary>
    public string Security { get; set; } = "auto";
    public string User { get; set; } = "";
    public string Password { get; set; } = "";
    public string From { get; set; } = "";
    public string FromName { get; set; } = "MedReminder";
}

/// <summary>Antrean email di tabel email_outbox. Email dikirim oleh <see cref="EmailWorker"/> di latar belakang.</summary>
public sealed class Mailer(IConfiguration config)
{
    private readonly EmailOptions _o = config.GetSection("Email").Get<EmailOptions>() ?? new();

    public EmailOptions Options => _o;
    public bool Enabled => _o.Mode is "log" or "smtp";

    /// <summary>
    /// Alamat website untuk tautan di email, mis. https://medreminder.contoh.com (pengaturan App:PublicUrl).
    /// Bila kosong, dipakai alamat dari permintaan yang sedang berjalan (bila ada).
    /// </summary>
    public string? PublicUrl(HttpContext? ctx = null)
    {
        var url = (config["App:PublicUrl"] ?? "").Trim().TrimEnd('/');
        if (url.Length > 0) return url;
        return ctx is null ? null : $"{ctx.Request.Scheme}://{ctx.Request.Host}";
    }

    public async Task Enqueue(MySqlConnection c, MySqlTransaction? tx, string to, string subject, string body)
    {
        if (!Enabled) return;
        await Sql.Exec(c, "INSERT INTO email_outbox (to_email, subject, body_text, created_at, next_try_at) VALUES (@to, @s, @b, UTC_TIMESTAMP(), UTC_TIMESTAMP())", tx,
            ("@to", to), ("@s", subject.Length > 200 ? subject[..200] : subject), ("@b", body));
    }
}

/// <summary>Mengirim isi email_outbox setiap 20 detik; gagal dicoba ulang sampai 6 kali dengan jeda makin lama.</summary>
public sealed class EmailWorker(Db db, Mailer mailer, ILogger<EmailWorker> log) : BackgroundService
{
    private const int MaxAttempts = 6;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!mailer.Enabled) return;
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(20));
        do
        {
            try { await SendPending(stoppingToken); }
            catch (Exception e) when (e is MySqlException or InvalidOperationException or TimeoutException)
            {
                log.LogDebug(e, "Antrean email belum bisa dibaca");
            }
        } while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    private sealed record Pending(long Id, string To, string Subject, string Body, int Attempts);

    private async Task SendPending(CancellationToken ct)
    {
        await using var c = await db.OpenAsync(ct);
        var list = await Sql.Query(c,
            "SELECT id, to_email, subject, body_text, attempts FROM email_outbox WHERE sent_at IS NULL AND attempts < @max AND next_try_at <= UTC_TIMESTAMP() ORDER BY id LIMIT 20",
            r => new Pending(r.L("id"), r.S("to_email"), r.S("subject"), r.S("body_text"), r.I("attempts")), null, ("@max", MaxAttempts));
        if (list.Count == 0) return;

        var o = mailer.Options;
        SmtpClient? smtp = null;
        try
        {
            foreach (var m in list)
            {
                try
                {
                    if (o.Mode == "log")
                    {
                        log.LogInformation("Email (mode log) ke {To}: {Subject}\n{Body}", m.To, m.Subject, m.Body);
                    }
                    else
                    {
                        smtp ??= await Connect(o, ct);
                        var msg = new MimeMessage();
                        msg.From.Add(new MailboxAddress(o.FromName, o.From.Length > 0 ? o.From : o.User));
                        msg.To.Add(MailboxAddress.Parse(m.To));
                        msg.Subject = m.Subject;
                        msg.Body = new TextPart("plain") { Text = m.Body };
                        await smtp.SendAsync(new SendRequest(msg), ct);
                    }
                    await Sql.Exec(c, "UPDATE email_outbox SET sent_at = UTC_TIMESTAMP(), attempts = attempts + 1, last_error = NULL WHERE id = @id", null, ("@id", m.Id));
                }
                catch (Exception e) when (e is not OperationCanceledException)
                {
                    var wait = (m.Attempts + 1) * (m.Attempts + 1) * 2; // 2, 8, 18, 32, 50 menit
                    var err = e.Message.Length > 250 ? e.Message[..250] : e.Message;
                    log.LogWarning("Email ke {To} gagal dikirim (percobaan {N}): {Error}", m.To, m.Attempts + 1, err);
                    await Sql.Exec(c,
                        "UPDATE email_outbox SET attempts = attempts + 1, last_error = @e, next_try_at = UTC_TIMESTAMP() + INTERVAL @w MINUTE WHERE id = @id", null,
                        ("@e", err), ("@w", wait), ("@id", m.Id));
                    // Sambungan SMTP yang rusak dibuka ulang untuk email berikutnya
                    if (smtp is not null) { smtp.Dispose(); smtp = null; }
                }
            }
        }
        finally
        {
            if (smtp is not null)
            {
                try { await smtp.DisconnectAsync(true, ct); } catch (Exception) { }
                smtp.Dispose();
            }
        }
    }

    private static async Task<SmtpClient> Connect(EmailOptions o, CancellationToken ct)
    {
        var smtp = new SmtpClient { Timeout = 20_000 };
        var security = o.Security.ToLowerInvariant() switch
        {
            "starttls" => SecureSocketOptions.StartTls,
            "ssl" => SecureSocketOptions.SslOnConnect,
            "none" => SecureSocketOptions.None,
            _ => SecureSocketOptions.Auto,
        };
        await smtp.ConnectAsync(o.Host, o.Port, security, ct);
        if (o.User.Length > 0) await smtp.AuthenticateAsync(o.User, o.Password, ct);
        return smtp;
    }
}
