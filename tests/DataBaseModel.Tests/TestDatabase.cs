using DataBaseModel.Storage;

namespace DataBaseModel.Tests
{
    /// <summary>A database in a temporary directory that is deleted after the test.</summary>
    public sealed class TestDatabase : IDisposable
    {
        public TestDatabase()
        {
            Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "dbm-test-" + Guid.NewGuid().ToString("N"));
            Db = Database.Open(Path);
        }

        public string Path { get; }

        public Database Db { get; private set; }

        public string Run(string command) => Db.Execute(command).Message;

        /// <summary>Runs a query and returns its rows as text values.</summary>
        public List<string[]> Rows(string command)
        {
            QueryResult r = Db.Execute(command);
            Assert.True(r.HasRows);
            var list = new List<string[]>();
            foreach (StoredRow row in r.Rows) list.Add(row.Values.Select(v => v.ToString()).ToArray());
            return list;
        }

        public List<int> RowIds(string command)
        {
            var ids = new List<int>();
            foreach (StoredRow row in Db.Execute(command).Rows) ids.Add(row.RowId);
            return ids;
        }

        public void Reopen()
        {
            Db.Dispose();
            Db = Database.Open(Path);
        }

        public void Dispose()
        {
            Db.Dispose();
            try { Directory.Delete(Path, true); } catch (IOException) { }
        }
    }
}
