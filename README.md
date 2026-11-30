# DataBaseModel

A simple database management system written from scratch in C# (.NET 9).

The tables are kept on disk and are never loaded into memory as a whole: rows are read
one at a time (or in bounded batches), sorting uses an external merge sort and indexes
are B+ trees in files. No external DBMS, LINQ, regular expressions, built-in collections,
built-in text helpers (`Split`, `IndexOf`, `Trim`, `Parse`, ...) or built-in hash
functions are used by the engine and the front ends — the dynamic array, hash map,
merge sort, min-heap, B+ tree, UTF-8 coder, date calendar, FNV-1a hash and CRC-32 are
implemented in this repository.

The on-disk format is described in [docs/FileFormat.md](docs/FileFormat.md).

## Layout

| Path | Purpose |
|------|---------|
| `src/DataBaseModel.Core` | The engine and its public API (`Database` class) |
| `src/DataBaseModel` | Command line front end |
| `src/DataBaseModel.Gui` | Graphical front end (Windows Forms), uses the same API |
| `tests/DataBaseModel.Tests` | Unit and integration tests (xUnit) |
| `examples/sample.sql` | Example script |

Inside the core:

| Folder | Contents |
|--------|----------|
| `Util` | Dynamic array, hash map, merge sort, min-heap, text and date helpers, UTF-8, CRC-32, byte encoding |
| `Schema` | Types, values, columns, table schema |
| `Storage` | Schema file, row directory, data heap, table store, B+ tree |
| `Sql` | Lexer, statements, parser |
| `Engine` | Value conversion, WHERE predicates, SELECT executor, external sorter, index planner, integrity checker |

## Building and running

```
dotnet build
dotnet test

dotnet run --project src/DataBaseModel -- <database-dir>                    # interactive
dotnet run --project src/DataBaseModel -- <database-dir> "SELECT * FROM T"  # one or more commands
dotnet run --project src/DataBaseModel -- <database-dir> -f script.sql      # a script
dotnet run --project src/DataBaseModel -- <database-dir> --check            # verify all data
dotnet run --project src/DataBaseModel.Gui -- [<database-dir>]              # GUI
```

The database directory is created if it does not exist. In interactive mode a command
can span several lines while a parenthesis or quote is open; `HELP` lists the commands
and `EXIT` quits.

## Commands

Keywords and names are case-insensitive. Strings and dates are written in `'...'` or
`"..."` (the typographic quotes `‘ ’ “ ”` are accepted too); a quote inside a string is
doubled. Dates are `dd.MM.yyyy` (`yyyy-MM-dd` is accepted as well). `--` starts a comment.
Several commands can be separated by `;`.

| Command | Example |
|---------|---------|
| `CREATE TABLE` | `CREATE TABLE Sample(Id:int, Name:string(50), BirthDate:date default '01.01.2022')` |
| `DROP TABLE` | `DROP TABLE Sample` |
| `TABLEINFO` | `TABLEINFO Sample` — schema, row count, free space, file and index sizes |
| `SHOW TABLES` | `SHOW TABLES` |
| `INSERT INTO` | `INSERT INTO Sample(Id, Name) VALUES (1, 'Иван'), (2, 'Ангел')` |
| `GET ROW` | `GET ROW 1,2,5-8 FROM Sample` |
| `DELETE FROM` | `DELETE FROM Sample ROW 1,2` or `DELETE FROM Sample WHERE Id <> 5` |
| `SELECT` | `SELECT DISTINCT Name, BirthDate FROM Sample WHERE Id <> 5 AND BirthDate > '01.01.2000' ORDER BY Name DESC` |
| `CREATE INDEX` | `CREATE INDEX SampleId ON Sample (Id)` |
| `DROP INDEX` | `DROP INDEX SampleId` |
| `EXPLAIN` | `EXPLAIN SELECT * FROM Sample WHERE Id = 5` — shows whether an index is used |
| `CHECK` | `CHECK` or `CHECK TABLE Sample` — full integrity check |

Types: `int` (64-bit), `date`, `string` / `string(M)` (at most `M` characters). Columns
left out of an `INSERT` get their default value; a column without a default must be
given. `WHERE` supports `=`, `<>`, `!=`, `<`, `<=`, `>`, `>=`, `AND`, `OR`, `NOT` and
parentheses; a value is converted to the type of the column it is compared with.

Row numbers (shown in the `#` column) are the slots of the row directory. A row keeps its
number until it is deleted; the slot of a deleted row is reused by a later insert.

## Design overview

* **Tables** — a CRC-protected schema file, a row directory (an array of 16-byte slots
  in a file: the slot of row *N* is at offset 64 + 16·(*N* − 1)) and a data heap. Records
  have variable length and are stored in blocks of 40 size classes (32, 48, 64, 96, …);
  each class has a free list, so the space of deleted rows is reused in O(1) by rows of
  the same class, with at most ~⅓ of a block unused.
* **Queries** — a recursive-descent parser builds statements; `WHERE` is bound to the
  table (columns resolved, literals converted) and evaluated row by row while the table
  is streamed. `ORDER BY` / `DISTINCT` go through an external merge sort (sorted runs in
  temporary files, merged with a min-heap), so results of any size use bounded memory.
* **Indexes** — B+ trees in 4 KB pages with keys *(value, row number)*. A query uses the
  index of the first indexed column found among the top-level `AND` conditions and narrows
  the key range with all comparisons on that column; the full condition is then checked on
  each candidate row. Indexes are updated by `INSERT` and `DELETE`.
* **Correctness** — all errors are reported as messages and the program keeps running.
  Every file carries CRC-32 checksums; the headers are verified when the database is
  opened (damaged indexes are rebuilt, damaged tables reported), and `CHECK` verifies every
  row, the free-space structures and every index.
