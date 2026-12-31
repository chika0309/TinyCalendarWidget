using System.Net.Http;
using System.Net.Http.Headers;
using System.Reflection;
using System.Text.Json;

namespace CalendarWidget;

/// <summary>
/// GitHub Releases の最新版を確認する。新版があればバージョン文字列を返す。
/// 失敗時は null（オフライン等では何もしない）。
/// </summary>
public static class UpdateChecker
{
    public const string RepoApiUrl =
        "https://api.github.com/repos/chika0309/TinyCalendarWidget/releases/latest";
    public const string ReleasesPageUrl =
        "https://github.com/chika0309/TinyCalendarWidget/releases/latest";

    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(15) };

    /// <summary>このアプリ自身のバージョン（例 "0.1.0"）。</summary>
    public static string CurrentVersion =>
        Assembly.GetExecutingAssembly().GetName().Version is { } v
            ? $"{v.Major}.{v.Minor}.{v.Build}"
            : "0.0.0";

    /// <summary>最新版のタグ（例 "v0.1.0"）を取得する。失敗時は null。</summary>
    public static async Task<string?> FetchLatestTagAsync()
    {
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, RepoApiUrl);
            req.Headers.UserAgent.Add(new ProductInfoHeaderValue("TinyCalendarWidget", CurrentVersion));
            req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
            using var res = await Http.SendAsync(req);
            if (!res.IsSuccessStatusCode) return null;
            using var doc = JsonDocument.Parse(await res.Content.ReadAsStringAsync());
            return doc.RootElement.TryGetProperty("tag_name", out var tag)
                ? tag.GetString()
                : null;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>タグ "v0.1.0" と現在版を比べて、新版ならそのバージョン文字列、そうでなければ null。</summary>
    public static string? NewerVersion(string? tag)
    {
        if (string.IsNullOrWhiteSpace(tag)) return null;
        var t = tag.Trim().TrimStart('v', 'V');
        if (!Version.TryParse(t, out var latest)) return null;
        if (!Version.TryParse(CurrentVersion, out var current)) return null;
        return latest > current ? t : null;
    }
}
