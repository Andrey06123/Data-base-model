using DataBaseModel.Schema;
using DataBaseModel.Sql;
using DataBaseModel.Util;

namespace DataBaseModel.Engine
{
    /// <summary>Converts literals from commands into typed values and validates them.</summary>
    internal static class ValueConverter
    {
        public static Value ToColumn(Literal literal, Column column)
        {
            if (!TryConvert(literal, column.Type, out Value v))
                throw new DbException("Value " + literal + " is not a valid " + DataTypes.Name(column.Type)
                    + " for column '" + column.Name + "'" + Hint(column.Type) + ".");
            if (column.Type == DataType.String && column.MaxLength > 0 && v.Str.Length > column.MaxLength)
                throw new DbException("Value for column '" + column.Name + "' is longer than "
                    + Text.FromLong(column.MaxLength) + " characters.");
            return v;
        }

        /// <summary>Converts a literal to a given type; false when it is not a valid value of the type.</summary>
        public static bool TryConvert(Literal literal, DataType type, out Value value)
        {
            value = default(Value);
            switch (type)
            {
                case DataType.Int:
                    if (literal.IsNumber)
                    {
                        value = Value.Int(literal.Number);
                        return true;
                    }
                    if (!Text.TryParseLong(Text.Strip(literal.Text), out long n)) return false;
                    value = Value.Int(n);
                    return true;
                case DataType.Date:
                    if (literal.IsNumber || !Dates.TryParse(literal.Text, out int days)) return false;
                    value = Value.Date(days);
                    return true;
                default:
                    value = Value.String(literal.Text);
                    return true;
            }
        }

        private static string Hint(DataType type) => type == DataType.Date ? " (expected dd.MM.yyyy)" : "";
    }
}
