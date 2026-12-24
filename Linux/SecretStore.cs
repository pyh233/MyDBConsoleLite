using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace MyDBConsoleLite;

// The desktop keyring is optional. Never pass a secret in argv, environment or profile JSON.
internal static class SecretStore
{
    private const string Tool = "/usr/bin/secret-tool";
    public static bool Available => OperatingSystem.IsLinux() && File.Exists(Tool);

    // Include the endpoint and TLS policy so an edited profile cannot redirect a saved credential.
    public static string Key(Profile p) => Convert.ToHexString(SHA256.HashData(
        JsonSerializer.SerializeToUtf8Bytes(new { p.Id, p.Kind, p.Host, p.Port, p.User, p.Database, p.Tls })));

    public static async Task<string?> LookupAsync(Profile p, CancellationToken ct)
    {
        if (!Available || !p.SavePassword || p.Kind == DbKind.SQLite) return null;
        try { return await RunAsync("lookup", p, null, ct); }
        catch (Exception) when (!ct.IsCancellationRequested) { return null; }
    }

    public static async Task SaveAsync(Profile p, string secret, CancellationToken ct)
    {
        if (await RunAsync("store", p, secret, ct) == null)
            throw new IOException("系统密钥环不可用或已锁定。密码未保存，下次连接时请重新输入。");
    }

    public static async Task RemoveAsync(Profile p, CancellationToken ct)
    {
        if (p.SavePassword && await RunAsync("clear", p, null, ct) == null)
            throw new IOException("无法确认旧密码已移除。请在系统密钥环中检查 MyDBConsole Lite 条目。");
    }

    private static async Task<string?> RunAsync(string operation, Profile p, string? secret, CancellationToken ct)
    {
        if (!Available) return null;
        ct.ThrowIfCancellationRequested();
        var start = new ProcessStartInfo(Tool)
        {
            UseShellExecute = false, RedirectStandardInput = true,
            RedirectStandardOutput = true, RedirectStandardError = true,
            StandardInputEncoding = new UTF8Encoding(false), StandardOutputEncoding = Encoding.UTF8
        };
        start.ArgumentList.Add(operation);
        if (secret != null) start.ArgumentList.Add("--label=MyDBConsole Lite · " + p.Name);
        foreach (var value in new[] { "application", "MyDBConsoleLite", "connection", Key(p) })
            start.ArgumentList.Add(value);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        using var process = new Process { StartInfo = start };
        try
        {
            if (!process.Start()) return null;
            using var stop = timeout.Token.Register(() =>
            {
                try { process.Kill(); }
                catch (InvalidOperationException) { }
                catch (System.ComponentModel.Win32Exception) { }
            });
            var output = process.StandardOutput.ReadToEndAsync(timeout.Token);
            var errors = process.StandardError.BaseStream.CopyToAsync(Stream.Null, timeout.Token);
            if (secret != null) await process.StandardInput.WriteAsync(secret.AsMemory(), timeout.Token);
            process.StandardInput.Close();
            await process.WaitForExitAsync(timeout.Token);
            await errors;
            var result = await output;
            return process.ExitCode == 0 ? result : null;
        }
        catch (Exception) when (!ct.IsCancellationRequested) { return null; }
    }
}
