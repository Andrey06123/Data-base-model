using System;
using DataBaseModel.Schema;
using DataBaseModel.Sql;
using DataBaseModel.Util;

namespace DataBaseModel.Engine
{
    /// <summary>
    /// Decides whether a WHERE condition can be answered with an index. The condition is
    /// split into its top-level AND parts; the first part of the form "column op constant"
    /// (op other than &lt;&gt;) whose column has an index selects that index, and every other
    /// such part on the same column narrows the key range. The index returns candidate rows
    /// and the whole condition is still checked on each of them.
    /// </summary>
    internal sealed class IndexPlan
    {
        public int Column;
        public bool HasLow;
        public Value Low;
        public bool HasHigh;
        public Value High;

        /// <summary>True when the range is empty (e.g. Id &gt; 10 AND Id &lt; 5).</summary>
        public bool IsEmpty => HasLow && HasHigh && Low.CompareTo(High) > 0;

        public static IndexPlan Choose(Predicate where, Func<int, bool> hasIndex)
        {
            if (where == null) return null;
            DynamicArray<ComparePredicate> parts = new DynamicArray<ComparePredicate>();
            CollectConjuncts(where, parts);

            IndexPlan plan = null;
            for (int i = 0; i < parts.Count && plan == null; i++)
                if (Usable(parts[i]) && hasIndex(parts[i].LeftColumn)) plan = new IndexPlan { Column = parts[i].LeftColumn };
            if (plan == null) return null;

            for (int i = 0; i < parts.Count; i++)
            {
                ComparePredicate p = parts[i];
                if (!Usable(p) || p.LeftColumn != plan.Column) continue;
                Value c = p.RightConst;
                if (p.Op == CompareOp.Equal || p.Op == CompareOp.Greater || p.Op == CompareOp.GreaterOrEqual)
                {
                    if (!plan.HasLow || c.CompareTo(plan.Low) > 0) plan.Low = c;
                    plan.HasLow = true;
                }
                if (p.Op == CompareOp.Equal || p.Op == CompareOp.Less || p.Op == CompareOp.LessOrEqual)
                {
                    if (!plan.HasHigh || c.CompareTo(plan.High) < 0) plan.High = c;
                    plan.HasHigh = true;
                }
            }
            return plan;
        }

        public string Describe(string indexName, string columnName)
        {
            string range = (HasLow ? Low.ToLiteral() : "-∞") + " .. " + (HasHigh ? High.ToLiteral() : "+∞");
            return "Index scan using '" + indexName + "' on column " + columnName + ", key range [" + range + "]"
                + (IsEmpty ? " (empty)" : "") + ".";
        }

        private static bool Usable(ComparePredicate p) => p.IsColumnWithConstant && p.Op != CompareOp.NotEqual;

        private static void CollectConjuncts(Predicate p, DynamicArray<ComparePredicate> into)
        {
            if (p is AndPredicate and)
            {
                CollectConjuncts(and.Left, into);
                CollectConjuncts(and.Right, into);
            }
            else if (p is ComparePredicate cmp)
            {
                into.Add(cmp);
            }
        }
    }
}
