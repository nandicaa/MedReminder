using System.Text.RegularExpressions;
using MedReminder.Core;
using MedReminder.Server.Data;
using MedReminder.Server.Security;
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
}
