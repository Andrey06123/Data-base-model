# DataBaseModel

A simple database management system written from scratch in C# (.NET 9).

The engine does not use any external DBMS, LINQ, regular expressions, the built-in
collections or the built-in text helpers (`Split`, `IndexOf`, ...). All data structures
(dynamic array, hash map, heap, B+ tree), the hash and checksum functions, the text
processing and the file formats are implemented in this repository.

## Layout

| Path | Purpose |
|------|---------|
| `src/DataBaseModel.Core` | The engine and its public API |
| `src/DataBaseModel` | Command line front end |
| `tests/DataBaseModel.Tests` | Unit tests |
