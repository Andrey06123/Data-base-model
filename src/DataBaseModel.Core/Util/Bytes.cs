using System;

namespace DataBaseModel.Util
{
    /// <summary>Little-endian encoding of integers into byte arrays.</summary>
    public static class Bytes
    {
        public static void WriteUInt16(byte[] b, int o, int v)
        {
            b[o] = (byte)v;
            b[o + 1] = (byte)(v >> 8);
        }

        public static int ReadUInt16(byte[] b, int o) => b[o] | (b[o + 1] << 8);

        public static void WriteInt32(byte[] b, int o, int v)
        {
            b[o] = (byte)v;
            b[o + 1] = (byte)(v >> 8);
            b[o + 2] = (byte)(v >> 16);
            b[o + 3] = (byte)(v >> 24);
        }

        public static int ReadInt32(byte[] b, int o) =>
            b[o] | (b[o + 1] << 8) | (b[o + 2] << 16) | (b[o + 3] << 24);

        public static void WriteUInt32(byte[] b, int o, uint v) => WriteInt32(b, o, (int)v);

        public static uint ReadUInt32(byte[] b, int o) => (uint)ReadInt32(b, o);

        public static void WriteInt64(byte[] b, int o, long v)
        {
            WriteInt32(b, o, (int)v);
            WriteInt32(b, o + 4, (int)(v >> 32));
        }

        public static long ReadInt64(byte[] b, int o) =>
            (uint)ReadInt32(b, o) | ((long)ReadInt32(b, o + 4) << 32);
    }

    /// <summary>Serialises values into a growable byte buffer.</summary>
    public sealed class ByteWriter
    {
        private byte[] _buffer;
        private int _length;

        public ByteWriter(int capacity = 64)
        {
            _buffer = new byte[capacity < 8 ? 8 : capacity];
        }

        public int Length => _length;

        public void WriteByte(byte v)
        {
            Ensure(1);
            _buffer[_length++] = v;
        }

        public void WriteBool(bool v) => WriteByte(v ? (byte)1 : (byte)0);

        public void WriteUInt16(int v)
        {
            Ensure(2);
            Bytes.WriteUInt16(_buffer, _length, v);
            _length += 2;
        }

        public void WriteInt32(int v)
        {
            Ensure(4);
            Bytes.WriteInt32(_buffer, _length, v);
            _length += 4;
        }

        public void WriteUInt32(uint v) => WriteInt32((int)v);

        public void WriteInt64(long v)
        {
            Ensure(8);
            Bytes.WriteInt64(_buffer, _length, v);
            _length += 8;
        }

        /// <summary>Unsigned LEB128 variable-length integer (1 byte for values below 128).</summary>
        public void WriteVarUInt(uint v)
        {
            while (v >= 0x80)
            {
                WriteByte((byte)(v | 0x80));
                v >>= 7;
            }
            WriteByte((byte)v);
        }

        /// <summary>A string as a variable-length byte count followed by UTF-8 bytes.</summary>
        public void WriteString(string s)
        {
            int count = Utf8.ByteCount(s);
            WriteVarUInt((uint)count);
            Ensure(count);
            Utf8.Encode(s, _buffer, _length);
            _length += count;
        }

        public void WriteBytes(byte[] data, int offset, int count)
        {
            Ensure(count);
            for (int i = 0; i < count; i++) _buffer[_length++] = data[offset + i];
        }

        public byte[] ToArray()
        {
            byte[] result = new byte[_length];
            for (int i = 0; i < _length; i++) result[i] = _buffer[i];
            return result;
        }

        private void Ensure(int extra)
        {
            if (_length + extra <= _buffer.Length) return;
            int capacity = _buffer.Length * 2;
            if (capacity < _length + extra) capacity = _length + extra;
            byte[] bigger = new byte[capacity];
            for (int i = 0; i < _length; i++) bigger[i] = _buffer[i];
            _buffer = bigger;
        }
    }

    /// <summary>Reads values written by <see cref="ByteWriter"/>; any overrun means corrupted data.</summary>
    public sealed class ByteReader
    {
        private readonly byte[] _data;
        private readonly int _end;
        private int _pos;

        public ByteReader(byte[] data) : this(data, 0, data.Length) { }

        public ByteReader(byte[] data, int offset, int length)
        {
            _data = data;
            _pos = offset;
            _end = offset + length;
        }

        public int Position => _pos;

        public bool AtEnd => _pos >= _end;

        public byte ReadByte()
        {
            Need(1);
            return _data[_pos++];
        }

        public bool ReadBool() => ReadByte() != 0;

        public int ReadUInt16()
        {
            Need(2);
            int v = Bytes.ReadUInt16(_data, _pos);
            _pos += 2;
            return v;
        }

        public int ReadInt32()
        {
            Need(4);
            int v = Bytes.ReadInt32(_data, _pos);
            _pos += 4;
            return v;
        }

        public uint ReadUInt32() => (uint)ReadInt32();

        public long ReadInt64()
        {
            Need(8);
            long v = Bytes.ReadInt64(_data, _pos);
            _pos += 8;
            return v;
        }

        public uint ReadVarUInt()
        {
            uint result = 0;
            int shift = 0;
            while (true)
            {
                byte b = ReadByte();
                result |= (uint)(b & 0x7F) << shift;
                if ((b & 0x80) == 0) return result;
                shift += 7;
                if (shift > 28) throw new CorruptDataException("Invalid variable-length integer.");
            }
        }

        public string ReadString()
        {
            uint count = ReadVarUInt();
            if (count > (uint)(_end - _pos)) throw new CorruptDataException("String length is out of range.");
            string s = Utf8.Decode(_data, _pos, (int)count);
            _pos += (int)count;
            return s;
        }

        private void Need(int count)
        {
            if (_pos + count > _end) throw new CorruptDataException("Unexpected end of data.");
        }
    }
}
