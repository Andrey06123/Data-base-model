using DataBaseModel.Util;

namespace DataBaseModel.Tests
{
    public class UtilTests
    {
        [Fact]
        public void DynamicArray_AddInsertRemove()
        {
            var a = new DynamicArray<int>(1);
            for (int i = 0; i < 100; i++) a.Add(i);
            a.Insert(0, -1);
            a.RemoveAt(50);
            Assert.Equal(100, a.Count);
            Assert.Equal(-1, a[0]);
            Assert.Equal(50, a[50]);
            Assert.Equal(99, a.RemoveLast());
        }

        [Fact]
        public void HashMap_IsCaseInsensitive()
        {
            var m = new HashMap<int>();
            for (int i = 0; i < 200; i++) m.Set("Key" + i, i);
            Assert.True(m.TryGet("KEY150", out int v));
            Assert.Equal(150, v);
            m.Set("ИмЕ", 7);
            Assert.True(m.TryGet("име", out v));
            Assert.Equal(7, v);
            Assert.True(m.Remove("key0"));
            Assert.False(m.ContainsKey("Key0"));
            Assert.Equal(200, m.Count);
        }

        [Fact]
        public void Sorting_IsStableAndCorrect()
        {
            var rnd = new Random(1);
            int[] data = new int[1000];
            for (int i = 0; i < data.Length; i++) data[i] = rnd.Next(100);
            Sorting.Sort(data, data.Length, (x, y) => x.CompareTo(y));
            for (int i = 1; i < data.Length; i++) Assert.True(data[i - 1] <= data[i]);
        }

        [Fact]
        public void MinHeap_PopsInOrder()
        {
            var h = new MinHeap<int>((x, y) => x.CompareTo(y));
            foreach (int x in new[] { 5, 3, 9, 1, 7, 1 }) h.Push(x);
            var result = new System.Collections.Generic.List<int>();
            while (h.Count > 0) result.Add(h.Pop());
            Assert.Equal(new[] { 1, 1, 3, 5, 7, 9 }, result);
        }

        [Theory]
        [InlineData("0", 0L)]
        [InlineData("-42", -42L)]
        [InlineData("+17", 17L)]
        [InlineData("9223372036854775807", long.MaxValue)]
        [InlineData("-9223372036854775808", long.MinValue)]
        public void ParseAndFormatLong(string s, long expected)
        {
            Assert.True(Text.TryParseLong(s, out long v));
            Assert.Equal(expected, v);
            Assert.Equal(expected.ToString(), Text.FromLong(v));
        }

        [Theory]
        [InlineData("")]
        [InlineData("-")]
        [InlineData("12a")]
        [InlineData("9223372036854775808")]
        public void ParseLong_RejectsInvalid(string s)
        {
            Assert.False(Text.TryParseLong(s, out _));
        }

        [Fact]
        public void Utf8_RoundTripsCyrillicAndEmoji()
        {
            string s = "Иван 😀 abc";
            byte[] bytes = Utf8.Encode(s);
            Assert.Equal(System.Text.Encoding.UTF8.GetBytes(s), bytes);
            Assert.Equal(s, Utf8.Decode(bytes, 0, bytes.Length));
        }

        [Fact]
        public void Crc32_MatchesKnownValue()
        {
            Assert.Equal(0xCBF43926u, Hashing.Crc32(Utf8.Encode("123456789")));
        }

        [Theory]
        [InlineData("01.01.2022", 2022, 1, 1)]
        [InlineData("29.02.2024", 2024, 2, 29)]
        [InlineData("1.3.1900", 1900, 3, 1)]
        [InlineData("2000-12-31", 2000, 12, 31)]
        public void Dates_ParseAndFormat(string s, int y, int m, int d)
        {
            Assert.True(Dates.TryParse(s, out int days));
            Assert.Equal((int)(new DateTime(y, m, d) - new DateTime(1970, 1, 1)).TotalDays, days);
            Assert.Equal(new DateTime(y, m, d).ToString("dd.MM.yyyy"), Dates.Format(days));
        }

        [Theory]
        [InlineData("29.02.2023")]
        [InlineData("32.01.2020")]
        [InlineData("01.13.2020")]
        [InlineData("01.01")]
        [InlineData("aa.bb.cccc")]
        public void Dates_RejectInvalid(string s)
        {
            Assert.False(Dates.TryParse(s, out _));
        }

        [Fact]
        public void ByteWriterReader_RoundTrip()
        {
            var w = new ByteWriter();
            w.WriteInt32(-5);
            w.WriteInt64(long.MinValue);
            w.WriteVarUInt(300);
            w.WriteString("Ангел");
            var r = new ByteReader(w.ToArray());
            Assert.Equal(-5, r.ReadInt32());
            Assert.Equal(long.MinValue, r.ReadInt64());
            Assert.Equal(300u, r.ReadVarUInt());
            Assert.Equal("Ангел", r.ReadString());
            Assert.True(r.AtEnd);
            Assert.Throws<CorruptDataException>(() => r.ReadByte());
        }
    }
}
