namespace MyDBConsoleLite;

internal enum DbKind { MySql = 0, PostgreSql = 1, SQLite = 2, SqlServer = 3 }

internal sealed record Profile
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public string Name { get; init; } = "";
    public string Environment { get; init; } = "";
    public string EnvironmentColor { get; init; } = "";
    public DbKind Kind { get; init; }
    public string Host { get; init; } = "localhost";
    public int Port { get; init; } = 3306;
    public string User { get; init; } = "";
    public string Database { get; init; } = "";
    public bool Tls { get; init; } = true;
    public bool ReadOnly { get; init; }
    public bool SavePassword { get; init; }
}
