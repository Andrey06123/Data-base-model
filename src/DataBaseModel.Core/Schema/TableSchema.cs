using DataBaseModel.Util;

namespace DataBaseModel.Schema
{
    /// <summary>Description of one column of a table.</summary>
    public sealed class Column
    {
        public Column(string name, DataType type, int maxLength = 0, bool hasDefault = false, Value defaultValue = default(Value))
        {
            Name = name;
            Type = type;
            MaxLength = maxLength;
            HasDefault = hasDefault;
            Default = defaultValue;
        }

        public string Name { get; }

        public DataType Type { get; }

        /// <summary>Maximum number of characters of a string column; 0 means no limit.</summary>
        public int MaxLength { get; }

        public bool HasDefault { get; }

        public Value Default { get; }

        public string TypeText =>
            Type == DataType.String && MaxLength > 0
                ? "string(" + Text.FromLong(MaxLength) + ")"
                : DataTypes.Name(Type);

        public override string ToString() =>
            Name + ":" + TypeText + (HasDefault ? " default " + Default.ToLiteral() : "");
    }

    /// <summary>An index over one column of a table.</summary>
    public sealed class IndexDefinition
    {
        public IndexDefinition(string name, string column)
        {
            Name = name;
            Column = column;
        }

        public string Name { get; }

        public string Column { get; }
    }

    /// <summary>The metadata of a table: its name, columns and indexes.</summary>
    public sealed class TableSchema
    {
        private readonly Column[] _columns;
        private readonly DynamicArray<IndexDefinition> _indexes = new DynamicArray<IndexDefinition>();

        public TableSchema(string name, Column[] columns)
        {
            Name = name;
            _columns = columns;
        }

        public string Name { get; }

        public int ColumnCount => _columns.Length;

        public Column this[int index] => _columns[index];

        public int IndexCount => _indexes.Count;

        public IndexDefinition Index(int i) => _indexes[i];

        /// <summary>Position of the column with this name (case-insensitive), or -1.</summary>
        public int FindColumn(string name)
        {
            for (int i = 0; i < _columns.Length; i++)
                if (Text.EqualsIgnoreCase(_columns[i].Name, name)) return i;
            return -1;
        }

        public int ColumnOrThrow(string name)
        {
            int i = FindColumn(name);
            if (i < 0) throw new DbException("Table '" + Name + "' has no column '" + name + "'.");
            return i;
        }

        internal void AddIndex(IndexDefinition index) => _indexes.Add(index);

        internal void RemoveIndex(string name)
        {
            for (int i = 0; i < _indexes.Count; i++)
            {
                if (Text.EqualsIgnoreCase(_indexes[i].Name, name))
                {
                    _indexes.RemoveAt(i);
                    return;
                }
            }
        }

        public override string ToString()
        {
            TextBuilder sb = new TextBuilder();
            sb.Append(Name).Append('(');
            for (int i = 0; i < _columns.Length; i++)
            {
                if (i > 0) sb.Append(", ");
                sb.Append(_columns[i].ToString());
            }
            return sb.Append(')').ToString();
        }
    }
}
