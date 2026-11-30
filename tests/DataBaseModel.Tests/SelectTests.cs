namespace DataBaseModel.Tests
{
    public class SelectTests
    {
        private static TestDatabase Sample()
        {
            var t = new TestDatabase();
            t.Run("CREATE TABLE Sample(Id:int, Name:string, DateBirth:date default '01.01.2022')");
            t.Run("INSERT INTO Sample VALUES (1, 'Иван', '05.06.1995'), (2, 'Ангел', '01.01.2024'), (3, 'Мария', '15.03.2001')");
            t.Run("INSERT INTO Sample VALUES (4, 'Иван', '20.10.2010'), (5, 'Петър', '01.02.2003'), (6, 'Ангел', '01.01.1990')");
            return t;
        }

        private static string Names(List<string[]> rows) => string.Join(",", rows.Select(r => r[0]));

        [Fact]
        public void ExampleFromTheAssignment()
        {
            using var t = Sample();
            var rows = t.Rows("SELECT Name, DateBirth FROM Sample WHERE Id <> 5 AND DateBirth > “01.01.2000”");
            Assert.Equal(3, rows.Count);
            Assert.Equal(new[] { "Ангел", "01.01.2024" }, rows[0]);
            Assert.Equal(new[] { "Мария", "15.03.2001" }, rows[1]);
            Assert.Equal(new[] { "Иван", "20.10.2010" }, rows[2]);
        }

        [Theory]
        [InlineData("SELECT Id FROM Sample WHERE Id = 3", "3")]
        [InlineData("SELECT Id FROM Sample WHERE Id != 3 AND Id <= 4", "1,2,4")]
        [InlineData("SELECT Id FROM Sample WHERE NOT Id < 5", "5,6")]
        [InlineData("SELECT Id FROM Sample WHERE Id = 1 OR Id = 6 AND Name = 'Ангел'", "1,6")]
        [InlineData("SELECT Id FROM Sample WHERE (Id = 1 OR Id = 6) AND Name = 'Ангел'", "6")]
        [InlineData("SELECT Id FROM Sample WHERE NOT (Id > 2 AND Id < 6)", "1,2,6")]
        [InlineData("SELECT Id FROM Sample WHERE 4 < Id", "5,6")]
        [InlineData("SELECT Id FROM Sample WHERE Name >= 'М'", "3,5")]
        [InlineData("SELECT Id FROM Sample WHERE 1 = 2", "")]
        [InlineData("SELECT Id FROM Sample WHERE Id = Id", "1,2,3,4,5,6")]
        public void WhereConditions(string query, string expected)
        {
            using var t = Sample();
            Assert.Equal(expected, Names(t.Rows(query)));
        }

        [Fact]
        public void OrderByAndDistinct()
        {
            using var t = Sample();
            Assert.Equal("6,1,3,5,4,2", Names(t.Rows("SELECT Id FROM Sample ORDER BY DateBirth")));
            Assert.Equal("2,6,1,4,3,5", Names(t.Rows("SELECT Id FROM Sample ORDER BY Name, Id")));
            Assert.Equal("5,3,4,1,6,2", Names(t.Rows("SELECT Id FROM Sample ORDER BY Name DESC, Id DESC")));
            Assert.Equal("Ангел,Иван,Мария,Петър", Names(t.Rows("SELECT DISTINCT Name FROM Sample")));
            Assert.Equal("Петър,Мария,Иван,Ангел", Names(t.Rows("SELECT DISTINCT Name FROM Sample ORDER BY Name DESC")));
            Assert.Equal(6, t.Rows("SELECT DISTINCT Name, Id FROM Sample").Count);
            Assert.Throws<DbException>(() => t.Rows("SELECT DISTINCT Name FROM Sample ORDER BY Id"));
        }

        [Fact]
        public void DeleteWhere()
        {
            using var t = Sample();
            Assert.Equal("2 row(s) deleted.", t.Run("DELETE FROM Sample WHERE Id <> 5 AND DateBirth > \"01.01.2005\""));
            Assert.Equal("1,3,5,6", Names(t.Rows("SELECT Id FROM Sample")));
        }

        [Theory]
        [InlineData("SELECT Id FROM Sample WHERE Id = 'abc'", "cannot be compared")]
        [InlineData("SELECT Id FROM Sample WHERE DateBirth > 5", "cannot be compared")]
        [InlineData("SELECT Id FROM Sample WHERE Id = Name", "Cannot compare")]
        [InlineData("SELECT Nope FROM Sample", "no column")]
        [InlineData("SELECT Id FROM Sample WHERE Id", "comparison operator")]
        [InlineData("SELECT Id FROM Sample WHERE (Id = 1", "Expected ')'")]
        public void InvalidQueries(string query, string expected)
        {
            using var t = Sample();
            var ex = Assert.Throws<DbException>(() => t.Rows(query));
            Assert.Contains(expected, ex.Message);
        }

        [Fact]
        public void LargeSortSpillsToDisk()
        {
            using var t = new TestDatabase();
            t.Run("CREATE TABLE Big(Id:int, Grp:int, Name:string)");
            var rnd = new Random(42);
            const int n = 45000;
            var sb = new System.Text.StringBuilder();
            for (int i = 1; i <= n; i += 500)
            {
                sb.Clear().Append("INSERT INTO Big VALUES ");
                for (int j = i; j < i + 500; j++)
                {
                    if (j > i) sb.Append(',');
                    sb.Append('(').Append(j).Append(',').Append(rnd.Next(100)).Append(",'n").Append(rnd.Next(1000)).Append("')");
                }
                t.Run(sb.ToString());
            }
            var rows = t.Rows("SELECT Grp, Id FROM Big ORDER BY Grp DESC, Id");
            Assert.Equal(n, rows.Count);
            for (int i = 1; i < rows.Count; i++)
            {
                int g0 = int.Parse(rows[i - 1][0]), g1 = int.Parse(rows[i][0]);
                Assert.True(g0 > g1 || (g0 == g1 && int.Parse(rows[i - 1][1]) < int.Parse(rows[i][1])));
            }
            Assert.Equal(100, t.Rows("SELECT DISTINCT Grp FROM Big").Count);
            Assert.Empty(Directory.GetFiles(Path.GetTempPath(), "dbm-sort-*.run"));
        }
    }
}
