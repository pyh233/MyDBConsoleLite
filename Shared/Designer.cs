using System.Data;
using System.Text.RegularExpressions;

namespace MyDBConsoleLite;

internal sealed class DesignField
{
    public string? OriginalName { get; init; }
    public string Name { get; set; } = "";
    public string Type { get; set; } = "VARCHAR(255)";
    public bool Nullable { get; set; } = true;
    public bool Primary { get; set; }
    public bool Auto { get; set; }
    public bool Unique { get; set; }
    public bool Generated { get; init; }
    public string? DefaultValue { get; set; }
    public string Comment { get; set; } = "";

    internal DesignField Copy() => (DesignField)MemberwiseClone();

    internal static List<DesignField> From(DataTable columns)
    {
        if (columns.Rows.Count == 0) throw new InvalidOperationException("未找到字段，请刷新对象列表。");
        return columns.AsEnumerable().Select(row =>
        {
            string extra = $"{row[6]}".ToUpperInvariant();
            return new DesignField
            {
                Name = (string)row[0], OriginalName = (string)row[0], Type = $"{row[1]}",
                Comment = $"{row[2]}", Primary = $"{row[3]}" is "是" or "PRI", Unique = row[3] is "UNI",
                Nullable = $"{row[4]}" is "是" or "YES", DefaultValue = row[5] as string,
                Auto = extra.Contains("AUTO_INCREMENT") || extra == "IDENTITY",
                Generated = extra.Contains("VIRTUAL") || extra.Contains("STORED") || extra == "GENERATED"
            };
        }).ToList();
    }
}

internal sealed partial class DbSession
{
    public async Task<List<DesignField>> FieldsAsync(DbObject obj, CancellationToken ct)
        => DesignField.From(await ColumnsAsync(obj, ct).ConfigureAwait(false));

    public async Task<Designer> DesignerAsync(string schema, DbObject? table, CancellationToken ct)
    {
        CheckCatalog(schema);
        if (table?.IsView == true || table != null && schema != table.Schema)
            throw new ArgumentException("请选择当前数据库中的表。");
        if (schema.Length == 0) throw new ArgumentException("请先选择数据库。");
        var fields = table == null ? new List<DesignField>() : await FieldsAsync(table, ct).ConfigureAwait(false);
        var options = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        string[] engines = [];
        string ddl = "";
        if (Profile.Kind == DbKind.MySql)
        {
            var supported = await CatalogAsync("SHOW ENGINES", ct).ConfigureAwait(false);
            engines = supported.AsEnumerable().Where(r => r[1] is "YES" or "DEFAULT" &&
                !string.Equals($"{r[0]}", "PERFORMANCE_SCHEMA", StringComparison.OrdinalIgnoreCase))
                .Select(r => (string)r[0]).Order().ToArray();
            var collations = await CatalogAsync("SHOW COLLATION", ct).ConfigureAwait(false);
            foreach (DataRow row in collations.Rows)
            {
                if (row[0] is not string name || row[1] is not string charset || charset.Length == 0) continue;
                if (!options.TryGetValue(charset, out var values)) options[charset] = values = [];
                values.Add(name);
            }
            if (table != null) ddl = await DdlAsync(table, ct).ConfigureAwait(false);
        }
        return new Designer(Profile.Kind, schema, table, fields, engines, options, ddl);
    }
}

internal sealed class Designer
{
    private readonly DbKind kind;
    private readonly string schema;
    private readonly DbObject? table;
    private readonly Dictionary<string, DesignField> originals;
    private readonly Dictionary<string, List<string>> options;
    private readonly string ddl;

    public string Name { get; set; }
    public string Comment { get; set; }
    public List<DesignField> Fields { get; }
    public string Engine { get; set; } = "";
    public string Charset { get; set; } = "";
    public string Collation { get; set; } = "";
    public string[] Engines { get; }
    public string[] Charsets => options.Keys.OrderBy(c => c == "utf8mb4" ? 0 : 1).ThenBy(c => c).ToArray();
    public string[] Collations(string charset) => options.TryGetValue(charset, out var values)
        ? values.Order().ToArray() : [];

    internal Designer(DbKind kind, string schema, DbObject? table, List<DesignField> fields,
        string[] engines, Dictionary<string, List<string>> options, string ddl)
    {
        this.kind = kind;
        this.schema = schema;
        this.table = table;
        this.options = options;
        this.ddl = ddl;
        Engines = engines;
        Name = table?.Name ?? "";
        Comment = table?.Comment ?? "";
        originals = fields.ToDictionary(f => f.Name, f => f.Copy());
        Fields = fields;
        if (table == null)
            Fields.Add(new DesignField { Name = "id", Type = kind == DbKind.SQLite ? "INTEGER" : "BIGINT",
                Nullable = false, Primary = true, Auto = true });
    }

    private string Id(string name) => Transfer.Identifier(kind, name);

    private string Literal(string value)
    {
        if (value.Contains('\0') || kind == DbKind.MySql && value.Contains('\\'))
            throw new ArgumentException("默认值或注释含空字符或反斜杠，请在 SQL 编辑器中按会话模式转义。");
        return Transfer.Literal(kind, value);
    }

    private static string CheckedType(string type)
    {
        type = type.Trim();
        const string pattern = @"\A(?:[A-Z][A-Z0-9_]*|DOUBLE +PRECISION|CHARACTER +VARYING)(?: *\( *\d+ *(?:, *\d+ *)?\))?(?: +(?:UNSIGNED|SIGNED|WITH(?:OUT)? +TIME +ZONE))?(?: +ZEROFILL)?(?:\[\])*\z";
        if (type.Length > 120 || !Regex.IsMatch(type, pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant))
            throw new ArgumentException("请填写有效的类型，例如 VARCHAR(255) 或 DECIMAL(12,2)。");
        return type;
    }

    private string NewColumn(DesignField field)
    {
        string type = CheckedType(field.Type);
        string definition = Id(field.Name) + " " + type;
        if (table != null && (field.Primary || field.Auto))
            throw new ArgumentException("已有表的主键或自增规则请在 SQL 编辑器中更改。");
        if (field.Auto)
        {
            if (!field.Primary || Fields.First(f => f.Primary) != field || field.DefaultValue != null ||
                !Regex.IsMatch(type, @"\A(?:TINYINT|SMALLINT|MEDIUMINT|INT|INTEGER|BIGINT)(?:\(\d+\))?(?: UNSIGNED)?\z", RegexOptions.IgnoreCase))
                throw new ArgumentException("自增字段须为第一个整数主键，且不能设置默认值。");
            definition += kind switch
            {
                DbKind.PostgreSql => " GENERATED BY DEFAULT AS IDENTITY",
                DbKind.SQLite when type.Equals("INTEGER", StringComparison.OrdinalIgnoreCase) && Fields.Count(f => f.Primary) == 1 =>
                    " PRIMARY KEY AUTOINCREMENT",
                DbKind.SQLite => throw new ArgumentException("SQLite 自增字段必须是单列 INTEGER 主键。"),
                _ => " AUTO_INCREMENT"
            };
        }
        if (!field.Nullable || field.Primary) definition += " NOT NULL";
        if (field.Unique && !field.Primary)
        {
            if (kind == DbKind.SQLite && table != null)
                throw new ArgumentException("请为已有 SQLite 表单独创建唯一索引。");
            definition += " UNIQUE";
        }
        if (field.DefaultValue != null) definition += " DEFAULT " + Literal(field.DefaultValue);
        if (kind == DbKind.MySql && field.Comment.Length > 0) definition += " COMMENT " + Literal(field.Comment);
        return definition;
    }

    private string TableOptions()
    {
        if (kind != DbKind.MySql) return "";
        static string Option(string clause, string value, string[] choices)
        {
            if (value.Length == 0) return "";
            if (!choices.Contains(value) || !Regex.IsMatch(value, @"\A[a-zA-Z0-9_]+\z"))
                throw new ArgumentException("请选择服务器支持的引擎、字符集与匹配的排序规则。");
            return clause + value;
        }
        var result = Option(" ENGINE=", Engine, Engines)
            + Option(" DEFAULT CHARSET=", Charset, Charsets)
            + Option(" COLLATE=", Collation, Collations(Charset));
        if (Comment != (table?.Comment ?? "")) result += " COMMENT=" + Literal(Comment);
        return result;
    }

    // MySQL CHANGE replaces the whole definition. Carry the canonical attributes from
    // SHOW CREATE verbatim; refuse definitions we cannot unambiguously split.
    private string MySqlChange(DesignField before, DesignField after)
    {
        var error = new InvalidOperationException($"无法完整保留字段「{before.Name}」的属性，请在 SQL 编辑器中修改。");
        string prefix = Id(before.Name) + " ";
        var line = ddl.Split('\n').Select(s => s.Trim()).SingleOrDefault(s => s.StartsWith(prefix, StringComparison.Ordinal));
        if (line == null || before.Generated || before.Type.Contains('\\')) throw error;
        string definition = line[prefix.Length..].TrimEnd(',');
        if (!definition.StartsWith(before.Type, StringComparison.OrdinalIgnoreCase)) throw error;
        string suffix = definition[before.Type.Length..];
        if (suffix.Length > 0 && suffix[0] != ' ') throw error;
        // Split the terminal COMMENT only. Do not rewrite keywords inside a literal.
        const string literal = @"'(?:''|\\.|[^'\\])*'";
        var comment = Regex.Match(suffix, @" COMMENT " + literal + @"\z", RegexOptions.IgnoreCase, TimeSpan.FromSeconds(1));
        if (comment.Success) suffix = suffix[..comment.Index];
        else if (before.Comment.Length > 0) throw error;
        var attrs = Regex.Match(suffix,
            @"\A(?<charset>(?: CHARACTER SET \w+)?(?: COLLATE \w+)?)(?<null> NOT NULL| NULL)?(?<rest>(?: DEFAULT (?:" +
            literal + @"|[\w.+-]+(?:\(\d*\))?|b'[01]+'))?(?: ON UPDATE CURRENT_TIMESTAMP(?:\(\d*\))?)?(?: AUTO_INCREMENT)?)\z",
            RegexOptions.IgnoreCase, TimeSpan.FromSeconds(1));
        if (!attrs.Success) throw error;
        string nullability = after.Nullable == before.Nullable ? attrs.Groups["null"].Value : after.Nullable ? " NULL" : " NOT NULL";
        string rest = attrs.Groups["rest"].Value;
        if (!after.Nullable && rest.StartsWith(" DEFAULT NULL", StringComparison.OrdinalIgnoreCase)) rest = rest[" DEFAULT NULL".Length..];
        string type = before.Type == after.Type ? before.Type : CheckedType(after.Type);
        return "CHANGE COLUMN " + Id(before.Name) + " " + Id(after.Name) + " " + type
            + attrs.Groups["charset"].Value + nullability + rest
            + (after.Comment.Length == 0 ? "" : " COMMENT " + Literal(after.Comment));
    }

    public string Preview()
    {
        if (Fields.Count == 0 || string.IsNullOrWhiteSpace(Name)) throw new ArgumentException("请填写表名并保留至少一个字段。");
        if (table != null && Name != table.Name) throw new ArgumentException("更改表名请使用 SQL 编辑器。");
        var comparer = kind == DbKind.PostgreSql ? StringComparer.Ordinal : StringComparer.OrdinalIgnoreCase;
        var names = new HashSet<string>(comparer);
        var kept = new HashSet<string>();
        var changes = new List<string>();
        var comments = new List<string>();
        string target = Id(schema) + "." + Id(Name);
        string alter = "ALTER TABLE " + target + " ";
        if (Fields.Count(f => f.Auto) > 1 && kind != DbKind.PostgreSql)
            throw new ArgumentException("只允许一个自增字段。");
        if (kind == DbKind.SQLite && (Comment != "" || Fields.Any(f => f.Comment != "")))
            throw new ArgumentException("SQLite 不支持字段或表注释。");
        foreach (var field in Fields)
        {
            if (string.IsNullOrWhiteSpace(field.Name) || !names.Add(field.Name))
                throw new ArgumentException("字段名不能为空或重复。");
            if (originals.Keys.Any(key => comparer.Equals(key, field.Name) && key != field.OriginalName))
                throw new ArgumentException($"字段名称「{field.Name}」仍被占用，请分两次修改。");
            string column = Id(field.Name);
            DesignField? before = null;
            if (field.OriginalName == null)
                changes.Add((table == null ? "" : "ADD COLUMN ") + NewColumn(field));
            else
            {
                if (!kept.Add(field.OriginalName) || !originals.TryGetValue(field.OriginalName, out before))
                    throw new ArgumentException("字段来源不一致，请刷新表结构。");
                if (before.Unique != field.Unique || before.Primary != field.Primary || before.Auto != field.Auto || before.DefaultValue != field.DefaultValue ||
                    field.Primary && field.Nullable)
                    throw new ArgumentException("已有列的唯一约束、主键、自增和默认值请在 SQL 编辑器中更改。");
                bool type = before.Type != field.Type, nullable = before.Nullable != field.Nullable;
                bool rename = before.Name != field.Name, comment = before.Comment != field.Comment;
                if (before.Generated && (type || nullable || rename || comment))
                    throw new ArgumentException("生成列请在 SQL 编辑器中修改。");
                if (kind == DbKind.MySql)
                {
                    if (type || nullable || rename || comment) changes.Add(MySqlChange(before, field));
                }
                else
                {
                    if (kind == DbKind.SQLite && (type || nullable))
                        throw new ArgumentException("SQLite 已有列只支持改名或删除。");
                    if (rename) changes.Add("RENAME COLUMN " + Id(before.Name) + " TO " + column);
                    if (type) changes.Add("ALTER COLUMN " + column + " TYPE " + CheckedType(field.Type));
                    if (nullable) changes.Add("ALTER COLUMN " + column + (field.Nullable ? " DROP" : " SET") + " NOT NULL");
                }
            }
            if (kind == DbKind.PostgreSql && field.Comment != (before?.Comment ?? ""))
                comments.Add($"COMMENT ON COLUMN {target}.{column} IS " + (field.Comment == "" ? "NULL" : Literal(field.Comment)) + ";");
        }

        if (kind == DbKind.PostgreSql && Comment != (table?.Comment ?? ""))
            comments.Add($"COMMENT ON TABLE {target} IS " + (Comment == "" ? "NULL" : Literal(Comment)) + ";");
        string options = TableOptions();
        var statements = new List<string>();
        if (table == null)
        {
            var keys = Fields.Where(f => f.Primary && !(kind == DbKind.SQLite && f.Auto)).Select(f => Id(f.Name)).ToArray();
            if (keys.Length > 0) changes.Add("PRIMARY KEY (" + string.Join(", ", keys) + ")");
            statements.Add($"CREATE TABLE {target} (\n  {string.Join(",\n  ", changes)}\n){options};");
        }
        else
        {
            foreach (var field in originals.Values.Where(f => !kept.Contains(f.Name)))
            {
                if (field.Primary) throw new ArgumentException("删除主键请使用 SQL 编辑器。");
                changes.Add("DROP COLUMN " + Id(field.Name));
            }
            if (options.Length > 0) changes.Add(options.Trim());
            if (kind == DbKind.MySql && changes.Count > 0)
                statements.Add(alter + string.Join(",\n  ", changes) + ";");
            else statements.AddRange(changes.Select(change => alter + change + ";"));
        }
        statements.AddRange(comments);
        if (statements.Count == 0) throw new ArgumentException("尚未更改表结构。");
        return string.Join("\n", statements);
    }
}
