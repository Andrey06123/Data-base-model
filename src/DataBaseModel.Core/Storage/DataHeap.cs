using System;
using DataBaseModel.Util;

namespace DataBaseModel.Storage
{
    /// <summary>
    /// The data file of a table (&lt;Table&gt;.data). Records have variable length and are kept
    /// in blocks whose sizes come from a fixed set of size classes:
    ///   32, 48, 64, 96, 128, 192, 256, 384, ... (class k: 32·2^(k/2) for even k, 48·2^(k/2) for odd k).
    /// A record goes into the smallest class that fits it, so at most about a third of a block
    /// is unused. Every class has its own list of free blocks; a deleted block is pushed on the
    /// list of its class and is handed out again to the next record of the same class in O(1).
    /// This is the chosen compromise between space usage (bounded waste per record) and fast
    /// reuse of freed space (no searching, no fragmentation inside the class).
    ///
    /// Header (512 bytes):
    ///   0 magic "DBTD"   4 version u16   8 end of the used area i64   16 bytes in free blocks i64
    ///   24 heads of the free lists, ClassCount × i64 (0 = empty)
    ///   508 CRC-32 of bytes 0..507
    /// Block:
    ///   0 status (0x55 used / 0xFE free)   1 size class   2 reserved u16
    ///   4 row number of the owner i32 (0 when free)
    ///   8 used: record bytes;  free: offset of the next free block of the class i64
    /// </summary>
    internal sealed class DataHeap : IDisposable
    {
        public const int HeaderSize = 512;
        public const int BlockHeaderSize = 8;
        public const int ClassCount = 40;
        public const int MaxRecordSize = 16 * 1024 * 1024;
        public const byte UsedMark = 0x55;
        public const byte FreeMark = 0xFE;
        private const uint Magic = 0x44544244; // "DBTD"
        private const int Version = 1;

        private readonly RandomAccessFile _file;
        private readonly long[] _freeHeads = new long[ClassCount];

        private DataHeap(RandomAccessFile file)
        {
            _file = file;
        }

        /// <summary>Offset where the next new block will be appended.</summary>
        public long End { get; private set; }

        /// <summary>Total size of the blocks currently on the free lists.</summary>
        public long FreeBytes { get; private set; }

        public long FileSize => _file.Length;

        public long FreeHead(int sizeClass) => _freeHeads[sizeClass];

        public static int ClassSize(int sizeClass) => (sizeClass % 2 == 0 ? 32 : 48) << (sizeClass / 2);

        public static int ClassFor(int blockBytes)
        {
            for (int k = 0; k < ClassCount; k++)
                if (ClassSize(k) >= blockBytes) return k;
            throw new DbException("The row is too large.");
        }

        public static DataHeap Create(string path)
        {
            DataHeap h = new DataHeap(RandomAccessFile.Create(path)) { End = HeaderSize };
            h.WriteHeader();
            return h;
        }

        public static DataHeap Open(string path)
        {
            DataHeap h = new DataHeap(RandomAccessFile.Open(path));
            try
            {
                h.ReadHeader();
            }
            catch
            {
                h.Dispose();
                throw;
            }
            return h;
        }

        /// <summary>Stores a record and returns the offset of its block.</summary>
        public long Write(int rowId, byte[] record)
        {
            if (record.Length > MaxRecordSize) throw new DbException("The row is larger than the maximum of 16 MB.");
            int k = ClassFor(record.Length + BlockHeaderSize);
            int size = ClassSize(k);
            long offset;
            if (_freeHeads[k] != 0)
            {
                offset = _freeHeads[k];
                byte[] head = new byte[16];
                _file.Read(offset, head, 0, 16);
                if (head[0] != FreeMark || head[1] != k)
                    throw new CorruptDataException("The free list of the data file is broken (offset " + Text.FromLong(offset) + ").");
                _freeHeads[k] = Bytes.ReadInt64(head, 8);
                FreeBytes -= size;
            }
            else
            {
                offset = End;
                End += size;
            }

            byte[] block = new byte[BlockHeaderSize + record.Length];
            block[0] = UsedMark;
            block[1] = (byte)k;
            Bytes.WriteInt32(block, 4, rowId);
            for (int i = 0; i < record.Length; i++) block[BlockHeaderSize + i] = record[i];
            _file.Write(offset, block, 0, block.Length);
            if (_file.Length < End) _file.SetLength(End);
            WriteHeader();
            return offset;
        }

        /// <summary>Reads the record stored in the block at <paramref name="offset"/>.</summary>
        public byte[] Read(long offset, int length, int expectedRowId)
        {
            if (offset < HeaderSize || offset >= End || length < 0 || length > MaxRecordSize)
                throw new CorruptDataException("Row " + Text.FromLong(expectedRowId) + " points outside the data file.");
            byte[] block = new byte[BlockHeaderSize + length];
            _file.Read(offset, block, 0, block.Length);
            if (block[0] != UsedMark || block[1] >= ClassCount || ClassSize(block[1]) < block.Length
                || Bytes.ReadInt32(block, 4) != expectedRowId)
                throw new CorruptDataException("The data block of row " + Text.FromLong(expectedRowId) + " is damaged.");
            byte[] record = new byte[length];
            for (int i = 0; i < length; i++) record[i] = block[BlockHeaderSize + i];
            return record;
        }

        /// <summary>Puts the block at <paramref name="offset"/> on the free list of its class.</summary>
        public void Free(long offset)
        {
            byte[] head = new byte[16];
            _file.Read(offset, head, 0, 2);
            if (head[0] != UsedMark || head[1] >= ClassCount)
                throw new CorruptDataException("Cannot free a damaged data block (offset " + Text.FromLong(offset) + ").");
            int k = head[1];
            head[0] = FreeMark;
            Bytes.WriteInt64(head, 8, _freeHeads[k]);
            _file.Write(offset, head, 0, 16);
            _freeHeads[k] = offset;
            FreeBytes += ClassSize(k);
            WriteHeader();
        }

        /// <summary>Reads the first 16 bytes of a block (used by the integrity check).</summary>
        public void ReadBlockHead(long offset, byte[] into) => _file.Read(offset, into, 0, 16);

        public void Flush() => _file.Flush();

        public void Dispose() => _file.Dispose();

        private void WriteHeader()
        {
            byte[] h = new byte[HeaderSize];
            Bytes.WriteUInt32(h, 0, Magic);
            Bytes.WriteUInt16(h, 4, Version);
            Bytes.WriteInt64(h, 8, End);
            Bytes.WriteInt64(h, 16, FreeBytes);
            for (int k = 0; k < ClassCount; k++) Bytes.WriteInt64(h, 24 + k * 8, _freeHeads[k]);
            Bytes.WriteUInt32(h, 508, Hashing.Crc32(h, 0, 508));
            _file.Write(0, h, 0, HeaderSize);
        }

        private void ReadHeader()
        {
            string name = System.IO.Path.GetFileName(_file.Path);
            byte[] h = new byte[HeaderSize];
            _file.Read(0, h, 0, HeaderSize);
            if (Bytes.ReadUInt32(h, 0) != Magic) throw new CorruptDataException("'" + name + "' is not a data file.");
            if (Hashing.Crc32(h, 0, 508) != Bytes.ReadUInt32(h, 508)) throw new CorruptDataException("Checksum mismatch in the header of '" + name + "'.");
            if (Bytes.ReadUInt16(h, 4) != Version) throw new CorruptDataException("Unsupported version of '" + name + "'.");
            End = Bytes.ReadInt64(h, 8);
            FreeBytes = Bytes.ReadInt64(h, 16);
            if (End < HeaderSize || End > _file.Length || FreeBytes < 0 || FreeBytes > End - HeaderSize)
                throw new CorruptDataException("Invalid header values in '" + name + "'.");
            for (int k = 0; k < ClassCount; k++)
            {
                long head = Bytes.ReadInt64(h, 24 + k * 8);
                if (head != 0 && (head < HeaderSize || head >= End))
                    throw new CorruptDataException("Invalid free list head in '" + name + "'.");
                _freeHeads[k] = head;
            }
        }
    }
}
