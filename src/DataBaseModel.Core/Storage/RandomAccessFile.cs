using System;
using System.IO;

namespace DataBaseModel.Storage
{
    /// <summary>A file read and written at arbitrary offsets.</summary>
    internal sealed class RandomAccessFile : IDisposable
    {
        private readonly FileStream _stream;

        private RandomAccessFile(FileStream stream, string path)
        {
            _stream = stream;
            Path = path;
        }

        public string Path { get; }

        public long Length => _stream.Length;

        public static RandomAccessFile Create(string path) =>
            new RandomAccessFile(new FileStream(path, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.Read, 4096, FileOptions.RandomAccess), path);

        public static RandomAccessFile Open(string path)
        {
            if (!File.Exists(path)) throw new CorruptDataException("Missing file '" + path + "'.");
            return new RandomAccessFile(new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.Read, 4096, FileOptions.RandomAccess), path);
        }

        /// <summary>Reads exactly <paramref name="count"/> bytes; a short file means corrupted data.</summary>
        public void Read(long offset, byte[] buffer, int index, int count)
        {
            if (offset < 0 || offset + count > _stream.Length)
                throw new CorruptDataException("Read beyond the end of '" + System.IO.Path.GetFileName(Path) + "' (offset " + Util.Text.FromLong(offset) + ").");
            _stream.Position = offset;
            int done = 0;
            while (done < count)
            {
                int n = _stream.Read(buffer, index + done, count - done);
                if (n <= 0) throw new CorruptDataException("Unexpected end of file '" + Path + "'.");
                done += n;
            }
        }

        public void Write(long offset, byte[] buffer, int index, int count)
        {
            _stream.Position = offset;
            _stream.Write(buffer, index, count);
        }

        public void SetLength(long length) => _stream.SetLength(length);

        public void Flush() => _stream.Flush();

        public void Dispose() => _stream.Dispose();
    }
}
