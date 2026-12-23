using System.Runtime.InteropServices;

namespace LobbyWatch;

public sealed partial class Catalog
{
    // Windows supplies winsqlite3.dll with the operating system.
    const int OpenReadWrite = 0x2,
        OpenCreate = 0x4,
        OpenFullMutex = 0x10000;
    const int SqliteRow = 100,
        SqliteDone = 101;
    const int NullTerminatedText = -1;
    const nint SqliteTransient = -1; // SQLite copies the marshalled text before the call returns.
    readonly object gate = new();
    nint db;

    [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
    static extern int sqlite3_open_v2(
        [MarshalAs(UnmanagedType.LPUTF8Str)] string file,
        out nint db,
        int flags,
        nint vfs
    );

    [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
    static extern int sqlite3_close_v2(nint db);

    [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
    static extern int sqlite3_prepare_v2(
        nint db,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string sql,
        int count,
        out nint statement,
        nint tail
    );

    [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
    static extern int sqlite3_bind_text(
        nint statement,
        int index,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string value,
        int count,
        nint destroy
    );

    [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
    static extern int sqlite3_step(nint statement);

    [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
    static extern int sqlite3_finalize(nint statement);

    [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
    static extern nint sqlite3_column_text(nint statement, int column);

    [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
    static extern long sqlite3_column_int64(nint statement, int column);

    [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
    static extern nint sqlite3_errmsg(nint db);

    [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
    static extern int sqlite3_changes(nint db);

    void ThrowIfDisposed() => ObjectDisposedException.ThrowIf(db == 0, this);

    internal T ReadLocked<T>(Func<T> read)
    {
        lock (gate)
        {
            ThrowIfDisposed();
            return read();
        }
    }

    void Check(int code)
    {
        if (code != 0)
        {
            string? message = db == 0 ? null : Marshal.PtrToStringUTF8(sqlite3_errmsg(db));
            throw new IOException(message ?? $"SQLite error {code}");
        }
    }

    nint Prepare(string sql, string[] values)
    {
        ThrowIfDisposed();
        Check(sqlite3_prepare_v2(db, sql, NullTerminatedText, out nint statement, 0));
        try
        {
            for (int i = 0; i < values.Length; i++)
                Check(sqlite3_bind_text(statement, i + 1, values[i], NullTerminatedText, SqliteTransient));
            return statement;
        }
        catch
        {
            sqlite3_finalize(statement);
            throw;
        }
    }

    // Public SQL may change reputation. Internal history and prompt writes opt out.
    public void Execute(string sql, params string[] values) => ExecuteStatement(sql, values, affectsReputation: true);

    void ExecuteStatement(string sql, string[] values, bool affectsReputation)
    {
        lock (gate)
        {
            nint statement = Prepare(sql, values);
            try
            {
                int status;
                do
                {
                    status = sqlite3_step(statement);
                } while (status == SqliteRow);
                if (status != SqliteDone)
                    Check(status);
                if (affectsReputation)
                    revision++;
            }
            finally
            {
                sqlite3_finalize(statement);
            }
        }
    }

    List<string> Query(string sql, params string[] values)
    {
        lock (gate)
        {
            var items = new List<string>();
            nint statement = Prepare(sql, values);
            try
            {
                int status;
                while ((status = sqlite3_step(statement)) == SqliteRow)
                    items.Add(Marshal.PtrToStringUTF8(sqlite3_column_text(statement, 0)) ?? "");
                if (status != SqliteDone)
                    Check(status);
                return items;
            }
            finally
            {
                sqlite3_finalize(statement);
            }
        }
    }

    public void Dispose()
    {
        lock (gate)
        {
            if (db == 0)
                return;
            sqlite3_close_v2(db);
            db = 0;
        }
    }
}
