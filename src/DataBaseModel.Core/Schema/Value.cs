using DataBaseModel.Util;

namespace DataBaseModel.Schema
{
    /// <summary>The column types supported by the DBMS.</summary>
    public enum DataType : byte
    {
        Int = 1,
        Date = 2,
        String = 3,
    }

    public static class DataTypes
    {
        public static string Name(DataType t)
        {
            switch (t)
            {
                case DataType.Int: return "int";
                case DataType.Date: return "date";
                default: return "string";
            }
        }

        public static bool TryParse(string name, out DataType type)
        {
            string n = Text.ToUpper(name);
            if (Text.Equals(n, "INT") || Text.Equals(n, "INTEGER") || Text.Equals(n, "NUMBER"))
            {
                type = DataType.Int;
                return true;
            }
            if (Text.Equals(n, "DATE"))
            {
                type = DataType.Date;
                return true;
            }
            if (Text.Equals(n, "STRING") || Text.Equals(n, "TEXT") || Text.Equals(n, "VARCHAR"))
            {
                type = DataType.String;
                return true;
            }
            type = DataType.Int;
            return false;
        }
    }

    /// <summary>
    /// A single typed value. Int holds a 64-bit integer, Date holds the day number
    /// (see <see cref="Dates"/>) in <see cref="Number"/>, String holds <see cref="Str"/>.
    /// </summary>
    public readonly struct Value
    {
        public readonly DataType Type;
        public readonly long Number;
        public readonly string Str;

        private Value(DataType type, long number, string str)
        {
            Type = type;
            Number = number;
            Str = str;
        }

        public static Value Int(long v) => new Value(DataType.Int, v, null);

        public static Value Date(int days) => new Value(DataType.Date, days, null);

        public static Value String(string s) => new Value(DataType.String, 0, s ?? "");

        /// <summary>Compares two values of the same type.</summary>
        public int CompareTo(Value other)
        {
            if (Type == DataType.String) return Text.Compare(Str, other.Str);
            return Number < other.Number ? -1 : (Number > other.Number ? 1 : 0);
        }

        public bool SameAs(Value other) => Type == other.Type && CompareTo(other) == 0;

        public override string ToString()
        {
            switch (Type)
            {
                case DataType.Int: return Text.FromLong(Number);
                case DataType.Date: return Dates.Format((int)Number);
                default: return Str;
            }
        }

        /// <summary>The value written as a literal in a command (strings and dates quoted).</summary>
        public string ToLiteral() => Type == DataType.Int ? ToString() : "'" + ToString() + "'";
    }
}
