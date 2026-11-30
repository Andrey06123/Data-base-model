using DataBaseModel.Util;

namespace DataBaseModel.Sql
{
    public enum TokenKind
    {
        Identifier,
        Number,
        String,
        Symbol,
        End,
    }

    public sealed class Token
    {
        public Token(TokenKind kind, string text, int position)
        {
            Kind = kind;
            Text = text;
            Position = position;
        }

        public TokenKind Kind { get; }

        /// <summary>The identifier, symbol, digits of a number or contents of a string.</summary>
        public string Text { get; }

        /// <summary>Character position in the command (for error messages).</summary>
        public int Position { get; }

        public bool IsSymbol(string s) => Kind == TokenKind.Symbol && Util.Text.Equals(Text, s);

        public bool IsKeyword(string word) => Kind == TokenKind.Identifier && Util.Text.EqualsIgnoreCase(Text, word);

        public override string ToString()
        {
            switch (Kind)
            {
                case TokenKind.End: return "end of command";
                case TokenKind.String: return "'" + Text + "'";
                default: return "'" + Text + "'";
            }
        }
    }

    /// <summary>
    /// Splits a command into tokens. Strings may be enclosed in ' ' or " " and also in the
    /// typographic quotes ‘ ’ “ ” „ (as found in text copied from documents); a quote is
    /// written inside a string by doubling it.
    /// </summary>
    public static class Lexer
    {
        public static Token[] Tokenize(string input)
        {
            DynamicArray<Token> tokens = new DynamicArray<Token>();
            int i = 0;
            while (true)
            {
                while (i < input.Length && Text.IsWhiteSpace(input[i])) i++;
                // "--" starts a comment until the end of the line.
                if (i + 1 < input.Length && input[i] == '-' && input[i + 1] == '-')
                {
                    while (i < input.Length && input[i] != '\n') i++;
                    continue;
                }
                if (i >= input.Length) break;

                char c = input[i];
                int start = i;
                if (Text.IsIdentifierStart(c))
                {
                    while (i < input.Length && Text.IsIdentifierPart(input[i])) i++;
                    tokens.Add(new Token(TokenKind.Identifier, Text.Slice(input, start, i - start), start));
                }
                else if (Text.IsDigit(c))
                {
                    while (i < input.Length && Text.IsDigit(input[i])) i++;
                    if (i < input.Length && Text.IsIdentifierStart(input[i]))
                        throw Error("Invalid number", start);
                    tokens.Add(new Token(TokenKind.Number, Text.Slice(input, start, i - start), start));
                }
                else if (QuoteFamily(c) != 0)
                {
                    int family = QuoteFamily(c);
                    TextBuilder sb = new TextBuilder();
                    i++;
                    bool closed = false;
                    while (i < input.Length)
                    {
                        char ch = input[i];
                        if (QuoteFamily(ch) == family)
                        {
                            if (i + 1 < input.Length && input[i + 1] == ch)
                            {
                                sb.Append(ch);
                                i += 2;
                                continue;
                            }
                            i++;
                            closed = true;
                            break;
                        }
                        sb.Append(ch);
                        i++;
                    }
                    if (!closed) throw Error("Unterminated string", start);
                    tokens.Add(new Token(TokenKind.String, sb.ToString(), start));
                }
                else
                {
                    string symbol = null;
                    if (i + 1 < input.Length)
                    {
                        char n = input[i + 1];
                        if ((c == '<' && (n == '=' || n == '>')) || (c == '>' && n == '=') || (c == '!' && n == '='))
                            symbol = new string(new[] { c, n });
                    }
                    if (symbol == null)
                    {
                        if (c == '(' || c == ')' || c == ',' || c == ';' || c == ':' || c == '*' || c == '='
                            || c == '<' || c == '>' || c == '-' || c == '+' || c == '.')
                            symbol = new string(c, 1);
                        else
                            throw Error("Unexpected character '" + new string(c, 1) + "'", start);
                    }
                    i += symbol.Length;
                    tokens.Add(new Token(TokenKind.Symbol, symbol, start));
                }
            }
            tokens.Add(new Token(TokenKind.End, "", input.Length));
            return tokens.ToArray();
        }

        /// <summary>1 for single quotes, 2 for double quotes, 0 for other characters.</summary>
        private static int QuoteFamily(char c)
        {
            if (c == '\'' || c == '‘' || c == '’') return 1;
            if (c == '"' || c == '“' || c == '”' || c == '„') return 2;
            return 0;
        }

        private static DbException Error(string message, int position) =>
            new DbException(message + " at position " + Text.FromLong(position + 1) + ".");
    }
}
