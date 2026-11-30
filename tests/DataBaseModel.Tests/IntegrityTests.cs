using DataBaseModel.Storage;

namespace DataBaseModel.Tests
{
    public class IntegrityTests
    {
        private static TestDatabase Filled()
        {
            var t = new TestDatabase();
            t.Run("CREATE TABLE Sample(Id:int, Name:string, BirthDate:date default '01.01.2022')");
            var sb = new System.Text.StringBuilder("INSERT INTO Sample(Id, Name) VALUES ");
            for (int i = 1; i <= 2000; i++) sb.Append(i > 1 ? "," : "").Append('(').Append(i).Append(",'Име ").Append(i).Append("')");
            t.Run(sb.ToString());
            t.Run("DELETE FROM Sample WHERE Id > 100 AND Id <= 150");
            t.Run("CREATE INDEX SampleId ON Sample (Id)");
            t.Run("CREATE INDEX SampleName ON Sample (Name)");
            return t;
        }

        private static void Patch(string file, long offset, byte xor)
        {
            using var fs = new FileStream(file, FileMode.Open, FileAccess.ReadWrite);
            fs.Position = offset;
            int b = fs.ReadByte();
            fs.Position = offset;
            fs.WriteByte((byte)(b ^ xor));
        }

        [Fact]
        public void HealthyDatabasePassesCheck()
        {
            using var t = Filled();
            var report = t.Db.Check();
            Assert.True(report.IsOk, report.ToString());
            Assert.Equal(1950, report.RowsChecked);
            Assert.Equal(2, report.IndexesChecked);
            Assert.Empty(report.Repairs);
            Assert.Contains("No damaged data found", t.Run("CHECK"));
        }

        [Fact]
        public void ChangedRowIsDetected()
        {
            using var t = Filled();
            t.Db.Dispose();
            // Change one byte inside the first record (past the 512-byte header and 8-byte block header).
            Patch(Path.Combine(t.Path, "Sample.data"), 512 + 8 + 4, 0x01);
            t.Reopen();
            var report = t.Db.Check("Sample");
            Assert.False(report.IsOk);
            Assert.Contains(report.Problems, p => p.Contains("Row 1") && p.Contains("checksum"));
            Assert.Throws<CorruptDataException>(() => t.Rows("GET ROW 1 FROM Sample"));
            Assert.Single(t.Rows("GET ROW 2 FROM Sample")); // the other rows stay readable
        }

        [Fact]
        public void BrokenDirectoryHeaderIsReportedAtStartup()
        {
            using var t = Filled();
            t.Db.Dispose();
            Patch(Path.Combine(t.Path, "Sample.rows"), 12, 0x10);
            t.Reopen();
            Assert.Contains(t.Db.StartupProblems, p => p.Contains("Checksum mismatch"));
            Assert.False(t.Db.HasTable("Sample"));
            var report = t.Db.Check();
            Assert.Contains(report.Problems, p => p.Contains("'Sample' cannot be opened"));
        }

        [Fact]
        public void DamagedIndexPageIsRepairedByCheck()
        {
            using var t = Filled();
            t.Db.Dispose();
            Patch(Path.Combine(t.Path, "SampleName.index"), BPlusTree.PageSize * 3 + 100, 0x55);
            t.Reopen();
            Assert.Empty(t.Db.StartupProblems); // the header is fine; page damage needs the full check
            var report = t.Db.Check();
            Assert.True(report.IsOk, report.ToString());
            Assert.Contains(report.Repairs, r => r.Contains("SampleName") && r.Contains("rebuilt"));
            Assert.True(t.Db.Check().Repairs.Length == 0);
            Assert.Single(t.Rows("SELECT * FROM Sample WHERE Name = 'Име 777'"));
        }

        [Fact]
        public void DamagedDataBlockHeaderIsDetected()
        {
            using var t = Filled();
            t.Db.Dispose();
            Patch(Path.Combine(t.Path, "Sample.data"), 512 + 32 * 10 + 1, 0x3F); // size class of a block
            t.Reopen();
            var report = t.Db.Check();
            Assert.False(report.IsOk);
            Assert.Contains(report.Problems, p => p.Contains("block"));
        }

        [Fact]
        public void StrayFilesAreReported()
        {
            using var t = Filled();
            File.WriteAllText(Path.Combine(t.Path, "junk.txt"), "x");
            Assert.Contains(t.Db.Check().Notes, n => n.Contains("junk.txt"));
        }
    }
}
