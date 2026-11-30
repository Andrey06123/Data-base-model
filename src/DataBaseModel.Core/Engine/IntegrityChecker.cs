using System;
using System.IO;
using DataBaseModel.Schema;
using DataBaseModel.Storage;
using DataBaseModel.Util;

namespace DataBaseModel.Engine
{
    /// <summary>Collects the problems found by a check, limiting the number kept per object.</summary>
    internal sealed class ProblemList
    {
        private const int MaxPerObject = 20;

        private readonly DynamicArray<string> _all;
        private readonly string _prefix;
        private int _count;

        public ProblemList(DynamicArray<string> all, string prefix)
        {
            _all = all;
            _prefix = prefix;
        }

        public int Count => _count;

        public void Add(string message)
        {
            _count++;
            if (_count <= MaxPerObject) _all.Add(_prefix + message);
            else if (_count == MaxPerObject + 1) _all.Add(_prefix + "(further problems are not listed)");
        }
    }

    /// <summary>
    /// Full verification of the stored data. Everything is read in a streaming fashion
    /// (bounded batches of the row directory, 16-byte block headers of the data file, one
    /// index page at a time), so a check also works for tables larger than the memory.
    /// </summary>
    internal static class IntegrityChecker
    {
        private const int Batch = 1024;

        /// <summary>Checks the row directory and the data file of a table; returns the number of rows read.</summary>
        public static long CheckTable(TableStore t, ProblemList problems)
        {
            RowDirectory dir = t.Rows;
            DataHeap heap = t.Data;
            TableSchema schema = t.Schema;

            // 1. Every live slot: the record must be readable, match its CRC and the schema.
            long live = 0, free = 0, rowsOk = 0;
            RowDirectory.Entry[] batch = new RowDirectory.Entry[Batch];
            for (int first = 1; first <= dir.SlotCount; first += Batch)
            {
                int count = dir.SlotCount - first + 1;
                if (count > Batch) count = Batch;
                dir.ReadRange(first, count, batch);
                for (int i = 0; i < count; i++)
                {
                    int rowId = first + i;
                    RowDirectory.Entry e = batch[i];
                    if (!e.IsLive)
                    {
                        if (e.Offset < 0) problems.Add("Slot " + Text.FromLong(rowId) + " has an invalid offset.");
                        free++;
                        continue;
                    }
                    live++;
                    try
                    {
                        byte[] record = heap.Read(e.Offset, e.Length, rowId);
                        if (Hashing.Crc32(record) != e.Crc)
                        {
                            problems.Add("Row " + Text.FromLong(rowId) + ": checksum mismatch (the data was changed or damaged).");
                            continue;
                        }
                        Value[] row = RecordCodec.Decode(schema, record, 0, record.Length);
                        for (int c = 0; c < row.Length; c++)
                        {
                            Column col = schema[c];
                            if (col.Type == DataType.String && col.MaxLength > 0 && row[c].Str.Length > col.MaxLength)
                                problems.Add("Row " + Text.FromLong(rowId) + ": value of '" + col.Name + "' is longer than allowed.");
                        }
                        rowsOk++;
                    }
                    catch (CorruptDataException ex)
                    {
                        problems.Add("Row " + Text.FromLong(rowId) + ": " + ex.Message);
                    }
                }
            }
            if (live != dir.LiveCount)
                problems.Add("The directory header says " + Text.FromLong(dir.LiveCount) + " rows but " + Text.FromLong(live) + " slots are used.");

            // 2. The chain of free slots must contain exactly the free slots, without cycles.
            long chain = 0;
            int slot = dir.FreeSlotHead;
            while (slot != 0)
            {
                if (slot < 1 || slot > dir.SlotCount || chain > dir.SlotCount)
                {
                    problems.Add("The list of free row slots is broken.");
                    break;
                }
                RowDirectory.Entry e = dir.Read(slot);
                if (e.IsLive)
                {
                    problems.Add("The list of free row slots contains the used slot " + Text.FromLong(slot) + ".");
                    break;
                }
                chain++;
                slot = e.Length;
            }
            if (slot == 0 && chain != free)
                problems.Add("The list of free row slots has " + Text.FromLong(chain) + " entries but " + Text.FromLong(free) + " slots are free.");

            // 3. The blocks of the data file must cover it exactly, from the header to the end.
            CheckHeap(heap, live, problems);
            return rowsOk;
        }

        private static void CheckHeap(DataHeap heap, long liveRows, ProblemList problems)
        {
            byte[] head = new byte[16];
            long offset = DataHeap.HeaderSize;
            long used = 0, freeBlocks = 0, freeBytes = 0;
            while (offset < heap.End)
            {
                heap.ReadBlockHead(offset, head);
                int k = head[1];
                if ((head[0] != DataHeap.UsedMark && head[0] != DataHeap.FreeMark) || k >= DataHeap.ClassCount
                    || offset + DataHeap.ClassSize(k) > heap.End)
                {
                    problems.Add("Damaged block header in the data file at offset " + Text.FromLong(offset) + "; the rest of the file cannot be walked.");
                    return;
                }
                if (head[0] == DataHeap.UsedMark) used++;
                else
                {
                    freeBlocks++;
                    freeBytes += DataHeap.ClassSize(k);
                }
                offset += DataHeap.ClassSize(k);
            }
            if (used != liveRows)
                problems.Add("The data file has " + Text.FromLong(used) + " used blocks but the table has " + Text.FromLong(liveRows) + " rows.");
            if (freeBytes != heap.FreeBytes)
                problems.Add("The data file has " + Text.FromLong(freeBytes) + " bytes in free blocks but its header says " + Text.FromLong(heap.FreeBytes) + ".");

            // Every free list must consist of free blocks of its own size class.
            long listed = 0;
            for (int k = 0; k < DataHeap.ClassCount; k++)
            {
                long limit = (heap.End - DataHeap.HeaderSize) / DataHeap.ClassSize(k) + 1;
                long steps = 0;
                long cur = heap.FreeHead(k);
                while (cur != 0)
                {
                    if (cur < DataHeap.HeaderSize || cur >= heap.End || steps > limit)
                    {
                        problems.Add("The free list of size class " + Text.FromLong(DataHeap.ClassSize(k)) + " is broken.");
                        break;
                    }
                    heap.ReadBlockHead(cur, head);
                    if (head[0] != DataHeap.FreeMark || head[1] != k)
                    {
                        problems.Add("The free list of size class " + Text.FromLong(DataHeap.ClassSize(k)) + " points to a block that is not free.");
                        break;
                    }
                    steps++;
                    cur = Bytes.ReadInt64(head, 8);
                }
                listed += steps;
            }
            if (listed != freeBlocks)
                problems.Add(Text.FromLong(freeBlocks) + " blocks are free but " + Text.FromLong(listed) + " are on the free lists.");
        }

        /// <summary>Checks the structure of an index and that it matches its table exactly.</summary>
        public static void CheckIndex(BPlusTree tree, TableStore t, int column, ProblemList problems)
        {
            try
            {
                // 1. Structure: page checksums, key order and bounds, equal depth of all leaves.
                bool[] visited = new bool[tree.PageCount];
                int leafDepth = -1;
                long leaves = 0;
                CheckNode(tree, tree.Root, 1, false, default(Value), 0, false, default(Value), 0, visited, ref leafDepth, ref leaves, problems);
                if (problems.Count > 0) return;
                if (leafDepth != tree.Height) problems.Add("The tree height in the header is wrong.");

                // 2. The leaf chain visits all leaves in order; every entry matches its row.
                long entries = 0, chainLeaves = 0;
                bool havePrevious = false;
                Value prevKey = default(Value);
                int prevRow = 0;
                BPlusTree.Node leaf = tree.FirstLeaf();
                while (true)
                {
                    chainLeaves++;
                    if (chainLeaves > leaves)
                    {
                        problems.Add("The chain of leaves is longer than the tree (a cycle?).");
                        return;
                    }
                    for (int i = 0; i < leaf.Keys.Count; i++)
                    {
                        Value key = leaf.Keys[i];
                        int rowId = leaf.RowIds[i];
                        if (havePrevious && CompareEntries(prevKey, prevRow, key, rowId) >= 0)
                            problems.Add("Index entries are out of order in page " + Text.FromLong(leaf.Page) + ".");
                        havePrevious = true;
                        prevKey = key;
                        prevRow = rowId;
                        entries++;
                        Value[] row;
                        bool exists;
                        try
                        {
                            exists = t.TryRead(rowId, out row);
                        }
                        catch (CorruptDataException)
                        {
                            continue; // a damaged row is reported by the table check
                        }
                        if (!exists)
                            problems.Add("Entry for the missing row " + Text.FromLong(rowId) + ".");
                        else if (BPlusTree.Truncate(row[column]).CompareTo(key) != 0)
                            problems.Add("Entry for row " + Text.FromLong(rowId) + " has the key " + key.ToLiteral()
                                + " but the row has " + row[column].ToLiteral() + ".");
                    }
                    if (leaf.Next == 0) break;
                    leaf = tree.ReadNode(leaf.Next);
                }
                if (chainLeaves != leaves) problems.Add("The chain of leaves does not reach all leaves.");
                if (entries != tree.EntryCount)
                    problems.Add("The header counts " + Text.FromLong(tree.EntryCount) + " entries but the tree has " + Text.FromLong(entries) + ".");
                if (entries != t.RowCount)
                    problems.Add("The index has " + Text.FromLong(entries) + " entries but the table has " + Text.FromLong(t.RowCount) + " rows.");
            }
            catch (CorruptDataException ex)
            {
                problems.Add(ex.Message);
            }
        }

        private static void CheckNode(BPlusTree tree, int page, int depth,
            bool hasLow, Value lowKey, int lowRow, bool hasHigh, Value highKey, int highRow,
            bool[] visited, ref int leafDepth, ref long leaves, ProblemList problems)
        {
            if (page < 1 || page >= visited.Length || visited[page])
            {
                problems.Add("Page " + Text.FromLong(page) + " is referenced twice or is out of range.");
                return;
            }
            visited[page] = true;
            BPlusTree.Node node = tree.ReadNode(page);
            for (int i = 0; i < node.Keys.Count; i++)
            {
                if (i > 0 && CompareEntries(node.Keys[i - 1], node.RowIds[i - 1], node.Keys[i], node.RowIds[i]) >= 0)
                    problems.Add("Keys are out of order in page " + Text.FromLong(page) + ".");
                if ((hasLow && CompareEntries(node.Keys[i], node.RowIds[i], lowKey, lowRow) < 0)
                    || (hasHigh && CompareEntries(node.Keys[i], node.RowIds[i], highKey, highRow) >= 0))
                    problems.Add("A key in page " + Text.FromLong(page) + " is outside the range of its parent.");
            }
            if (node.IsLeaf)
            {
                leaves++;
                if (leafDepth < 0) leafDepth = depth;
                else if (leafDepth != depth) problems.Add("Leaves are at different depths (the tree is not balanced).");
                return;
            }
            for (int c = 0; c < node.Children.Count; c++)
            {
                bool lo = c > 0 || hasLow;
                Value lk = c > 0 ? node.Keys[c - 1] : lowKey;
                int lr = c > 0 ? node.RowIds[c - 1] : lowRow;
                bool hi = c < node.Keys.Count || hasHigh;
                Value hk = c < node.Keys.Count ? node.Keys[c] : highKey;
                int hr = c < node.Keys.Count ? node.RowIds[c] : highRow;
                CheckNode(tree, node.Children[c], depth + 1, lo, lk, lr, hi, hk, hr, visited, ref leafDepth, ref leaves, problems);
                if (problems.Count > 0) return;
            }
        }

        private static int CompareEntries(Value k1, int r1, Value k2, int r2)
        {
            int c = k1.CompareTo(k2);
            if (c != 0) return c;
            return r1 < r2 ? -1 : (r1 > r2 ? 1 : 0);
        }

        /// <summary>Files in the database directory that belong to no table or index.</summary>
        public static void CheckStrayFiles(string directory, Func<string, bool> isKnown, DynamicArray<string> notes)
        {
            string[] files = Directory.GetFiles(directory);
            for (int i = 0; i < files.Length; i++)
            {
                string name = Path.GetFileName(files[i]);
                if (!isKnown(name)) notes.Add("Unknown file '" + name + "' in the database directory.");
            }
        }
    }
}

namespace DataBaseModel
{
    using DataBaseModel.Util;

    /// <summary>The outcome of CHECK.</summary>
    public sealed class CheckReport
    {
        public int TablesChecked;
        public int IndexesChecked;
        public long RowsChecked;
        public string[] Problems;
        public string[] Repairs;
        public string[] Notes;

        public bool IsOk => Problems.Length == 0;

        public override string ToString()
        {
            TextBuilder sb = new TextBuilder();
            sb.Append("Checked ").Append(TablesChecked).Append(" table(s), ").Append(RowsChecked).Append(" row(s) and ")
              .Append(IndexesChecked).Append(" index(es).");
            for (int i = 0; i < Problems.Length; i++) sb.Append("\n  PROBLEM: ").Append(Problems[i]);
            for (int i = 0; i < Repairs.Length; i++) sb.Append("\n  REPAIRED: ").Append(Repairs[i]);
            for (int i = 0; i < Notes.Length; i++) sb.Append("\n  NOTE: ").Append(Notes[i]);
            sb.Append(Problems.Length == 0 ? "\nNo damaged data found." : "\nDamaged data was found.");
            return sb.ToString();
        }
    }
}
