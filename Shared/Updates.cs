using System.Net.Http;
using System.Reflection;

namespace MyDBConsoleLite;

internal static class Updates
{
    private const string Releases = "https://github.com/pyh233/MyDBConsoleLite/releases/";
    public const string LatestUrl = Releases + "latest";

    // Read only GitHub's redirect header. No API quota, cookies or automatic downloads.
    public static async Task<(bool Available, string Message)> CheckAsync(CancellationToken ct)
    {
        var version = Assembly.GetExecutingAssembly().GetName().Version!;
        var current = new Version(version.Major, version.Minor, version.Build);
        using var client = new HttpClient(new HttpClientHandler { UseCookies = false, AllowAutoRedirect = false })
        {
            Timeout = TimeSpan.FromSeconds(12)
        };
        using var request = new HttpRequestMessage(HttpMethod.Head, LatestUrl);
        request.Headers.UserAgent.ParseAdd($"MyDBConsoleLite/{current}");
        using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
        const string prefix = Releases + "tag/v";
        var location = response.Headers.Location?.OriginalString;
        if ((int)response.StatusCode is not (301 or 302 or 303 or 307 or 308) ||
            location == null || !location.StartsWith(prefix, StringComparison.Ordinal) ||
            !Version.TryParse(location[prefix.Length..], out var latest) ||
            latest.Build < 0 || latest.Revision >= 0 || location != prefix + latest)
            throw new InvalidDataException("无法获取 GitHub 正式版本，请稍后重试。");
        return latest > current ? (true, $"发现新版本 {latest}，当前版本 {current}。") :
                                  (false, $"已是最新版本（{current}）。");
    }
}
