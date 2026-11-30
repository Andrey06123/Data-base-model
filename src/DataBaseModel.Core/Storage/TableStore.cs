using System;
using System.Collections.Generic;
using System.IO;
using DataBaseModel.Schema;
using DataBaseModel.Util;

namespace DataBaseModel.Storage
{
    /// <summary>A row together with its row number.</summary>
    public struct StoredRow
    {
        public int RowId;
        public Value[] Values;

        public StoredRow(int rowId, Value[] values)
        {
            RowId = rowId;
            Values = values;
        }
    }

    /// <summary>
    /// One table on disk: the schema file, the row directory and the data heap.
    /// Rows are read one at a time (or a bounded batch of directory slots at a time while
    /// scanning), so the table is never loaded into memory as a whole.
    /// </summary>
    internal sealed class TableStore : IDisposable
    {
        private const int ScanBatch = 1024;

        private readonly string _directory;
        private RowDirectory _rows;
        private DataHeap _data;

        private TableStore(string directory, TableSchema schema)
        {
            _directory = directory;
            Schema = schema;
        }

        public TableSchema Schema { get; }

        public int RowCount => _rows.LiveCount;

        public int SlotCount => _rows.SlotCount;

        internal RowDirectory Rows => _rows;

        internal DataHeap Data => _data;

        public string SchemaPath => SchemaPathFor(_directory, Schema.Name);

        public string RowsPath => Path.Combine(_directory, Schema.Name + ".rows");

        public string DataPath => Path.Combine(_directory, Schema.Name + ".data");

        public static string SchemaPathFor(string directory, string table) => Path.Combine(directory, table + ".schema");

        public static TableStore Create(string directory, TableSchema schema)
        {
            TableStore t = new TableStore(directory, schema);
            DeleteFiles(t);
            try
            {
                t._rows = RowDirectory.Create(t.RowsPath);
                t._data = DataHeap.Create(t.DataPath);
                // The schema is written last: a table exists only when its schema file exists.
                SchemaFile.Write(t.SchemaPath, schema);
            }
            catch
            {
                t.Dispose();
                DeleteFiles(t);
                throw;
            }
            return t;
        }

        public static TableStore Open(string directory, TableSchema schema)
        {
            TableStore t = new TableStore(directory, schema);
            try
            {
                t._rows = RowDirectory.Open(t.RowsPath);
                t._data = DataHeap.Open(t.DataPath);
            }
            catch
            {
                t.Dispose();
                throw;
            }
            return t;
        }

        public void SaveSchema() => SchemaFile.Write(SchemaPath, Schema);

        public int Insert(Value[] row)
        {
            byte[] record = RecordCodec.Encode(Schema, row);
            int rowId = _rows.NextRowId;
            long offset = _data.Write(rowId, record);
            int stored = _rows.Add(offset, record.Length, Hashing.Crc32(record));
            if (stored != rowId) throw new CorruptDataException("Row directory changed unexpectedly.");
            return rowId;
        }

        /// <summary>Reads one row; returns false when there is no such row.</summary>
        public bool TryRead(int rowId, out Value[] row)
        {
            RowDirectory.Entry e = _rows.Read(rowId);
            if (!e.IsLive)
            {
                row = null;
                return false;
            }
            row = ReadEntry(rowId, e);
            return true;
        }

        /// <summary>Deletes one row; returns false when there is no such row.</summary>
        public bool Delete(int rowId)
        {
            RowDirectory.Entry e = _rows.Read(rowId);
            if (!e.IsLive) return false;
            _data.Free(e.Offset);
            _rows.Free(rowId);
            return true;
        }

        /// <summary>Streams all live rows in row number order.</summary>
        public IEnumerable<StoredRow> Scan()
        {
            RowDirectory.Entry[] batch = new RowDirectory.Entry[ScanBatch];
            int slotCount = _rows.SlotCount;
            for (int first = 1; first <= slotCount; first += ScanBatch)
            {
                int count = slotCount - first + 1;
                if (count > ScanBatch) count = ScanBatch;
                _rows.ReadRange(first, count, batch);
                for (int i = 0; i < count; i++)
                {
                    if (!batch[i].IsLive) continue;
                    int rowId = first + i;
                    yield return new StoredRow(rowId, ReadEntry(rowId, batch[i]));
                }
            }
        }

        public void Flush()
        {
            _rows.Flush();
            _data.Flush();
        }

        public void Dispose()
        {
            if (_rows != null) _rows.Dispose();
            if (_data != null) _data.Dispose();
            _rows = null;
            _data = null;
        }

        /// <summary>Closes the table and deletes its files.</summary>
        public void Drop()
        {
            Dispose();
            DeleteFiles(this);
        }

        private Value[] ReadEntry(int rowId, RowDirectory.Entry e)
        {
            byte[] record = _data.Read(e.Offset, e.Length, rowId);
            if (Hashing.Crc32(record) != e.Crc)
                throw new CorruptDataException("Checksum mismatch in row " + Text.FromLong(rowId) + " of table '" + Schema.Name + "'.");
            return RecordCodec.Decode(Schema, record, 0, record.Length);
        }

        private static void DeleteFiles(TableStore t)
        {
            // The schema goes first so that a crash in the middle leaves no half-table behind.
            DeleteFile(t.SchemaPath);
            DeleteFile(t.RowsPath);
            DeleteFile(t.DataPath);
        }

        private static void DeleteFile(string path)
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }
}
