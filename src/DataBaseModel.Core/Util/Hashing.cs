namespace DataBaseModel.Util
{
    /// <summary>
    /// Hash and checksum functions implemented by hand:
    /// FNV-1a (32 bit) for hash tables and CRC-32 (IEEE 802.3, reflected polynomial
    /// 0xEDB88320) for detecting corrupted data on disk.
    /// </summary>
    public static class Hashing
    {
        private const uint FnvOffset = 2166136261;
        private const uint FnvPrime = 16777619;

        private static readonly uint[] CrcTable = BuildCrcTable();

        /// <summary>FNV-1a over the characters of a string, ignoring letter case.</summary>
        public static uint HashIgnoreCase(string text)
        {
            uint hash = FnvOffset;
            for (int i = 0; i < text.Length; i++)
            {
                char c = Text.ToUpper(text[i]);
                hash ^= (byte)c;
                hash *= FnvPrime;
                hash ^= (byte)(c >> 8);
                hash *= FnvPrime;
            }
            return hash;
        }

        public static uint Crc32(byte[] data) => Crc32(data, 0, data.Length);

        public static uint Crc32(byte[] data, int offset, int length)
        {
            uint crc = 0xFFFFFFFF;
            for (int i = 0; i < length; i++)
                crc = CrcTable[(crc ^ data[offset + i]) & 0xFF] ^ (crc >> 8);
            return ~crc;
        }

        private static uint[] BuildCrcTable()
        {
            uint[] table = new uint[256];
            for (uint n = 0; n < 256; n++)
            {
                uint c = n;
                for (int k = 0; k < 8; k++)
                    c = (c & 1) != 0 ? 0xEDB88320 ^ (c >> 1) : c >> 1;
                table[n] = c;
            }
            return table;
        }
    }
}
