using MySqlConnector;

namespace MedReminder.Server.Data;

/// <summary>
/// Menambah kolom baru ke database lama saat server dijalankan, supaya pemilik server tidak perlu
/// menjalankan SQL sendiri setelah memperbarui aplikasi. Perubahan yang sama ada di database/upgrade-pose-obat.sql.
/// </summary>
public sealed class SchemaUpgrade(Db db, ILogger<SchemaUpgrade> log) : IHostedService
{
    private static readonly (string Table, string Column, string Definition)[] Columns =
    [
        ("doses", "pose_check", "ENUM('ok','tidak_cocok','tidak_diverifikasi') NULL AFTER face_check"),
        ("doses", "med_check", "ENUM('ok','tidak_terdeteksi','tidak_diperiksa') NULL AFTER pose_check"),
    ];

    public async Task StartAsync(CancellationToken ct)
    {
        try
        {
            await using var c = await db.OpenAsync(ct);
            foreach (var (table, column, definition) in Columns)
            {
                await using var check = new MySqlCommand(
                    "SELECT COUNT(*) FROM information_schema.COLUMNS WHERE TABLE_SCHEMA = DATABASE() AND TABLE_NAME = @t AND COLUMN_NAME = @c", c);
                check.Parameters.AddWithValue("@t", table);
                check.Parameters.AddWithValue("@c", column);
                var tableExists = await TableExists(c, table, ct);
                if (!tableExists || Convert.ToInt64(await check.ExecuteScalarAsync(ct)) > 0) continue;
                // Nama tabel, kolom, dan definisi berasal dari daftar tetap di atas, bukan dari masukan pengguna
                await using var alter = new MySqlCommand($"ALTER TABLE `{table}` ADD COLUMN `{column}` {definition}", c);
                await alter.ExecuteNonQueryAsync(ct);
                log.LogInformation("Database diperbarui: kolom {Table}.{Column} ditambahkan", table, column);
            }
        }
        catch (Exception e) when (e is MySqlException or InvalidOperationException or TimeoutException)
        {
            log.LogWarning("Pembaruan database dilewati: {Message}. Jalankan database/upgrade-pose-obat.sql bila perlu.", e.Message);
        }
    }

    private static async Task<bool> TableExists(MySqlConnection c, string table, CancellationToken ct)
    {
        await using var cmd = new MySqlCommand(
            "SELECT COUNT(*) FROM information_schema.TABLES WHERE TABLE_SCHEMA = DATABASE() AND TABLE_NAME = @t", c);
        cmd.Parameters.AddWithValue("@t", table);
        return Convert.ToInt64(await cmd.ExecuteScalarAsync(ct)) > 0;
    }

    public Task StopAsync(CancellationToken ct) => Task.CompletedTask;
}
