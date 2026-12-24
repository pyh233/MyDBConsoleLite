using System.Data;
using System.Data.Common;
using System.Globalization;
using Microsoft.Data.Sqlite;
using MySqlConnector;
using Npgsql;
using NativeSqlite = SQLitePCL.raw;

namespace MyDBConsoleLite;

internal sealed record DbObject(string Schema, string Name, bool IsView, string Comment);
internal sealed record DbResult(DataTable Data, string Message, bool Truncated = false);

internal sealed partial class DbSession : IAsyncDisposable
{
    private readonly DbConnection connection;
    private readonly SemaphoreSlim gate = new(1, 1);
    private readonly CancellationTokenSource lifetime = new();
    private bool disposed;
    private CancellationToken activeToken;

    public Profile Profile { get; }

    private DbSession(Profile profile, DbConnection connection)
    {
        Profile = profile;
        this.connection = connection;
    }

    public static Task<DbSession> OpenAsync(Profile profile, string password, CancellationToken ct)
        => ConnectAsync(profile, password, false, ct);

    public static Task<DbSession> CreateAsync(Profile profile, CancellationToken ct)
        => ConnectAsync(profile, "", true, ct);

    private static Task<DbSession> ConnectAsync(Profile p, string password, bool create, CancellationToken ct)
        => Task.Run(async () =>
        {
            if (create)
            {
                if (p.Kind != DbKind.SQLite || p.ReadOnly || !Path.IsPathFullyQualified(p.Database))
                    throw new ArgumentException("请选择一个新的 SQLite 数据库文件。");
                // 只预留新路径，已有文件即使为空也不覆盖。
                using var file = new FileStream(p.Database, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            }

            DbConnection db = p.Kind switch
            {
                DbKind.SQLite => new SqliteConnection(new SqliteConnectionStringBuilder
                {
                    DataSource = p.Database,
                    Mode = p.Database == ":memory:" ? SqliteOpenMode.Memory :
                        p.ReadOnly ? SqliteOpenMode.ReadOnly : SqliteOpenMode.ReadWrite,
                    ForeignKeys = true, Pooling = false, DefaultTimeout = 4
                }.ConnectionString),
                DbKind.MySql => new MySqlConnection(new MySqlConnectionStringBuilder
                {
                    Server = p.Host, Port = checked((uint)p.Port), UserID = p.User, Password = password,
                    Database = p.Database, SslMode = p.Tls ? MySqlSslMode.VerifyFull : MySqlSslMode.Preferred,
                    Pooling = false, PersistSecurityInfo = false, ConnectionTimeout = 10,
                    AllowUserVariables = true, AllowZeroDateTime = true, AllowLoadLocalInfile = false
                }.ConnectionString),
                DbKind.PostgreSql => new NpgsqlConnection(new NpgsqlConnectionStringBuilder
                {
                    Host = p.Host, Port = p.Port, Username = p.User, Password = password,
                    Database = p.Database.Length == 0 ? "postgres" : p.Database,
                    SslMode = p.Tls ? SslMode.VerifyFull : SslMode.Prefer,
                    Pooling = false, PersistSecurityInfo = false, IncludeErrorDetail = false,
                    Timeout = 10, ApplicationName = "MyDBConsole Lite"
                }.ConnectionString),
                _ => throw new ArgumentException("不支持的数据库类型。")
            };

            try
            {
                await db.OpenAsync(ct);
                var session = new DbSession(p, db);
                if (create) await session.ExecuteAsync("PRAGMA user_version = 0", ct);
                if (p.ReadOnly)
                    await session.ExecuteAsync(p.Kind switch
                    {
                        DbKind.SQLite => "PRAGMA query_only = ON",
                        DbKind.MySql => "SET SESSION TRANSACTION READ ONLY",
                        _ => "SET default_transaction_read_only = on"
                    }, ct);
                if (db is SqliteConnection sqlite)
                {
                    await session.ExecuteAsync("SELECT count(*) FROM main.sqlite_schema", ct);
                    if (NativeSqlite.sqlite3_set_authorizer(sqlite.Handle!,
                            (SQLitePCL.strdelegate_authorizer)session.AuthorizeSqlite, null) != NativeSqlite.SQLITE_OK)
                        throw new InvalidOperationException("无法启用 SQLite 语句保护。");
                }
                ct.ThrowIfCancellationRequested();
                return session;
            }
            catch
            {
                await db.DisposeAsync();
                throw;
            }
        }, ct);

    public static async Task<DbSession> DemoAsync(CancellationToken ct)
    {
        var profile = new Profile { Id = Guid.Empty, Name = "本地示例", Kind = DbKind.SQLite, Database = ":memory:" };
        var db = await OpenAsync(profile, "", ct).ConfigureAwait(false);
        try
        {
            await db.QueryAsync("main", """
                CREATE TABLE customers (
                    id INTEGER PRIMARY KEY,
                    name TEXT NOT NULL,
                    city TEXT,
                    email TEXT UNIQUE
                );
                INSERT INTO customers VALUES
                    (1,'陈晨','上海','chen@example.com'), (2,'林夏','杭州','lin@example.com'),
                    (3,'肖宁','广州',NULL), (4,'李璐','深圳','li@example.com'),
                    (5,'王洋','成都','wang@example.com'), (6,'刘楠','北京',NULL);
                CREATE TABLE orders (
                    id INTEGER PRIMARY KEY,
                    order_no TEXT NOT NULL UNIQUE,
                    customer_id INTEGER NOT NULL REFERENCES customers(id),
                    status TEXT NOT NULL DEFAULT '待付款',
                    amount NUMERIC NOT NULL CHECK(amount >= 0),
                    created_at TEXT NOT NULL DEFAULT CURRENT_TIMESTAMP
                );
                CREATE INDEX idx_orders_customer ON orders(customer_id, created_at);
                WITH RECURSIVE seq(n) AS (VALUES(1) UNION ALL SELECT n+1 FROM seq WHERE n<240)
                INSERT INTO orders SELECT n, printf('SO-%05d',n), 1+(n-1)%6,
                    CASE n%5 WHEN 1 THEN '已付款' WHEN 2 THEN '配送中' WHEN 3 THEN '待付款' ELSE '已完成' END,
                    (990 + n*3879%80000)/100.0, datetime('2026-03-01 09:00:00', '+' || (n*37) || ' minutes')
                FROM seq;
                CREATE VIEW order_details AS
                    SELECT o.order_no, c.name, c.city, o.status, o.amount, o.created_at
                    FROM orders o JOIN customers c ON c.id=o.customer_id;
                """, 1, ct).ConfigureAwait(false);
            db.history.Clear();
            return db;
        }
        catch
        {
            await db.DisposeAsync();
            throw;
        }
    }

    // SqliteDataReader 在释放时仍可能准备批次中的后续语句。取消后禁止继续执行。
    private int AuthorizeSqlite(object? state, int action, string? arg1, string? arg2, string? db, string? source)
    {
        if (activeToken.IsCancellationRequested) return NativeSqlite.SQLITE_DENY;
        if (Profile.ReadOnly && (action is NativeSqlite.SQLITE_ATTACH or NativeSqlite.SQLITE_DETACH ||
            action == NativeSqlite.SQLITE_PRAGMA && arg2 != null &&
            string.Equals(arg1, "query_only", StringComparison.OrdinalIgnoreCase)))
            return NativeSqlite.SQLITE_DENY;
        return NativeSqlite.SQLITE_OK;
    }

    // Sqlite 的异步 API 会同步执行，将整个操作（包括结果转换）放到工作线程。
    private async Task<T> RunAsync<T>(Func<CancellationToken, Task<T>> action, CancellationToken ct)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, lifetime.Token);
        var token = linked.Token;
        await gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            return await Task.Run(async () =>
            {
                activeToken = token;
                using var registration = connection is SqliteConnection sqlite
                    ? token.Register(() => NativeSqlite.sqlite3_interrupt(sqlite.Handle!))
                    : default;
                try
                {
                    return await action(token);
                }
                catch (DbException) when (token.IsCancellationRequested)
                {
                    throw new OperationCanceledException(token);
                }
            }, token).ConfigureAwait(false);
        }
        finally { gate.Release(); }
    }

    public async ValueTask DisposeAsync()
    {
        await lifetime.CancelAsync().ConfigureAwait(false);
        await gate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (disposed) return;
            disposed = true;
            await Task.Run(async () => await connection.DisposeAsync()).ConfigureAwait(false);
        }
        finally { gate.Release(); }
    }

    private async Task ExecuteAsync(string sql, CancellationToken ct)
    {
        await using var cmd = connection.CreateCommand();
        cmd.CommandText = sql;
        await cmd.ExecuteNonQueryAsync(ct);
    }

    private string Quote(string name)
    {
        if (name.Length == 0 || name.Contains('\0')) throw new ArgumentException("无效的数据库对象名称。");
        string quote = Profile.Kind == DbKind.MySql ? "`" : "\"";
        return quote + name.Replace(quote, quote + quote) + quote;
    }

    public string Qualified(DbObject obj) => Quote(obj.Schema) + "." + Quote(obj.Name);

    private readonly List<HistoryItem> history = [];
    public IReadOnlyList<HistoryItem> History { get { lock (history) return history.ToArray(); } }

    public Task<List<DbResult>> QueryAsync(string schema, string sql, int limit, CancellationToken ct)
        => RunAsync(async token =>
        {
            if (string.IsNullOrWhiteSpace(sql) || sql.Contains('\0'))
                throw new ArgumentException("SQL 不能为空或包含空字符。");
            // 上一次 SQL 可能自行切换了库。PostgreSQL 事务失败后必须允许先回滚。
            if (schema.Length > 0 && Profile.Kind == DbKind.MySql)
                await ExecuteAsync("USE " + Quote(schema), token);
            if (schema.Length > 0 && Profile.Kind == DbKind.PostgreSql)
            {
                string statement = sql.TrimEnd().TrimEnd(';').Trim();
                if (!statement.Equals("ROLLBACK", StringComparison.OrdinalIgnoreCase) &&
                    !statement.Equals("ABORT", StringComparison.OrdinalIgnoreCase))
                    await ExecuteAsync("SET search_path TO " + Quote(schema), token);
            }
            var results = await ReadAsync(sql, limit, false, token);
            // Keep successful queries in this session only. Never save SQL or connection details to disk.
            if (sql.Length <= 65_536)
                lock (history)
                {
                    history.Insert(0, new HistoryItem(sql, schema, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss")));
                    if (history.Count > 100) history.RemoveAt(history.Count - 1);
                }
            return results;
        }, ct);

    public Task<DbResult> PageAsync(DbObject obj, int offset, int limit, CancellationToken ct, string filter = "")
        => RunAsync(async token =>
        {
            string sql = $"SELECT * FROM {Qualified(obj)}{SqlTools.Where(filter)} LIMIT @take OFFSET @skip";
            var results = await ReadAsync(sql, limit, true, token,
                ("@take", Math.Clamp(limit, 1, MaxRows) + 1), ("@skip", Math.Max(0, offset)));
            results[0].Data.ExtendedProperties["Source"] = obj;
            return results[0];
        }, ct);

    private const int MaxRows = 100_000;
    private const int MaxFieldLength = 1_048_576;
    private const int MaxResults = 64;

    private async Task<List<DbResult>> ReadAsync(string sql, int limit, bool page, CancellationToken ct,
        params (string Name, object Value)[] parameters)
        => await ReadAsync(sql, limit, page, ct, null, parameters);

    private async Task<List<DbResult>> ReadAsync(string sql, int limit, bool page, CancellationToken ct,
        DbTransaction? transaction, params (string Name, object Value)[] parameters)
    {
        await using var cmd = connection.CreateCommand();
        cmd.Transaction = transaction;
        cmd.CommandText = sql;
        if (connection is not SqliteConnection) cmd.CommandTimeout = 120;
        // 让 PostgreSQL 格式化任意精度数值、数组及扩展类型。
        if (cmd is NpgsqlCommand pg) pg.AllResultTypesAreUnknown = true;
        foreach (var (name, value) in parameters)
        {
            var parameter = cmd.CreateParameter();
            parameter.ParameterName = name;
            if (transaction != null && parameter is NpgsqlParameter pgParam)
                pgParam.NpgsqlDbType = NpgsqlTypes.NpgsqlDbType.Unknown;
            parameter.Value = value;
            cmd.Parameters.Add(parameter);
        }

        int remaining = 32 * 1024 * 1024;
        limit = Math.Clamp(limit, 1, MaxRows);
        var results = new List<DbResult>();
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        do
        {
            ct.ThrowIfCancellationRequested();
            if (reader.FieldCount == 0) continue;
            if (results.Count >= MaxResults)
            {
                results[^1] = results[^1] with { Truncated = true, Message = $"只显示前 {MaxResults} 个结果集" };
                continue;
            }

            var table = new DataTable { Locale = CultureInfo.InvariantCulture };
            var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < reader.FieldCount; i++)
            {
                var name = reader.GetName(i);
                if (string.IsNullOrEmpty(name)) name = $"列{i+1}";
                var unique = name;
                for (int n = 2; !used.Add(unique); n++) unique = $"{name} ({n})";
                var col = table.Columns.Add(unique, typeof(string));
                col.ExtendedProperties["Type"] = reader.GetDataTypeName(i);
            }

            bool more = false, largeField = false;
            while (await reader.ReadAsync(ct))
            {
                ct.ThrowIfCancellationRequested();
                if (table.Rows.Count >= limit || !page && remaining <= 0) { more = true; break; }
                var values = new object[table.Columns.Count];
                // 分页按固定偏移读取，保留整页行号；超大字段用占位符，避免翻页跳过记录。
                int rowBudget = page ? remaining / (limit - table.Rows.Count) : remaining;
                remaining -= 64;
                for (int i = 0; i < values.Length; i++)
                {
                    if (reader.IsDBNull(i)) { values[i] = DBNull.Value; remaining -= 8; continue; }
                    if (reader.GetFieldType(i) == typeof(byte[]))
                        table.Columns[i].ExtendedProperties["Binary"] = true;
                    var text = FieldText(reader, i, ref largeField);
                    if (!page && text.Length * 2 > remaining) { remaining = 0; more = true; break; }
                    if (page && text.Length > 128 && text.Length * 2 > rowBudget)
                    {
                        text = $"⟨{text.Length:N0} 字符⟩";
                        largeField = true;
                    }
                    values[i] = text;
                    rowBudget -= 32 + text.Length * 2;
                    remaining -= 32 + text.Length * 2;
                }
                if (more) break;
                if (page && remaining < 0)
                    throw new InvalidOperationException("当前页超过 32 MB，请减少每页记录数或用 SQL 选择部分字段。");
                table.Rows.Add(values);
            }
            string message = page ? "" : $"{table.Rows.Count:N0} 行";
            if (!page && more) message += remaining <= 0 ? "，结果达到 32 MB 显示上限" : "，还有更多记录";
            if (largeField) table.ExtendedProperties["Omitted"] = true;
            if (largeField) message += page ? "过大字段已省略" : "，过大字段已省略";
            results.Add(new DbResult(table, message, more || (!page && largeField)));
        } while (await reader.NextResultAsync(ct));

        if (results.Count == 0)
            results.Add(new DbResult(new DataTable(), reader.RecordsAffected >= 0
                ? $"影响 {reader.RecordsAffected:N0} 行" : "执行成功"));
        return results;
    }

    private static string FieldText(DbDataReader reader, int i, ref bool largeField)
    {
        long bytes = 0;
        if (reader is SqliteDataReader sqlite && sqlite.Handle is { } statement)
        {
            int type = NativeSqlite.sqlite3_column_type(statement, i);
            if (type is NativeSqlite.SQLITE_BLOB or NativeSqlite.SQLITE_TEXT)
                bytes = NativeSqlite.sqlite3_column_bytes(statement, i);
        }
        else if (reader.GetFieldType(i) == typeof(byte[]))
            bytes = reader.GetBytes(i, 0, null, 0, 0);
        if (bytes > MaxFieldLength)
        {
            largeField = true;
            return $"⟨{bytes:N0} 字节⟩";
        }
        string text = reader.GetValue(i) switch
        {
            bool value => value ? "1" : "0",
            byte[] data => "0x" + Convert.ToHexString(data),
            DateTime date => date.ToString("yyyy-MM-dd HH:mm:ss.FFFFFFF", CultureInfo.InvariantCulture),
            MySqlDateTime date when date.IsValidDateTime =>
                date.GetDateTime().ToString("yyyy-MM-dd HH:mm:ss.FFFFFFF", CultureInfo.InvariantCulture),
            MySqlDateTime date => date.ToString(),
            var value => Convert.ToString(value, CultureInfo.InvariantCulture) ?? ""
        };
        if (text.Length <= MaxFieldLength) return text;
        largeField = true;
        return $"⟨{text.Length:N0} 字符⟩";
    }
}
