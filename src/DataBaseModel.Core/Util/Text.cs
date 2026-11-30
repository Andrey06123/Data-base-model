using System;

namespace DataBaseModel.Util
{
    /// <summary>
    /// Hand-written text helpers. The assignment forbids the built-in text processing
    /// functions (Split, IndexOf, Trim, Parse, ...), so everything needed is here.
    /// </summary>
    public static class Text
    {
        public static bool IsDigit(char c) => c >= '0' && c <= '9';

        public static bool IsWhiteSpace(char c) =>
            c == ' ' || c == '\t' || c == '\r' || c == '\n' || c == '\f' || c == '\v' || c == ' ';

        /// <summary>Latin or Cyrillic letter.</summary>
        public static bool IsLetter(char c) =>
            (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || (c >= 'Ѐ' && c <= 'ӿ');

        public static bool IsIdentifierStart(char c) => IsLetter(c) || c == '_';

        public static bool IsIdentifierPart(char c) => IsLetter(c) || IsDigit(c) || c == '_';

        /// <summary>Upper case for Latin and Cyrillic letters; other characters are unchanged.</summary>
        public static char ToUpper(char c)
        {
            if (c >= 'a' && c <= 'z') return (char)(c - 32);
            if (c >= 'а' && c <= 'я') return (char)(c - 0x20);
            if (c >= 'ѐ' && c <= 'џ') return (char)(c - 0x50);
            return c;
        }

        public static string ToUpper(string s)
        {
            char[] chars = new char[s.Length];
            for (int i = 0; i < s.Length; i++) chars[i] = ToUpper(s[i]);
            return new string(chars);
        }

        public static bool EqualsIgnoreCase(string a, string b)
        {
            if (a == null || b == null) return a == b;
            if (a.Length != b.Length) return false;
            for (int i = 0; i < a.Length; i++)
                if (ToUpper(a[i]) != ToUpper(b[i])) return false;
            return true;
        }

        /// <summary>Ordinal (character code) comparison: negative, zero or positive.</summary>
        public static int Compare(string a, string b)
        {
            int n = a.Length < b.Length ? a.Length : b.Length;
            for (int i = 0; i < n; i++)
                if (a[i] != b[i]) return a[i] < b[i] ? -1 : 1;
            return a.Length == b.Length ? 0 : (a.Length < b.Length ? -1 : 1);
        }

        public static bool Equals(string a, string b) => a.Length == b.Length && Compare(a, b) == 0;

        public static string Slice(string s, int start, int length)
        {
            if (start < 0 || length < 0 || start + length > s.Length)
                throw new ArgumentOutOfRangeException(nameof(start));
            char[] chars = new char[length];
            for (int i = 0; i < length; i++) chars[i] = s[start + i];
            return new string(chars);
        }

        public static string FromLong(long value)
        {
            if (value == 0) return "0";
            char[] buffer = new char[20];
            int pos = buffer.Length;
            bool negative = value < 0;
            // Work with negative numbers so that long.MinValue is handled too.
            long v = negative ? value : -value;
            while (v != 0)
            {
                buffer[--pos] = (char)('0' - (int)(v % 10));
                v /= 10;
            }
            int length = buffer.Length - pos + (negative ? 1 : 0);
            char[] result = new char[length];
            int k = 0;
            if (negative) result[k++] = '-';
            for (int i = pos; i < buffer.Length; i++) result[k++] = buffer[i];
            return new string(result);
        }

        /// <summary>Parses an optional sign followed by decimal digits.</summary>
        public static bool TryParseLong(string s, out long value)
        {
            value = 0;
            if (s == null || s.Length == 0) return false;
            int i = 0;
            bool negative = false;
            if (s[0] == '-' || s[0] == '+')
            {
                negative = s[0] == '-';
                i = 1;
            }
            if (i == s.Length) return false;
            long result = 0; // accumulated as a negative number
            for (; i < s.Length; i++)
            {
                if (!IsDigit(s[i])) return false;
                int d = s[i] - '0';
                if (result < (long.MinValue + d) / 10) return false; // overflow
                result = result * 10 - d;
            }
            if (!negative)
            {
                if (result == long.MinValue) return false;
                result = -result;
            }
            value = result;
            return true;
        }

        public static string PadRight(string s, int width)
        {
            if (s.Length >= width) return s;
            char[] chars = new char[width];
            for (int i = 0; i < width; i++) chars[i] = i < s.Length ? s[i] : ' ';
            return new string(chars);
        }

        public static string PadLeft(string s, int width)
        {
            if (s.Length >= width) return s;
            char[] chars = new char[width];
            int pad = width - s.Length;
            for (int i = 0; i < width; i++) chars[i] = i < pad ? ' ' : s[i - pad];
            return new string(chars);
        }

        public static string Repeat(char c, int count)
        {
            char[] chars = new char[count < 0 ? 0 : count];
            for (int i = 0; i < chars.Length; i++) chars[i] = c;
            return new string(chars);
        }

        /// <summary>Removes white space from both ends.</summary>
        public static string Strip(string s)
        {
            int start = 0, end = s.Length;
            while (start < end && IsWhiteSpace(s[start])) start++;
            while (end > start && IsWhiteSpace(s[end - 1])) end--;
            return start == 0 && end == s.Length ? s : Slice(s, start, end - start);
        }

        /// <summary>Formats a byte count as B / KB / MB.</summary>
        public static string FormatSize(long bytes)
        {
            if (bytes < 1024) return FromLong(bytes) + " B";
            if (bytes < 1024 * 1024) return FormatOneDecimal(bytes * 10 / 1024) + " KB";
            return FormatOneDecimal(bytes * 10 / (1024 * 1024)) + " MB";
        }

        private static string FormatOneDecimal(long tenths) => FromLong(tenths / 10) + "." + FromLong(tenths % 10);
    }

    /// <summary>Growable character buffer used to build strings.</summary>
    public sealed class TextBuilder
    {
        private char[] _chars = new char[64];
        private int _length;

        public int Length => _length;

        public TextBuilder Append(char c)
        {
            if (_length == _chars.Length) Grow(_length + 1);
            _chars[_length++] = c;
            return this;
        }

        public TextBuilder Append(string s)
        {
            if (s == null) return this;
            if (_length + s.Length > _chars.Length) Grow(_length + s.Length);
            for (int i = 0; i < s.Length; i++) _chars[_length++] = s[i];
            return this;
        }

        public TextBuilder Append(long value) => Append(Text.FromLong(value));

        public TextBuilder AppendLine(string s = null)
        {
            Append(s);
            return Append('\n');
        }

        public void Clear() => _length = 0;

        public override string ToString() => new string(_chars, 0, _length);

        private void Grow(int min)
        {
            int capacity = _chars.Length * 2;
            if (capacity < min) capacity = min;
            char[] bigger = new char[capacity];
            for (int i = 0; i < _length; i++) bigger[i] = _chars[i];
            _chars = bigger;
        }
    }
}
