using System.Data.Common;
using MySqlConnector;

namespace MedReminder.Server.Data;

/// <summary>Koneksi MySQL / MariaDB. Semua kolom DATETIME disimpan dan dibaca sebagai UTC.</summary>
public sealed class Db
{
    private readonly string _cs;

    public Db(IConfiguration config)
    {
        var cs = config.GetConnectionString("MedReminder")
                 ?? "Server=localhost;Port=3306;User ID=root;Password=;Database=medreminder";
        var b = new MySqlConnectionStringBuilder(cs)
        {
            DateTimeKind = MySqlDateTimeKind.Utc,
            AllowUserVariables = false,
            ConnectionTimeout = 5,
        };
        _cs = b.ConnectionString;
    }

    public async Task<MySqlConnection> OpenAsync(CancellationToken ct = default)
    {
        var c = new MySqlConnection(_cs);
        await c.OpenAsync(ct);
        return c;
    }
}

/// <summary>Perintah SQL singkat dengan parameter bernama (@nama).</summary>
public static class Sql
{
    public static MySqlCommand Cmd(MySqlConnection c, string sql, MySqlTransaction? tx, params (string Name, object? Value)[] ps)
    {
        var cmd = new MySqlCommand(sql, c, tx);
        foreach (var (n, v) in ps) cmd.Parameters.AddWithValue(n, v ?? DBNull.Value);
        return cmd;
    }

    public static async Task<int> Exec(MySqlConnection c, string sql, MySqlTransaction? tx, params (string, object?)[] ps)
    {
        await using var cmd = Cmd(c, sql, tx, ps);
        return await cmd.ExecuteNonQueryAsync();
    }

    public static async Task<List<T>> Query<T>(MySqlConnection c, string sql, Func<DbDataReader, T> map, MySqlTransaction? tx, params (string, object?)[] ps)
    {
        await using var cmd = Cmd(c, sql, tx, ps);
        await using var r = await cmd.ExecuteReaderAsync();
        var list = new List<T>();
        while (await r.ReadAsync()) list.Add(map(r));
        return list;
    }

    public static async Task<T?> One<T>(MySqlConnection c, string sql, Func<DbDataReader, T> map, MySqlTransaction? tx, params (string, object?)[] ps) where T : class
    {
        var list = await Query(c, sql, map, tx, ps);
        return list.Count > 0 ? list[0] : null;
    }

    // Pembaca kolom yang aman untuk tipe UNSIGNED / NULL
    public static long L(this DbDataReader r, string col) => Convert.ToInt64(r[col]);
    public static int I(this DbDataReader r, string col) => Convert.ToInt32(r[col]);
    public static int? IN(this DbDataReader r, string col) => r[col] is DBNull ? null : Convert.ToInt32(r[col]);
    public static decimal D(this DbDataReader r, string col) => Convert.ToDecimal(r[col]);
    public static string S(this DbDataReader r, string col) => Convert.ToString(r[col]) ?? "";
    public static string? SN(this DbDataReader r, string col) => r[col] is DBNull ? null : Convert.ToString(r[col]);
    public static bool B(this DbDataReader r, string col) => Convert.ToBoolean(r[col]);
    public static DateTime T(this DbDataReader r, string col) => DateTime.SpecifyKind(Convert.ToDateTime(r[col]), DateTimeKind.Utc);
    public static DateTime? TN(this DbDataReader r, string col) => r[col] is DBNull ? null : DateTime.SpecifyKind(Convert.ToDateTime(r[col]), DateTimeKind.Utc);

    /// <summary>"@id0,@id1,..." beserta parameternya, untuk WHERE ... IN (...).</summary>
    public static (string Marks, (string, object?)[] Params) InList(string prefix, IReadOnlyList<long> ids)
    {
        var ps = new (string, object?)[ids.Count];
        var marks = new string[ids.Count];
        for (var i = 0; i < ids.Count; i++) { marks[i] = $"@{prefix}{i}"; ps[i] = (marks[i], ids[i]); }
        return (string.Join(",", marks), ps);
    }
}
