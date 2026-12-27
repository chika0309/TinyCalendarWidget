using System.IO;
using System.Net.Http;
using System.Text;
using System.Text.Json;

namespace CalendarWidget;

/// <summary>
/// 日本の祝日を holidays-jp の API から取得する。
/// https://holidays-jp.github.io/api/v1/{year}/date.json
/// 形式: { "2026-01-01": "元日", ... }
/// 年ごとにローカルキャッシュし、取得に失敗したらキャッシュ、それも無ければ祝日なしで続行する。
/// </summary>
public static class HolidayService
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(15) };

    // year -> (yyyy-MM-dd -> 祝日名)
    private static readonly Dictionary<int, Dictionary<DateOnly, string>> Cache = new();

    public static async Task<Dictionary<DateOnly, string>> GetHolidaysAsync(int year, CancellationToken ct = default)
    {
        lock (Cache)
        {
            if (Cache.TryGetValue(year, out var hit)) return hit;
        }

        var result = TryLoadLocalCache(year);

        try
        {
            string url = $"https://holidays-jp.github.io/api/v1/{year}/date.json";
            string json = await Http.GetStringAsync(url, ct);
            var parsed = Parse(json);
            if (parsed.Count > 0)
            {
                result = parsed;
                SaveLocalCache(year, json);
            }
        }
        catch
        {
            // ネットに繋がらない等：キャッシュ（無ければ空）で続行し、落とさない
            result ??= new Dictionary<DateOnly, string>();
        }

        result ??= new Dictionary<DateOnly, string>();
        lock (Cache) { Cache[year] = result; }
        return result;
    }

    /// <summary>表示範囲に必要な年（またぎあり）すべてをまとめて取得する。</summary>
    public static async Task<Dictionary<DateOnly, string>> GetHolidaysForRangeAsync(
        DateTime from, DateTime to, CancellationToken ct = default)
    {
        var merged = new Dictionary<DateOnly, string>();
        for (int year = from.Year; year <= to.Year; year++)
        {
            var one = await GetHolidaysAsync(year, ct);
            foreach (var kv in one) merged[kv.Key] = kv.Value;
        }
        return merged;
    }

    private static Dictionary<DateOnly, string> Parse(string json)
    {
        var result = new Dictionary<DateOnly, string>();
        using var doc = JsonDocument.Parse(json);
        foreach (var prop in doc.RootElement.EnumerateObject())
        {
            if (DateOnly.TryParse(prop.Name, out var date))
                result[date] = prop.Value.GetString() ?? "";
        }
        return result;
    }

    private static string CachePath(int year) =>
        Path.Combine(SettingsService.AppDataDir, $"holidays-{year}.json");

    private static Dictionary<DateOnly, string>? TryLoadLocalCache(int year)
    {
        try
        {
            var path = CachePath(year);
            if (!File.Exists(path)) return null;
            return Parse(File.ReadAllText(path, Encoding.UTF8));
        }
        catch
        {
            return null;
        }
    }

    private static void SaveLocalCache(int year, string json)
    {
        try
        {
            Directory.CreateDirectory(SettingsService.AppDataDir);
            File.WriteAllText(CachePath(year), json, Encoding.UTF8);
        }
        catch
        {
            // キャッシュ保存失敗は無視
        }
    }
}
