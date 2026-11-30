# Storage format

A database is a directory. Each table is stored in three files and each index in one
file, all named after the object:

| File | Contents |
|------|----------|
| `<Table>.schema` | Metadata: table name, columns (name, type, max length, default value), index list |
| `<Table>.rows`   | Row directory: one fixed-size slot per row number |
| `<Table>.data`   | Data heap: the records, in blocks of fixed size classes |
| `<Index>.index`  | B+ tree over one column |

All integers are little-endian. Strings in the metadata are a variable-length byte
count (unsigned LEB128) followed by UTF-8 bytes. Every file carries CRC-32 checksums
(IEEE polynomial, implemented in `Util/Hashing.cs`) so damage is detected.

## Values

| Type | In a record | Notes |
|------|-------------|-------|
| `int` | 8 bytes, signed | 64-bit integer |
| `date` | 4 bytes, signed | days since 01.01.1970 (proleptic Gregorian), written as `dd.MM.yyyy` |
| `string` / `string(M)` | var-length byte count + UTF-8 | `M` limits the number of characters |

## `<Table>.schema` — metadata

```
offset  size  field
0       4     magic "DBTS"
4       2     version (1)
6       4     payload length L
10      L     payload
10+L    4     CRC-32 of the payload
```

Payload:

```
string   table name
varuint  column count
  per column: string name, byte type (1 int, 2 date, 3 string), int32 max length (0 = none),
              byte has-default, [default value encoded as in a record]
varuint  index count
  per index:  string index name, string column name
```

The schema is small and changes only with DDL commands, so it is rewritten as a whole:
written to `<Table>.schema.tmp` and then moved over the old file, so a crash never
leaves a half-written schema. A table exists exactly when its schema file exists
(it is created last and deleted first).

## `<Table>.rows` — row directory (array in a stream)

```
header (64 bytes)
0   4  magic "DBTR"
4   2  version
8   4  slot count          (row numbers 1..slot count have a slot)
12  4  live row count
16  4  first free slot     (0 = none)
60  4  CRC-32 of bytes 0..59

slot N (16 bytes) at offset 64 + (N - 1) * 16
  live:  int64 offset of the record block in .data (> 0) | int32 record length | uint32 CRC-32 of the record
  free:  int64 0                                         | int32 next free slot | uint32 0
```

The row number used by `GET ROW` and `DELETE ... ROW` is the slot number, so the slot of
a row is found with one computation and one 16-byte read. Freed slots form a linked list
(LIFO) and are given to the next inserted rows, so the directory does not grow while
rows are deleted and inserted. The live row count in the header is the row count shown by
`TABLEINFO`; it is updated with every insert and delete.

## `<Table>.data` — data heap with size classes

Records have variable length (strings), so they cannot be kept in a plain array of
fixed-size elements without wasting the space of the longest possible row. They are kept
in **blocks whose size is one of 40 size classes**:

```
class k size = 32 · 2^(k/2)   for even k      32, 64, 128, 256, ...
               48 · 2^(k/2)   for odd k       48, 96, 192, 384, ...
```

A record of `n` bytes is stored in the smallest class with at least `n + 8` bytes, so at
most about a third of a block is unused. Each class has its own **free list**: deleting a
row pushes its block on the list of the block's class, and the next record that needs
this class takes the first block from the list. Reuse is O(1), needs no searching and
never splits blocks, so the file does not fragment into unusable small holes — this is
the compromise between space usage and fast reuse that the assignment asks for. The
largest record is 16 MB.

```
header (512 bytes)
0    4    magic "DBTD"
4    2    version
8    8    end of the used area (offset where the next new block is appended)
16   8    total bytes in free blocks
24   320  heads of the 40 free lists (int64 offsets, 0 = empty)
508  4    CRC-32 of bytes 0..507

block (starts right after the previous one)
0    1    status: 0x55 used, 0xFE free
1    1    size class
2    2    reserved
4    4    row number of the owner (0 when free)
8    ...  used: record bytes   /   free: int64 offset of the next free block of the class
```

Because every block records its own size class, the blocks tile the file exactly from
offset 512 to the end of the used area; `CHECK` walks them sequentially.

Record layout:

```
uint16 column count, then every column in schema order (see "Values")
```

### Insert

1. Encode the row and choose the size class.
2. Take a block from that class's free list, or append one at the end of the used area.
3. Write the block (status, class, row number, record).
4. Take a free directory slot (or a new one) and write offset, length and CRC.
5. Update both headers (row count, free lists).

### Delete

Mark the block free and push it on its free list, then put the slot on the free slot list
and decrease the row count.

## `<Index>.index` — B+ tree

Pages of 4096 bytes; page 0 is the header, the others are nodes. Every page ends with a
CRC-32 of its first 4092 bytes.

```
header page
0   4  magic "DBIX"
4   2  version
6   1  key type (1 int, 2 date, 3 string)
8   4  root page
12  4  page count
16  8  entry count
24  4  height

node page
0   1  type: 1 leaf, 2 internal
2   2  entry count
4   4  leaf: next leaf page (0 = last)  /  internal: first child page
12  …  entries
       leaf entry:      key | int32 row number
       internal entry:  key | int32 row number | int32 child page (keys ≥ this entry)
```

Keys: `int` 8 bytes, `date` 4 bytes, `string` uint16 character count + UTF-16 code units,
cut to the first 200 characters. Every entry is the pair *(key, row number)*, so all
entries are distinct even when the column has duplicate values. Cutting strings keeps the
order (`a ≤ b ⇒ cut(a) ≤ cut(b)`), so an index search returns a superset of the matching
rows and the query re-checks every candidate.

* **Search**: binary search inside each node from the root to a leaf, then follow the leaf
  chain through the requested key range — O(log n + results).
* **Insert**: into the leaf; a full node is split in the middle (by bytes) and the
  separator moves to the parent; a split root adds a new level. All leaves are always at
  the same depth (the tree is balanced).
* **Delete**: the entry is removed from its leaf. Nodes are not merged, so pages may become
  under-filled after many deletions; the height stays balanced. `DROP INDEX` + `CREATE INDEX`
  (or a rebuild by `CHECK`) packs the tree again.
* **Create**: the (key, row number) pairs of the table are sorted with the external sorter
  and the tree is built bottom-up with leaves filled to 85 %.
* The header is written when a command finishes. If the program stops before that, the
  entry count in the header disagrees with the table and the index is rebuilt on the next
  start.

## Temporary files

`ORDER BY` and `DISTINCT` use an external merge sort. Up to 20 000 rows (or 8 MB) are
sorted in memory; larger results are written in sorted runs to
`%TEMP%/dbm-sort-<process>-<n>.run` and merged with a min-heap. Run records are
`int32 length | int32 row number | values`. The files are deleted when the query finishes.

## Integrity checks

When the database is opened: every schema file is read and its CRC verified, the headers
of the `.rows`, `.data` and `.index` files are verified (magic, version, CRC, sizes), and an
index whose header is damaged or whose entry count differs from the table's row count is
rebuilt. A table whose files are damaged is not loaded and is reported.

`CHECK` (or the `--check` option) additionally verifies every row (block header, owner,
CRC, structure, string length limits), the free slot chain, the tiling of the data file,
the free lists, and every index (page CRCs, key order and bounds, equal leaf depth, leaf
chain, entry count, and that every entry belongs to an existing row with the same key).
Damaged indexes are rebuilt from intact tables.
