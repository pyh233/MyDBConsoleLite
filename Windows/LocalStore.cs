using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace MyDBConsoleLite;

// A favorite is a locator only. It never includes a profile, password, query text or result data.
internal sealed record Favorite(Guid Connection, string Schema, string Group, string? Item = null, string? FilePath = null);
internal sealed record SavedQuery(Guid Connection, string Schema, string Name, string Sql);
internal sealed record Entry(Profile Profile, byte[]? Secret)
{
    // Bind saved credentials to the destination as well as the current Windows user.
    private static byte[] Context(Profile p) =>
        JsonSerializer.SerializeToUtf8Bytes(new { p.Id, p.Kind, p.Host, p.Port, p.User, p.Database, p.Tls });

    public static Entry Create(Profile p, string password)
    {
        if (!p.SavePassword || p.Kind == DbKind.SQLite) return new(p, null);
        byte[] bytes = Encoding.UTF8.GetBytes(password);
        try { return new(p, ProtectedData.Protect(bytes, Context(p), DataProtectionScope.CurrentUser)); }
        finally { CryptographicOperations.ZeroMemory(bytes); }
    }

    public string? Password()
    {
        if (Secret == null || !Profile.SavePassword) return null;
        byte[] bytes = ProtectedData.Unprotect(Secret, Context(Profile), DataProtectionScope.CurrentUser);
        try { return Encoding.UTF8.GetString(bytes); }
        finally { CryptographicOperations.ZeroMemory(bytes); }
    }
}

internal sealed class LocalStore
{
    private static readonly string Folder = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MyDBConsoleLite");
    private static readonly string FilePath = Path.Combine(Folder, "workspace.json");
    private sealed record Workspace(List<Entry> Entries, List<SavedQuery> Queries, List<Favorite>? Favorites = null);
    private Workspace state = new([], []);
    private byte[]? snapshot;

    public IReadOnlyList<Entry> Entries => state.Entries;
    public IReadOnlyList<SavedQuery> Queries => state.Queries;
    public IReadOnlyList<Favorite> Favorites => state.Favorites ?? [];

    public LocalStore()
    {
        if (!File.Exists(FilePath)) return;
        snapshot = File.ReadAllBytes(FilePath);
        state = JsonSerializer.Deserialize<Workspace>(snapshot) ?? throw new InvalidDataException(FilePath);
        if (state.Entries == null || state.Queries == null ||
            state.Entries.Any(x => x?.Profile == null || x.Profile.Id == Guid.Empty) ||
            state.Entries.Select(x => x.Profile.Id).Distinct().Count() != state.Entries.Count ||
            state.Queries.Any(x => x == null) ||
            Favorites.Any(f => f == null || string.IsNullOrEmpty(f.Schema) || f.Group is not ("表" or "视图" or "查询") ||
                f.FilePath != null && (f.Group != "查询" || f.Item != null || !Path.IsPathFullyQualified(f.FilePath))))
            throw new InvalidDataException($"配置文件损坏，请检查 {FilePath}");
    }

    public void Save(Entry entry) => Commit(state with
    {
        Entries = [.. Entries.Where(x => x.Profile.Id != entry.Profile.Id), entry]
    });

    public void Remove(Guid id) => Commit(new(
        Entries.Where(e => e.Profile.Id != id).ToList(), Queries.Where(x => x.Connection != id).ToList(),
        Favorites.Where(f => f.Connection != id).ToList()));

    public void Save(SavedQuery query) => Commit(state with
    {
        Queries = [.. Queries.Where(q => q.Connection != query.Connection ||
            q.Schema != query.Schema || q.Name != query.Name), query]
    });

    public void Remove(SavedQuery query) =>
        Commit(state with
        {
            Queries = Queries.Where(q => q != query).ToList(),
            Favorites = Favorites.Where(f => f != new Favorite(query.Connection, query.Schema, "查询", query.Name)).ToList()
        });

    public void SetFavorite(Favorite favorite, bool enabled)
    {
        if (Favorites.Contains(favorite) == enabled) return;
        Commit(state with { Favorites = enabled ? [.. Favorites, favorite] : Favorites.Where(f => f != favorite).ToList() });
    }

    private void Commit(Workspace next)
    {
        Directory.CreateDirectory(Folder);
        using var guard = File.Open(FilePath + ".lock", FileMode.OpenOrCreate, FileAccess.Write, FileShare.None);
        if (File.Exists(FilePath) ? snapshot == null || !File.ReadAllBytes(FilePath).SequenceEqual(snapshot)
                                  : snapshot != null)
            throw new IOException("配置已在其他窗口更改。请将当前 SQL 另存为文件，再重新打开应用。");
        string temp = Path.Combine(Folder, Path.GetRandomFileName());
        byte[] data = JsonSerializer.SerializeToUtf8Bytes(next);
        try
        {
            File.WriteAllBytes(temp, data);
            File.Move(temp, FilePath, true);
            snapshot = data;
            state = next;
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }
}
