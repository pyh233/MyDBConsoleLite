using System.Data;

namespace MyDBConsoleLite;

internal static class CellFilter
{
    internal static string Append(DbKind kind, DataRow row, int index, bool exclude, string previous,
        DataTable? fields = null)
    {
        if (row.RowState is DataRowState.Detached or DataRowState.Deleted || index < 0 || index >= row.Table.Columns.Count)
            throw new ArgumentException("记录已失效，请重新选择单元格。");
        var column = row.Table.Columns[index];
        if (fields != null && fields.Rows.Count == row.Table.Columns.Count &&
            fields.Rows[index][0] as string != column.ColumnName)
            throw new ArgumentException("字段名称与表定义不一致，请刷新或手动输入筛选条件。");
        var storage = kind == DbKind.SQLite ? DbSession.StorageAt(column, row.Table.Rows.IndexOf(row)) : SqliteStorage.Text;
        if (DbSession.RowOmitted(row) || (kind == DbKind.SQLite ? storage == SqliteStorage.Blob :
            column.ExtendedProperties["Binary"] is true))
            throw new ArgumentException("无法从省略数据或二进制字段生成筛选条件。");
        string name = Transfer.Identifier(kind, column.ColumnName);
        if (name.Any(char.IsControl)) throw new ArgumentException("字段名称包含控制字符，请改用 SQL 查询。");
        string expression;
        if (row.IsNull(index)) expression = name + (exclude ? " IS NOT NULL" : " IS NULL");
        else
        {
            string value = (string)row[index];
            if (value.Length > 8192 || value.Any(char.IsControl))
                throw new ArgumentException("当前单元格过长或包含控制字符，请在查询页中筛选。");
            string literal = Transfer.Literal(kind, value, storage);
            expression = exclude ? $"({name} <> {literal} OR {name} IS NULL)" : $"{name} = {literal}";
        }
        string result = string.IsNullOrWhiteSpace(previous) ? expression : $"({previous.Trim()}) AND {expression}";
        string where = SqlTools.Where(result, kind);
        if (kind == DbKind.SqlServer && !SqlServer.IsQuery("SELECT 1" + where))
            throw new ArgumentException("无法生成 SQL Server 筛选条件，请在查询页中筛选。");
        return result;
    }
}
