using DataBaseModel.Schema;
using DataBaseModel.Util;

namespace DataBaseModel.Storage
{
    /// <summary>
    /// Binary form of a row: column count (u16), then the columns in schema order:
    /// int = 8 bytes, date = 4 bytes (day number), string = var-length byte count + UTF-8.
    /// </summary>
    internal static class RecordCodec
    {
        public static byte[] Encode(TableSchema schema, Value[] row)
        {
            ByteWriter w = new ByteWriter(64);
            w.WriteUInt16(schema.ColumnCount);
            for (int i = 0; i < schema.ColumnCount; i++) WriteValue(w, row[i]);
            return w.ToArray();
        }

        public static Value[] Decode(TableSchema schema, byte[] data, int offset, int length)
        {
            ByteReader r = new ByteReader(data, offset, length);
            if (r.ReadUInt16() != schema.ColumnCount) throw new CorruptDataException("Record does not match the table schema.");
            Value[] row = new Value[schema.ColumnCount];
            for (int i = 0; i < row.Length; i++) row[i] = ReadValue(r, schema[i].Type);
            if (!r.AtEnd) throw new CorruptDataException("Record has unexpected trailing data.");
            return row;
        }

        public static void WriteValue(ByteWriter w, Value v)
        {
            switch (v.Type)
            {
                case DataType.Int: w.WriteInt64(v.Number); break;
                case DataType.Date: w.WriteInt32((int)v.Number); break;
                default: w.WriteString(v.Str); break;
            }
        }

        public static Value ReadValue(ByteReader r, DataType type)
        {
            switch (type)
            {
                case DataType.Int: return Value.Int(r.ReadInt64());
                case DataType.Date: return Value.Date(r.ReadInt32());
                default: return Value.String(r.ReadString());
            }
        }
    }
}
