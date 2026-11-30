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
    /// The public API of the DBMS. A database is a directory; every table is stored in its
    /// own files inside it (see docs/FileFormat.md). Commands are executed with
    /// <see cref="Execute(string)"/>; the typed methods are used by the graphical interface.
    /// </summary>
    public sealed class Database : IDisposable
    {
        private const int MaxNameLength = 64;

        private readonly HashMap<TableStore> _tables = new HashMap<TableStore>();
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
                catch (Exception ex) when (ex is DbException || ex is IOException || ex is UnauthorizedAccessException)
                {
                    db._startupProblems.Add(Path.GetFileName(files[i]) + ": " + ex.Message);
                }
            }
            return db;
        }

        public void Dispose()
        {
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

            int first = 0, last = 0;
            for (int r = 0; r < rows.Length; r++)
            {
                int id = t.Insert(rows[r]);
                if (r == 0) first = id;
                last = id;
            }
            t.Flush();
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
            int deleted = 0;
            if (s.Rows != null)
            {
                for (int i = 0; i < s.Rows.Length; i++)
                {
                    int to = s.Rows[i].To < t.SlotCount ? s.Rows[i].To : t.SlotCount;
                    for (int id = s.Rows[i].From; id <= to; id++)
                        if (t.Delete(id)) deleted++;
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
                    if (t.Delete(ids[i])) deleted++;
            }
            t.Flush();
            return QueryResult.FromMessage(Text.FromLong(deleted) + " row(s) deleted.");
        }

        // ------------------------------------------------------------------ SELECT

        private QueryResult Select(SelectStatement s)
        {
            TableStore t = Table(s.Table);
            Predicate where = s.Where != null ? Predicate.Bind(s.Where, t.Schema) : null;
            return SelectExecutor.Run(t.Schema, s, FilterRows(t, where));
        }

        /// <summary>The rows of a table that satisfy a condition (all rows when it is null).</summary>
        private IEnumerable<StoredRow> FilterRows(TableStore t, Predicate where)
        {
            foreach (StoredRow row in t.Scan())
                if (where == null || where.Test(row.Values)) yield return row;
        }

        // ------------------------------------------------------------------ helpers

        private TableStore Table(string name)
        {
            if (!_tables.TryGet(name, out TableStore t)) throw new DbException("Table '" + name + "' does not exist.");
            return t;
        }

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

        private static bool EndsWith(string s, string suffix)
        {
            if (s.Length < suffix.Length) return false;
            for (int i = 0; i < suffix.Length; i++)
                if (Text.ToUpper(s[s.Length - suffix.Length + i]) != Text.ToUpper(suffix[i])) return false;
            return true;
        }
    }
}
