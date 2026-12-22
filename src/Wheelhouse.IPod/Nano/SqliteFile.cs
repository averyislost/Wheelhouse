using System.Runtime.InteropServices;
using System.Text;

namespace Wheelhouse.IPod.Nano;

/// <summary>An SQLite database couldn't be read or made.</summary>
internal sealed class SqliteException(string message) : Exception(message);

/// <summary>
/// One of a nano's small databases, worked on as a private copy in the temp folder (never on the iPod) with the SQLite that is part
/// of Windows. Numbers come back as long or double, text as string, blobs as byte[], and an empty value as null.
/// </summary>
internal sealed partial class SqliteFile : IDisposable
{
    private const int Row = 100, Done = 101, ReadWrite = 2, CreateNew = 4, EnableTriggers = 1003;
    private readonly string _path;
    private readonly Dictionary<string, nint> _statements = new(StringComparer.Ordinal);
    private nint _db;

    private SqliteFile(byte[]? data)
    {
        _path = Path.Combine(Path.GetTempPath(), $"Wheelhouse-{Guid.NewGuid():N}.itdb");
        try
        {
            if (data is not null) File.WriteAllBytes(_path, data);
            var result = sqlite3_open_v2(_path, out _db, ReadWrite | CreateNew, null);
            if (result != 0) throw Failed();
            // The iPod's own triggers aren't for this program to run.
            sqlite3_db_config(_db, EnableTriggers, 0, 0);
            Run("PRAGMA trusted_schema=OFF");
            Query("PRAGMA journal_mode=MEMORY");
            Run("PRAGMA synchronous=OFF");
        }
        catch { Dispose(); throw; }
    }

    /// <summary>A new database with these tables.</summary>
    public static SqliteFile Create(string schema)
    {
        var file = new SqliteFile(null);
        try
        {
            file.Run("BEGIN");
            foreach (var statement in schema.Split(';', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)) file.Run(statement);
            return file;
        }
        catch { file.Dispose(); throw; }
    }

    /// <summary>A copy of a database from the iPod, checked first.</summary>
    public static SqliteFile Open(byte[] data)
    {
        var file = new SqliteFile(data);
        try
        {
            file.Check();
            file.Run("BEGIN");
            return file;
        }
        catch { file.Dispose(); throw; }
    }

    public void Check()
    {
        var rows = Query("PRAGMA integrity_check");
        if (rows.Count != 1 || rows[0][0] is not "ok") throw new SqliteException("damaged database");
    }

    public void Run(string sql, params object?[] values)
    {
        var statement = Prepare(sql, values);
        int result;
        while ((result = sqlite3_step(statement)) == Row) { }
        sqlite3_reset(statement);
        if (result != Done) throw Failed();
    }

    public List<object?[]> Query(string sql, params object?[] values)
    {
        var statement = Prepare(sql, values);
        var rows = new List<object?[]>();
        int result;
        while ((result = sqlite3_step(statement)) == Row)
        {
            var row = new object?[sqlite3_column_count(statement)];
            for (var i = 0; i < row.Length; i++)
                row[i] = sqlite3_column_type(statement, i) switch
                {
                    1 => sqlite3_column_int64(statement, i),
                    2 => sqlite3_column_double(statement, i),
                    3 => Encoding.UTF8.GetString(Bytes(sqlite3_column_text(statement, i), sqlite3_column_bytes(statement, i))),
                    4 => Bytes(sqlite3_column_blob(statement, i), sqlite3_column_bytes(statement, i)),
                    _ => null,
                };
            rows.Add(row);
        }
        sqlite3_reset(statement);
        return result == Done ? rows : throw Failed();
    }

    public static string Quote(string name) => '"' + name.Replace("\"", "\"\"") + '"';

    public HashSet<string> Tables() => Query("SELECT name FROM sqlite_master WHERE type='table'").Select(r => (string)r[0]!).ToHashSet(StringComparer.Ordinal);

    /// <summary>A table's columns and their place in its key (0 = not in it), without the ones SQLite works out itself.</summary>
    public List<(string Name, long Key)> Columns(string table) =>
        Query($"PRAGMA table_xinfo({Quote(table)})").Where(r => r[6] is 0L).Select(r => ((string)r[1]!, (long)r[5]!)).ToList();

    public List<Dictionary<string, object?>> Rows(string table)
    {
        var names = Columns(table).Select(c => c.Name).ToList();
        return Query($"SELECT {string.Join(',', names.Select(Quote))} FROM {Quote(table)}")
            .Select(r => names.Zip(r).ToDictionary(x => x.First, x => x.Second, StringComparer.Ordinal)).ToList();
    }

    /// <summary>Saves everything, closes the database and gives its bytes.</summary>
    public byte[] Finish()
    {
        Run("COMMIT");
        Close();
        return File.ReadAllBytes(_path);
    }

    private nint Prepare(string sql, object?[] values)
    {
        if (!_statements.TryGetValue(sql, out var statement))
        {
            var bytes = Encoding.UTF8.GetBytes(sql);
            if (sqlite3_prepare_v2(_db, bytes, bytes.Length, out statement, 0) != 0) throw Failed();
            _statements[sql] = statement;
        }
        for (var i = 0; i < values.Length; i++)
        {
            var result = values[i] switch
            {
                null => sqlite3_bind_null(statement, i + 1),
                string s => Text(statement, i + 1, Encoding.UTF8.GetBytes(s)),
                byte[] b => sqlite3_bind_blob(statement, i + 1, b.Length == 0 ? [0] : b, b.Length, -1),
                double d => sqlite3_bind_double(statement, i + 1, d),
                bool b => sqlite3_bind_int64(statement, i + 1, b ? 1 : 0),
                ulong u => sqlite3_bind_int64(statement, i + 1, unchecked((long)u)),
                var n => sqlite3_bind_int64(statement, i + 1, Convert.ToInt64(n)),
            };
            if (result != 0) throw Failed();
        }
        return statement;

        static int Text(nint statement, int at, byte[] text) => sqlite3_bind_text(statement, at, text.Length == 0 ? [0] : text, text.Length, -1);
    }

    private static byte[] Bytes(nint at, int length)
    {
        var data = new byte[length];
        if (length > 0) Marshal.Copy(at, data, 0, length);
        return data;
    }

    private SqliteException Failed() => new(_db == 0 ? "no database" : Marshal.PtrToStringUTF8(sqlite3_errmsg(_db)) ?? "unknown problem");

    private void Close()
    {
        foreach (var statement in _statements.Values) sqlite3_finalize(statement);
        _statements.Clear();
        if (_db != 0) sqlite3_close_v2(_db);
        _db = 0;
    }

    public void Dispose()
    {
        Close();
        foreach (var end in new[] { "", "-journal", "-wal", "-shm" })
            try { File.Delete(_path + end); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
    }

    private const string Dll = "winsqlite3.dll";
    [LibraryImport(Dll, StringMarshalling = StringMarshalling.Utf8)] private static partial int sqlite3_open_v2(string path, out nint db, int flags, string? vfs);
    [LibraryImport(Dll)] private static partial int sqlite3_close_v2(nint db);
    [LibraryImport(Dll)] private static partial int sqlite3_db_config(nint db, int option, int value, nint result);
    [LibraryImport(Dll)] private static partial int sqlite3_prepare_v2(nint db, byte[] sql, int length, out nint statement, nint tail);
    [LibraryImport(Dll)] private static partial int sqlite3_step(nint statement);
    [LibraryImport(Dll)] private static partial int sqlite3_reset(nint statement);
    [LibraryImport(Dll)] private static partial int sqlite3_finalize(nint statement);
    [LibraryImport(Dll)] private static partial nint sqlite3_errmsg(nint db);
    [LibraryImport(Dll)] private static partial int sqlite3_bind_null(nint statement, int at);
    [LibraryImport(Dll)] private static partial int sqlite3_bind_int64(nint statement, int at, long value);
    [LibraryImport(Dll)] private static partial int sqlite3_bind_double(nint statement, int at, double value);
    [LibraryImport(Dll)] private static partial int sqlite3_bind_text(nint statement, int at, byte[] value, int length, nint keep);
    [LibraryImport(Dll)] private static partial int sqlite3_bind_blob(nint statement, int at, byte[] value, int length, nint keep);
    [LibraryImport(Dll)] private static partial int sqlite3_column_count(nint statement);
    [LibraryImport(Dll)] private static partial int sqlite3_column_type(nint statement, int at);
    [LibraryImport(Dll)] private static partial long sqlite3_column_int64(nint statement, int at);
    [LibraryImport(Dll)] private static partial double sqlite3_column_double(nint statement, int at);
    [LibraryImport(Dll)] private static partial nint sqlite3_column_text(nint statement, int at);
    [LibraryImport(Dll)] private static partial nint sqlite3_column_blob(nint statement, int at);
    [LibraryImport(Dll)] private static partial int sqlite3_column_bytes(nint statement, int at);
}
