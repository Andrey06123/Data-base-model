using System;
using DataBaseModel.Util;

namespace DataBaseModel.Storage
{
    /// <summary>
    /// The row directory of a table (&lt;Table&gt;.rows): an array of fixed-size slots stored in
    /// a file. The row number is the slot number, so the location of row N is computed
    /// directly: HeaderSize + (N - 1) * EntrySize.
    ///
    /// Header (64 bytes):
    ///   0  magic "DBTR"      4  version u16
    ///   8  slot count i32    12 live row count i32    16 first free slot i32 (0 = none)
    ///   60 CRC-32 of bytes 0..59
    /// Slot (16 bytes):
    ///   live: offset of the record block in the data file (i64 > 0), record length (i32),
    ///         CRC-32 of the record (u32)
    ///   free: 0 (i64), number of the next free slot (i32), 0 (u32)
    /// Freed slots form a linked list and are reused by later inserts.
    /// </summary>
    internal sealed class RowDirectory : IDisposable
    {
        public const int HeaderSize = 64;
        public const int EntrySize = 16;
        private const uint Magic = 0x52544244; // "DBTR"
        private const int Version = 1;

        private readonly RandomAccessFile _file;
        private readonly byte[] _entry = new byte[EntrySize];

        private RowDirectory(RandomAccessFile file)
        {
            _file = file;
        }

        public int SlotCount { get; private set; }

        public int LiveCount { get; private set; }

        public int FreeSlotHead { get; private set; }

        public long FileSize => _file.Length;

        public struct Entry
        {
            public long Offset;
            public int Length;
            public uint Crc;

            public bool IsLive => Offset > 0;
        }

        public static RowDirectory Create(string path)
        {
            RowDirectory d = new RowDirectory(RandomAccessFile.Create(path));
            d.WriteHeader();
            return d;
        }

        public static RowDirectory Open(string path)
        {
            RowDirectory d = new RowDirectory(RandomAccessFile.Open(path));
            try
            {
                d.ReadHeader();
            }
            catch
            {
                d.Dispose();
                throw;
            }
            return d;
        }

        /// <summary>Reads the slot of a row; slots outside the directory are reported as not live.</summary>
        public Entry Read(int rowId)
        {
            if (rowId < 1 || rowId > SlotCount) return default(Entry);
            _file.Read(SlotOffset(rowId), _entry, 0, EntrySize);
            return Decode(_entry, 0);
        }

        /// <summary>Reads <paramref name="count"/> consecutive slots starting at <paramref name="firstRowId"/>.</summary>
        public void ReadRange(int firstRowId, int count, Entry[] into)
        {
            byte[] buffer = new byte[count * EntrySize];
            _file.Read(SlotOffset(firstRowId), buffer, 0, buffer.Length);
            for (int i = 0; i < count; i++) into[i] = Decode(buffer, i * EntrySize);
        }

        /// <summary>The number the next inserted row will get.</summary>
        public int NextRowId => FreeSlotHead != 0 ? FreeSlotHead : SlotCount + 1;

        /// <summary>Stores a new live row in the slot given by <see cref="NextRowId"/>.</summary>
        public int Add(long offset, int length, uint crc)
        {
            int rowId;
            if (FreeSlotHead != 0)
            {
                rowId = FreeSlotHead;
                Entry free = Read(rowId);
                if (free.IsLive || free.Length < 0 || free.Length > SlotCount)
                    throw new CorruptDataException("The free slot list of the row directory is broken.");
                FreeSlotHead = free.Length;
            }
            else
            {
                if (SlotCount == int.MaxValue) throw new DbException("The table is full.");
                rowId = SlotCount + 1;
                SlotCount = rowId;
            }
            WriteEntry(rowId, offset, length, crc);
            LiveCount++;
            WriteHeader();
            return rowId;
        }

        public void Free(int rowId)
        {
            WriteEntry(rowId, 0, FreeSlotHead, 0);
            FreeSlotHead = rowId;
            LiveCount--;
            WriteHeader();
        }

        public void Flush() => _file.Flush();

        public void Dispose() => _file.Dispose();

        private static long SlotOffset(int rowId) => HeaderSize + (long)(rowId - 1) * EntrySize;

        private static Entry Decode(byte[] b, int o) => new Entry
        {
            Offset = Bytes.ReadInt64(b, o),
            Length = Bytes.ReadInt32(b, o + 8),
            Crc = Bytes.ReadUInt32(b, o + 12),
        };

        private void WriteEntry(int rowId, long offset, int length, uint crc)
        {
            Bytes.WriteInt64(_entry, 0, offset);
            Bytes.WriteInt32(_entry, 8, length);
            Bytes.WriteUInt32(_entry, 12, crc);
            _file.Write(SlotOffset(rowId), _entry, 0, EntrySize);
        }

        private void WriteHeader()
        {
            byte[] h = new byte[HeaderSize];
            Bytes.WriteUInt32(h, 0, Magic);
            Bytes.WriteUInt16(h, 4, Version);
            Bytes.WriteInt32(h, 8, SlotCount);
            Bytes.WriteInt32(h, 12, LiveCount);
            Bytes.WriteInt32(h, 16, FreeSlotHead);
            Bytes.WriteUInt32(h, 60, Hashing.Crc32(h, 0, 60));
            _file.Write(0, h, 0, HeaderSize);
        }

        private void ReadHeader()
        {
            string name = System.IO.Path.GetFileName(_file.Path);
            byte[] h = new byte[HeaderSize];
            _file.Read(0, h, 0, HeaderSize);
            if (Bytes.ReadUInt32(h, 0) != Magic) throw new CorruptDataException("'" + name + "' is not a row directory file.");
            if (Hashing.Crc32(h, 0, 60) != Bytes.ReadUInt32(h, 60)) throw new CorruptDataException("Checksum mismatch in the header of '" + name + "'.");
            if (Bytes.ReadUInt16(h, 4) != Version) throw new CorruptDataException("Unsupported version of '" + name + "'.");
            SlotCount = Bytes.ReadInt32(h, 8);
            LiveCount = Bytes.ReadInt32(h, 12);
            FreeSlotHead = Bytes.ReadInt32(h, 16);
            if (SlotCount < 0 || LiveCount < 0 || LiveCount > SlotCount || FreeSlotHead < 0 || FreeSlotHead > SlotCount)
                throw new CorruptDataException("Invalid header values in '" + name + "'.");
            if (_file.Length < HeaderSize + (long)SlotCount * EntrySize)
                throw new CorruptDataException("'" + name + "' is shorter than its header says.");
        }
    }
}
