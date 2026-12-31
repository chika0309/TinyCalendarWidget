using System.IO;
using System.Text;
using System.Text.Json;

namespace CalendarWidget;

/// <summary>予定編集画面と Google API の間でやり取りする下書き。</summary>
public sealed class EventDraft
{
    public string Title { get; set; } = "";
    public string Location { get; set; } = "";
    public string Description { get; set; } = "";
    public bool IsAllDay { get; set; }

    /// <summary>開始日時。終日のときは開始日の 0:00。</summary>
    public DateTime Start { get; set; }

    /// <summary>終了日時。終日のときは「終了日（この日まで）の翌日 0:00」（Google の排他形式に合わせる）。</summary>
    public DateTime End { get; set; }

    /// <summary>リマインダー（分）。null = 通知なし、-1 = カレンダーの既定、それ以外は分数。</summary>
    public int? ReminderMinutes { get; set; } = -1;

    /// <summary>繰り返し頻度。"" = なし、"DAILY" / "WEEKLY" / "MONTHLY" / "YEARLY"。</summary>
    public string RecurFreq { get; set; } = "";

    /// <summary>繰り返しの間隔（1 = 毎回、2 = 1つおき…）。</summary>
    public int RecurInterval { get; set; } = 1;

    /// <summary>繰り返しの終わり方。0 = 終わりなし、1 = 日付まで、2 = 回数。</summary>
    public int RecurEndKind { get; set; } = 0;

    public DateTime RecurUntil { get; set; } = DateTime.Today.AddMonths(3);
    public int RecurCount { get; set; } = 10;

    /// <summary>下書きを Google Calendar API の予定JSONにする。</summary>
    public string ToJson()
    {
        using var ms = new MemoryStream();
        using (var w = new Utf8JsonWriter(ms))
        {
            w.WriteStartObject();
            w.WriteString("summary", Title);
            if (!string.IsNullOrWhiteSpace(Location)) w.WriteString("location", Location);
            if (!string.IsNullOrWhiteSpace(Description)) w.WriteString("description", Description);

            w.WritePropertyName("start");
            w.WriteStartObject();
            if (IsAllDay)
            {
                w.WriteString("date", Start.ToString("yyyy-MM-dd"));
            }
            else
            {
                w.WriteString("dateTime", new DateTimeOffset(Start).ToString("yyyy-MM-dd'T'HH:mm:sszzz"));
            }
            w.WriteEndObject();

            w.WritePropertyName("end");
            w.WriteStartObject();
            if (IsAllDay)
            {
                w.WriteString("date", End.ToString("yyyy-MM-dd"));
            }
            else
            {
                w.WriteString("dateTime", new DateTimeOffset(End).ToString("yyyy-MM-dd'T'HH:mm:sszzz"));
            }
            w.WriteEndObject();

            var rrule = BuildRRule();
            if (rrule != null)
            {
                w.WritePropertyName("recurrence");
                w.WriteStartArray();
                w.WriteStringValue(rrule);
                w.WriteEndArray();
            }

            w.WritePropertyName("reminders");
            w.WriteStartObject();
            if (ReminderMinutes == -1)
            {
                w.WriteBoolean("useDefault", true);
            }
            else
            {
                w.WriteBoolean("useDefault", false);
                if (ReminderMinutes is int m)
                {
                    w.WritePropertyName("overrides");
                    w.WriteStartArray();
                    w.WriteStartObject();
                    w.WriteString("method", "popup");
                    w.WriteNumber("minutes", m);
                    w.WriteEndObject();
                    w.WriteEndArray();
                }
            }
            w.WriteEndObject();

            w.WriteEndObject();
        }
        return Encoding.UTF8.GetString(ms.ToArray());
    }

    private string? BuildRRule()
    {
        if (string.IsNullOrEmpty(RecurFreq)) return null;
        var sb = new StringBuilder("RRULE:FREQ=" + RecurFreq);
        if (RecurInterval > 1) sb.Append(";INTERVAL=").Append(RecurInterval);
        if (RecurEndKind == 1)
        {
            // UNTIL は終日なら日付形式、時刻ありなら UTC 日時形式
            sb.Append(";UNTIL=").Append(IsAllDay
                ? RecurUntil.ToString("yyyyMMdd")
                : RecurUntil.Date.AddDays(1).AddSeconds(-1).ToUniversalTime().ToString("yyyyMMdd'T'HHmmss'Z'"));
        }
        else if (RecurEndKind == 2)
        {
            sb.Append(";COUNT=").Append(Math.Max(1, RecurCount));
        }
        return sb.ToString();
    }

    /// <summary>Google から取得した予定JSON（親予定など）を下書きに読み戻す。</summary>
    public static EventDraft FromJson(JsonElement item)
    {
        var d = new EventDraft
        {
            Title = item.TryGetProperty("summary", out var sm) ? sm.GetString() ?? "" : "",
            Location = item.TryGetProperty("location", out var loc) ? loc.GetString() ?? "" : "",
            Description = item.TryGetProperty("description", out var desc) ? desc.GetString() ?? "" : "",
        };

        if (item.TryGetProperty("start", out var s))
        {
            if (s.TryGetProperty("dateTime", out var dt) && DateTimeOffset.TryParse(dt.GetString(), out var dto))
            {
                d.IsAllDay = false;
                d.Start = dto.LocalDateTime;
            }
            else if (s.TryGetProperty("date", out var dd) && DateTime.TryParse(dd.GetString(), out var date))
            {
                d.IsAllDay = true;
                d.Start = date.Date;
            }
        }
        if (item.TryGetProperty("end", out var e))
        {
            if (e.TryGetProperty("dateTime", out var edt) && DateTimeOffset.TryParse(edt.GetString(), out var edto))
                d.End = edto.LocalDateTime;
            else if (e.TryGetProperty("date", out var ed) && DateTime.TryParse(ed.GetString(), out var edate))
                d.End = edate.Date; // 排他形式のまま保持する
        }
        if (d.End <= d.Start) d.End = d.IsAllDay ? d.Start.AddDays(1) : d.Start.AddHours(1);

        if (item.TryGetProperty("reminders", out var rem))
        {
            bool useDefault = rem.TryGetProperty("useDefault", out var ud) && ud.GetBoolean();
            if (useDefault)
            {
                d.ReminderMinutes = -1;
            }
            else if (rem.TryGetProperty("overrides", out var ov) && ov.GetArrayLength() > 0 &&
                     ov[0].TryGetProperty("minutes", out var min))
            {
                d.ReminderMinutes = min.GetInt32();
            }
            else
            {
                d.ReminderMinutes = null;
            }
        }

        if (item.TryGetProperty("recurrence", out var rec))
        {
            foreach (var line in rec.EnumerateArray())
            {
                var s2 = line.GetString() ?? "";
                if (!s2.StartsWith("RRULE:", StringComparison.OrdinalIgnoreCase)) continue;
                foreach (var part in s2.Substring(6).Split(';'))
                {
                    var kv = part.Split('=');
                    if (kv.Length != 2) continue;
                    switch (kv[0].ToUpperInvariant())
                    {
                        case "FREQ": d.RecurFreq = kv[1].ToUpperInvariant(); break;
                        case "INTERVAL": if (int.TryParse(kv[1], out var iv)) d.RecurInterval = iv; break;
                        case "COUNT":
                            if (int.TryParse(kv[1], out var c)) { d.RecurCount = c; d.RecurEndKind = 2; }
                            break;
                        case "UNTIL":
                            if (DateTime.TryParseExact(kv[1], "yyyyMMdd", null,
                                    System.Globalization.DateTimeStyles.None, out var u1))
                            { d.RecurUntil = u1; d.RecurEndKind = 1; }
                            else if (DateTimeOffset.TryParseExact(kv[1], "yyyyMMdd'T'HHmmss'Z'", null,
                                    System.Globalization.DateTimeStyles.AssumeUniversal, out var u2))
                            { d.RecurUntil = u2.LocalDateTime.Date; d.RecurEndKind = 1; }
                            break;
                    }
                }
            }
        }
        return d;
    }

    /// <summary>表示中の予定（展開済みの回を含む）を下書きにする。繰り返しルールは引き継がない。</summary>
    public static EventDraft FromEventItem(CalendarEventItem ev)
    {
        return new EventDraft
        {
            Title = ev.Title,
            Location = ev.Location,
            Description = ev.Description,
            IsAllDay = ev.IsAllDay,
            Start = ev.Start,
            End = ev.IsAllDay ? ev.Start.AddDays(1) : ev.End,
            ReminderMinutes = -1,
        };
    }
}
