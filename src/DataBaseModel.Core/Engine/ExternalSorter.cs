using System;
using System.Collections.Generic;
using System.IO;
using DataBaseModel.Schema;
using DataBaseModel.Storage;
using DataBaseModel.Util;

namespace DataBaseModel.Engine
{
    /// <summary>
    /// External merge sort for query results (ORDER BY, DISTINCT). Rows are collected in a
    /// bounded buffer; when it is full the buffer is sorted and written to a temporary "run"
    /// file. At the end the runs are merged with a min-heap (k-way merge), so a result of any
    /// size is sorted with bounded memory.
    /// </summary>
    internal sealed class ExternalSorter : IDisposable
    {
        private const int MaxBufferedRows = 20000;
        private const long MaxBufferedBytes = 8 * 1024 * 1024;

        private readonly DataType[] _types;
        private readonly Comparison<StoredRow> _compare;
        private readonly DynamicArray<StoredRow> _buffer = new DynamicArray<StoredRow>();
        private readonly DynamicArray<string> _runs = new DynamicArray<string>();
        private long _bufferedBytes;
        private static long _runCounter;

        public ExternalSorter(DataType[] types, Comparison<StoredRow> compare)
        {
            _types = types;
            _compare = compare;
        }

        /// <summary>Number of temporary files written (for tests and diagnostics).</summary>
        public int RunCount => _runs.Count;

        public void Add(StoredRow row)
        {
            _buffer.Add(row);
            _bufferedBytes += 16;
            for (int i = 0; i < row.Values.Length; i++)
                _bufferedBytes += row.Values[i].Type == DataType.String ? 24 + row.Values[i].Str.Length * 2 : 16;
            if (_buffer.Count >= MaxBufferedRows || _bufferedBytes >= MaxBufferedBytes) SpillRun();
        }

        /// <summary>Returns the rows in order. Call once, after all rows were added.</summary>
        public IEnumerable<StoredRow> Sorted()
        {
            Sorting.Sort(_buffer, _compare);
            if (_runs.Count == 0)
            {
                for (int i = 0; i < _buffer.Count; i++) yield return _buffer[i];
                yield break;
            }
            if (_buffer.Count > 0) SpillRun();

            RunReader[] readers = new RunReader[_runs.Count];
            try
            {
                MinHeap<RunReader> heap = new MinHeap<RunReader>((a, b) =>
                {
                    int c = _compare(a.Current, b.Current);
                    return c != 0 ? c : a.Index - b.Index; // keeps the merge stable
                });
                for (int i = 0; i < readers.Length; i++)
                {
                    readers[i] = new RunReader(_runs[i], i, _types);
                    if (readers[i].MoveNext()) heap.Push(readers[i]);
                }
                while (heap.Count > 0)
                {
                    RunReader r = heap.Pop();
                    yield return r.Current;
                    if (r.MoveNext()) heap.Push(r);
                }
            }
            finally
            {
                for (int i = 0; i < readers.Length; i++)
                    if (readers[i] != null) readers[i].Dispose();
            }
        }

        public void Dispose()
        {
            for (int i = 0; i < _runs.Count; i++)
            {
                try { File.Delete(_runs[i]); }
                catch (IOException) { }
            }
            _runs.Clear();
        }

        private void SpillRun()
        {
            Sorting.Sort(_buffer, _compare);
            long unique = System.Threading.Interlocked.Increment(ref _runCounter);
            string path = Path.Combine(Path.GetTempPath(), "dbm-sort-" + Text.FromLong(Environment.ProcessId) + "-"
                + Text.FromLong(unique) + ".run");
            if (File.Exists(path)) File.Delete(path); // left over from an earlier process with the same id
            _runs.Add(path);
            using (FileStream fs = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536))
            {
                for (int i = 0; i < _buffer.Count; i++)
                {
                    ByteWriter w = new ByteWriter(64);
                    w.WriteInt32(0); // length, filled in below
                    w.WriteInt32(_buffer[i].RowId);
                    for (int c = 0; c < _types.Length; c++) RecordCodec.WriteValue(w, _buffer[i].Values[c]);
                    byte[] bytes = w.ToArray();
                    Bytes.WriteInt32(bytes, 0, bytes.Length - 4);
                    fs.Write(bytes, 0, bytes.Length);
                }
            }
            _buffer.Clear();
            _bufferedBytes = 0;
        }

        /// <summary>Reads the rows of one run file sequentially.</summary>
        private sealed class RunReader : IDisposable
        {
            private readonly FileStream _stream;
            private readonly DataType[] _types;
            private readonly byte[] _lengthBytes = new byte[4];

            public RunReader(string path, int index, DataType[] types)
            {
                _stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None, 65536);
                Index = index;
                _types = types;
            }

            public int Index { get; }

            public StoredRow Current { get; private set; }

            public bool MoveNext()
            {
                if (!ReadExactly(_lengthBytes, 4, true)) return false;
                byte[] data = new byte[Bytes.ReadInt32(_lengthBytes, 0)];
                ReadExactly(data, data.Length, false);
                ByteReader r = new ByteReader(data);
                int rowId = r.ReadInt32();
                Value[] values = new Value[_types.Length];
                for (int c = 0; c < values.Length; c++) values[c] = RecordCodec.ReadValue(r, _types[c]);
                Current = new StoredRow(rowId, values);
                return true;
            }

            public void Dispose() => _stream.Dispose();

            private bool ReadExactly(byte[] buffer, int count, bool allowEnd)
            {
                int done = 0;
                while (done < count)
                {
                    int n = _stream.Read(buffer, done, count - done);
                    if (n <= 0)
                    {
                        if (allowEnd && done == 0) return false;
                        throw new CorruptDataException("A temporary sort file is truncated.");
                    }
                    done += n;
                }
                return true;
            }
        }
    }
}
