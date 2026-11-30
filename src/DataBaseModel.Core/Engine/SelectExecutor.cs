using System.Collections.Generic;
using DataBaseModel.Schema;
using DataBaseModel.Sql;
using DataBaseModel.Storage;
using DataBaseModel.Util;

namespace DataBaseModel.Engine
{
    /// <summary>
    /// Executes SELECT: filter (WHERE) → projection → optional external sort (ORDER BY)
    /// and removal of duplicates (DISTINCT). Every stage is streamed.
    /// </summary>
    internal static class SelectExecutor
    {
        public static QueryResult Run(TableSchema schema, SelectStatement s, IEnumerable<StoredRow> filteredRows)
        {
            // Selected columns.
            int[] selected;
            if (s.Columns == null)
            {
                selected = new int[schema.ColumnCount];
                for (int i = 0; i < selected.Length; i++) selected[i] = i;
            }
            else
            {
                selected = new int[s.Columns.Length];
                for (int i = 0; i < selected.Length; i++) selected[i] = schema.ColumnOrThrow(s.Columns[i]);
            }

            // ORDER BY columns refer to positions in the projected row. Without DISTINCT a
            // column that is not selected is carried along as a hidden column.
            DynamicArray<int> projection = new DynamicArray<int>();
            for (int i = 0; i < selected.Length; i++) projection.Add(selected[i]);
            OrderItem[] order = s.OrderBy ?? new OrderItem[0];
            int[] orderPositions = new int[order.Length];
            for (int i = 0; i < order.Length; i++)
            {
                int col = schema.ColumnOrThrow(order[i].Column);
                int pos = -1;
                for (int p = 0; p < projection.Count; p++)
                    if (projection[p] == col) { pos = p; break; }
                if (pos < 0)
                {
                    if (s.Distinct)
                        throw new DbException("With DISTINCT, ORDER BY column '" + order[i].Column + "' must be selected.");
                    projection.Add(col);
                    pos = projection.Count - 1;
                }
                orderPositions[i] = pos;
            }

            int[] proj = projection.ToArray();
            string[] names = new string[selected.Length];
            DataType[] types = new DataType[selected.Length];
            DataType[] projTypes = new DataType[proj.Length];
            for (int i = 0; i < proj.Length; i++) projTypes[i] = schema[proj[i]].Type;
            for (int i = 0; i < selected.Length; i++)
            {
                names[i] = schema[selected[i]].Name;
                types[i] = schema[selected[i]].Type;
            }

            IEnumerable<StoredRow> rows = Project(filteredRows, proj);
            if (order.Length > 0 || s.Distinct)
                rows = SortAndDistinct(rows, projTypes, order, orderPositions, s.Distinct, selected.Length);
            if (proj.Length != selected.Length) rows = Trim(rows, selected.Length);
            return QueryResult.FromRows(names, types, rows, !s.Distinct);
        }

        private static IEnumerable<StoredRow> Project(IEnumerable<StoredRow> rows, int[] proj)
        {
            foreach (StoredRow row in rows)
            {
                Value[] values = new Value[proj.Length];
                for (int i = 0; i < proj.Length; i++) values[i] = row.Values[proj[i]];
                yield return new StoredRow(row.RowId, values);
            }
        }

        private static IEnumerable<StoredRow> Trim(IEnumerable<StoredRow> rows, int count)
        {
            foreach (StoredRow row in rows)
            {
                Value[] values = new Value[count];
                for (int i = 0; i < count; i++) values[i] = row.Values[i];
                yield return new StoredRow(row.RowId, values);
            }
        }

        private static IEnumerable<StoredRow> SortAndDistinct(IEnumerable<StoredRow> rows, DataType[] types,
            OrderItem[] order, int[] orderPositions, bool distinct, int selectedCount)
        {
            System.Comparison<StoredRow> compare = (a, b) =>
            {
                for (int i = 0; i < order.Length; i++)
                {
                    int c = a.Values[orderPositions[i]].CompareTo(b.Values[orderPositions[i]]);
                    if (c != 0) return order[i].Descending ? -c : c;
                }
                if (distinct)
                {
                    // Equal rows must end up next to each other.
                    for (int i = 0; i < selectedCount; i++)
                    {
                        int c = a.Values[i].CompareTo(b.Values[i]);
                        if (c != 0) return c;
                    }
                    return 0;
                }
                return a.RowId - b.RowId;
            };

            using (ExternalSorter sorter = new ExternalSorter(types, compare))
            {
                foreach (StoredRow row in rows) sorter.Add(row);
                bool havePrevious = false;
                StoredRow previous = default(StoredRow);
                foreach (StoredRow row in sorter.Sorted())
                {
                    if (distinct && havePrevious && SameValues(previous, row, selectedCount)) continue;
                    previous = row;
                    havePrevious = true;
                    yield return distinct ? new StoredRow(0, row.Values) : row;
                }
            }
        }

        private static bool SameValues(StoredRow a, StoredRow b, int count)
        {
            for (int i = 0; i < count; i++)
                if (a.Values[i].CompareTo(b.Values[i]) != 0) return false;
            return true;
        }
    }
}
