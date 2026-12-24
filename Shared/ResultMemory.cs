using System.Data;

namespace MyDBConsoleLite;

internal static class ResultMemory
{
    // Approximate retained DataTable costs, not a limit on process RSS. Both desktop
    // front ends use the same per-read budget and reclaimable table-page budget.
    public const long CacheBudget = 96L * 1024 * 1024;
    internal const int ReadBudget = 32 * 1024 * 1024;
    internal const int ColumnCost = 1536;
    internal const int RowCost = 192;
    internal const int TextCost = 32;
    internal const int NullCost = 8;

    internal static void SetEstimate(DataTable table, int spent)
        => table.ExtendedProperties["ResultBytes"] = Math.Clamp(spent, 0, ReadBudget);

    public static long Estimate(DataTable? data)
    {
        if (data == null) return 0;
        if (data.ExtendedProperties["ResultBytes"] is int bytes) return bytes;
        return (long)data.Columns.Count * ColumnCost +
            (long)data.Rows.Count * (RowCost + (long)data.Columns.Count * TextCost);
    }
}
