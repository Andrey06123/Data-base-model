using System;
using System.IO;
using DataBaseModel.Schema;
using DataBaseModel.Storage;
using DataBaseModel.Util;

namespace DataBaseModel.Cli
{
    /// <summary>
    /// Prints query results as a text table. Column widths are measured on the first rows
    /// only, so a large result is streamed and never kept in memory as a whole.
    /// </summary>
    internal static class ResultPrinter
    {
        private const int MeasureRows = 200;
        private const int MaxWidth = 40;

        public static void Print(QueryResult result, TextWriter output)
        {
            if (!result.HasRows)
            {
                output.WriteLine(result.Message);
                return;
            }

            int columnCount = result.Columns.Length;
            int offset = result.HasRowIds ? 1 : 0;
            int[] widths = new int[columnCount + offset];
            if (result.HasRowIds) widths[0] = 1;
            for (int c = 0; c < columnCount; c++) widths[c + offset] = result.Columns[c].Length + 1;

            StoredRow[] head = new StoredRow[MeasureRows];
            int buffered = 0;
            long total = 0;
            var enumerator = result.Rows.GetEnumerator();
            try
            {
                while (buffered < MeasureRows && enumerator.MoveNext())
                {
                    StoredRow row = enumerator.Current;
                    head[buffered++] = row;
                    if (result.HasRowIds) widths[0] = Max(widths[0], Text.FromLong(row.RowId).Length);
                    for (int c = 0; c < columnCount; c++)
                        widths[c + offset] = Max(widths[c + offset], Display(row.Values[c]).Length);
                }
                for (int i = 0; i < widths.Length; i++) widths[i] = widths[i] > MaxWidth ? MaxWidth : widths[i];

                TextBuilder line = new TextBuilder();
                if (result.HasRowIds) line.Append(Text.PadRight("#", widths[0])).Append("  ");
                for (int c = 0; c < columnCount; c++)
                    line.Append(Text.PadRight(result.Columns[c] + ":", widths[c + offset])).Append("  ");
                output.WriteLine(TrimEnd(line.ToString()));
                line.Clear();
                for (int i = 0; i < widths.Length; i++) line.Append(Text.Repeat('-', widths[i])).Append("  ");
                output.WriteLine(TrimEnd(line.ToString()));

                for (int i = 0; i < buffered; i++) PrintRow(head[i], result, widths, output);
                total = buffered;
                while (enumerator.MoveNext())
                {
                    PrintRow(enumerator.Current, result, widths, output);
                    total++;
                }
            }
            finally
            {
                enumerator.Dispose();
            }
            output.WriteLine("(" + Text.FromLong(total) + (total == 1 ? " row)" : " rows)"));
        }

        private static void PrintRow(StoredRow row, QueryResult result, int[] widths, TextWriter output)
        {
            TextBuilder line = new TextBuilder();
            int offset = 0;
            if (result.HasRowIds)
            {
                line.Append(Text.PadRight(Text.FromLong(row.RowId), widths[0])).Append("  ");
                offset = 1;
            }
            for (int c = 0; c < result.Columns.Length; c++)
            {
                string s = Display(row.Values[c]);
                if (result.ColumnTypes[c] == DataType.Int) line.Append(Text.PadLeft(s, widths[c + offset]));
                else line.Append(Text.PadRight(s, widths[c + offset]));
                line.Append("  ");
            }
            output.WriteLine(TrimEnd(line.ToString()));
        }

        private static string Display(Value v) => v.ToString();

        private static int Max(int a, int b) => a > b ? a : b;

        private static string TrimEnd(string s)
        {
            int end = s.Length;
            while (end > 0 && s[end - 1] == ' ') end--;
            return end == s.Length ? s : Text.Slice(s, 0, end);
        }
    }
}
