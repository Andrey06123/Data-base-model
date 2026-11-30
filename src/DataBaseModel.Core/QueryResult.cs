using System.Collections.Generic;
using DataBaseModel.Schema;
using DataBaseModel.Storage;
using DataBaseModel.Util;

namespace DataBaseModel
{
    /// <summary>
    /// The outcome of a command: either a message (CREATE, INSERT, DELETE, ...) or a set of
    /// rows (GET ROW, SELECT). Rows are produced lazily while they are enumerated, so the
    /// result must be consumed before the next command is executed.
    /// </summary>
    public sealed class QueryResult
    {
        private QueryResult() { }

        public string Message { get; private set; }

        public bool HasRows => Columns != null;

        public string[] Columns { get; private set; }

        public DataType[] ColumnTypes { get; private set; }

        /// <summary>False when the row numbers have no meaning (e.g. after DISTINCT).</summary>
        public bool HasRowIds { get; private set; }

        public IEnumerable<StoredRow> Rows { get; private set; }

        public static QueryResult FromMessage(string message) => new QueryResult { Message = message };

        public static QueryResult FromRows(string[] columns, DataType[] types, IEnumerable<StoredRow> rows, bool hasRowIds) =>
            new QueryResult { Columns = columns, ColumnTypes = types, Rows = rows, HasRowIds = hasRowIds };
    }

    /// <summary>Statistics about a table returned by TABLEINFO.</summary>
    public sealed class TableInfo
    {
        public TableSchema Schema;
        public int RowCount;
        public int SlotCount;
        public int FreeSlots;
        public long DirectoryFileSize;
        public long DataFileSize;
        public long FreeDataBytes;
        public string[] IndexNames;
        public string[] IndexColumns;
        public long[] IndexFileSizes;

        public long TotalSize
        {
            get
            {
                long total = DirectoryFileSize + DataFileSize;
                if (IndexFileSizes != null)
                    for (int i = 0; i < IndexFileSizes.Length; i++) total += IndexFileSizes[i];
                return total;
            }
        }

        public override string ToString()
        {
            TextBuilder sb = new TextBuilder();
            sb.AppendLine("Table:            " + Schema.Name);
            sb.AppendLine("Columns:");
            for (int i = 0; i < Schema.ColumnCount; i++)
            {
                Column c = Schema[i];
                sb.Append("  ").Append(Text.PadRight(c.Name, 20)).Append(Text.PadRight(c.TypeText, 16));
                if (c.HasDefault) sb.Append("default ").Append(c.Default.ToLiteral());
                sb.AppendLine();
            }
            sb.AppendLine("Rows:             " + Text.FromLong(RowCount));
            sb.AppendLine("Row slots:        " + Text.FromLong(SlotCount) + " (" + Text.FromLong(FreeSlots) + " free for reuse)");
            sb.AppendLine("Directory file:   " + Text.FormatSize(DirectoryFileSize));
            sb.AppendLine("Data file:        " + Text.FormatSize(DataFileSize) + " (" + Text.FormatSize(FreeDataBytes) + " in free blocks)");
            if (IndexNames != null && IndexNames.Length > 0)
            {
                sb.AppendLine("Indexes:");
                for (int i = 0; i < IndexNames.Length; i++)
                    sb.AppendLine("  " + Text.PadRight(IndexNames[i], 20) + Text.PadRight("(" + IndexColumns[i] + ")", 16)
                        + Text.FormatSize(IndexFileSizes[i]));
            }
            sb.Append("Total size:       " + Text.FormatSize(TotalSize));
            return sb.ToString();
        }
    }
}
