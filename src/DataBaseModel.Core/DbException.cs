using System;

namespace DataBaseModel
{
    /// <summary>An error reported to the user (bad command, unknown table, invalid value, ...).</summary>
    public class DbException : Exception
    {
        public DbException(string message) : base(message) { }

        public DbException(string message, Exception inner) : base(message, inner) { }
    }

    /// <summary>The stored data does not match its checksum or structure.</summary>
    public sealed class CorruptDataException : DbException
    {
        public CorruptDataException(string message) : base(message) { }
    }
}
