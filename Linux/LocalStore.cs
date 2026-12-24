using System.Text.Json;
using System.Text.Json.Serialization.Metadata;

namespace MyDBConsoleLite;

internal sealed record SavedQuery(Guid Connection, string Schema, string Name, string Sql);

internal sealed class LocalStore
{
    private const UnixFileMode PrivateFile = UnixFileMode.UserRead | UnixFileMode.UserWrite;
    private const UnixFileMode PrivateFolder = PrivateFile | UnixFileMode.UserExecute;

    private sealed record Workspace(List<Profile> Entries, List<SavedQuery> Queries);

    // 仅保留是否使用密钥环的标记。
    private static readonly JsonSerializerOptions Json = new()
    {
        TypeInfoResolver = new DefaultJsonTypeInfoResolver().WithAddedModifier(info =>
        {
            if (info.Type != typeof(Profile)) return;
            var flag = info.Properties.Single(x => x.Name == nameof(Profile.SavePassword));
            flag.Name = "UseKeyring";
            flag.ShouldSerialize = (_, value) => value is true;
        })
    };

    private readonly string folder;
    private readonly string path;
    private Workspace state = new([], []);
    private byte[]? snapshot;

    public IReadOnlyList<Profile> Entries => state.Entries;
    public IReadOnlyList<SavedQuery> Queries => state.Queries;

    public LocalStore()
    {
        var root = Environment.GetEnvironmentVariable("XDG_CONFIG_HOME");
        if (string.IsNullOrEmpty(root) || !Path.IsPathFullyQualified(root))
            root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config");
        folder = Path.Combine(root, "MyDBConsoleLite");
        path = Path.Combine(folder, "workspace.json");
        if (!File.Exists(path)) return;

        snapshot = File.ReadAllBytes(path);
        state = JsonSerializer.Deserialize<Workspace>(snapshot, Json) ?? throw new InvalidDataException(path);
        if (state.Entries == null || state.Queries == null ||
            state.Entries.Any(p => p == null || p.Id == Guid.Empty || !Enum.IsDefined(p.Kind) ||
                p.Name == null || p.Host == null || p.User == null || p.Database == null) ||
            state.Entries.Select(p => p.Id).Distinct().Count() != state.Entries.Count ||
            state.Queries.Any(q => q == null || q.Schema == null || q.Name == null || q.Sql == null))
            throw new InvalidDataException($"配置文件损坏，请检查 {path}");
    }

    public void Save(Profile profile) => Commit(state with
    {
        Entries = [.. Entries.Where(x => x.Id != profile.Id), profile with
        {
            SavePassword = profile.SavePassword && profile.Kind != DbKind.SQLite && SecretStore.Available
        }]
    });

    public void Remove(Guid id) => Commit(new(
        Entries.Where(p => p.Id != id).ToList(), Queries.Where(q => q.Connection != id).ToList()));

    public void Save(SavedQuery query) => Commit(state with
    {
        Queries = [.. Queries.Where(q => q.Connection != query.Connection ||
            q.Schema != query.Schema || q.Name != query.Name), query]
    });

    public void Remove(SavedQuery query) =>
        Commit(state with { Queries = Queries.Where(q => q != query).ToList() });

    private void Commit(Workspace next)
    {
        if (OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
        var directory = Directory.CreateDirectory(folder, PrivateFolder);
        if (directory.LinkTarget == null && directory.UnixFileMode != PrivateFolder)
            directory.UnixFileMode = PrivateFolder;

        var options = new FileStreamOptions
        {
            Access = FileAccess.Write, Share = FileShare.None,
            Mode = FileMode.OpenOrCreate, UnixCreateMode = PrivateFile
        };
        using var guard = new FileStream(path + ".lock", options);
        if (File.Exists(path) ? snapshot == null || !File.ReadAllBytes(path).AsSpan().SequenceEqual(snapshot)
                              : snapshot != null)
            throw new IOException("配置已在其他窗口更改。请将当前 SQL 另存为文件，再重新打开应用。");

        byte[] data = JsonSerializer.SerializeToUtf8Bytes(next, Json);
        var temp = Path.Combine(folder, Path.GetRandomFileName());
        options.Mode = FileMode.CreateNew;
        using var pending = new FileStream(temp, options);
        try
        {
            pending.Write(data);
            pending.Flush(true);
            File.Move(temp, path, true);
            snapshot = data;
            state = next;
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }
}
