using System.Data;
using System.Data.Common;
using Microsoft.Data.Sqlite;
using Npgsql;

namespace MyDBConsoleLite;

internal sealed partial class DbSession
{
    public Task ChangeAsync(DbObject obj, DataRow? original, Dictionary<string, string?>? values, CancellationToken ct)
    {
        var names = values?.Keys.ToArray();
        var data = values == null ? null : new List<string?[]> { values.Values.ToArray() };
        return WriteRowsAsync(obj, original, names, data, ct);
    }

    public async Task<int> ImportAsync(DbObject obj, Stream input, CancellationToken ct)
    {
        EnsureWritable(obj);
        var rows = await Task.Run(() => Transfer.ReadCsvAsync(input, ct), ct).ConfigureAwait(false);
        string[] names = rows[0].Select(n => n ?? "").ToArray();
        rows.RemoveAt(0);
        return await WriteRowsAsync(obj, null, names, rows, ct).ConfigureAwait(false);
    }

    private void EnsureWritable(DbObject obj)
    {
        CheckCatalog(obj.Schema);
        if (Profile.Kind == DbKind.SqlServer)
            throw new NotSupportedException("SQL Server 暂不支持表格编辑和 CSV 导入，请在查询页手动检查和运行 SQL。");
        if (Profile.ReadOnly || obj.IsView) throw new InvalidOperationException("只读连接和视图不能修改数据。");
    }

    private Task<int> WriteRowsAsync(DbObject obj, DataRow? original, string[]? names, List<string?[]>? rows, CancellationToken ct)
        => RunAsync(async token =>
        {
            EnsureWritable(obj);
            if (original != null && (!ReferenceEquals(original.Table.ExtendedProperties["PageOwner"], pageOwner) ||
                !obj.Equals(original.Table.ExtendedProperties["Source"]) ||
                RowOmitted(original)))
                throw new InvalidOperationException("请刷新并选择当前连接同一张表中未省略字段的记录。");
            if (original == null && names == null || names is { Length: 0 } ||
                names != null && (names.Any(string.IsNullOrEmpty) || names.Distinct().Count() != names.Length))
                throw new ArgumentException("请提供非空且不重复的字段名和至少一个值。");
            if (connection is SqliteConnection)
                return await WriteTransactionAsync(obj, original, names, rows, token);

            // Never commit a transaction opened manually in a query tab. Clone through the
            // provider so saved passwords are not needed in the UI or in connection strings.
            await using var writer = (DbConnection)((ICloneable)connection).Clone();
            await writer.OpenAsync(token);
            var isolated = new DbSession(Profile, writer);
            return await isolated.WriteTransactionAsync(obj, original, names, rows, token);
        }, ct);

    private async Task<int> WriteTransactionAsync(DbObject obj, DataRow? original,
        string[]? names, List<string?[]>? rows, CancellationToken ct)
    {
        var location = new (string, object)[] { ("@schema", obj.Schema), ("@name", obj.Name) };
        if (Profile.Kind == DbKind.MySql)
        {
            const string engines = """
                SELECT e.TRANSACTIONS FROM information_schema.tables t
                JOIN information_schema.engines e ON t.ENGINE = e.ENGINE
                WHERE t.TABLE_SCHEMA=@schema AND t.TABLE_NAME=@name
                """;
            var check = (await ReadAsync(engines, 1, false, ct, location))[0].Data;
            if (check.Rows.Count != 1 || check.Rows[0][0] is not "YES")
                throw new InvalidOperationException("记录编辑和导入需要支持事务的 MySQL 存储引擎。");
        }

        await using var tx = await connection.BeginTransactionAsync(ct);
        try
        {
            // Read the authoritative primary key, never a key from the UI or CSV.
            var columns = (await ReadAsync(ColumnsSql(), 5000, false, ct, tx, location))[0];
            if (columns.Truncated) throw new InvalidOperationException("字段信息不完整，请使用 SQL 编辑器。");
            var fields = DesignField.From(columns.Data);
            var byName = fields.ToDictionary(f => f.Name);
            var target = Qualified(obj);
            var keys = fields.Where(f => f.Primary).ToArray();
            await using var command = connection.CreateCommand();
            command.Transaction = tx;
            void Bind(string name, object value)
            {
                var p = command.CreateParameter();
                p.ParameterName = name;
                if (p is NpgsqlParameter pg) pg.NpgsqlDbType = NpgsqlTypes.NpgsqlDbType.Unknown;
                p.Value = value;
                command.Parameters.Add(p);
            }

            string condition = "";
            if (original != null)
            {
                if (keys.Length == 0) throw new InvalidOperationException("没有主键，无法安全定位单条记录。");
                int index = original.Table.Rows.IndexOf(original);
                if (index < 0) throw new InvalidOperationException("请选择当前表中的记录。");
                var args = new List<(string, object)>();
                var parts = new List<string>();
                foreach (var key in keys)
                {
                    if (original.Table.Columns[key.Name] is not { } column || original.IsNull(column) ||
                        (Profile.Kind == DbKind.SQLite ? StorageAt(column, index) == SqliteStorage.Blob :
                            column.ExtendedProperties["Binary"] is true))
                        throw new InvalidOperationException("无法安全读取完整主键。");
                    object value = Profile.Kind == DbKind.SQLite
                        ? SqliteValue(StorageAt(column, index), (string)original[column]) : original[column];
                    string parameter = $"@pk{args.Count}";
                    parts.Add($"{Quote(key.Name)}={parameter}");
                    args.Add((parameter, value));
                    Bind(parameter, value);
                }
                condition = " WHERE " + string.Join(" AND ", parts);
                string locked = Profile.Kind == DbKind.SQLite ? "" : " FOR UPDATE";
                var result = (await ReadAsync($"SELECT * FROM {target}{condition} LIMIT 2{locked}",
                    2, false, ct, tx, args.ToArray()))[0];
                if (result.Truncated || result.Data.Rows.Count != 1 ||
                    !result.Data.Columns.Cast<DataColumn>().Select(c => c.ColumnName)
                        .SequenceEqual(original.Table.Columns.Cast<DataColumn>().Select(c => c.ColumnName)) ||
                    !result.Data.Rows[0].ItemArray.SequenceEqual(original.ItemArray) ||
                    Profile.Kind == DbKind.SQLite && result.Data.Columns.Cast<DataColumn>().Any(c =>
                        StorageAt(c, 0) != StorageAt(original.Table.Columns[c.Ordinal], index)))
                    throw new InvalidOperationException("这条记录已更改或无法唯一定位，请刷新再操作。");
            }

            if (names == null) command.CommandText = $"DELETE FROM {target}{condition}";
            else
            {
                foreach (var name in names)
                {
                    if (!byName.TryGetValue(name, out var field)) throw new ArgumentException($"字段「{name}」不存在。");
                    if (field.Generated || original != null && (field.Auto || field.Primary))
                        throw new ArgumentException($"不能修改字段「{name}」。");
                    if (field.Type.Split('(')[0].ToUpperInvariant() is "BLOB" or "TINYBLOB" or "LONGBLOB" or "MEDIUMBLOB" or "BINARY" or "VARBINARY")
                        throw new ArgumentException($"二进制字段「{name}」请通过 SQL 编辑器写入。");
                }
                var placeholders = names.Select((_, i) => $"@value{i}").ToArray();
                foreach (string placeholder in placeholders) Bind(placeholder, DBNull.Value);
                command.CommandText = original == null
                    ? $"INSERT INTO {target} ({string.Join(", ", names.Select(Quote))}) VALUES ({string.Join(", ", placeholders)})"
                    : $"UPDATE {target} SET " + string.Join(", ", names.Select((name, i) =>
                        $"{Quote(name)}={placeholders[i]}")) + condition;
            }

            int count = rows?.Count ?? 1;
            for (int i = 0; i < count; i++)
            {
                ct.ThrowIfCancellationRequested();
                if (rows != null && names != null)
                    for (int j = 0; j < names.Length; j++)
                    {
                        string? value = rows[i][j];
                        if (value == null && !byName[names[j]].Nullable && !byName[names[j]].Auto)
                            throw new ArgumentException($"第 {i + 1} 条记录的「{names[j]}」不允许 NULL。");
                        command.Parameters[$"@value{j}"].Value = (object?)value ?? DBNull.Value;
                    }
                try
                {
                    if (await command.ExecuteNonQueryAsync(ct) != 1)
                        throw new InvalidOperationException("影响的行数不符合预期，已取消写入。");
                }
                catch (DbException e) when (count > 1 && !ct.IsCancellationRequested)
                {
                    throw new InvalidOperationException($"第 {i + 1} 条记录导入失败。{e.Message}", e);
                }
            }
            ct.ThrowIfCancellationRequested();
            await tx.CommitAsync(CancellationToken.None);
            return count;
        }
        catch
        {
            // SQLite authorizer must allow ROLLBACK even after the user pressed Stop.
            activeToken = default;
            await tx.RollbackAsync(CancellationToken.None);
            throw;
        }
    }
}
