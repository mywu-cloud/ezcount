namespace LittleLedger.Data;

/// <summary>Loads the SQLCipher build of SQLite once per process (both databases use it).</summary>
public static class SqliteSetup
{
    private static readonly Lazy<bool> Initialized = new(() =>
    {
        SQLitePCL.Batteries_V2.Init();
        return true;
    });

    public static void EnsureInitialized() => _ = Initialized.Value;
}
