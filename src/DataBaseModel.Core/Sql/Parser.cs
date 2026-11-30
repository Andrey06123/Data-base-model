using DataBaseModel.Schema;
using DataBaseModel.Util;

namespace DataBaseModel.Sql
{
    /// <summary>
    /// Recursive-descent parser for the command language. Keywords are case-insensitive.
    /// Several commands may be separated by ';'.
    /// </summary>
    public sealed class Parser
    {
        private readonly Token[] _tokens;
        private int _pos;

        private Parser(string input)
        {
            _tokens = Lexer.Tokenize(input);
        }

        /// <summary>Parses a script of one or more commands separated by ';'.</summary>
        public static Statement[] ParseScript(string input)
        {
            Parser p = new Parser(input);
            DynamicArray<Statement> result = new DynamicArray<Statement>();
            while (true)
            {
                while (p.Peek.IsSymbol(";")) p._pos++;
                if (p.Peek.Kind == TokenKind.End) break;
                result.Add(p.ParseStatement());
                if (!p.Peek.IsSymbol(";") && p.Peek.Kind != TokenKind.End)
                    throw p.Error("Expected ';' or end of command but found " + p.Peek);
            }
            return result.ToArray();
        }

        /// <summary>Parses exactly one command.</summary>
        public static Statement Parse(string input)
        {
            Statement[] all = ParseScript(input);
            if (all.Length != 1) throw new DbException(all.Length == 0 ? "Empty command." : "Expected a single command.");
            return all[0];
        }

        private Token Peek => _tokens[_pos];

        private Token PeekAt(int offset) => _tokens[_pos + offset < _tokens.Length ? _pos + offset : _tokens.Length - 1];

        private Statement ParseStatement()
        {
            Token t = Peek;
            if (t.IsKeyword("CREATE"))
            {
                if (PeekAt(1).IsKeyword("TABLE")) return ParseCreateTable();
                if (PeekAt(1).IsKeyword("INDEX")) return ParseCreateIndex();
                throw Error("Expected TABLE or INDEX after CREATE");
            }
            if (t.IsKeyword("DROP"))
            {
                _pos++;
                if (AcceptKeyword("TABLE")) return new DropTableStatement { Table = ExpectIdentifier("table name") };
                if (AcceptKeyword("INDEX")) return new DropIndexStatement { Name = ExpectIdentifier("index name") };
                throw Error("Expected TABLE or INDEX after DROP");
            }
            if (t.IsKeyword("TABLEINFO"))
            {
                _pos++;
                return new TableInfoStatement { Table = ExpectIdentifier("table name") };
            }
            if (t.IsKeyword("SHOW") || t.IsKeyword("LIST"))
            {
                _pos++;
                ExpectKeyword("TABLES");
                return new ShowTablesStatement();
            }
            if (t.IsKeyword("INSERT")) return ParseInsert();
            if (t.IsKeyword("GET")) return ParseGetRow();
            if (t.IsKeyword("DELETE")) return ParseDelete();
            if (t.IsKeyword("SELECT")) return ParseSelect();
            if (t.IsKeyword("EXPLAIN"))
            {
                _pos++;
                if (!Peek.IsKeyword("SELECT") && !Peek.IsKeyword("DELETE")) throw Error("Expected SELECT or DELETE after EXPLAIN");
                return new ExplainStatement { Inner = ParseStatement() };
            }
            if (t.IsKeyword("CHECK"))
            {
                _pos++;
                CheckStatement check = new CheckStatement();
                if (AcceptKeyword("TABLE")) check.Table = ExpectIdentifier("table name");
                else AcceptKeyword("DATABASE");
                return check;
            }
            throw Error("Unknown command " + t);
        }

        // CREATE TABLE name ( col : type [ (M) ] [ DEFAULT literal ] , ... )
        private Statement ParseCreateTable()
        {
            _pos += 2;
            CreateTableStatement s = new CreateTableStatement { Table = ExpectIdentifier("table name") };
            ExpectSymbol("(");
            DynamicArray<ColumnDefinition> columns = new DynamicArray<ColumnDefinition>();
            do
            {
                ColumnDefinition c = new ColumnDefinition { Name = ExpectIdentifier("column name") };
                ExpectSymbol(":");
                Token typeToken = Peek;
                string typeName = ExpectIdentifier("column type");
                if (!DataTypes.TryParse(typeName, out c.Type))
                    throw Error("Unknown type '" + typeName + "' (use int, date or string)", typeToken);
                if (AcceptSymbol("("))
                {
                    if (c.Type != DataType.String) throw Error("Only string columns can have a maximum length", typeToken);
                    long m = ExpectInteger();
                    if (m < 1 || m > 1000000) throw Error("The maximum length must be between 1 and 1000000", typeToken);
                    c.MaxLength = (int)m;
                    ExpectSymbol(")");
                }
                if (AcceptKeyword("DEFAULT")) c.Default = ParseLiteral();
                columns.Add(c);
            } while (AcceptSymbol(","));
            ExpectSymbol(")");
            s.Columns = columns.ToArray();
            return s;
        }

        // CREATE INDEX name ON table ( column )
        private Statement ParseCreateIndex()
        {
            _pos += 2;
            CreateIndexStatement s = new CreateIndexStatement { Name = ExpectIdentifier("index name") };
            ExpectKeyword("ON");
            s.Table = ExpectIdentifier("table name");
            ExpectSymbol("(");
            s.Column = ExpectIdentifier("column name");
            ExpectSymbol(")");
            return s;
        }

        // INSERT INTO name [ ( col, ... ) ] VALUES ( v, ... ) [, ( v, ... ) ...]
        private Statement ParseInsert()
        {
            _pos++;
            ExpectKeyword("INTO");
            InsertStatement s = new InsertStatement { Table = ExpectIdentifier("table name") };
            if (AcceptSymbol("("))
            {
                DynamicArray<string> cols = new DynamicArray<string>();
                do cols.Add(ExpectIdentifier("column name"));
                while (AcceptSymbol(","));
                ExpectSymbol(")");
                s.Columns = cols.ToArray();
            }
            ExpectKeyword("VALUES");
            DynamicArray<Literal[]> rows = new DynamicArray<Literal[]>();
            do
            {
                ExpectSymbol("(");
                DynamicArray<Literal> values = new DynamicArray<Literal>();
                do values.Add(ParseLiteral());
                while (AcceptSymbol(","));
                ExpectSymbol(")");
                rows.Add(values.ToArray());
            } while (AcceptSymbol(","));
            s.Rows = rows.ToArray();
            return s;
        }

        // GET ROW 1, 2, 5-8 FROM name
        private Statement ParseGetRow()
        {
            _pos++;
            if (!AcceptKeyword("ROW") && !AcceptKeyword("ROWS")) throw Error("Expected ROW after GET");
            GetRowStatement s = new GetRowStatement { Rows = ParseRowList() };
            ExpectKeyword("FROM");
            s.Table = ExpectIdentifier("table name");
            return s;
        }

        // DELETE FROM name ROW 1,2  |  DELETE FROM name WHERE condition  |  DELETE FROM name
        private Statement ParseDelete()
        {
            _pos++;
            ExpectKeyword("FROM");
            DeleteStatement s = new DeleteStatement { Table = ExpectIdentifier("table name") };
            if (AcceptKeyword("ROW") || AcceptKeyword("ROWS")) s.Rows = ParseRowList();
            else if (AcceptKeyword("WHERE")) s.Where = ParseExpression();
            return s;
        }

        private RowRange[] ParseRowList()
        {
            DynamicArray<RowRange> ranges = new DynamicArray<RowRange>();
            do
            {
                Token at = Peek;
                long from = ExpectInteger();
                long to = from;
                if (AcceptSymbol("-")) to = ExpectInteger();
                if (from < 1 || to < from || to > int.MaxValue) throw Error("Invalid row number range", at);
                ranges.Add(new RowRange { From = (int)from, To = (int)to });
            } while (AcceptSymbol(","));
            return ranges.ToArray();
        }

        // SELECT [DISTINCT] * | col, ... FROM name [WHERE condition] [ORDER BY col [ASC|DESC], ...]
        private Statement ParseSelect()
        {
            _pos++;
            SelectStatement s = new SelectStatement { Distinct = AcceptKeyword("DISTINCT") };
            if (!AcceptSymbol("*"))
            {
                DynamicArray<string> cols = new DynamicArray<string>();
                do cols.Add(ExpectIdentifier("column name"));
                while (AcceptSymbol(","));
                s.Columns = cols.ToArray();
            }
            ExpectKeyword("FROM");
            s.Table = ExpectIdentifier("table name");
            if (AcceptKeyword("WHERE")) s.Where = ParseExpression();
            if (AcceptKeyword("ORDER"))
            {
                ExpectKeyword("BY");
                DynamicArray<OrderItem> items = new DynamicArray<OrderItem>();
                do
                {
                    OrderItem item = new OrderItem { Column = ExpectIdentifier("column name") };
                    if (AcceptKeyword("DESC")) item.Descending = true;
                    else AcceptKeyword("ASC");
                    items.Add(item);
                } while (AcceptSymbol(","));
                s.OrderBy = items.ToArray();
            }
            return s;
        }

        // condition := and-condition { OR and-condition }
        private Expression ParseExpression()
        {
            Expression left = ParseAnd();
            while (AcceptKeyword("OR")) left = new OrExpression { Left = left, Right = ParseAnd() };
            return left;
        }

        // and-condition := not-condition { AND not-condition }
        private Expression ParseAnd()
        {
            Expression left = ParseNot();
            while (AcceptKeyword("AND")) left = new AndExpression { Left = left, Right = ParseNot() };
            return left;
        }

        // not-condition := NOT not-condition | ( condition ) | operand operator operand
        private Expression ParseNot()
        {
            if (AcceptKeyword("NOT")) return new NotExpression { Inner = ParseNot() };
            if (AcceptSymbol("("))
            {
                Expression inner = ParseExpression();
                ExpectSymbol(")");
                return inner;
            }
            Operand left = ParseOperand();
            Token opToken = Peek;
            CompareOp op;
            if (opToken.IsSymbol("=")) op = CompareOp.Equal;
            else if (opToken.IsSymbol("<>") || opToken.IsSymbol("!=")) op = CompareOp.NotEqual;
            else if (opToken.IsSymbol("<")) op = CompareOp.Less;
            else if (opToken.IsSymbol("<=")) op = CompareOp.LessOrEqual;
            else if (opToken.IsSymbol(">")) op = CompareOp.Greater;
            else if (opToken.IsSymbol(">=")) op = CompareOp.GreaterOrEqual;
            else throw Error("Expected a comparison operator but found " + opToken);
            _pos++;
            return new Comparison { Left = left, Op = op, Right = ParseOperand() };
        }

        private Operand ParseOperand()
        {
            Token t = Peek;
            if (t.Kind == TokenKind.Identifier && !IsReserved(t))
            {
                _pos++;
                return new Operand { Column = t.Text };
            }
            return new Operand { Literal = ParseLiteral() };
        }

        private static bool IsReserved(Token t) =>
            t.IsKeyword("AND") || t.IsKeyword("OR") || t.IsKeyword("NOT") || t.IsKeyword("ORDER")
            || t.IsKeyword("FROM") || t.IsKeyword("WHERE");

        /// <summary>A number (optionally signed) or a quoted text.</summary>
        private Literal ParseLiteral()
        {
            Token t = Peek;
            if (t.Kind == TokenKind.String)
            {
                _pos++;
                return Literal.FromText(t.Text);
            }
            if (t.Kind == TokenKind.Number || t.IsSymbol("-") || t.IsSymbol("+"))
                return Literal.FromNumber(ExpectInteger());
            throw Error("Expected a value but found " + t);
        }

        private long ExpectInteger()
        {
            bool negative = false;
            if (AcceptSymbol("-")) negative = true;
            else AcceptSymbol("+");
            Token t = Peek;
            if (t.Kind != TokenKind.Number) throw Error("Expected a number but found " + t);
            _pos++;
            if (!Text.TryParseLong(negative ? "-" + t.Text : t.Text, out long value))
                throw Error("The number " + t + " is out of range", t);
            return value;
        }

        private string ExpectIdentifier(string what)
        {
            Token t = Peek;
            if (t.Kind != TokenKind.Identifier) throw Error("Expected " + what + " but found " + t);
            _pos++;
            return t.Text;
        }

        private void ExpectKeyword(string word)
        {
            if (!AcceptKeyword(word)) throw Error("Expected " + word + " but found " + Peek);
        }

        private bool AcceptKeyword(string word)
        {
            if (!Peek.IsKeyword(word)) return false;
            _pos++;
            return true;
        }

        private void ExpectSymbol(string symbol)
        {
            if (!AcceptSymbol(symbol)) throw Error("Expected '" + symbol + "' but found " + Peek);
        }

        private bool AcceptSymbol(string symbol)
        {
            if (!Peek.IsSymbol(symbol)) return false;
            _pos++;
            return true;
        }

        private DbException Error(string message) => Error(message, Peek);

        private static DbException Error(string message, Token at) =>
            new DbException("Syntax error: " + message + " (position " + Text.FromLong(at.Position + 1) + ").");
    }
}
