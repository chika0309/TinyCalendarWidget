using System.Globalization;
using System.Net.Http;
using System.Text;
using System.Text.RegularExpressions;

namespace CalendarWidget;

/// <summary>
/// iCal（.ics）フィードを HttpClient で取得し、表示範囲分だけを
/// CalendarEventItem に変換する。OAuth は使わない読み取り専用。
/// - 行の折り返し（continuation line）、エスケープ文字に対応
/// - DTSTART/DTEND：VALUE=DATE（終日）／UTC（Z）／TZID／浮動（ローカル）
/// - RRULE は表示範囲分だけ展開（DAILY/WEEKLY/MONTHLY/YEARLY、INTERVAL、COUNT、UNTIL、BYDAY）
/// - EXDATE を尊重する
/// - 日またぎ・複数日の予定も Start は開始日時そのまま（表示側で開始日にだけ出す既定ルール）
/// </summary>
public static class ICalService
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(30) };

    /// <summary>1予定あたり、表示範囲内に展開する最大件数（暴走防止）。</summary>
    private const int MaxOccurrencesInRange = 500;

    /// <summary>繰り返し走査する最大日数（約60年分）。</summary>
    private const int MaxScanDays = 366 * 60;

    /// <summary>
    /// iCal の URL から .ics の生テキストを取得する（接続テスト等の診断用にも使う）。
    /// webcal:// は https:// に読み替える。
    /// </summary>
    public static async Task<string> FetchRawAsync(string url, CancellationToken ct = default)
    {
        url = (url ?? "").Trim();
        if (url.Length == 0)
            throw new InvalidOperationException("iCal の URL が設定されていません。");
        if (url.StartsWith("webcal://", StringComparison.OrdinalIgnoreCase))
            url = "https://" + url["webcal://".Length..];

        return await Http.GetStringAsync(url, ct);
    }

    public static async Task<List<CalendarEventItem>> GetEventsAsync(
        ICalCalendarSettings feed, DateTime rangeStart, DateTime rangeEnd,
        CancellationToken ct = default)
    {
        string url = SettingsService.Unprotect(feed.UrlEncrypted).Trim();
        string ics = await FetchRawAsync(url, ct);
        return Parse(ics, feed, rangeStart, rangeEnd);
    }

    // ------------------------------------------------------------------
    // パース
    // ------------------------------------------------------------------
    private sealed class ICalProperty
    {
        public string Name = "";
        public Dictionary<string, string> Params = new(StringComparer.OrdinalIgnoreCase);
        public string Value = "";
    }

    private sealed class RawEvent
    {
        public string Uid = "";
        public string Summary = "(無題)";
        public string Location = "";
        public string Description = "";
        public ICalProperty? DtStart;
        public ICalProperty? DtEnd;
        public string? DurationValue;
        public string? RRuleValue;
        public List<ICalProperty> ExDates = new();
    }

    public static List<CalendarEventItem> Parse(
        string ics, ICalCalendarSettings feed, DateTime rangeStart, DateTime rangeEnd)
    {
        var result = new List<CalendarEventItem>();
        foreach (var raw in ExtractEvents(Unfold(ics)))
        {
            // 1件の予定が壊れていても（DTSTART の形式が想定外など）、
            // その予定だけを飛ばしてフィード全体は生かす。
            try
            {
                if (raw.DtStart == null) continue;
                var (start, isAllDay) = ParseDateTimeValue(raw.DtStart);
                var duration = ResolveDuration(raw, start, isAllDay);

                var exDatesExact = new HashSet<DateTime>();
                var exDatesDateOnly = new HashSet<DateTime>();
                foreach (var ex in raw.ExDates)
                {
                    foreach (var part in ex.Value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                    {
                        var p = new ICalProperty { Name = ex.Name, Params = ex.Params, Value = part };
                        var (exDt, exIsDate) = ParseDateTimeValue(p);
                        exDatesExact.Add(exDt);
                        if (exIsDate) exDatesDateOnly.Add(exDt.Date);
                    }
                }

                if (string.IsNullOrWhiteSpace(raw.RRuleValue))
                {
                    if (start >= rangeStart && start < rangeEnd &&
                        !exDatesExact.Contains(start) && !exDatesDateOnly.Contains(start.Date))
                    {
                        result.Add(MakeItem(raw, feed, start, duration, isAllDay));
                    }
                    continue;
                }

                result.AddRange(ExpandRecurrence(
                    raw, feed, start, duration, isAllDay,
                    ParseRRule(raw.RRuleValue), exDatesExact, exDatesDateOnly,
                    rangeStart, rangeEnd));
            }
            catch
            {
                // 壊れた予定はスキップ（診断は VEVENT 総数と範囲内件数の差で見える）
                continue;
            }
        }
        return result;
    }

    /// <summary>折り返し行（次行が空白/タブで始まる場合は前の行の続き）を展開する。</summary>
    private static List<string> Unfold(string ics)
    {
        var lines = new List<string>();
        foreach (var rawLine in ics.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n'))
        {
            if (rawLine.Length > 0 && (rawLine[0] == ' ' || rawLine[0] == '\t') && lines.Count > 0)
                lines[^1] += rawLine[1..];
            else
                lines.Add(rawLine);
        }
        return lines;
    }

    private static List<RawEvent> ExtractEvents(List<string> lines)
    {
        var events = new List<RawEvent>();
        RawEvent? cur = null;
        foreach (var line in lines)
        {
            if (line.Equals("BEGIN:VEVENT", StringComparison.OrdinalIgnoreCase)) { cur = new RawEvent(); continue; }
            if (line.Equals("END:VEVENT", StringComparison.OrdinalIgnoreCase))
            {
                if (cur != null) events.Add(cur);
                cur = null;
                continue;
            }
            if (cur == null) continue;
            var prop = ParsePropertyLine(line);
            if (prop == null) continue;
            switch (prop.Name.ToUpperInvariant())
            {
                case "UID": cur.Uid = Unescape(prop.Value); break;
                case "SUMMARY": cur.Summary = Unescape(prop.Value); break;
                // Unescape は \n→改行、\,→カンマ、\;→セミコロン、\\→バックスラッシュ を処理する
                case "LOCATION": cur.Location = Unescape(prop.Value); break;
                case "DESCRIPTION": cur.Description = Unescape(prop.Value); break;
                case "DTSTART": cur.DtStart = prop; break;
                case "DTEND": cur.DtEnd = prop; break;
                case "DURATION": cur.DurationValue = prop.Value.Trim(); break;
                case "RRULE": cur.RRuleValue = prop.Value.Trim(); break;
                case "EXDATE": cur.ExDates.Add(prop); break;
            }
        }
        return events;
    }

    private static ICalProperty? ParsePropertyLine(string line)
    {
        int colon = line.IndexOf(':');
        if (colon < 0) return null;
        string left = line[..colon];
        var prop = new ICalProperty { Value = line[(colon + 1)..] };
        var parts = left.Split(';');
        prop.Name = parts[0];
        for (int i = 1; i < parts.Length; i++)
        {
            int eq = parts[i].IndexOf('=');
            if (eq > 0) prop.Params[parts[i][..eq]] = parts[i][(eq + 1)..].Trim('"');
        }
        return prop;
    }

    private static string Unescape(string value)
    {
        if (!value.Contains('\\')) return value;
        var sb = new StringBuilder(value.Length);
        for (int i = 0; i < value.Length; i++)
        {
            if (value[i] == '\\' && i + 1 < value.Length)
            {
                char n = value[++i];
                sb.Append(n is 'n' or 'N' ? '\n' : n);
            }
            else sb.Append(value[i]);
        }
        return sb.ToString();
    }

    // ------------------------------------------------------------------
    // 日時
    // ------------------------------------------------------------------
    private static readonly string[] DateTimeFormats =
        { "yyyyMMdd'T'HHmmss", "yyyyMMdd'T'HHmm", "yyyyMMdd" };

    /// <returns>(ローカル日時, 終日かどうか)</returns>
    private static (DateTime Local, bool IsAllDay) ParseDateTimeValue(ICalProperty prop)
    {
        string v = prop.Value.Trim();
        bool dateForm = (prop.Params.TryGetValue("VALUE", out var vt) &&
                         vt.Equals("DATE", StringComparison.OrdinalIgnoreCase)) || v.Length == 8;
        if (dateForm)
        {
            var d = DateTime.ParseExact(v, "yyyyMMdd", CultureInfo.InvariantCulture);
            return (d.Date, true);
        }

        if (v.EndsWith("Z", StringComparison.OrdinalIgnoreCase))
        {
            var dto = DateTimeOffset.ParseExact(
                v, "yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal);
            return (dto.LocalDateTime, false);
        }

        DateTime naive;
        try
        {
            naive = DateTime.ParseExact(v, DateTimeFormats, CultureInfo.InvariantCulture);
        }
        catch
        {
            if (!DateTime.TryParse(v, CultureInfo.InvariantCulture, DateTimeStyles.None, out naive))
                throw;
        }

        if (prop.Params.TryGetValue("TZID", out var tzid))
        {
            var tz = ResolveTimeZone(tzid);
            if (tz != null)
            {
                var unspecified = DateTime.SpecifyKind(naive, DateTimeKind.Unspecified);
                return (TimeZoneInfo.ConvertTime(unspecified, tz, TimeZoneInfo.Local), false);
            }
        }
        // TZID 不明、または浮動（TZIDなし）はローカル時刻として扱う
        return (DateTime.SpecifyKind(naive, DateTimeKind.Local), false);
    }

    private static TimeZoneInfo? ResolveTimeZone(string tzid)
    {
        if (string.IsNullOrWhiteSpace(tzid)) return null;
        try { return TimeZoneInfo.FindSystemTimeZoneById(tzid.Trim()); }
        catch { /* IANA ID がそのまま使えない環境では下の対応表を使う */ }

        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["Asia/Tokyo"] = "Tokyo Standard Time",
            ["Asia/Seoul"] = "Korea Standard Time",
            ["Asia/Shanghai"] = "China Standard Time",
            ["UTC"] = "UTC",
            ["Etc/UTC"] = "UTC",
            ["America/New_York"] = "Eastern Standard Time",
            ["America/Chicago"] = "Central Standard Time",
            ["America/Denver"] = "Mountain Standard Time",
            ["America/Los_Angeles"] = "Pacific Standard Time",
            ["Europe/London"] = "GMT Standard Time",
            ["Europe/Paris"] = "Romance Standard Time",
            ["Europe/Berlin"] = "W. Europe Standard Time",
            ["Australia/Sydney"] = "AUS Eastern Standard Time",
        };
        if (map.TryGetValue(tzid.Trim(), out var winId))
        {
            try { return TimeZoneInfo.FindSystemTimeZoneById(winId); }
            catch { return null; }
        }
        return null;
    }

    private static TimeSpan ResolveDuration(RawEvent raw, DateTime start, bool isAllDay)
    {
        if (raw.DtEnd != null)
        {
            var (end, _) = ParseDateTimeValue(raw.DtEnd);
            var d = end - start;
            return d >= TimeSpan.Zero ? d : TimeSpan.Zero;
        }
        if (!string.IsNullOrWhiteSpace(raw.DurationValue) && TryParseDuration(raw.DurationValue, out var dur))
            return dur;
        // DTEND も DURATION も無い場合：終日は開始日のみ（End=Start）、時刻ありは End=Start
        // （Google 側の既存実装に合わせる）
        return TimeSpan.Zero;
    }

    private static bool TryParseDuration(string value, out TimeSpan result)
    {
        result = TimeSpan.Zero;
        var m = Regex.Match(value.Trim(),
            @"^P(?:(\d+)W)?(?:(\d+)D)?(?:T(?:(\d+)H)?(?:(\d+)M)?(?:(\d+)S)?)?$",
            RegexOptions.IgnoreCase);
        if (!m.Success) return false;
        int Get(int i) => m.Groups[i].Success ? int.Parse(m.Groups[i].Value) : 0;
        result = new TimeSpan(Get(1) * 7 + Get(2), Get(3), Get(4), Get(5));
        return true;
    }

    // ------------------------------------------------------------------
    // RRULE 展開
    // ------------------------------------------------------------------
    private sealed class RRule
    {
        public string Freq = "";
        public int Interval = 1;
        public int? Count;
        public DateTime? UntilDate;      // 日付形式の UNTIL（その日まで含む）
        public DateTime? UntilUtc;       // UTC 日時形式の UNTIL
        public DateTime? UntilLocal;     // 浮動日時形式の UNTIL
        public List<(int Ordinal, DayOfWeek Day)> ByDay = new();
        public List<int> ByMonth = new();
        public List<int> ByMonthDay = new();
    }

    private static RRule ParseRRule(string value)
    {
        var rule = new RRule();
        foreach (var part in value.Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            int eq = part.IndexOf('=');
            if (eq < 0) continue;
            string key = part[..eq].Trim().ToUpperInvariant();
            string val = part[(eq + 1)..].Trim();
            switch (key)
            {
                case "FREQ": rule.Freq = val.ToUpperInvariant(); break;
                case "INTERVAL": if (int.TryParse(val, out var iv) && iv > 0) rule.Interval = iv; break;
                case "COUNT": if (int.TryParse(val, out var c) && c > 0) rule.Count = c; break;
                case "UNTIL":
                    if (val.Length == 8 &&
                        DateTime.TryParseExact(val, "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var ud))
                        rule.UntilDate = ud.Date;
                    else if (val.EndsWith("Z", StringComparison.OrdinalIgnoreCase) &&
                             DateTimeOffset.TryParseExact(val, "yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture,
                                 DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var uo))
                        rule.UntilUtc = uo.UtcDateTime;
                    else if (DateTime.TryParseExact(val, DateTimeFormats, CultureInfo.InvariantCulture, DateTimeStyles.None, out var ul))
                        rule.UntilLocal = ul;
                    break;
                case "BYDAY":
                    foreach (var tok in val.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                    {
                        var mm = Regex.Match(tok.Trim().ToUpperInvariant(), @"^([+-]?\d{1,2})?(MO|TU|WE|TH|FR|SA|SU)$");
                        if (!mm.Success) continue;
                        int ord = mm.Groups[1].Success ? int.Parse(mm.Groups[1].Value) : 0;
                        rule.ByDay.Add((ord, MapDay(mm.Groups[2].Value)));
                    }
                    break;
                case "BYMONTH":
                    foreach (var tok in val.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                        if (int.TryParse(tok, out var mo)) rule.ByMonth.Add(mo);
                    break;
                case "BYMONTHDAY":
                    foreach (var tok in val.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                        if (int.TryParse(tok, out var md)) rule.ByMonthDay.Add(md);
                    break;
            }
        }
        return rule;
    }

    private static DayOfWeek MapDay(string code) => code switch
    {
        "SU" => DayOfWeek.Sunday,
        "MO" => DayOfWeek.Monday,
        "TU" => DayOfWeek.Tuesday,
        "WE" => DayOfWeek.Wednesday,
        "TH" => DayOfWeek.Thursday,
        "FR" => DayOfWeek.Friday,
        _ => DayOfWeek.Saturday,
    };

    private static List<CalendarEventItem> ExpandRecurrence(
        RawEvent raw, ICalCalendarSettings feed, DateTime start, TimeSpan duration, bool isAllDay,
        RRule rule, HashSet<DateTime> exExact, HashSet<DateTime> exDateOnly,
        DateTime rangeStart, DateTime rangeEnd)
    {
        var result = new List<CalendarEventItem>();
        if (rule.Freq is not ("DAILY" or "WEEKLY" or "MONTHLY" or "YEARLY"))
            return result;

        var startDate = start.Date;
        int occurrenceCount = 0; // COUNT は EXDATE で消える分も含めて数える（RFC 5545 の生成順）

        for (int offset = 0; offset <= MaxScanDays; offset++)
        {
            var d = startDate.AddDays(offset);
            if (d > rangeEnd.Date) break;
            var occ = d + start.TimeOfDay;

            // UNTIL を過ぎたら（昇順走査なので）終了
            if (rule.UntilDate.HasValue && d > rule.UntilDate.Value) break;
            if (rule.UntilUtc.HasValue && occ.ToUniversalTime() > rule.UntilUtc.Value) break;
            if (rule.UntilLocal.HasValue && occ > rule.UntilLocal.Value) break;

            if (!Matches(rule, start, d)) continue;

            occurrenceCount++;
            if (rule.Count.HasValue && occurrenceCount > rule.Count.Value) break;

            if (exExact.Contains(occ) || exDateOnly.Contains(d)) continue;

            if (occ >= rangeStart && occ < rangeEnd)
            {
                result.Add(MakeItem(raw, feed, occ, duration, isAllDay));
                if (result.Count >= MaxOccurrencesInRange) break;
            }
        }
        return result;
    }

    private static bool Matches(RRule rule, DateTime start, DateTime d)
    {
        switch (rule.Freq)
        {
            case "DAILY":
                return (d.Date - start.Date).Days % rule.Interval == 0;

            case "WEEKLY":
            {
                int days = (d.Date - start.Date).Days;
                if (rule.ByDay.Count > 0)
                {
                    if (!rule.ByDay.Any(b => b.Day == d.DayOfWeek)) return false;
                    // 週の区切りは DTSTART を含む週を 0 週目とする（月曜始まり）
                    var weekStart0 = start.Date.AddDays(-(((int)start.DayOfWeek + 6) % 7));
                    int weeks = (d.Date - weekStart0).Days / 7;
                    return weeks % rule.Interval == 0 && d.Date >= start.Date;
                }
                return days % (7 * rule.Interval) == 0;
            }

            case "MONTHLY":
            {
                int months = (d.Year - start.Year) * 12 + (d.Month - start.Month);
                if (months < 0 || months % rule.Interval != 0) return false;
                if (rule.ByMonthDay.Count > 0) return rule.ByMonthDay.Contains(d.Day) ||
                    rule.ByMonthDay.Any(md => md < 0 && d.Day == DateTime.DaysInMonth(d.Year, d.Month) + md + 1);
                if (rule.ByDay.Count > 0) return MatchesByDayInMonth(rule.ByDay, d);
                return d.Day == start.Day;
            }

            case "YEARLY":
            {
                int years = d.Year - start.Year;
                if (years < 0 || years % rule.Interval != 0) return false;
                if (rule.ByMonth.Count > 0 && !rule.ByMonth.Contains(d.Month)) return false;
                if (rule.ByMonth.Count == 0 && d.Month != start.Month) return false;
                if (rule.ByMonthDay.Count > 0) return rule.ByMonthDay.Contains(d.Day) ||
                    rule.ByMonthDay.Any(md => md < 0 && d.Day == DateTime.DaysInMonth(d.Year, d.Month) + md + 1);
                if (rule.ByDay.Count > 0) return MatchesByDayInMonth(rule.ByDay, d);
                return d.Day == start.Day;
            }

            default:
                return false;
        }
    }

    /// <summary>BYDAY の序数指定（例：2MO=第2月曜、-1FR=最終金曜）。序数なしはその曜日の日すべて。</summary>
    private static bool MatchesByDayInMonth(List<(int Ordinal, DayOfWeek Day)> byDay, DateTime d)
    {
        foreach (var (ord, day) in byDay)
        {
            if (d.DayOfWeek != day) continue;
            if (ord == 0) return true;
            if (ord > 0 && (d.Day - 1) / 7 + 1 == ord) return true;
            if (ord < 0 && d.Day + 7 > DateTime.DaysInMonth(d.Year, d.Month) &&
                (DateTime.DaysInMonth(d.Year, d.Month) - d.Day) / 7 + 1 == -ord) return true;
        }
        return false;
    }

    private static CalendarEventItem MakeItem(
        RawEvent raw, ICalCalendarSettings feed, DateTime occStart, TimeSpan duration, bool isAllDay) =>
        new()
        {
            Id = raw.Uid.Length > 0 ? $"{raw.Uid}_{occStart:yyyyMMddHHmmss}" : $"ical_{occStart:yyyyMMddHHmmss}_{raw.Summary}",
            AccountId = "",
            CalendarId = "ical:" + feed.Name,
            CalendarName = feed.Name,
            Title = string.IsNullOrWhiteSpace(raw.Summary) ? "(無題)" : raw.Summary,
            // LOCATION / DESCRIPTION は元の VEVENT のもの。繰り返し展開した各回にもそのまま引き継ぐ
            Location = raw.Location,
            Description = raw.Description,
            Start = occStart,
            End = occStart + duration,
            // 終日予定（VALUE=DATE）は必ず IsAllDay=true で返す。
            // 表示側の「印の件数・タイトルだけの行・終日を先に」の扱いにそのまま乗る。
            IsAllDay = isAllDay,
            ColorHex = string.IsNullOrWhiteSpace(feed.ColorHex) ? "#4682B4" : feed.ColorHex,
        };
}
