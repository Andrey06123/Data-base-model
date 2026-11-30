using System;
using System.Collections.Generic;
using DataBaseModel.Schema;
using DataBaseModel.Util;

namespace DataBaseModel.Storage
{
    /// <summary>
    /// A B+ tree stored in a file of 4 KB pages (&lt;Index&gt;.index). It maps
    /// (column value, row number) → row number; adding the row number makes every entry
    /// unique, so a column may contain duplicate values. All leaves are on the same level
    /// (the tree grows only at the root), and the leaves are linked for range scans.
    ///
    /// Page 0 (header): magic "DBIX" | version u16 | key type byte | root page i32 |
    ///   page count i32 | entry count i64 | height i32 | ... | CRC-32 of bytes 0..4091
    /// Node page: type byte (1 leaf, 2 internal) | reserved | entry count u16 |
    ///   leaf: next leaf page i32 / internal: first child page i32 | reserved i32 |
    ///   entries | ... | CRC-32 of bytes 0..4091
    ///   leaf entry: key, row number i32
    ///   internal entry: key, row number i32, child page i32 (subtree with entries ≥ this key)
    /// Key: int 8 bytes, date 4 bytes, string u16 character count + UTF-16 code units.
    /// String keys are cut to <see cref="MaxStringKeyChars"/> characters; cutting keeps the
    /// order (a ≤ b ⇒ cut(a) ≤ cut(b)), so a search returns a superset of the matching rows
    /// and the query re-checks each row.
    ///
    /// Deleting removes the entry from its leaf without merging nodes, so the tree stays
    /// balanced in height but may have under-filled pages after many deletions.
    /// </summary>
    internal sealed class BPlusTree : IDisposable
    {
        public const int PageSize = 4096;
        public const int MaxStringKeyChars = 200;
        private const int NodeHeaderSize = 12;
        private const int CrcOffset = PageSize - 4;
        private const int Capacity = CrcOffset - NodeHeaderSize;
        private const byte LeafType = 1;
        private const byte InternalType = 2;
        private const uint Magic = 0x58494244; // "DBIX"
        private const int Version = 1;

        private readonly RandomAccessFile _file;
        private readonly byte[] _page = new byte[PageSize];
        private bool _headerDirty;

        private BPlusTree(RandomAccessFile file, DataType keyType)
        {
            _file = file;
            KeyType = keyType;
        }

        public DataType KeyType { get; }

        public int Root { get; private set; }

        public int PageCount { get; private set; }

        public long EntryCount { get; private set; }

        public int Height { get; private set; }

        public long FileSize => _file.Length;

        /// <summary>A node read into memory.</summary>
        internal sealed class Node
        {
            public int Page;
            public bool IsLeaf;
            public int Next; // leaf: next leaf (0 = none)
            public DynamicArray<Value> Keys = new DynamicArray<Value>();
            public DynamicArray<int> RowIds = new DynamicArray<int>();
            public DynamicArray<int> Children = new DynamicArray<int>(); // internal: Keys.Count + 1
        }

        public static BPlusTree Create(string path, DataType keyType)
        {
            BPlusTree t = new BPlusTree(RandomAccessFile.Create(path), keyType);
            try
            {
                t.PageCount = 2;
                t.Root = 1;
                t.Height = 1;
                t.WriteNode(new Node { Page = 1, IsLeaf = true });
                t.WriteHeader();
            }
            catch
            {
                t.Dispose();
                throw;
            }
            return t;
        }

        public static BPlusTree Open(string path, DataType keyType)
        {
            BPlusTree t = new BPlusTree(RandomAccessFile.Open(path), keyType);
            try
            {
                t.ReadHeader();
            }
            catch
            {
                t.Dispose();
                throw;
            }
            return t;
        }

        public static Value Truncate(Value key)
        {
            if (key.Type != DataType.String || key.Str.Length <= MaxStringKeyChars) return key;
            return Value.String(Text.Slice(key.Str, 0, MaxStringKeyChars));
        }

        // ------------------------------------------------------------------ insert

        public void Insert(Value key, int rowId)
        {
            key = Truncate(key);
            if (InsertInto(Root, key, rowId, out Value upKey, out int upRow, out int newPage))
            {
                // The root was split: the tree grows by one level.
                Node root = new Node { Page = PageCount++, IsLeaf = false };
                root.Children.Add(Root);
                root.Keys.Add(upKey);
                root.RowIds.Add(upRow);
                root.Children.Add(newPage);
                WriteNode(root);
                Root = root.Page;
                Height++;
            }
            EntryCount++;
            _headerDirty = true;
        }

        /// <summary>
        /// Builds a tree from entries sorted by (key, row number), bottom-up: leaves are filled
        /// to about 85 % (room for later inserts), then each internal level is built from the
        /// first keys of the level below.
        /// </summary>
        public static BPlusTree BulkCreate(string path, DataType keyType, IEnumerable<StoredRow> sortedEntries)
        {
            BPlusTree t = new BPlusTree(RandomAccessFile.Create(path), keyType);
            try
            {
                int fill = Capacity * 85 / 100;
                t.PageCount = 1;
                DynamicArray<Value> levelKeys = new DynamicArray<Value>();
                DynamicArray<int> levelRows = new DynamicArray<int>();
                DynamicArray<int> levelPages = new DynamicArray<int>();

                Node leaf = new Node { Page = t.PageCount++, IsLeaf = true };
                bool havePrevious = false;
                Value previousKey = default(Value);
                int previousRow = 0;
                foreach (StoredRow e in sortedEntries)
                {
                    Value key = Truncate(e.Values[0]);
                    if (havePrevious && Compare(previousKey, previousRow, key, e.RowId) >= 0)
                        throw new DbException("Index entries are not sorted.");
                    havePrevious = true;
                    previousKey = key;
                    previousRow = e.RowId;

                    if (leaf.Keys.Count > 0 && t.NodeSize(leaf) + t.KeySize(key) + 4 > fill)
                    {
                        Node next = new Node { Page = t.PageCount++, IsLeaf = true };
                        leaf.Next = next.Page;
                        t.WriteNode(leaf);
                        AddToLevel(leaf, levelKeys, levelRows, levelPages);
                        leaf = next;
                    }
                    leaf.Keys.Add(key);
                    leaf.RowIds.Add(e.RowId);
                    t.EntryCount++;
                }
                t.WriteNode(leaf);
                AddToLevel(leaf, levelKeys, levelRows, levelPages);
                t.Height = 1;

                // Build internal levels until a single node (the root) remains.
                while (levelPages.Count > 1)
                {
                    DynamicArray<Value> upKeys = new DynamicArray<Value>();
                    DynamicArray<int> upRows = new DynamicArray<int>();
                    DynamicArray<int> upPages = new DynamicArray<int>();
                    Node node = null;
                    Value nodeFirstKey = default(Value);
                    int nodeFirstRow = 0;
                    for (int i = 0; i < levelPages.Count; i++)
                    {
                        if (node != null && t.NodeSize(node) + t.KeySize(levelKeys[i]) + 8 > fill)
                        {
                            t.WriteNode(node);
                            upKeys.Add(nodeFirstKey);
                            upRows.Add(nodeFirstRow);
                            upPages.Add(node.Page);
                            node = null;
                        }
                        if (node == null)
                        {
                            node = new Node { Page = t.PageCount++, IsLeaf = false };
                            node.Children.Add(levelPages[i]);
                            nodeFirstKey = levelKeys[i];
                            nodeFirstRow = levelRows[i];
                        }
                        else
                        {
                            node.Keys.Add(levelKeys[i]);
                            node.RowIds.Add(levelRows[i]);
                            node.Children.Add(levelPages[i]);
                        }
                    }
                    t.WriteNode(node);
                    upKeys.Add(nodeFirstKey);
                    upRows.Add(nodeFirstRow);
                    upPages.Add(node.Page);
                    levelKeys = upKeys;
                    levelRows = upRows;
                    levelPages = upPages;
                    t.Height++;
                }
                t.Root = levelPages[0];
                t.WriteHeader();
            }
            catch
            {
                t.Dispose();
                throw;
            }
            return t;
        }

        private static void AddToLevel(Node node, DynamicArray<Value> keys, DynamicArray<int> rows, DynamicArray<int> pages)
        {
            keys.Add(node.Keys.Count > 0 ? node.Keys[0] : default(Value));
            rows.Add(node.RowIds.Count > 0 ? node.RowIds[0] : 0);
            pages.Add(node.Page);
        }

        /// <summary>Inserts into a subtree; returns true when the node was split.</summary>
        private bool InsertInto(int page, Value key, int rowId, out Value upKey, out int upRow, out int newPage)
        {
            upKey = default(Value);
            upRow = 0;
            newPage = 0;
            Node node = ReadNode(page);
            if (node.IsLeaf)
            {
                int pos = UpperBound(node, key, rowId);
                if (pos > 0 && Compare(node.Keys[pos - 1], node.RowIds[pos - 1], key, rowId) == 0)
                    throw new CorruptDataException("Duplicate entry in index.");
                node.Keys.Insert(pos, key);
                node.RowIds.Insert(pos, rowId);
            }
            else
            {
                int child = UpperBound(node, key, rowId);
                if (!InsertInto(node.Children[child], key, rowId, out Value k, out int r, out int p)) return false;
                node.Keys.Insert(child, k);
                node.RowIds.Insert(child, r);
                node.Children.Insert(child + 1, p);
            }

            if (NodeSize(node) <= Capacity)
            {
                WriteNode(node);
                return false;
            }
            Split(node, out upKey, out upRow, out newPage);
            return true;
        }

        private void Split(Node node, out Value upKey, out int upRow, out int newPage)
        {
            int n = node.Keys.Count;
            int total = NodeSize(node) - NodeHeaderSize;
            int extra = node.IsLeaf ? 4 : 8;
            int mid = 0, acc = 0;
            while (mid < n - 1 && acc + KeySize(node.Keys[mid]) + extra <= total / 2)
            {
                acc += KeySize(node.Keys[mid]) + extra;
                mid++;
            }
            if (mid == 0) mid = 1;

            Node right = new Node { Page = PageCount++, IsLeaf = node.IsLeaf };
            if (node.IsLeaf)
            {
                // Leaf: the right half moves, its first entry is copied up as the separator.
                for (int i = mid; i < n; i++)
                {
                    right.Keys.Add(node.Keys[i]);
                    right.RowIds.Add(node.RowIds[i]);
                }
                right.Next = node.Next;
                node.Next = right.Page;
                upKey = right.Keys[0];
                upRow = right.RowIds[0];
            }
            else
            {
                // Internal: the middle entry moves up, the entries after it move right.
                upKey = node.Keys[mid];
                upRow = node.RowIds[mid];
                right.Children.Add(node.Children[mid + 1]);
                for (int i = mid + 1; i < n; i++)
                {
                    right.Keys.Add(node.Keys[i]);
                    right.RowIds.Add(node.RowIds[i]);
                    right.Children.Add(node.Children[i + 1]);
                }
            }
            // The left node keeps the first `mid` entries (and mid + 1 children).
            while (node.Keys.Count > mid)
            {
                node.Keys.RemoveLast();
                node.RowIds.RemoveLast();
                if (!node.IsLeaf) node.Children.RemoveLast();
            }
            WriteNode(right);
            WriteNode(node);
            newPage = right.Page;
        }

        // ------------------------------------------------------------------ delete

        /// <summary>Removes an entry; returns false when it is not in the index.</summary>
        public bool Delete(Value key, int rowId)
        {
            key = Truncate(key);
            Node node = ReadNode(Root);
            while (!node.IsLeaf) node = ReadNode(node.Children[UpperBound(node, key, rowId)]);
            int pos = UpperBound(node, key, rowId) - 1;
            if (pos < 0 || Compare(node.Keys[pos], node.RowIds[pos], key, rowId) != 0) return false;
            node.Keys.RemoveAt(pos);
            node.RowIds.RemoveAt(pos);
            WriteNode(node);
            EntryCount--;
            _headerDirty = true;
            return true;
        }

        // ------------------------------------------------------------------ search

        /// <summary>
        /// Row numbers whose key is within [low, high] (a missing bound is open), in key order.
        /// </summary>
        public IEnumerable<int> Range(bool hasLow, Value low, bool hasHigh, Value high)
        {
            if (hasLow) low = Truncate(low);
            if (hasHigh) high = Truncate(high);
            Node node = ReadNode(Root);
            while (!node.IsLeaf)
                node = ReadNode(node.Children[hasLow ? UpperBound(node, low, 0) : 0]);
            while (true)
            {
                for (int i = 0; i < node.Keys.Count; i++)
                {
                    if (hasLow && node.Keys[i].CompareTo(low) < 0) continue;
                    if (hasHigh && node.Keys[i].CompareTo(high) > 0) yield break;
                    yield return node.RowIds[i];
                }
                if (node.Next == 0) yield break;
                node = ReadNode(node.Next);
            }
        }

        /// <summary>The leftmost leaf (used by the integrity check to walk all entries).</summary>
        internal Node FirstLeaf()
        {
            Node node = ReadNode(Root);
            while (!node.IsLeaf) node = ReadNode(node.Children[0]);
            return node;
        }

        internal Node ReadNode(int page)
        {
            if (page < 1 || page >= PageCount) throw new CorruptDataException("Index page number " + Text.FromLong(page) + " is out of range.");
            ReadPage(page);
            byte type = _page[0];
            if (type != LeafType && type != InternalType) throw new CorruptDataException("Index page " + Text.FromLong(page) + " has an invalid type.");
            Node node = new Node { Page = page, IsLeaf = type == LeafType };
            int count = Bytes.ReadUInt16(_page, 2);
            int first = Bytes.ReadInt32(_page, 4);
            if (node.IsLeaf) node.Next = first;
            else node.Children.Add(first);
            ByteReader r = new ByteReader(_page, NodeHeaderSize, Capacity);
            for (int i = 0; i < count; i++)
            {
                node.Keys.Add(ReadKey(r));
                node.RowIds.Add(r.ReadInt32());
                if (!node.IsLeaf) node.Children.Add(r.ReadInt32());
            }
            return node;
        }

        /// <summary>
        /// Writes the header (it is kept in memory between changes) and flushes the file.
        /// If the program stops before this, the entry count in the header does not match the
        /// table and the index is rebuilt when the database is opened.
        /// </summary>
        public void Flush()
        {
            if (_headerDirty) WriteHeader();
            _headerDirty = false;
            _file.Flush();
        }

        public void Dispose()
        {
            try
            {
                if (_headerDirty) WriteHeader();
            }
            finally
            {
                _file.Dispose();
            }
        }

        // ------------------------------------------------------------------ helpers

        private static int Compare(Value k1, int r1, Value k2, int r2)
        {
            int c = k1.CompareTo(k2);
            if (c != 0) return c;
            return r1 < r2 ? -1 : (r1 > r2 ? 1 : 0);
        }

        /// <summary>Number of entries in the node that are ≤ (key, rowId) (binary search).</summary>
        private static int UpperBound(Node node, Value key, int rowId)
        {
            int lo = 0, hi = node.Keys.Count;
            while (lo < hi)
            {
                int mid = (lo + hi) / 2;
                if (Compare(node.Keys[mid], node.RowIds[mid], key, rowId) <= 0) lo = mid + 1;
                else hi = mid;
            }
            return lo;
        }

        private int KeySize(Value key)
        {
            switch (KeyType)
            {
                case DataType.Int: return 8;
                case DataType.Date: return 4;
                default: return 2 + 2 * key.Str.Length;
            }
        }

        private int NodeSize(Node node)
        {
            int size = NodeHeaderSize;
            int extra = node.IsLeaf ? 4 : 8;
            for (int i = 0; i < node.Keys.Count; i++) size += KeySize(node.Keys[i]) + extra;
            return size;
        }

        private Value ReadKey(ByteReader r)
        {
            switch (KeyType)
            {
                case DataType.Int: return Value.Int(r.ReadInt64());
                case DataType.Date: return Value.Date(r.ReadInt32());
                default:
                    int length = r.ReadUInt16();
                    if (length > MaxStringKeyChars) throw new CorruptDataException("Invalid key length in index.");
                    char[] chars = new char[length];
                    for (int i = 0; i < length; i++) chars[i] = (char)r.ReadUInt16();
                    return Value.String(new string(chars));
            }
        }

        private void WriteNode(Node node)
        {
            for (int i = 0; i < PageSize; i++) _page[i] = 0;
            _page[0] = node.IsLeaf ? LeafType : InternalType;
            Bytes.WriteUInt16(_page, 2, node.Keys.Count);
            Bytes.WriteInt32(_page, 4, node.IsLeaf ? node.Next : node.Children[0]);
            int p = NodeHeaderSize;
            for (int i = 0; i < node.Keys.Count; i++)
            {
                Value key = node.Keys[i];
                switch (KeyType)
                {
                    case DataType.Int:
                        Bytes.WriteInt64(_page, p, key.Number);
                        p += 8;
                        break;
                    case DataType.Date:
                        Bytes.WriteInt32(_page, p, (int)key.Number);
                        p += 4;
                        break;
                    default:
                        Bytes.WriteUInt16(_page, p, key.Str.Length);
                        p += 2;
                        for (int c = 0; c < key.Str.Length; c++)
                        {
                            Bytes.WriteUInt16(_page, p, key.Str[c]);
                            p += 2;
                        }
                        break;
                }
                Bytes.WriteInt32(_page, p, node.RowIds[i]);
                p += 4;
                if (!node.IsLeaf)
                {
                    Bytes.WriteInt32(_page, p, node.Children[i + 1]);
                    p += 4;
                }
            }
            Bytes.WriteUInt32(_page, CrcOffset, Hashing.Crc32(_page, 0, CrcOffset));
            _file.Write((long)node.Page * PageSize, _page, 0, PageSize);
        }

        private void ReadPage(int page)
        {
            _file.Read((long)page * PageSize, _page, 0, PageSize);
            if (Hashing.Crc32(_page, 0, CrcOffset) != Bytes.ReadUInt32(_page, CrcOffset))
                throw new CorruptDataException("Checksum mismatch in index page " + Text.FromLong(page) + " of '"
                    + System.IO.Path.GetFileName(_file.Path) + "'.");
        }

        private void WriteHeader()
        {
            for (int i = 0; i < PageSize; i++) _page[i] = 0;
            Bytes.WriteUInt32(_page, 0, Magic);
            Bytes.WriteUInt16(_page, 4, Version);
            _page[6] = (byte)KeyType;
            Bytes.WriteInt32(_page, 8, Root);
            Bytes.WriteInt32(_page, 12, PageCount);
            Bytes.WriteInt64(_page, 16, EntryCount);
            Bytes.WriteInt32(_page, 24, Height);
            Bytes.WriteUInt32(_page, CrcOffset, Hashing.Crc32(_page, 0, CrcOffset));
            _file.Write(0, _page, 0, PageSize);
        }

        private void ReadHeader()
        {
            string name = System.IO.Path.GetFileName(_file.Path);
            ReadPage(0);
            if (Bytes.ReadUInt32(_page, 0) != Magic) throw new CorruptDataException("'" + name + "' is not an index file.");
            if (Bytes.ReadUInt16(_page, 4) != Version) throw new CorruptDataException("Unsupported version of '" + name + "'.");
            if (_page[6] != (byte)KeyType) throw new CorruptDataException("Index '" + name + "' has the wrong key type.");
            Root = Bytes.ReadInt32(_page, 8);
            PageCount = Bytes.ReadInt32(_page, 12);
            EntryCount = Bytes.ReadInt64(_page, 16);
            Height = Bytes.ReadInt32(_page, 24);
            if (PageCount < 2 || Root < 1 || Root >= PageCount || EntryCount < 0 || Height < 1
                || _file.Length < (long)PageCount * PageSize)
                throw new CorruptDataException("Invalid header values in '" + name + "'.");
        }
    }
}
