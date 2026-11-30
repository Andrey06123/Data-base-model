using System;
using System.Collections.Generic;
using System.IO;
using DataBaseModel.Engine;
using DataBaseModel.Schema;
using DataBaseModel.Sql;
using DataBaseModel.Storage;
using DataBaseModel.Util;

namespace DataBaseModel
{
    /// <summary>
    /// The public API of the DBMS. A database is a directory; every table and every index is
    /// stored in its own files inside it (see docs/FileFormat.md). Commands are executed with
    /// <see cref="Execute(string)"/>; the typed methods are used by the graphical interface.
    /// </summary>
    public sealed class Database : IDisposable
    {
        private const int MaxNameLength = 64;

        /// <summary>An index that is open, with the table and column it belongs to.</summary>
        private sealed class OpenIndex
        {
            public string Name;
            public TableStore Table;
            public int Column;
            public BPlusTree Tree;
        }

        private readonly HashMap<TableStore> _tables = new HashMap<TableStore>();
        private readonly HashMap<OpenIndex> _indexes = new HashMap<OpenIndex>();
        private readonly DynamicArray<string> _startupProblems = new DynamicArray<string>();

        private Database(string directory)
        {
            Directory = directory;
        }

        /// <summary>The directory holding the database files.</summary>
        public string Directory { get; }

        /// <summary>Problems found while opening the database (damaged tables are not loaded).</summary>
        public string[] StartupProblems => _startupProblems.ToArray();

        /// <summary>Opens the database in a directory, creating the directory if needed.</summary>
        public static Database Open(string directory)
        {
            string full = Path.GetFullPath(directory);
            System.IO.Directory.CreateDirectory(full);
            Database db = new Database(full);
            string[] files = System.IO.Directory.GetFiles(full);
            for (int i = 0; i < files.Length; i++)
            {
                if (!EndsWith(files[i], ".schema")) continue;
                try
                {
                    TableSchema schema = SchemaFile.Read(files[i]);
                    string expected = Path.GetFileNameWithoutExtension(files[i]);
                    if (!Text.EqualsIgnoreCase(schema.Name, expected))
                        throw new CorruptDataException("Schema file '" + Path.GetFileName(files[i]) + "' describes table '" + schema.Name + "'.");
                    db._tables.Set(schema.Name, TableStore.Open(full, schema));
                }
                catch (Exception ex) when (IsExpected(ex))
                {
                    db._startupProblems.Add(Path.GetFileName(files[i]) + ": " + ex.Message);
                }
            }
            db.OpenIndexes();
            return db;
        }

        public void Dispose()
        {
            DynamicArray<OpenIndex> indexes = _indexes.Values();
            for (int i = 0; i < indexes.Count; i++) indexes[i].Tree.Dispose();
            DynamicArray<TableStore> all = _tables.Values();
            for (int i = 0; i < all.Count; i++) all[i].Dispose();
        }

        // ------------------------------------------------------------------ commands

        /// <summary>Parses and executes a single command.</summary>
        public QueryResult Execute(string command) => Execute(Parser.Parse(command));

        /// <summary>Parses a script of commands separated by ';' (execute them one by one).</summary>
        public static Statement[] Parse(string script) => Parser.ParseScript(script);

        public QueryResult Execute(Statement statement)
        {
            try
            {
                switch (statement)
                {
                    case CreateTableStatement s: return CreateTable(s);
                    case DropTableStatement s: return DropTable(s.Table);
                    case TableInfoStatement s: return QueryResult.FromMessage(GetTableInfo(s.Table).ToString());
                    case ShowTablesStatement _: return ShowTables();
                    case InsertStatement s: return Insert(s);
                    case GetRowStatement s: return GetRows(s);
                    case DeleteStatement s: return Delete(s);
                    case SelectStatement s: return Select(s);
                    case CreateIndexStatement s: return CreateIndex(s);
                    case DropIndexStatement s: return DropIndex(s.Name);
                    case ExplainStatement s: return Explain(s);
                    case CheckStatement s: return QueryResult.FromMessage(Check(s.Table).ToString());
                    default: throw new DbException("This command is not supported yet.");
                }
            }
            catch (IOException ex)
            {
                throw new DbException("I/O error: " + ex.Message, ex);
            }
            catch (UnauthorizedAccessException ex)
            {
                throw new DbException("Access denied: " + ex.Message, ex);
            }
        }

        // ------------------------------------------------------------------ typed API

        /// <summary>The names of all tables in alphabetical order.</summary>
        public string[] TableNames()
        {
            DynamicArray<TableStore> all = _tables.Values();
            string[] names = new string[all.Count];
            for (int i = 0; i < names.Length; i++) names[i] = all[i].Schema.Name;
            Sorting.Sort(names, names.Length, (a, b) => Text.Compare(Text.ToUpper(a), Text.ToUpper(b)));
            return names;
        }

        public bool HasTable(string name) => _tables.ContainsKey(name);

        public TableSchema GetSchema(string table) => Table(table).Schema;

        public TableInfo GetTableInfo(string table)
        {
            TableStore t = Table(table);
            TableInfo info = new TableInfo
            {
                Schema = t.Schema,
                RowCount = t.RowCount,
                SlotCount = t.SlotCount,
                FreeSlots = t.SlotCount - t.RowCount,
                DirectoryFileSize = t.Rows.FileSize,
                DataFileSize = t.Data.FileSize,
                FreeDataBytes = t.Data.FreeBytes,
                IndexNames = new string[t.Schema.IndexCount],
                IndexColumns = new string[t.Schema.IndexCount],
                IndexFileSizes = new long[t.Schema.IndexCount],
            };
            for (int i = 0; i < t.Schema.IndexCount; i++)
            {
                info.IndexNames[i] = t.Schema.Index(i).Name;
                info.IndexColumns[i] = t.Schema.Index(i).Column;
                if (_indexes.TryGet(info.IndexNames[i], out OpenIndex index)) info.IndexFileSizes[i] = index.Tree.FileSize;
            }
            return info;
        }

        // ------------------------------------------------------------------ CREATE / DROP TABLE

        private QueryResult CreateTable(CreateTableStatement s)
        {
            CheckName(s.Table, "table");
            if (_tables.ContainsKey(s.Table)) throw new DbException("Table '" + s.Table + "' already exists.");
            Column[] columns = new Column[s.Columns.Length];
            for (int i = 0; i < columns.Length; i++)
            {
                ColumnDefinition d = s.Columns[i];
                CheckName(d.Name, "column");
                for (int j = 0; j < i; j++)
                    if (Text.EqualsIgnoreCase(columns[j].Name, d.Name)) throw new DbException("Duplicate column '" + d.Name + "'.");
                Column plain = new Column(d.Name, d.Type, d.MaxLength);
                if (d.Default != null)
                    columns[i] = new Column(d.Name, d.Type, d.MaxLength, true, ValueConverter.ToColumn(d.Default, plain));
                else
                    columns[i] = plain;
            }
            TableSchema schema = new TableSchema(s.Table, columns);
            _tables.Set(s.Table, TableStore.Create(Directory, schema));
            return QueryResult.FromMessage("Table '" + s.Table + "' created.");
        }

        private QueryResult DropTable(string name)
        {
            TableStore t = Table(name);
            DynamicArray<OpenIndex> indexes = IndexesOf(t);
            for (int i = 0; i < indexes.Count; i++)
            {
                indexes[i].Tree.Dispose();
                _indexes.Remove(indexes[i].Name);
                DeleteFile(IndexPath(indexes[i].Name));
            }
            t.Drop();
            _tables.Remove(name);
            return QueryResult.FromMessage("Table '" + t.Schema.Name + "' dropped.");
        }

        private QueryResult ShowTables()
        {
            string[] names = TableNames();
            if (names.Length == 0) return QueryResult.FromMessage("The database has no tables.");
            TextBuilder sb = new TextBuilder();
            for (int i = 0; i < names.Length; i++)
            {
                if (i > 0) sb.Append('\n');
                TableStore t = Table(names[i]);
                sb.Append(Text.PadRight(names[i], 24)).Append(Text.FromLong(t.RowCount)).Append(" row(s)");
            }
            return QueryResult.FromMessage(sb.ToString());
        }

        // ------------------------------------------------------------------ INSERT

        private QueryResult Insert(InsertStatement s)
        {
            TableStore t = Table(s.Table);
            TableSchema schema = t.Schema;

            // Map every listed column to its position in the table.
            int[] positions;
            if (s.Columns == null)
            {
                positions = new int[schema.ColumnCount];
                for (int i = 0; i < positions.Length; i++) positions[i] = i;
            }
            else
            {
                positions = new int[s.Columns.Length];
                for (int i = 0; i < positions.Length; i++)
                {
                    positions[i] = schema.ColumnOrThrow(s.Columns[i]);
                    for (int j = 0; j < i; j++)
                        if (positions[j] == positions[i]) throw new DbException("Column '" + s.Columns[i] + "' is listed twice.");
                }
            }

            // Validate all rows before writing any of them.
            Value[][] rows = new Value[s.Rows.Length][];
            for (int r = 0; r < rows.Length; r++)
            {
                Literal[] literals = s.Rows[r];
                if (literals.Length != positions.Length)
                    throw new DbException("Expected " + Text.FromLong(positions.Length) + " value(s) but got "
                        + Text.FromLong(literals.Length) + ".");
                Value[] row = new Value[schema.ColumnCount];
                bool[] given = new bool[schema.ColumnCount];
                for (int i = 0; i < positions.Length; i++)
                {
                    row[positions[i]] = ValueConverter.ToColumn(literals[i], schema[positions[i]]);
                    given[positions[i]] = true;
                }
                for (int c = 0; c < schema.ColumnCount; c++)
                {
                    if (given[c]) continue;
                    if (!schema[c].HasDefault)
                        throw new DbException("Column '" + schema[c].Name + "' has no default value and must be given.");
                    row[c] = schema[c].Default;
                }
                rows[r] = row;
            }

            DynamicArray<OpenIndex> indexes = IndexesOf(t);
            int first = 0;
            for (int r = 0; r < rows.Length; r++)
            {
                int id = t.Insert(rows[r]);
                for (int i = 0; i < indexes.Count; i++) indexes[i].Tree.Insert(rows[r][indexes[i].Column], id);
                if (r == 0) first = id;
            }
            Flush(t, indexes);
            if (rows.Length == 1) return QueryResult.FromMessage("1 row inserted (row " + Text.FromLong(first) + ").");
            return QueryResult.FromMessage(Text.FromLong(rows.Length) + " rows inserted.");
        }

        // ------------------------------------------------------------------ GET ROW

        private QueryResult GetRows(GetRowStatement s)
        {
            TableStore t = Table(s.Table);
            return QueryResult.FromRows(ColumnNames(t.Schema), ColumnTypes(t.Schema), ReadRows(t, s.Rows), true);
        }

        private static IEnumerable<StoredRow> ReadRows(TableStore t, RowRange[] ranges)
        {
            for (int i = 0; i < ranges.Length; i++)
            {
                int to = ranges[i].To < t.SlotCount ? ranges[i].To : t.SlotCount;
                for (int id = ranges[i].From; id <= to; id++)
                    if (t.TryRead(id, out Value[] row)) yield return new StoredRow(id, row);
            }
        }

        // ------------------------------------------------------------------ DELETE

        private QueryResult Delete(DeleteStatement s)
        {
            TableStore t = Table(s.Table);
            DynamicArray<OpenIndex> indexes = IndexesOf(t);
            int deleted = 0;
            if (s.Rows != null)
            {
                for (int i = 0; i < s.Rows.Length; i++)
                {
                    int to = s.Rows[i].To < t.SlotCount ? s.Rows[i].To : t.SlotCount;
                    for (int id = s.Rows[i].From; id <= to; id++)
                        if (DeleteRow(t, indexes, id)) deleted++;
                }
            }
            else
            {
                // Only the numbers of the matching rows are collected (4 bytes per row, never
                // the rows themselves), then the rows are deleted.
                Predicate where = s.Where != null ? Predicate.Bind(s.Where, t.Schema) : null;
                DynamicArray<int> ids = new DynamicArray<int>();
                foreach (StoredRow row in FilterRows(t, where)) ids.Add(row.RowId);
                for (int i = 0; i < ids.Count; i++)
                    if (DeleteRow(t, indexes, ids[i])) deleted++;
            }
            Flush(t, indexes);
            return QueryResult.FromMessage(Text.FromLong(deleted) + " row(s) deleted.");
        }

        private static bool DeleteRow(TableStore t, DynamicArray<OpenIndex> indexes, int rowId)
        {
            if (indexes.Count > 0)
            {
                if (!t.TryRead(rowId, out Value[] row)) return false;
                for (int i = 0; i < indexes.Count; i++)
                    if (!indexes[i].Tree.Delete(row[indexes[i].Column], rowId))
                        throw new CorruptDataException("Index '" + indexes[i].Name + "' has no entry for row "
                            + Text.FromLong(rowId) + ". Run CHECK to repair it.");
            }
            return t.Delete(rowId);
        }

        // ------------------------------------------------------------------ SELECT

        private QueryResult Select(SelectStatement s)
        {
            TableStore t = Table(s.Table);
            Predicate where = s.Where != null ? Predicate.Bind(s.Where, t.Schema) : null;
            return SelectExecutor.Run(t.Schema, s, FilterRows(t, where));
        }

        private QueryResult Explain(ExplainStatement s)
        {
            string table;
            Expression condition;
            if (s.Inner is SelectStatement select)
            {
                table = select.Table;
                condition = select.Where;
            }
            else
            {
                DeleteStatement delete = (DeleteStatement)s.Inner;
                if (delete.Rows != null) return QueryResult.FromMessage("Direct access to the listed row numbers.");
                table = delete.Table;
                condition = delete.Where;
            }
            TableStore t = Table(table);
            Predicate where = condition != null ? Predicate.Bind(condition, t.Schema) : null;
            IndexPlan plan = PlanFor(t, where, out OpenIndex index);
            if (plan == null) return QueryResult.FromMessage("Full table scan of '" + t.Schema.Name + "'.");
            return QueryResult.FromMessage(plan.Describe(index.Name, t.Schema[plan.Column].Name));
        }

        /// <summary>The rows of a table that satisfy a condition (all rows when it is null).</summary>
        private IEnumerable<StoredRow> FilterRows(TableStore t, Predicate where)
        {
            IndexPlan plan = PlanFor(t, where, out OpenIndex index);
            if (plan == null) return ScanRows(t, where);
            return IndexRows(t, where, plan, index);
        }

        private static IEnumerable<StoredRow> ScanRows(TableStore t, Predicate where)
        {
            foreach (StoredRow row in t.Scan())
                if (where == null || where.Test(row.Values)) yield return row;
        }

        private static IEnumerable<StoredRow> IndexRows(TableStore t, Predicate where, IndexPlan plan, OpenIndex index)
        {
            if (plan.IsEmpty) yield break;
            foreach (int rowId in index.Tree.Range(plan.HasLow, plan.Low, plan.HasHigh, plan.High))
            {
                if (!t.TryRead(rowId, out Value[] row))
                    throw new CorruptDataException("Index '" + index.Name + "' refers to the missing row "
                        + Text.FromLong(rowId) + ". Run CHECK to repair it.");
                if (where.Test(row)) yield return new StoredRow(rowId, row);
            }
        }

        private IndexPlan PlanFor(TableStore t, Predicate where, out OpenIndex chosen)
        {
            chosen = null;
            DynamicArray<OpenIndex> indexes = IndexesOf(t);
            if (indexes.Count == 0) return null;
            IndexPlan plan = IndexPlan.Choose(where, column => FindIndex(indexes, column) != null);
            if (plan != null) chosen = FindIndex(indexes, plan.Column);
            return plan;
        }

        private static OpenIndex FindIndex(DynamicArray<OpenIndex> indexes, int column)
        {
            for (int i = 0; i < indexes.Count; i++)
                if (indexes[i].Column == column) return indexes[i];
            return null;
        }

        // ------------------------------------------------------------------ CREATE / DROP INDEX

        private QueryResult CreateIndex(CreateIndexStatement s)
        {
            CheckName(s.Name, "index");
            if (_indexes.ContainsKey(s.Name)) throw new DbException("Index '" + s.Name + "' already exists.");
            TableStore t = Table(s.Table);
            int column = t.Schema.ColumnOrThrow(s.Column);
            for (int i = 0; i < t.Schema.IndexCount; i++)
                if (Text.EqualsIgnoreCase(t.Schema.Index(i).Column, t.Schema[column].Name))
                    throw new DbException("Column '" + t.Schema[column].Name + "' already has the index '" + t.Schema.Index(i).Name + "'.");

            BPlusTree tree = BuildIndex(t, column, IndexPath(s.Name));
            t.Schema.AddIndex(new IndexDefinition(s.Name, t.Schema[column].Name));
            try
            {
                t.SaveSchema();
            }
            catch
            {
                t.Schema.RemoveIndex(s.Name);
                tree.Dispose();
                DeleteFile(IndexPath(s.Name));
                throw;
            }
            _indexes.Set(s.Name, new OpenIndex { Name = s.Name, Table = t, Column = column, Tree = tree });
            return QueryResult.FromMessage("Index '" + s.Name + "' created on " + t.Schema.Name + "(" + t.Schema[column].Name
                + ") with " + Text.FromLong(tree.EntryCount) + " entries.");
        }

        private QueryResult DropIndex(string name)
        {
            if (!_indexes.TryGet(name, out OpenIndex index)) throw new DbException("Index '" + name + "' does not exist.");
            index.Table.Schema.RemoveIndex(index.Name);
            index.Table.SaveSchema();
            index.Tree.Dispose();
            _indexes.Remove(index.Name);
            DeleteFile(IndexPath(index.Name));
            return QueryResult.FromMessage("Index '" + index.Name + "' dropped.");
        }

        /// <summary>
        /// Creates a new index file from the rows of the table: the (key, row number) pairs are
        /// sorted with the external sorter and the tree is built bottom-up from them.
        /// </summary>
        private static BPlusTree BuildIndex(TableStore t, int column, string path)
        {
            DeleteFile(path);
            DataType type = t.Schema[column].Type;
            try
            {
                using (ExternalSorter sorter = new ExternalSorter(new[] { type }, (a, b) =>
                {
                    int c = a.Values[0].CompareTo(b.Values[0]);
                    return c != 0 ? c : (a.RowId < b.RowId ? -1 : (a.RowId > b.RowId ? 1 : 0));
                }))
                {
                    foreach (StoredRow row in t.Scan())
                        sorter.Add(new StoredRow(row.RowId, new[] { BPlusTree.Truncate(row.Values[column]) }));
                    BPlusTree tree = BPlusTree.BulkCreate(path, type, sorter.Sorted());
                    tree.Flush();
                    return tree;
                }
            }
            catch
            {
                DeleteFile(path);
                throw;
            }
        }

        /// <summary>
        /// Opens the indexes listed in the table schemas. An index holds only derived data, so
        /// one that is missing or damaged is rebuilt from its table.
        /// </summary>
        private void OpenIndexes()
        {
            DynamicArray<TableStore> tables = _tables.Values();
            for (int ti = 0; ti < tables.Count; ti++)
            {
                TableStore t = tables[ti];
                for (int i = 0; i < t.Schema.IndexCount; i++)
                {
                    IndexDefinition def = t.Schema.Index(i);
                    if (_indexes.ContainsKey(def.Name))
                    {
                        _startupProblems.Add("Index name '" + def.Name + "' is used twice; the index on table '" + t.Schema.Name + "' is ignored.");
                        continue;
                    }
                    int column = t.Schema.FindColumn(def.Column);
                    BPlusTree tree = null;
                    try
                    {
                        tree = BPlusTree.Open(IndexPath(def.Name), t.Schema[column].Type);
                        if (tree.EntryCount != t.RowCount)
                            throw new CorruptDataException("it has " + Text.FromLong(tree.EntryCount) + " entries but the table has "
                                + Text.FromLong(t.RowCount) + " rows");
                    }
                    catch (Exception ex) when (IsExpected(ex))
                    {
                        if (tree != null) tree.Dispose();
                        tree = null;
                        try
                        {
                            tree = BuildIndex(t, column, IndexPath(def.Name));
                            _startupProblems.Add("Index '" + def.Name + "' was damaged (" + ex.Message + ") and has been rebuilt.");
                        }
                        catch (Exception ex2) when (IsExpected(ex2))
                        {
                            _startupProblems.Add("Index '" + def.Name + "' is damaged and could not be rebuilt: " + ex2.Message);
                        }
                    }
                    if (tree != null)
                        _indexes.Set(def.Name, new OpenIndex { Name = def.Name, Table = t, Column = column, Tree = tree });
                }
            }
        }

        // ------------------------------------------------------------------ CHECK

        /// <summary>
        /// Verifies the stored data of one table (or of the whole database when
        /// <paramref name="table"/> is null). Indexes that fail the check are rebuilt.
        /// </summary>
        public CheckReport Check(string table = null)
        {
            DynamicArray<string> problems = new DynamicArray<string>();
            DynamicArray<string> repairs = new DynamicArray<string>();
            DynamicArray<string> notes = new DynamicArray<string>();
            CheckReport report = new CheckReport();

            DynamicArray<TableStore> tables = new DynamicArray<TableStore>();
            if (table != null) tables.Add(Table(table));
            else
            {
                string[] names = TableNames();
                for (int i = 0; i < names.Length; i++) tables.Add(Table(names[i]));
            }

            for (int ti = 0; ti < tables.Count; ti++)
            {
                TableStore t = tables[ti];
                ProblemList tableProblems = new ProblemList(problems, "Table '" + t.Schema.Name + "': ");
                try
                {
                    report.RowsChecked += IntegrityChecker.CheckTable(t, tableProblems);
                }
                catch (Exception ex) when (IsExpected(ex))
                {
                    tableProblems.Add(ex.Message);
                }
                report.TablesChecked++;

                DynamicArray<OpenIndex> indexes = IndexesOf(t);
                for (int i = 0; i < indexes.Count; i++)
                {
                    OpenIndex index = indexes[i];
                    DynamicArray<string> found = new DynamicArray<string>();
                    IntegrityChecker.CheckIndex(index.Tree, t, index.Column, new ProblemList(found, ""));
                    report.IndexesChecked++;
                    if (found.Count == 0) continue;
                    if (tableProblems.Count > 0)
                    {
                        // The index is built from the table, so it can be rebuilt only from intact data.
                        problems.Add("Index '" + index.Name + "': " + found[0] + " It cannot be rebuilt while the table is damaged.");
                        continue;
                    }
                    try
                    {
                        index.Tree.Dispose();
                        index.Tree = BuildIndex(t, index.Column, IndexPath(index.Name));
                        repairs.Add("Index '" + index.Name + "' (" + found[0] + ") has been rebuilt.");
                    }
                    catch (Exception ex) when (IsExpected(ex))
                    {
                        _indexes.Remove(index.Name);
                        problems.Add("Index '" + index.Name + "': " + found[0] + " Rebuilding failed: " + ex.Message);
                    }
                }
                // An index listed in the schema that could not be opened at all.
                for (int i = 0; i < t.Schema.IndexCount; i++)
                    if (!_indexes.ContainsKey(t.Schema.Index(i).Name))
                        problems.Add("Index '" + t.Schema.Index(i).Name + "' of table '" + t.Schema.Name + "' is not available.");
            }

            if (table == null)
            {
                // Tables whose files could not be opened at startup.
                string[] files = System.IO.Directory.GetFiles(Directory);
                for (int i = 0; i < files.Length; i++)
                {
                    if (!EndsWith(files[i], ".schema")) continue;
                    string name = Path.GetFileNameWithoutExtension(files[i]);
                    if (_tables.ContainsKey(name)) continue;
                    try
                    {
                        TableSchema schema = SchemaFile.Read(files[i]);
                        TableStore.Open(Directory, schema).Dispose();
                        notes.Add("Table '" + name + "' is readable now; reopen the database to load it.");
                    }
                    catch (Exception ex) when (IsExpected(ex))
                    {
                        problems.Add("Table '" + name + "' cannot be opened: " + ex.Message);
                    }
                }
                IntegrityChecker.CheckStrayFiles(Directory, IsKnownFile, notes);
            }

            report.Problems = problems.ToArray();
            report.Repairs = repairs.ToArray();
            report.Notes = notes.ToArray();
            return report;
        }

        private bool IsKnownFile(string fileName)
        {
            string[] tableExtensions = { ".schema", ".rows", ".data" };
            for (int i = 0; i < tableExtensions.Length; i++)
            {
                if (!EndsWith(fileName, tableExtensions[i])) continue;
                string baseName = Text.Slice(fileName, 0, fileName.Length - tableExtensions[i].Length);
                return _tables.ContainsKey(baseName) || File.Exists(TableStore.SchemaPathFor(Directory, baseName));
            }
            if (EndsWith(fileName, ".index"))
                return _indexes.ContainsKey(Text.Slice(fileName, 0, fileName.Length - 6));
            return false;
        }

        // ------------------------------------------------------------------ helpers

        private TableStore Table(string name)
        {
            if (!_tables.TryGet(name, out TableStore t)) throw new DbException("Table '" + name + "' does not exist.");
            return t;
        }

        private DynamicArray<OpenIndex> IndexesOf(TableStore t)
        {
            DynamicArray<OpenIndex> result = new DynamicArray<OpenIndex>();
            for (int i = 0; i < t.Schema.IndexCount; i++)
                if (_indexes.TryGet(t.Schema.Index(i).Name, out OpenIndex index) && index.Table == t) result.Add(index);
            return result;
        }

        private static void Flush(TableStore t, DynamicArray<OpenIndex> indexes)
        {
            t.Flush();
            for (int i = 0; i < indexes.Count; i++) indexes[i].Tree.Flush();
        }

        private string IndexPath(string name) => Path.Combine(Directory, name + ".index");

        private static string[] ColumnNames(TableSchema schema)
        {
            string[] names = new string[schema.ColumnCount];
            for (int i = 0; i < names.Length; i++) names[i] = schema[i].Name;
            return names;
        }

        private static DataType[] ColumnTypes(TableSchema schema)
        {
            DataType[] types = new DataType[schema.ColumnCount];
            for (int i = 0; i < types.Length; i++) types[i] = schema[i].Type;
            return types;
        }

        /// <summary>Names become file names, so they are limited in length and must not be device names.</summary>
        private static void CheckName(string name, string what)
        {
            if (name.Length > MaxNameLength)
                throw new DbException("The " + what + " name '" + name + "' is longer than " + Text.FromLong(MaxNameLength) + " characters.");
            string upper = Text.ToUpper(name);
            string[] reserved = { "CON", "PRN", "AUX", "NUL", "COM1", "COM2", "COM3", "COM4", "LPT1", "LPT2", "LPT3" };
            for (int i = 0; i < reserved.Length; i++)
                if (Text.Equals(upper, reserved[i])) throw new DbException("'" + name + "' cannot be used as a " + what + " name.");
        }

        private static bool IsExpected(Exception ex) =>
            ex is DbException || ex is IOException || ex is UnauthorizedAccessException;

        private static void DeleteFile(string path)
        {
            if (File.Exists(path)) File.Delete(path);
        }

        private static bool EndsWith(string s, string suffix)
        {
            if (s.Length < suffix.Length) return false;
            for (int i = 0; i < suffix.Length; i++)
                if (Text.ToUpper(s[s.Length - suffix.Length + i]) != Text.ToUpper(suffix[i])) return false;
            return true;
        }
    }
}
