using MySqlConnector;

namespace MedReminder.Server.Data;

/// <summary>
/// Menambah kolom dan tabel baru ke database lama saat server dijalankan, supaya pemilik server tidak perlu
/// menjalankan SQL sendiri setelah memperbarui aplikasi. Perubahan yang sama ada di database/upgrade-pose-obat.sql
/// dan database/upgrade-fitur-baru.sql.
/// </summary>
public sealed class SchemaUpgrade(Db db, ILogger<SchemaUpgrade> log) : IHostedService
{
    /// <summary>Kolom baru. AfterAdd dijalankan sekali, tepat setelah kolom ditambahkan.</summary>
    private static readonly (string Table, string Column, string Definition, string? AfterAdd)[] Columns =
    [
        ("doses", "pose_check", "ENUM('ok','tidak_cocok','tidak_diverifikasi') NULL AFTER face_check", null),
        ("doses", "med_check", "ENUM('ok','tidak_terdeteksi','tidak_diperiksa') NULL AFTER pose_check", null),
        ("users", "notify_email", "TINYINT(1) NOT NULL DEFAULT 1 AFTER consent_at", null),
        ("medications", "custom_times", "TINYINT(1) NOT NULL DEFAULT 0 AFTER schedule_times", null),
        ("medications", "every_days", "TINYINT UNSIGNED NOT NULL DEFAULT 1 AFTER custom_times", null),
        ("doses", "confirmed_by", "INT UNSIGNED NULL AFTER analysis_confidence", null),
        // Dosis terlewat yang sudah ada sebelum fitur email tidak dikirim lagi
        ("doses", "notified", "TINYINT(1) NOT NULL DEFAULT 0 AFTER confirmed_by",
            "UPDATE doses SET notified = 1 WHERE status = 'terlewat'"),
        ("supervisor_links", "can_confirm", "TINYINT(1) NOT NULL DEFAULT 0 AFTER supervisor_id", null),
    ];

    private static readonly (string Table, string Index, string Definition)[] Indexes =
    [
        ("doses", "idx_dose_notify", "(status, notified, scheduled_at)"),
    ];

    private static readonly (string Table, string Sql)[] Tables =
    [
        ("email_outbox", """
            CREATE TABLE IF NOT EXISTS email_outbox (
              id          BIGINT UNSIGNED AUTO_INCREMENT PRIMARY KEY,
              to_email    VARCHAR(190) NOT NULL,
              subject     VARCHAR(200) NOT NULL,
              body_text   TEXT NOT NULL,
              created_at  DATETIME NOT NULL DEFAULT CURRENT_TIMESTAMP,
              next_try_at DATETIME NOT NULL DEFAULT CURRENT_TIMESTAMP,
              attempts    TINYINT UNSIGNED NOT NULL DEFAULT 0,
              sent_at     DATETIME NULL,
              last_error  VARCHAR(255) NULL,
              KEY idx_outbox_pending (sent_at, next_try_at)
            ) ENGINE=InnoDB
            """),
        ("password_resets", """
            CREATE TABLE IF NOT EXISTS password_resets (
              id          BIGINT UNSIGNED AUTO_INCREMENT PRIMARY KEY,
              user_id     INT UNSIGNED NOT NULL,
              token_hash  CHAR(64) NOT NULL,
              expires_at  DATETIME NOT NULL,
              used_at     DATETIME NULL,
              created_at  DATETIME NOT NULL DEFAULT CURRENT_TIMESTAMP,
              UNIQUE KEY uq_reset_token (token_hash),
              KEY idx_reset_user (user_id),
              CONSTRAINT fk_reset_user FOREIGN KEY (user_id) REFERENCES users(id) ON DELETE CASCADE
            ) ENGINE=InnoDB
            """),
    ];

    public async Task StartAsync(CancellationToken ct)
    {
        try
        {
            await using var c = await db.OpenAsync(ct);
            // Tabel baru dibuat hanya bila tabel users sudah ada (database sudah diimpor)
            if (!await TableExists(c, "users", ct)) return;
            foreach (var (table, sql) in Tables)
            {
                if (await TableExists(c, table, ct)) continue;
                await Exec(c, sql, ct);
                log.LogInformation("Database diperbarui: tabel {Table} dibuat", table);
            }
            foreach (var (table, column, definition, afterAdd) in Columns)
            {
                if (!await TableExists(c, table, ct) || await ColumnExists(c, table, column, ct)) continue;
                // Nama tabel, kolom, dan definisi berasal dari daftar tetap di atas, bukan dari masukan pengguna
                await Exec(c, $"ALTER TABLE `{table}` ADD COLUMN `{column}` {definition}", ct);
                if (afterAdd is not null) await Exec(c, afterAdd, ct);
                log.LogInformation("Database diperbarui: kolom {Table}.{Column} ditambahkan", table, column);
            }
            foreach (var (table, index, definition) in Indexes)
            {
                if (!await TableExists(c, table, ct) || await IndexExists(c, table, index, ct)) continue;
                await Exec(c, $"ALTER TABLE `{table}` ADD KEY `{index}` {definition}", ct);
            }
        }
        catch (Exception e) when (e is MySqlException or InvalidOperationException or TimeoutException)
        {
            log.LogWarning("Pembaruan database dilewati: {Message}. Jalankan database/upgrade-fitur-baru.sql bila perlu.", e.Message);
        }
    }

    private static async Task Exec(MySqlConnection c, string sql, CancellationToken ct)
    {
        await using var cmd = new MySqlCommand(sql, c);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    private static async Task<bool> Count(MySqlConnection c, string sql, CancellationToken ct, params (string, string)[] ps)
    {
        await using var cmd = new MySqlCommand(sql, c);
        foreach (var (n, v) in ps) cmd.Parameters.AddWithValue(n, v);
        return Convert.ToInt64(await cmd.ExecuteScalarAsync(ct)) > 0;
    }

    private static Task<bool> TableExists(MySqlConnection c, string table, CancellationToken ct) =>
        Count(c, "SELECT COUNT(*) FROM information_schema.TABLES WHERE TABLE_SCHEMA = DATABASE() AND TABLE_NAME = @t", ct, ("@t", table));

    private static Task<bool> ColumnExists(MySqlConnection c, string table, string column, CancellationToken ct) =>
        Count(c, "SELECT COUNT(*) FROM information_schema.COLUMNS WHERE TABLE_SCHEMA = DATABASE() AND TABLE_NAME = @t AND COLUMN_NAME = @c", ct,
            ("@t", table), ("@c", column));

    private static Task<bool> IndexExists(MySqlConnection c, string table, string index, CancellationToken ct) =>
        Count(c, "SELECT COUNT(*) FROM information_schema.STATISTICS WHERE TABLE_SCHEMA = DATABASE() AND TABLE_NAME = @t AND INDEX_NAME = @i", ct,
            ("@t", table), ("@i", index));

    public Task StopAsync(CancellationToken ct) => Task.CompletedTask;
}
