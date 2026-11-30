namespace DataBaseModel.Sql
{
    public enum CompareOp
    {
        Equal,
        NotEqual,
        Less,
        LessOrEqual,
        Greater,
        GreaterOrEqual,
    }

    /// <summary>A condition of a WHERE clause (as parsed, before column names are resolved).</summary>
    public abstract class Expression { }

    /// <summary>One side of a comparison: a column name or a literal.</summary>
    public sealed class Operand
    {
        public string Column;
        public Literal Literal;

        public bool IsColumn => Column != null;

        public override string ToString() => IsColumn ? Column : Literal.ToString();
    }

    public sealed class Comparison : Expression
    {
        public Operand Left;
        public CompareOp Op;
        public Operand Right;
    }

    public sealed class AndExpression : Expression
    {
        public Expression Left;
        public Expression Right;
    }

    public sealed class OrExpression : Expression
    {
        public Expression Left;
        public Expression Right;
    }

    public sealed class NotExpression : Expression
    {
        public Expression Inner;
    }

    public static class CompareOps
    {
        public static bool Test(CompareOp op, int cmp)
        {
            switch (op)
            {
                case CompareOp.Equal: return cmp == 0;
                case CompareOp.NotEqual: return cmp != 0;
                case CompareOp.Less: return cmp < 0;
                case CompareOp.LessOrEqual: return cmp <= 0;
                case CompareOp.Greater: return cmp > 0;
                default: return cmp >= 0;
            }
        }

        /// <summary>The operator with its sides swapped: a &lt; b is the same as b &gt; a.</summary>
        public static CompareOp Mirror(CompareOp op)
        {
            switch (op)
            {
                case CompareOp.Less: return CompareOp.Greater;
                case CompareOp.LessOrEqual: return CompareOp.GreaterOrEqual;
                case CompareOp.Greater: return CompareOp.Less;
                case CompareOp.GreaterOrEqual: return CompareOp.LessOrEqual;
                default: return op;
            }
        }
    }
}
