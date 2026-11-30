namespace DataBaseModel.Tests
{
    public class IndexTests
    {
        private static string Sorted(List<string[]> rows) =>
            string.Join(";", rows.Select(r => string.Join(",", r)).OrderBy(s => s, StringComparer.Ordinal));

        [Fact]
        public void ExplainShowsIndexUsage()
        {
            using var t = new TestDatabase();
            t.Run("CREATE TABLE Sample(Id:int, Name:string)");
            Assert.StartsWith("Full table scan", t.Run("EXPLAIN SELECT * FROM Sample WHERE Id = 5"));
            t.Run("CREATE INDEX SampleId ON Sample (Id)");
            Assert.Contains("Index scan using 'SampleId'", t.Run("EXPLAIN SELECT * FROM Sample WHERE Id = 5"));
            Assert.Contains("[5 .. 10]", t.Run("EXPLAIN SELECT * FROM Sample WHERE Name = 'x' AND Id >= 5 AND Id < 10"));
            Assert.Contains("(empty)", t.Run("EXPLAIN DELETE FROM Sample WHERE Id > 10 AND Id < 5"));
            Assert.StartsWith("Full table scan", t.Run("EXPLAIN SELECT * FROM Sample WHERE Id = 5 OR Id = 6"));
            Assert.StartsWith("Full table scan", t.Run("EXPLAIN SELECT * FROM Sample WHERE Id <> 5"));
        }

        [Fact]
        public void IndexedQueriesMatchFullScans()
        {
            using var t = new TestDatabase();
            t.Run("CREATE TABLE P(Id:int, Name:string, Born:date)");
            var rnd = new Random(7);
            string[] names = { "Иван", "Ангел", "Мария", "Петър", "Георги", new string('Ж', 300) + "a", new string('Ж', 300) + "b" };
            var sb = new System.Text.StringBuilder();
            for (int block = 0; block < 12; block++)
            {
                sb.Clear().Append("INSERT INTO P VALUES ");
                for (int j = 0; j < 250; j++)
                {
                    if (j > 0) sb.Append(',');
                    sb.Append('(').Append(rnd.Next(500)).Append(",'").Append(names[rnd.Next(names.Length)])
                      .Append(rnd.Next(30)).Append("','").Append(rnd.Next(1, 28)).Append('.').Append(rnd.Next(1, 13))
                      .Append('.').Append(rnd.Next(1950, 2020)).Append("')");
                }
                t.Run(sb.ToString());
            }

            string[] queries =
            {
                "SELECT * FROM P WHERE Id = 250",
                "SELECT * FROM P WHERE Id >= 100 AND Id < 120",
                "SELECT * FROM P WHERE Id > 480",
                "SELECT * FROM P WHERE Id <= 3 AND Name > 'М'",
                "SELECT * FROM P WHERE Name = 'Мария7'",
                "SELECT * FROM P WHERE Name >= 'Г' AND Name < 'И'",
                "SELECT * FROM P WHERE Name > '" + new string('Ж', 300) + "a5'",
                "SELECT * FROM P WHERE Born < '01.01.1960' AND Id > 200",
                "SELECT * FROM P WHERE Born = Born AND Born >= '01.06.2000'",
            };
            var expected = queries.Select(q => Sorted(t.Rows(q))).ToArray();

            t.Run("CREATE INDEX PId ON P (Id)");
            t.Run("CREATE INDEX PName ON P (Name)");
            t.Run("CREATE INDEX PBorn ON P (Born)");
            for (int i = 0; i < queries.Length; i++)
            {
                Assert.Contains("Index scan", t.Run("EXPLAIN " + queries[i]));
                Assert.Equal(expected[i], Sorted(t.Rows(queries[i])));
            }

            // Deleting through an index keeps all indexes consistent.
            string deleted = t.Run("DELETE FROM P WHERE Id >= 100 AND Id < 300");
            Assert.EndsWith("row(s) deleted.", deleted);
            t.Run("INSERT INTO P VALUES (150, 'Нов', '02.02.2002')");
            t.Reopen();
            Assert.Empty(t.Db.StartupProblems);
            foreach (string q in queries)
            {
                string withIndex = Sorted(t.Rows(q));
                t.Run("DROP INDEX PId");
                t.Run("DROP INDEX PName");
                t.Run("DROP INDEX PBorn");
                Assert.Equal(Sorted(t.Rows(q)), withIndex);
                t.Run("CREATE INDEX PId ON P (Id)");
                t.Run("CREATE INDEX PName ON P (Name)");
                t.Run("CREATE INDEX PBorn ON P (Born)");
            }
            Assert.Single(t.Rows("SELECT * FROM P WHERE Id = 150 AND Name = 'Нов'"));
        }

        [Fact]
        public void IndexMaintenanceOnSequentialInsertsAndDeletes()
        {
            using var t = new TestDatabase();
            t.Run("CREATE TABLE T(Id:int)");
            t.Run("CREATE INDEX TId ON T (Id)");
            for (int i = 0; i < 40; i++)
            {
                var sb = new System.Text.StringBuilder("INSERT INTO T VALUES ");
                for (int j = 0; j < 250; j++) sb.Append(j > 0 ? "," : "").Append('(').Append(i * 250 + j).Append(')');
                t.Run(sb.ToString());
            }
            Assert.Equal(new[] { "5000" }, t.Rows("SELECT Id FROM T WHERE Id = 5000")[0]);
            Assert.Equal(101, t.Rows("SELECT Id FROM T WHERE Id >= 9000 AND Id <= 9100").Count);
            Assert.Equal("5000 row(s) deleted.", t.Run("DELETE FROM T WHERE Id < 5000"));
            Assert.Empty(t.Rows("SELECT Id FROM T WHERE Id < 5000"));
            Assert.Equal(5000, t.Rows("SELECT Id FROM T WHERE Id >= 0").Count);
        }

        [Fact]
        public void CreateAndDropIndexErrors()
        {
            using var t = new TestDatabase();
            t.Run("CREATE TABLE A(X:int, Y:string)");
            t.Run("CREATE TABLE B(X:int)");
            t.Run("CREATE INDEX AX ON A (X)");
            Assert.Contains("already exists", Assert.Throws<DbException>(() => t.Run("CREATE INDEX ax ON B (X)")).Message);
            Assert.Contains("already has", Assert.Throws<DbException>(() => t.Run("CREATE INDEX AX2 ON A (x)")).Message);
            Assert.Contains("no column", Assert.Throws<DbException>(() => t.Run("CREATE INDEX AZ ON A (Z)")).Message);
            Assert.Contains("does not exist", Assert.Throws<DbException>(() => t.Run("DROP INDEX Nope")).Message);
            t.Run("DROP TABLE A");
            t.Run("CREATE INDEX AX ON B (X)"); // the name is free again
            Assert.Equal(new[] { "B.data", "B.rows", "B.schema", "AX.index" }.OrderBy(x => x),
                Directory.GetFiles(t.Path).Select(Path.GetFileName).OrderBy(x => x));
        }

        [Fact]
        public void DamagedIndexIsRebuiltOnStartup()
        {
            using var t = new TestDatabase();
            t.Run("CREATE TABLE T(Id:int)");
            t.Run("INSERT INTO T VALUES (1), (2), (3)");
            t.Run("CREATE INDEX TId ON T (Id)");
            t.Db.Dispose();
            string path = Path.Combine(t.Path, "TId.index");
            byte[] bytes = File.ReadAllBytes(path);
            bytes[20] ^= 0xFF; // damage the header page (entry count)
            File.WriteAllBytes(path, bytes);

            t.Reopen();
            Assert.Contains(t.Db.StartupProblems, p => p.Contains("rebuilt"));
            Assert.Single(t.Rows("SELECT Id FROM T WHERE Id = 2"));
        }
    }
}
