namespace DataBaseModel.Util
{
    /// <summary>Hand-written UTF-8 encoder / decoder (strings are stored as UTF-8 on disk).</summary>
    public static class Utf8
    {
        public static int ByteCount(string s)
        {
            int count = 0;
            for (int i = 0; i < s.Length; i++)
            {
                int cp = CodePointAt(s, ref i);
                count += cp < 0x80 ? 1 : cp < 0x800 ? 2 : cp < 0x10000 ? 3 : 4;
            }
            return count;
        }

        public static byte[] Encode(string s)
        {
            byte[] bytes = new byte[ByteCount(s)];
            Encode(s, bytes, 0);
            return bytes;
        }

        /// <summary>Writes the encoded string at <paramref name="offset"/>; returns the bytes written.</summary>
        public static int Encode(string s, byte[] target, int offset)
        {
            int p = offset;
            for (int i = 0; i < s.Length; i++)
            {
                int cp = CodePointAt(s, ref i);
                if (cp < 0x80)
                {
                    target[p++] = (byte)cp;
                }
                else if (cp < 0x800)
                {
                    target[p++] = (byte)(0xC0 | (cp >> 6));
                    target[p++] = (byte)(0x80 | (cp & 0x3F));
                }
                else if (cp < 0x10000)
                {
                    target[p++] = (byte)(0xE0 | (cp >> 12));
                    target[p++] = (byte)(0x80 | ((cp >> 6) & 0x3F));
                    target[p++] = (byte)(0x80 | (cp & 0x3F));
                }
                else
                {
                    target[p++] = (byte)(0xF0 | (cp >> 18));
                    target[p++] = (byte)(0x80 | ((cp >> 12) & 0x3F));
                    target[p++] = (byte)(0x80 | ((cp >> 6) & 0x3F));
                    target[p++] = (byte)(0x80 | (cp & 0x3F));
                }
            }
            return p - offset;
        }

        public static string Decode(byte[] data, int offset, int length)
        {
            char[] chars = new char[length]; // a string never has more chars than UTF-8 bytes
            int n = 0;
            int end = offset + length;
            int i = offset;
            while (i < end)
            {
                int b = data[i];
                int cp, extra;
                if (b < 0x80) { cp = b; extra = 0; }
                else if ((b & 0xE0) == 0xC0) { cp = b & 0x1F; extra = 1; }
                else if ((b & 0xF0) == 0xE0) { cp = b & 0x0F; extra = 2; }
                else if ((b & 0xF8) == 0xF0) { cp = b & 0x07; extra = 3; }
                else { cp = 0xFFFD; extra = 0; }
                i++;
                for (int k = 0; k < extra; k++)
                {
                    if (i >= end || (data[i] & 0xC0) != 0x80) { cp = 0xFFFD; break; }
                    cp = (cp << 6) | (data[i] & 0x3F);
                    i++;
                }
                if (cp >= 0x10000)
                {
                    cp -= 0x10000;
                    chars[n++] = (char)(0xD800 + (cp >> 10));
                    chars[n++] = (char)(0xDC00 + (cp & 0x3FF));
                }
                else
                {
                    chars[n++] = (char)cp;
                }
            }
            return new string(chars, 0, n);
        }

        private static int CodePointAt(string s, ref int i)
        {
            char c = s[i];
            if (c >= 0xD800 && c <= 0xDBFF && i + 1 < s.Length && s[i + 1] >= 0xDC00 && s[i + 1] <= 0xDFFF)
            {
                int cp = 0x10000 + ((c - 0xD800) << 10) + (s[i + 1] - 0xDC00);
                i++;
                return cp;
            }
            return c;
        }
    }
}
