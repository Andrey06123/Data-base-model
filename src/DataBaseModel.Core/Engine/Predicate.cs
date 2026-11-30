using DataBaseModel.Schema;
using DataBaseModel.Sql;

namespace DataBaseModel.Engine
{
    /// <summary>
    /// A WHERE condition bound to a table: column names are resolved to positions and
    /// literals are converted to the types of the columns they are compared with.
    /// </summary>
    internal abstract class Predicate
    {
        public abstract bool Test(Value[] row);

        public static Predicate Bind(Expression e, TableSchema schema)
        {
            switch (e)
            {
                case AndExpression a: return new AndPredicate(Bind(a.Left, schema), Bind(a.Right, schema));
                case OrExpression o: return new OrPredicate(Bind(o.Left, schema), Bind(o.Right, schema));
                case NotExpression n: return new NotPredicate(Bind(n.Inner, schema));
                case Comparison c: return BindComparison(c, schema);
                default: throw new DbException("Unsupported condition.");
            }
        }

        private static Predicate BindComparison(Comparison c, TableSchema schema)
        {
            if (c.Left.IsColumn && c.Right.IsColumn)
            {
                int l = schema.ColumnOrThrow(c.Left.Column);
                int r = schema.ColumnOrThrow(c.Right.Column);
                if (schema[l].Type != schema[r].Type)
                    throw new DbException("Cannot compare " + DataTypes.Name(schema[l].Type) + " column '" + schema[l].Name
                        + "' with " + DataTypes.Name(schema[r].Type) + " column '" + schema[r].Name + "'.");
                return new ComparePredicate(l, default(Value), c.Op, r, default(Value));
            }
            if (c.Left.IsColumn) return ColumnWithLiteral(schema, c.Left.Column, c.Op, c.Right.Literal);
            if (c.Right.IsColumn) return ColumnWithLiteral(schema, c.Right.Column, CompareOps.Mirror(c.Op), c.Left.Literal);

            // Two constants: compare as numbers when both are numbers, otherwise as text.
            Value a = c.Left.Literal.IsNumber && c.Right.Literal.IsNumber ? Value.Int(c.Left.Literal.Number) : Value.String(c.Left.Literal.Text);
            Value b = c.Left.Literal.IsNumber && c.Right.Literal.IsNumber ? Value.Int(c.Right.Literal.Number) : Value.String(c.Right.Literal.Text);
            return new ConstPredicate(CompareOps.Test(c.Op, a.CompareTo(b)));
        }

        /// <summary>Normalised to the form "column op constant".</summary>
        private static Predicate ColumnWithLiteral(TableSchema schema, string column, CompareOp op, Literal literal)
        {
            int col = schema.ColumnOrThrow(column);
            if (!ValueConverter.TryConvert(literal, schema[col].Type, out Value v))
                throw new DbException("Value " + literal + " cannot be compared with " + DataTypes.Name(schema[col].Type)
                    + " column '" + schema[col].Name + "'.");
            return new ComparePredicate(col, default(Value), op, -1, v);
        }
    }

    /// <summary>
    /// left op right, where each side is a column (position >= 0) or a constant.
    /// Comparisons with a constant are always stored as "column op constant".
    /// </summary>
    internal sealed class ComparePredicate : Predicate
    {
        public readonly int LeftColumn;
        public readonly Value LeftConst;
        public readonly CompareOp Op;
        public readonly int RightColumn;
        public readonly Value RightConst;

        public ComparePredicate(int leftColumn, Value leftConst, CompareOp op, int rightColumn, Value rightConst)
        {
            LeftColumn = leftColumn;
            LeftConst = leftConst;
            Op = op;
            RightColumn = rightColumn;
            RightConst = rightConst;
        }

        /// <summary>True for "column op constant" (the form an index can answer).</summary>
        public bool IsColumnWithConstant => LeftColumn >= 0 && RightColumn < 0;

        public override bool Test(Value[] row)
        {
            Value l = LeftColumn >= 0 ? row[LeftColumn] : LeftConst;
            Value r = RightColumn >= 0 ? row[RightColumn] : RightConst;
            return CompareOps.Test(Op, l.CompareTo(r));
        }
    }

    internal sealed class AndPredicate : Predicate
    {
        public readonly Predicate Left;
        public readonly Predicate Right;

        public AndPredicate(Predicate left, Predicate right)
        {
            Left = left;
            Right = right;
        }

        public override bool Test(Value[] row) => Left.Test(row) && Right.Test(row);
    }

    internal sealed class OrPredicate : Predicate
    {
        private readonly Predicate _left;
        private readonly Predicate _right;

        public OrPredicate(Predicate left, Predicate right)
        {
            _left = left;
            _right = right;
        }

        public override bool Test(Value[] row) => _left.Test(row) || _right.Test(row);
    }

    internal sealed class NotPredicate : Predicate
    {
        private readonly Predicate _inner;

        public NotPredicate(Predicate inner)
        {
            _inner = inner;
        }

        public override bool Test(Value[] row) => !_inner.Test(row);
    }

    internal sealed class ConstPredicate : Predicate
    {
        private readonly bool _value;

        public ConstPredicate(bool value)
        {
            _value = value;
        }

        public override bool Test(Value[] row) => _value;
    }
}
