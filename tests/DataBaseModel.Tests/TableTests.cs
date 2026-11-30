namespace DataBaseModel.Tests
{
    public class TableTests
    {
        private const string CreateSample =
            "CREATE TABLE Sample(Id:int, Name:string, BirthDate:date default ‘01.01.2022’)";

        [Fact]
        public void InsertUsesDefaultsAndGetRowReadsBack()
        {
            using var t = new TestDatabase();
            t.Run(CreateSample);
            t.Run("INSERT INTO Sample(Id, Name) VALUES (1, ‘Иван’)");
            t.Run("INSERT INTO Sample(Id, Name, BirthDate) VALUES (2, 'Ангел', '01.01.2024')");
            var rows = t.Rows("GET ROW 1,2 FROM Sample");
            Assert.Equal(new[] { "1", "Иван", "01.01.2022" }, rows[0]);
            Assert.Equal(new[] { "2", "Ангел", "01.01.2024" }, rows[1]);
        }

        [Fact]
        public void DataSurvivesReopen()
        {
            using var t = new TestDatabase();
            t.Run(CreateSample);
            t.Run("INSERT INTO Sample VALUES (7, 'Мария', '15.03.1999')");
            t.Reopen();
            Assert.Equal(new[] { "Sample" }, t.Db.TableNames());
            Assert.Equal(new[] { "7", "Мария", "15.03.1999" }, t.Rows("GET ROW 1 FROM Sample")[0]);
            Assert.Equal(1, t.Db.GetTableInfo("sample").RowCount);
        }

        [Fact]
        public void DeletedSpaceIsReused()
        {
            using var t = new TestDatabase();
            t.Run("CREATE TABLE T(Id:int, Name:string)");
            for (int i = 1; i <= 50; i++) t.Run("INSERT INTO T VALUES (" + i + ", 'name " + i + "')");
            long sizeBefore = t.Db.GetTableInfo("T").DataFileSize;

            Assert.Equal("10 row(s) deleted.", t.Run("DELETE FROM T ROW 1-10"));
            var info = t.Db.GetTableInfo("T");
            Assert.Equal(40, info.RowCount);
            Assert.Equal(10, info.FreeSlots);
            Assert.True(info.FreeDataBytes > 0);

            for (int i = 51; i <= 60; i++) t.Run("INSERT INTO T VALUES (" + i + ", 'name " + i + "')");
            info = t.Db.GetTableInfo("T");
            Assert.Equal(50, info.RowCount);
            Assert.Equal(0, info.FreeSlots);
            Assert.Equal(0, info.FreeDataBytes);
            Assert.Equal(sizeBefore, info.DataFileSize);
            Assert.Equal(50, t.Rows("GET ROW 1-100 FROM T").Count);
        }

        [Fact]
        public void LongStringsAndManyRows()
        {
            using var t = new TestDatabase();
            t.Run("CREATE TABLE T(Id:int, Text:string)");
            string big = new string('x', 100000);
            t.Run("INSERT INTO T VALUES (1, '" + big + "')");
            for (int i = 2; i <= 3000; i++) t.Run("INSERT INTO T VALUES (" + i + ", 'v')");
            Assert.Equal(big, t.Rows("GET ROW 1 FROM T")[0][1]);
            Assert.Equal(3000, t.Db.GetTableInfo("T").RowCount);
            Assert.Equal("3000 row(s) deleted.", t.Run("DELETE FROM T"));
        }

        [Theory]
        [InlineData("INSERT INTO Sample(Name) VALUES ('x')", "no default")]
        [InlineData("INSERT INTO Sample(Id, Name) VALUES ('abc', 'x')", "not a valid int")]
        [InlineData("INSERT INTO Sample(Id, Name, BirthDate) VALUES (1, 'x', '31.02.2020')", "not a valid date")]
        [InlineData("INSERT INTO Sample(Id, Name) VALUES (1)", "Expected 2 value(s)")]
        [InlineData("INSERT INTO Sample(Id, Id) VALUES (1, 2)", "listed twice")]
        [InlineData("INSERT INTO Missing VALUES (1)", "does not exist")]
        [InlineData("INSERT INTO Sample(Id, Name, Short) VALUES (1, 'x', 'too long')", "longer than 3")]
        public void InvalidInsertsAreRejected(string command, string expected)
        {
            using var t = new TestDatabase();
            t.Run("CREATE TABLE Sample(Id:int, Name:string, BirthDate:date default '01.01.2022', Short:string(3) default 'a')");
            var ex = Assert.Throws<DbException>(() => t.Run(command));
            Assert.Contains(expected, ex.Message);
            Assert.Equal(0, t.Db.GetTableInfo("Sample").RowCount);
        }

        [Fact]
        public void CreateAndDropTable()
        {
            using var t = new TestDatabase();
            t.Run("CREATE TABLE A(X:int)");
            Assert.Throws<DbException>(() => t.Run("CREATE TABLE a(Y:int)"));
            Assert.Throws<DbException>(() => t.Run("CREATE TABLE B(X:int, x:string)"));
            Assert.Throws<DbException>(() => t.Run("CREATE TABLE C(X:date default 'nope')"));
            t.Run("DROP TABLE a");
            Assert.Empty(t.Db.TableNames());
            Assert.Empty(Directory.GetFiles(t.Path));
        }
    }
}
