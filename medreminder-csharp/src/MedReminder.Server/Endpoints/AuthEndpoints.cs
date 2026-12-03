using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using MedReminder.Core;
using MedReminder.Server.Data;
using MedReminder.Server.Security;
using MedReminder.Server.Services;
using MySqlConnector;

namespace MedReminder.Server.Endpoints;

public static partial class AuthEndpoints
{
    [GeneratedRegex(@"^[^\s@]+@[^\s@]+\.[^\s@]+$")]
    private static partial Regex EmailRegex();

    private static UserDto ReadUser(System.Data.Common.DbDataReader r) => new()
    {
        Id = r.L("id"), Name = r.S("name"), Email = r.S("email"), Role = r.S("role"), Timezone = r.S("timezone"),
    };

    public static void Map(RouteGroupBuilder api)
    {
        var g = api.MapGroup("/auth");

        // POST /api/auth/register  { name, email, password, role, consent, timezone }
        g.MapPost("/register", async (RegisterRequest? body, HttpContext ctx, Db db, Jwt jwt, Limiters limits, InternalKey ik) =>
        {
            body ??= new();
            var name = (body.Name ?? "").Trim();
            var email = (body.Email ?? "").Trim().ToLowerInvariant();
            var password = body.Password ?? "";
            var role = body.Role;
            var timezone = Schedule.FindZone(body.Timezone) is not null ? body.Timezone! : Schedule.DefaultTimezone;

            var ipKey = ik.ClientIp(ctx);
            var wait = limits.Register.Blocked(ipKey);
            if (wait > 0) return Api.Error(429, $"Terlalu banyak pendaftaran dari perangkat ini. Coba lagi dalam {wait} menit.");
            if (name.Length == 0) return Api.Error(400, "Isi nama terlebih dahulu.");
            if (name.Length > 100) return Api.Error(400, "Nama maksimal 100 karakter.");
            if (!EmailRegex().IsMatch(email) || email.Length > 190) return Api.Error(400, "Masukkan email yang valid.");
            if (password.Length < 6) return Api.Error(400, "Password minimal 6 karakter.");
            if (password.Length > 128) return Api.Error(400, "Password maksimal 128 karakter.");
            if (!Roles.IsValid(role)) return Api.Error(400, "Peran harus pasien atau pengawas.");
            if (role == Roles.Patient && body.Consent != true)
                return Api.Error(400, "Centang persetujuan penggunaan data untuk mendaftar.");

            var hash = Passwords.Hash(password);
            limits.Register.Hit(ipKey);
            await using var c = await db.OpenAsync();
            try
            {
                await using var cmd = Sql.Cmd(c,
                    "INSERT INTO users (name, email, password_hash, role, timezone, consent_at) VALUES (@n, @e, @h, @r, @tz, @c)", null,
                    ("@n", name), ("@e", email), ("@h", hash), ("@r", role), ("@tz", timezone),
                    ("@c", role == Roles.Patient ? DateTime.UtcNow : null));
                await cmd.ExecuteNonQueryAsync();
                var user = new UserDto { Id = cmd.LastInsertedId, Name = name, Email = email, Role = role!, Timezone = timezone };
                return Api.Ok(new AuthResponse { Token = jwt.Sign(user.Id, user.Role, user.Email), User = user }, 201);
            }
            catch (MySqlException e) when (e.ErrorCode == MySqlErrorCode.DuplicateKeyEntry)
            {
                return Api.Error(409, "Email ini sudah terdaftar. Silakan masuk.");
            }
        });

        // POST /api/auth/login  { email, password, role }
        g.MapPost("/login", async (LoginRequest? body, HttpContext ctx, Db db, Jwt jwt, Limiters limits, InternalKey ik) =>
        {
            body ??= new();
            var email = (body.Email ?? "").Trim().ToLowerInvariant();
            var password = body.Password ?? "";
            if (!Roles.IsValid(body.Role)) return Api.Error(400, "Peran harus pasien atau pengawas.");
            var key = ik.ClientIp(ctx) + "|" + email;
            var wait = limits.Login.Blocked(key);
            if (wait > 0) return Api.Error(429, $"Terlalu banyak percobaan masuk yang salah. Coba lagi dalam {wait} menit.");

            await using var c = await db.OpenAsync();
            var rows = await Sql.Query(c, "SELECT * FROM users WHERE email = @e AND role = @r",
                r => (User: ReadUser(r), Hash: r.S("password_hash")), null,
                ("@e", email), ("@r", body.Role));
            var found = rows.Count > 0;
            var ok = Passwords.Verify(found ? rows[0].Hash : Passwords.DummyHash, password);
            if (!found || !ok)
            {
                limits.Login.Hit(key);
                return Api.Error(401, "Email atau password salah.");
            }
            limits.Login.Clear(key);
            var u = rows[0].User;
            return Api.Ok(new AuthResponse { Token = jwt.Sign(u.Id, u.Role, u.Email), User = u });
        });

        // POST /api/auth/forgot  { email, role }  -> kirim tautan reset password (berlaku 30 menit) ke email
        // Jawabannya selalu sama, terdaftar atau tidak, supaya orang lain tidak bisa menebak email siapa yang terdaftar.
        g.MapPost("/forgot", async (ForgotRequest? body, HttpContext ctx, Db db, Mailer mailer, Limiters limits, InternalKey ik) =>
        {
            if (!mailer.Enabled)
                return Api.Error(503, "Server ini belum diatur untuk mengirim email, jadi password belum bisa direset. Hubungi pengelola MedReminder.");
            var email = (body?.Email ?? "").Trim().ToLowerInvariant();
            var role = body?.Role;
            if (!EmailRegex().IsMatch(email) || email.Length > 190) return Api.Error(400, "Masukkan email yang valid.");
            if (!Roles.IsValid(role)) return Api.Error(400, "Peran harus pasien atau pengawas.");
            var ipKey = ik.ClientIp(ctx);
            var wait = Math.Max(limits.Forgot.Blocked(ipKey), limits.Forgot.Blocked(email));
            if (wait > 0) return Api.Error(429, $"Terlalu banyak permintaan. Coba lagi dalam {wait} menit.");
            limits.Forgot.Hit(ipKey);
            limits.Forgot.Hit(email);

            var done = new MessageResponse { Message = "Kalau email itu terdaftar, tautan untuk membuat password baru sudah dikirim. Periksa juga folder spam." };
            await using var c = await db.OpenAsync();
            var user = await Sql.One(c, "SELECT * FROM users WHERE email = @e AND role = @r", ReadUser, null, ("@e", email), ("@r", role));
            if (user is null) return Api.Ok(done);

            var token = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
            var url = mailer.PublicUrl(ctx);
            await using var tx = await c.BeginTransactionAsync();
            // Tautan lama yang belum dipakai tidak berlaku lagi
            await Sql.Exec(c, "DELETE FROM password_resets WHERE user_id = @u AND used_at IS NULL", tx, ("@u", user.Id));
            await Sql.Exec(c, "INSERT INTO password_resets (user_id, token_hash, expires_at, created_at) VALUES (@u, @h, @x, UTC_TIMESTAMP())", tx,
                ("@u", user.Id), ("@h", TokenHash(token)), ("@x", DateTime.UtcNow.AddMinutes(30)));
            await mailer.Enqueue(c, tx, user.Email, "Buat password baru MedReminder",
                $"Halo {user.Name},\n\n" +
                $"Ada permintaan membuat password baru untuk akun {(role == Roles.Patient ? "pasien" : "pengawas")} MedReminder dengan email ini.\n\n" +
                $"Buka tautan berikut dalam 30 menit:\n{url}/reset-password?token={token}&role={role}\n\n" +
                "Kalau kamu tidak meminta ini, abaikan saja email ini. Password lama tetap berlaku.");
            await tx.CommitAsync();
            return Api.Ok(done);
        });

        // POST /api/auth/reset  { token, password }  -> simpan password baru dari tautan email
        g.MapPost("/reset", async (ResetRequest? body, Db db) =>
        {
            var token = (body?.Token ?? "").Trim();
            var password = body?.Password ?? "";
            if (token.Length is < 20 or > 100) return Api.Error(400, "Tautan tidak valid. Minta tautan baru dari halaman masuk.");
            if (password.Length < 6) return Api.Error(400, "Password minimal 6 karakter.");
            if (password.Length > 128) return Api.Error(400, "Password maksimal 128 karakter.");
            await using var c = await db.OpenAsync();
            await using var tx = await c.BeginTransactionAsync();
            var row = await Sql.One(c,
                @"SELECT r.id, r.user_id, u.role FROM password_resets r JOIN users u ON u.id = r.user_id
                  WHERE r.token_hash = @h AND r.used_at IS NULL AND r.expires_at > UTC_TIMESTAMP() FOR UPDATE",
                r => new { Id = r.L("id"), UserId = r.L("user_id"), Role = r.S("role") }, tx, ("@h", TokenHash(token)));
            if (row is null) return Api.Error(400, "Tautan sudah tidak berlaku atau sudah dipakai. Minta tautan baru dari halaman masuk.");
            await Sql.Exec(c, "UPDATE users SET password_hash = @p WHERE id = @u", tx, ("@p", Passwords.Hash(password)), ("@u", row.UserId));
            await Sql.Exec(c, "UPDATE password_resets SET used_at = UTC_TIMESTAMP() WHERE id = @id", tx, ("@id", row.Id));
            await tx.CommitAsync();
            return Api.Ok(new MessageResponse { Message = row.Role });
        });

        // GET /api/auth/me
        var me = g.MapGroup("/me").RequireRole(null);
        me.MapGet("", async (HttpContext ctx, Db db) =>
        {
            await using var c = await db.OpenAsync();
            var u = await Sql.One(c, "SELECT * FROM users WHERE id = @id", ReadUser, null, ("@id", ctx.Me().Id));
            return u is null
                ? Api.Error(401, "Akun tidak ditemukan. Silakan masuk lagi.")
                : Api.Ok(new MeResponse { User = u });
        });
    }

    /// <summary>Yang disimpan di database hanya hash token, supaya isi database tidak bisa dipakai untuk mereset password.</summary>
    private static string TokenHash(string token) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token))).ToLowerInvariant();
}
