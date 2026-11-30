using System.IO;
using DataBaseModel.Schema;
using DataBaseModel.Util;

namespace DataBaseModel.Storage
{
    /// <summary>
    /// Reads and writes the metadata file of a table (&lt;Table&gt;.schema).
    ///
    /// Layout (little-endian):
    ///   magic "DBTS" | version u16 | payload length i32 | payload | CRC-32 of payload
    /// Payload:
    ///   table name | column count | for each column: name, type (byte), max length i32,
    ///   has default (byte), default value | index count | for each index: name, column name
    /// Strings are a variable-length byte count followed by UTF-8 bytes.
    /// The file is written to a temporary file first and then moved over the old one,
    /// so a crash never leaves a half-written schema.
    /// </summary>
    internal static class SchemaFile
    {
        private const uint Magic = 0x53544244; // "DBTS"
        private const int Version = 1;

        public static void Write(string path, TableSchema schema)
        {
            ByteWriter p = new ByteWriter(256);
            p.WriteString(schema.Name);
            p.WriteVarUInt((uint)schema.ColumnCount);
            for (int i = 0; i < schema.ColumnCount; i++)
            {
                Column c = schema[i];
                p.WriteString(c.Name);
                p.WriteByte((byte)c.Type);
                p.WriteInt32(c.MaxLength);
                p.WriteBool(c.HasDefault);
                if (c.HasDefault) RecordCodec.WriteValue(p, c.Default);
            }
            p.WriteVarUInt((uint)schema.IndexCount);
            for (int i = 0; i < schema.IndexCount; i++)
            {
                p.WriteString(schema.Index(i).Name);
                p.WriteString(schema.Index(i).Column);
            }
            byte[] payload = p.ToArray();

            ByteWriter f = new ByteWriter(payload.Length + 14);
            f.WriteUInt32(Magic);
            f.WriteUInt16(Version);
            f.WriteInt32(payload.Length);
            f.WriteBytes(payload, 0, payload.Length);
            f.WriteUInt32(Hashing.Crc32(payload));

            string temp = path + ".tmp";
            File.WriteAllBytes(temp, f.ToArray());
            File.Move(temp, path, true);
        }

        public static TableSchema Read(string path)
        {
            byte[] data = File.ReadAllBytes(path);
            string file = Path.GetFileName(path);
            if (data.Length < 14) throw new CorruptDataException("Schema file '" + file + "' is truncated.");
            if (Bytes.ReadUInt32(data, 0) != Magic) throw new CorruptDataException("'" + file + "' is not a schema file.");
            if (Bytes.ReadUInt16(data, 4) != Version) throw new CorruptDataException("Unsupported schema version in '" + file + "'.");
            int length = Bytes.ReadInt32(data, 6);
            if (length < 0 || length != data.Length - 14) throw new CorruptDataException("Schema file '" + file + "' has a wrong length.");
            if (Hashing.Crc32(data, 10, length) != Bytes.ReadUInt32(data, 10 + length))
                throw new CorruptDataException("Checksum mismatch in schema file '" + file + "'.");

            ByteReader r = new ByteReader(data, 10, length);
            string name = r.ReadString();
            uint count = r.ReadVarUInt();
            if (count == 0 || count > 4096) throw new CorruptDataException("Invalid column count in '" + file + "'.");
            Column[] columns = new Column[count];
            for (int i = 0; i < columns.Length; i++)
            {
                string colName = r.ReadString();
                byte type = r.ReadByte();
                if (type < 1 || type > 3) throw new CorruptDataException("Invalid column type in '" + file + "'.");
                int maxLength = r.ReadInt32();
                bool hasDefault = r.ReadBool();
                Value def = hasDefault ? RecordCodec.ReadValue(r, (DataType)type) : default(Value);
                columns[i] = new Column(colName, (DataType)type, maxLength, hasDefault, def);
            }
            TableSchema schema = new TableSchema(name, columns);
            uint indexCount = r.ReadVarUInt();
            for (uint i = 0; i < indexCount; i++)
            {
                string indexName = r.ReadString();
                string column = r.ReadString();
                if (schema.FindColumn(column) < 0) throw new CorruptDataException("Index '" + indexName + "' refers to a missing column.");
                schema.AddIndex(new IndexDefinition(indexName, column));
            }
            if (!r.AtEnd) throw new CorruptDataException("Unexpected data at the end of '" + file + "'.");
            return schema;
        }
    }
}
