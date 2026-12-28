using Npgsql;

namespace Nabard.Data;

/// <summary>Short forms for plain SQL. Values always travel as parameters ($1, $2, ...), never inside the text.</summary>
public static class Db
{
    /// <summary>PostgreSQL allows 100 connections in all, so one host never opens more than 30; the rest wait their turn.</summary>
    public static NpgsqlDataSource Open(string connection)
    {
        var b = new NpgsqlConnectionStringBuilder(connection);
        if (!b.ContainsKey("Maximum Pool Size") || b.MaxPoolSize == 100) b.MaxPoolSize = 30;
        return NpgsqlDataSource.Create(b);
    }

    public static async Task<List<T>> Rows<T>(this NpgsqlConnection c, string sql, Func<NpgsqlDataReader, T> read, params object?[] values)
    {
        await using var cmd = Command(c, sql, values);
        await using var r = await cmd.ExecuteReaderAsync();
        var list = new List<T>();
        while (await r.ReadAsync()) list.Add(read(r));
        return list;
    }

    public static async Task<T?> One<T>(this NpgsqlConnection c, string sql, Func<NpgsqlDataReader, T> read, params object?[] values) where T : class =>
        (await c.Rows(sql, read, values)).FirstOrDefault();

    public static async Task<int> Run(this NpgsqlConnection c, string sql, params object?[] values)
    {
        await using var cmd = Command(c, sql, values);
        return await cmd.ExecuteNonQueryAsync();
    }

    public static T? Maybe<T>(this NpgsqlDataReader r, int i) => r.IsDBNull(i) ? default : r.GetFieldValue<T>(i);

    /// <summary>All or nothing. The work throws: nothing is kept. Two players in each other's way: tried again.</summary>
    public static async Task<T> InTransaction<T>(this NpgsqlDataSource db, Func<NpgsqlConnection, Task<T>> work)
    {
        for (var attempt = 1; ; attempt++)
        {
            await using var c = await db.OpenConnectionAsync();
            await using var tx = await c.BeginTransactionAsync();
            try
            {
                var result = await work(c);
                await tx.CommitAsync();
                return result;
            }
            catch (PostgresException e) when (e.SqlState is PostgresErrorCodes.DeadlockDetected or PostgresErrorCodes.SerializationFailure && attempt < 4)
            {
                await tx.RollbackAsync();
                await Task.Delay(Random.Shared.Next(10, 40) * attempt);
            }
        }
    }

    private static NpgsqlCommand Command(NpgsqlConnection c, string sql, object?[] values)
    {
        var cmd = new NpgsqlCommand(sql, c);
        foreach (var v in values) cmd.Parameters.Add(new NpgsqlParameter { Value = v ?? DBNull.Value });
        return cmd;
    }
}
