using DataBaseModel.Schema;

namespace DataBaseModel.Sql
{
    /// <summary>A constant written in a command: a number or a quoted text.</summary>
    public sealed class Literal
    {
        private Literal(bool isNumber, long number, string text)
        {
            IsNumber = isNumber;
            Number = number;
            Text = text;
        }

        public bool IsNumber { get; }

        public long Number { get; }

        /// <summary>The text of a quoted literal (or the digits of a number).</summary>
        public string Text { get; }

        public static Literal FromNumber(long n) => new Literal(true, n, Util.Text.FromLong(n));

        public static Literal FromText(string s) => new Literal(false, 0, s);

        public override string ToString() => IsNumber ? Text : "'" + Text + "'";
    }

    /// <summary>An inclusive range of row numbers (a single number is a range of one).</summary>
    public struct RowRange
    {
        public int From;
        public int To;
    }

    public abstract class Statement { }

    public sealed class ColumnDefinition
    {
        public string Name;
        public DataType Type;
        public int MaxLength;
        public Literal Default;
    }

    public sealed class CreateTableStatement : Statement
    {
        public string Table;
        public ColumnDefinition[] Columns;
    }

    public sealed class DropTableStatement : Statement
    {
        public string Table;
    }

    public sealed class TableInfoStatement : Statement
    {
        public string Table;
    }

    public sealed class ShowTablesStatement : Statement { }

    public sealed class InsertStatement : Statement
    {
        public string Table;
        /// <summary>The listed columns, or null when the values are given for all columns.</summary>
        public string[] Columns;
        public Literal[][] Rows;
    }

    public sealed class GetRowStatement : Statement
    {
        public string Table;
        public RowRange[] Rows;
    }

    public sealed class DeleteStatement : Statement
    {
        public string Table;
        /// <summary>Row numbers to delete (DELETE ... ROW 1,2); null when a WHERE clause is used.</summary>
        public RowRange[] Rows;
        /// <summary>The WHERE condition; null means all rows when <see cref="Rows"/> is null too.</summary>
        public Expression Where;
    }

    public sealed class OrderItem
    {
        public string Column;
        public bool Descending;
    }

    public sealed class SelectStatement : Statement
    {
        public bool Distinct;
        /// <summary>The selected columns, or null for *.</summary>
        public string[] Columns;
        public string Table;
        public Expression Where;
        public OrderItem[] OrderBy;
    }

    public sealed class CreateIndexStatement : Statement
    {
        public string Name;
        public string Table;
        public string Column;
    }

    public sealed class DropIndexStatement : Statement
    {
        public string Name;
    }

    /// <summary>EXPLAIN SELECT ... / EXPLAIN DELETE ...: shows how the rows would be found.</summary>
    public sealed class ExplainStatement : Statement
    {
        public Statement Inner;
    }

    public sealed class CheckStatement : Statement
    {
        /// <summary>The table to check, or null for the whole database.</summary>
        public string Table;
    }
}
