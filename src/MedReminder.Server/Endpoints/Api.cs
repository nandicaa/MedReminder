using MedReminder.Core;
using MedReminder.Server.Security;
using MedReminder.Server.Services;

namespace MedReminder.Server.Endpoints;

/// <summary>Jawaban API dan pemeriksaan login.</summary>
public static class Api
{
    public static IResult Error(int status, string message) =>
        Results.Json(new ErrorResponse { Error = message }, Json.Options, statusCode: status);

    public static IResult Ok<T>(T value, int status = 200) => Results.Json(value, Json.Options, statusCode: status);

    /// <summary>Akun yang sedang masuk (diisi oleh RequireRole).</summary>
    public static TokenUser Me(this HttpContext ctx) => (TokenUser)ctx.Items[nameof(TokenUser)]!;

    /// <summary>
    /// Semua alamat di grup ini butuh header "Authorization: Bearer &lt;token&gt;".
    /// role null = semua akun; "pasien" atau "pengawas" = hanya peran itu.
    /// </summary>
    public static RouteGroupBuilder RequireRole(this RouteGroupBuilder group, string? role)
    {
        group.AddEndpointFilter(async (ctx, next) =>
        {
            var http = ctx.HttpContext;
            var header = http.Request.Headers.Authorization.ToString();
            var token = header.StartsWith("Bearer ", StringComparison.Ordinal) ? header[7..] : null;
            if (token is null) return Error(401, "Silakan masuk terlebih dahulu.");
            var user = http.RequestServices.GetRequiredService<Jwt>().Verify(token);
            if (user is null) return Error(401, "Sesi berakhir. Silakan masuk lagi.");
            if (role is not null && user.Role != role) return Error(403, "Akun ini tidak punya akses ke fitur tersebut.");
            http.Items[nameof(TokenUser)] = user;
            return await next(ctx);
        });
        return group;
    }

    /// <summary>Dosis yang lewat 30 menit tanpa konfirmasi ditandai terlewat sebelum data dibaca.</summary>
    public static RouteGroupBuilder MarkMissedBeforeRead(this RouteGroupBuilder group)
    {
        group.AddEndpointFilter(async (ctx, next) =>
        {
            if (HttpMethods.IsGet(ctx.HttpContext.Request.Method))
                await ctx.HttpContext.RequestServices.GetRequiredService<DoseService>().MarkMissedAsync();
            return await next(ctx);
        });
        return group;
    }

    /// <summary>Teks tanpa spasi di ujung, dipotong ke panjang maksimal.</summary>
    public static string Clean(string? s, int max)
    {
        var t = (s ?? "").Trim();
        return t.Length > max ? t[..max] : t;
    }
}
