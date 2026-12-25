using System.Data;
using System.Data.Common;
using System.Data.Odbc;
using System.Globalization;
using System.Text;
using Microsoft.Data.Sqlite;
using MySqlConnector;
using Npgsql;
using NativeSqlite = SQLitePCL.raw;

namespace MyDBConsoleLite;

internal sealed record DbObject(string Schema, string Name, bool IsView, string Comment);
internal enum SqliteStorage : byte { Text, Integer, Real, Blob }
internal sealed record DbResult(DataTable Data, string Message, bool Truncated = false);

internal sealed partial class DbSession : IAsyncDisposable
{
    private readonly DbConnection connection;
    // A page can outlive its connection. Keep a small identity token, not the session.
    private readonly object pageOwner = new();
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
                DbKind.SqlServer => SqlServer.Connect(p, password),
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
                if (p.ReadOnly && p.Kind != DbKind.SqlServer)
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
            catch (Exception e)
            {
                await db.DisposeAsync();
                ct.ThrowIfCancellationRequested();
                if (p.Kind == DbKind.SqlServer && SqlServer.MissingDriver(e))
                    throw new InvalidOperationException(SqlServer.MissingDriverMessage, e);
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
                    if (connection is OdbcConnection odbc)
                    {
                        if (odbc.State != ConnectionState.Open)
                            throw new InvalidOperationException("SQL Server 连接已断开，请重新连接。");
                        // An explicit USE in a previous batch must not redirect future tabs or metadata.
                        string catalog = SqlServer.Database(Profile);
                        if (!string.Equals(odbc.Database, catalog, StringComparison.Ordinal))
                        {
                            odbc.ChangeDatabase(catalog);
                            if (!string.Equals(odbc.Database, catalog, StringComparison.Ordinal))
                                throw new InvalidOperationException("无法恢复目标数据库，请使用服务器所示的准确库名重新连接。");
                        }
                    }
                    token.ThrowIfCancellationRequested();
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
            lock (history) history.Clear();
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

    private string Quote(string name) => Transfer.Identifier(Profile.Kind, name);

    public string Qualified(DbObject obj) => Quote(obj.Schema) + "." + Quote(obj.Name);

    private readonly List<HistoryItem> history = [];
    private const int MaxHistoryChars = 512 * 1024;
    public IReadOnlyList<HistoryItem> History { get { lock (history) return history.ToArray(); } }

    public Task<List<DbResult>> QueryAsync(string schema, string sql, int limit, CancellationToken ct)
        => RunAsync(async token =>
        {
            if (string.IsNullOrWhiteSpace(sql) || sql.Contains('\0'))
                throw new ArgumentException("SQL 不能为空或包含空字符。");
            if (Profile.Kind == DbKind.SqlServer && Profile.ReadOnly && !SqlServer.IsQuery(sql))
                throw new InvalidOperationException("SQL Server 只读模式仅允许单条可识别的 SELECT 查询。");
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
                    int chars = 0;
                    for (int i = 0; i < history.Count; i++)
                    {
                        chars += history[i].Sql.Length;
                        if (i < 100 && chars <= MaxHistoryChars) continue;
                        history.RemoveRange(i, history.Count - i);
                        break;
                    }
                }
            return results;
        }, ct);

    public Task<DbResult> PageAsync(DbObject obj, int offset, int limit, CancellationToken ct, string filter = "")
        => RunAsync(async token =>
        {
            string query = $"SELECT * FROM {Qualified(obj)}{SqlTools.Where(filter, Profile.Kind)}";
            int take = Math.Clamp(limit, 1, MaxRows) + 1, skip = Math.Max(0, offset);
            List<DbResult> results;
            if (Profile.Kind == DbKind.SqlServer)
            {
                if (!SqlServer.IsQuery(query)) throw new ArgumentException("请简化 SQL Server 筛选条件。");
                var key = (await ReadAsync(SqlServer.PageKey, 64, false, token,
                    ("@schema", obj.Schema), ("@name", obj.Name)))[0];
                string order = key.Data.Rows.Count == 0 || key.Truncated ? "(SELECT NULL)" :
                    string.Join(", ", key.Data.AsEnumerable().Select(r => Quote((string)r[0])));
                results = await ReadAsync($"{query} ORDER BY {order} OFFSET ? ROWS FETCH NEXT ? ROWS ONLY",
                    limit, true, token, ("@skip", skip), ("@take", take));
            }
            else
                results = await ReadAsync(query + " LIMIT @take OFFSET @skip", limit, true, token,
                    ("@take", take), ("@skip", skip));
            results[0].Data.ExtendedProperties["Source"] = obj;
            results[0].Data.ExtendedProperties["PageOwner"] = pageOwner;
            return results[0];
        }, ct);

    private const int MaxRows = 100_000;
    private const int MaxFieldLength = 1_048_576;
    private const int MaxResults = 64;

    // A partial page cannot be exported. A complete row on that page can still be
    // checked against its current database value before an update or deletion.
    private sealed record PartialRows(DataTable Source, HashSet<DataRow> Rows);
    public static bool RowOmitted(DataRow row) => row.Table.ExtendedProperties["Omitted"] is true &&
        (row.Table.ExtendedProperties["PartialRows"] is not PartialRows partial ||
         partial.Source != row.Table || partial.Rows.Contains(row));

    // The grid displays strings, but SQLite distinguishes 1, '1', and X'31'.
    // Two bits per row, allocated only for columns containing non-text values.
    // NULL is already represented by DBNull.
    private static void MarkStorage(DataColumn column, int index, SqliteStorage kind, ref int remaining)
    {
        int slot = index >> 2;
        var properties = column.ExtendedProperties;
        var map = properties["SqliteStorage"] as byte[] ?? [];
        if (slot >= map.Length)
        {
            int capacity = Math.Max(16, (slot + 1) * 2);
            remaining -= capacity - map.Length;
            Array.Resize(ref map, capacity);
            properties["SqliteStorage"] = map;
        }
        map[slot] |= (byte)((byte)kind << ((index & 3) * 2));
    }

    internal static SqliteStorage StorageAt(DataColumn column, int index)
    {
        // Drivers without per-cell storage metadata mark the entire column instead.
        if (column.ExtendedProperties["SqliteStorage"] is not byte[] map)
            return column.ExtendedProperties["Binary"] is true ? SqliteStorage.Blob : SqliteStorage.Text;
        return index >= 0 && (index >> 2) < map.Length
            ? (SqliteStorage)((map[index >> 2] >> ((index & 3) * 2)) & 3)
            : SqliteStorage.Text;
    }

    internal static bool BinaryCell(DataColumn column, int rowIndex)
        => StorageAt(column, rowIndex) == SqliteStorage.Blob;

    internal static object SqliteValue(SqliteStorage storage, string text) => storage switch
    {
        SqliteStorage.Integer => long.Parse(text, CultureInfo.InvariantCulture),
        SqliteStorage.Real => double.Parse(text, CultureInfo.InvariantCulture),
        _ => text
    };

    private static DataTable? ReadColumns(DbDataReader reader, ref int remaining, CancellationToken ct)
    {
        // Include the column object, storage, label and metadata even for empty results.
        if (reader.FieldCount > remaining / ResultMemory.ColumnCost) return null;
        var table = new DataTable { Locale = CultureInfo.InvariantCulture };
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var next = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < reader.FieldCount; i++)
        {
            ct.ThrowIfCancellationRequested();
            string name = reader.GetName(i);
            if (string.IsNullOrEmpty(name)) name = $"列{i + 1}";
            string unique = name;
            if (!used.Add(unique))
            {
                int suffix = next.GetValueOrDefault(name, 2);
                do { unique = $"{name} ({suffix++})"; } while (!used.Add(unique));
                next[name] = suffix;
            }
            string type = reader.GetDataTypeName(i);
            long cost = ResultMemory.ColumnCost + 2L * (unique.Length + (long)type.Length);
            if (cost > remaining) return null;
            remaining -= (int)cost;
            var col = table.Columns.Add(unique, typeof(string));
            col.ExtendedProperties["Type"] = type;
        }
        return table;
    }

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

        int remaining = ResultMemory.ReadBudget;
        bool exhausted = false;
        limit = Math.Clamp(limit, 1, MaxRows);
        var results = new List<DbResult>();
        // ODBC runs synchronously on the session worker. Keep Cancel active during fetch as well.
        using var cancellation = cmd is OdbcCommand odbc ? ct.Register(() =>
        {
            try { odbc.Cancel(); }
            catch (Exception e) when (e is OdbcException or InvalidOperationException) { }
        }) : default;
        ct.ThrowIfCancellationRequested();
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        do
        {
            ct.ThrowIfCancellationRequested();
            if (reader.FieldCount == 0 || exhausted) continue;
            if (results.Count >= MaxResults)
            {
                results[^1] = results[^1] with { Truncated = true, Message = $"只显示前 {MaxResults} 个结果集" };
                continue;
            }

            int before = remaining;
            var table = ReadColumns(reader, ref remaining, ct);
            if (table == null)
            {
                const string notice = "结果总量达到 32 MB 显示上限，后续结果集已省略。";
                if (page) throw new InvalidOperationException(notice);
                results.Add(new DbResult(new DataTable(), notice, true));
                exhausted = true;
                continue;
            }

            bool more = false;
            HashSet<DataRow>? incomplete = null;
            while (await reader.ReadAsync(ct))
            {
                ct.ThrowIfCancellationRequested();
                if (table.Rows.Count >= limit || !page && remaining <= 0) { more = true; break; }
                var values = new object[table.Columns.Count];
                // 分页按固定偏移读取，保留整页行号；超大字段用占位符，避免翻页跳过记录。
                int rowBudget = page ? remaining / (limit - table.Rows.Count) : remaining;
                remaining -= ResultMemory.RowCost;
                bool partial = false;
                for (int i = 0; i < values.Length; i++)
                {
                    if (reader.IsDBNull(i)) { values[i] = DBNull.Value; remaining -= ResultMemory.NullCost; continue; }
                    Type type = reader.GetFieldType(i);
                    if (type == typeof(byte[])) table.Columns[i].ExtendedProperties["Binary"] = true;
                    if (reader is SqliteDataReader && type != typeof(string))
                    {
                        var storage = type == typeof(long) ? SqliteStorage.Integer :
                            type == typeof(double) ? SqliteStorage.Real : SqliteStorage.Blob;
                        MarkStorage(table.Columns[i], table.Rows.Count, storage, ref remaining);
                    }
                    int maxChars = page ? Math.Clamp(rowBudget / 2, 128, MaxFieldLength) : MaxFieldLength;
                    var text = FieldText(reader, i, maxChars, ref partial);
                    if (!page && text.Length * 2 > remaining) { remaining = 0; more = true; break; }
                    values[i] = text;
                    rowBudget -= ResultMemory.TextCost + text.Length * 2;
                    remaining -= ResultMemory.TextCost + text.Length * 2;
                }
                if (more) break;
                if (page && remaining < 0)
                    throw new InvalidOperationException("当前页超过 32 MB，请减少每页记录数或用 SQL 选择部分字段。");
                var row = table.Rows.Add(values);
                if (partial) (incomplete ??= []).Add(row);
            }
            string message = page ? "" : $"{table.Rows.Count:N0} 行";
            if (!page && more) message += remaining <= 0 ? "，结果达到 32 MB 显示上限" : "，还有更多记录";
            if (incomplete != null)
            {
                table.ExtendedProperties["Omitted"] = true;
                table.ExtendedProperties["PartialRows"] = new PartialRows(table, incomplete);
                message += (page ? "" : "，") + $"{incomplete.Count} 行含已省略的过大字段";
            }
            ResultMemory.SetEstimate(table, before - remaining);
            results.Add(new DbResult(table, message, more || (!page && incomplete != null)));
        } while (await reader.NextResultAsync(ct));

        if (results.Count == 0)
            results.Add(new DbResult(new DataTable(), reader.RecordsAffected >= 0
                ? $"影响 {reader.RecordsAffected:N0} 行" : "执行成功"));
        return results;
    }

    private static string FieldText(DbDataReader reader, int i, int maxChars, ref bool largeField)
    {
        long bytes = 0;
        bool binary = false;
        if (reader is SqliteDataReader sqlite && sqlite.Handle is { } statement)
        {
            int type = NativeSqlite.sqlite3_column_type(statement, i);
            if (type is NativeSqlite.SQLITE_BLOB or NativeSqlite.SQLITE_TEXT)
                bytes = NativeSqlite.sqlite3_column_bytes(statement, i);
            binary = type == NativeSqlite.SQLITE_BLOB;
            if (type == NativeSqlite.SQLITE_TEXT && bytes > maxChars && bytes <= MaxFieldLength)
            {
                // Count the UTF-8 payload before allocating a string that cannot fit on this page.
                var payload = NativeSqlite.sqlite3_column_blob(statement, i);
                if (Encoding.UTF8.GetCharCount(payload) <= maxChars) return Encoding.UTF8.GetString(payload);
                largeField = true;
                return $"⟨{bytes:N0} 字节⟩";
            }
        }
        else if (reader.GetFieldType(i) == typeof(byte[]))
        {
            binary = true;
            bytes = reader.GetBytes(i, 0, null, 0, 0);
        }
        if (bytes > MaxFieldLength || binary && bytes * 2 + 2 > maxChars)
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
        if (text.Length <= maxChars) return text;
        largeField = true;
        return $"⟨{text.Length:N0} 字符⟩";
    }
}
