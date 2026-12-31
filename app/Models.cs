using System.Text.Json.Serialization;

namespace CalendarWidget;

/// <summary>アプリ全体の設定。%AppData%/CalendarWidget/settings.json に保存する。</summary>
public sealed class AppSettings
{
    /// <summary>Google Cloud で作成した OAuth クライアントID（ユーザーが設定画面で入力）。</summary>
    public string ClientId { get; set; } = "";

    /// <summary>OAuth クライアントシークレット。DPAPI で暗号化し Base64 にした文字列。</summary>
    public string ClientSecretEncrypted { get; set; } = "";

    /// <summary>表示する週数。2 / 3 / 4。</summary>
    public int Weeks { get; set; } = 2;

    /// <summary>文字サイズの倍率（%）。100 / 125 / 150 / 175。基本フォントサイズに掛ける。</summary>
    public int FontScalePercent { get; set; } = 100;

    /// <summary>最後にアップデート確認をした日時（UTC）。確認の間引きに使う。</summary>
    public DateTime? LastUpdateCheckUtc { get; set; }

    /// <summary>確認で見つかった最新版のバージョン文字列（例 "0.1.0"）。無ければ空。</summary>
    public string LatestKnownVersion { get; set; } = "";

    /// <summary>表示形式。"calendar"（グリッド）または "list"（リスト）。旧設定に無ければ calendar。</summary>
    public string ViewMode { get; set; } = "calendar";

    /// <summary>背景の不透明度 0.0〜1.0。0 で完全透過。</summary>
    public double Opacity { get; set; } = 0.85;

    /// <summary>背景色（#RRGGBB）。</summary>
    public string BackgroundColor { get; set; } = "#20242B";

    /// <summary>文字色（#RRGGBB）。</summary>
    public string ForegroundColor { get; set; } = "#FFFFFF";

    /// <summary>基本フォントサイズ。</summary>
    public double FontSize { get; set; } = 12.0;

    /// <summary>自動更新の間隔（分）。15 / 30 / 60。</summary>
    public int RefreshMinutes { get; set; } = 30;

    /// <summary>クリック透過が有効かどうか。</summary>
    public bool ClickThrough { get; set; } = false;

    /// <summary>
    /// 試験的なデスクトップ貼り付け（WorkerW への SetParent）を使うかどうか。
    /// 既定は false。通常は通常のトップレベルウィンドウとして最背面に表示する。
    /// 透明（AllowsTransparency）ウィンドウを SetParent で子ウィンドウ化すると
    /// 環境によって一切描画されなくなることがあるため、貼り付けは任意設定にした。
    /// </summary>
    public bool UseDesktopAttach { get; set; } = false;

    /// <summary>Windows 起動時に自動起動するかどうか（HKCU Run、任意）。</summary>
    public bool AutoStart { get; set; } = false;

    public double? WindowLeft { get; set; }
    public double? WindowTop { get; set; }
    public double WindowWidth { get; set; } = 760;
    public double WindowHeight { get; set; } = 420;

    public List<AccountSettings> Accounts { get; set; } = new();

    /// <summary>iCal フィード（OAuth を使わず .ics の URL から取得するカレンダー）。</summary>
    public List<ICalCalendarSettings> ICalCalendars { get; set; } = new();
}

/// <summary>iCal フィード 1 件分。特定のカレンダーの iCal アドレスから読み取り専用で取得する。</summary>
public sealed class ICalCalendarSettings
{
    /// <summary>表示名（ユーザーが自由に付けられる）。</summary>
    public string Name { get; set; } = "";

    /// <summary>iCal アドレス。非公開アドレスは秘密情報なので DPAPI で暗号化し Base64 にした文字列で保存する。</summary>
    public string UrlEncrypted { get; set; } = "";

    /// <summary>このフィードの予定の表示色（#RRGGBB）。</summary>
    public string ColorHex { get; set; } = "#4682B4";

    /// <summary>表示するかどうか。</summary>
    public bool Visible { get; set; } = true;
}

/// <summary>連携した Google アカウント 1 件分。</summary>
public sealed class AccountSettings
{
    /// <summary>内部識別子（Guid）。</summary>
    public string Id { get; set; } = Guid.NewGuid().ToString("N");

    /// <summary>メールアドレス（userinfo で取得）。</summary>
    public string Email { get; set; } = "";

    /// <summary>リフレッシュトークン。DPAPI で暗号化し Base64 にした文字列。</summary>
    public string RefreshTokenEncrypted { get; set; } = "";

    public List<CalendarSettings> Calendars { get; set; } = new();
}

/// <summary>アカウント配下のカレンダー 1 件分。</summary>
public sealed class CalendarSettings
{
    /// <summary>Google のカレンダーID。</summary>
    public string Id { get; set; } = "";

    /// <summary>カレンダー名。</summary>
    public string Summary { get; set; } = "";

    /// <summary>Google 側の背景色（#RRGGBB）。calendarList の backgroundColor。</summary>
    public string BackgroundColor { get; set; } = "#3B82F6";

    /// <summary>ユーザー指定の色（#RRGGBB）。null / 空なら Google の色を使う。</summary>
    public string? ColorOverride { get; set; }

    /// <summary>表示するかどうか。</summary>
    public bool Visible { get; set; } = true;

    [JsonIgnore]
    public string EffectiveColor =>
        !string.IsNullOrWhiteSpace(ColorOverride) ? ColorOverride! : BackgroundColor;
}

/// <summary>画面表示用に正規化した予定 1 件。</summary>
public sealed class CalendarEventItem
{
    public string Id { get; set; } = "";
    public string AccountId { get; set; } = "";
    public string CalendarId { get; set; } = "";

    /// <summary>この予定が属するカレンダー名（Google カレンダー名／iCal フィード名）。詳細表示用。</summary>
    public string CalendarName { get; set; } = "";

    public string Title { get; set; } = "(無題)";

    /// <summary>場所（Google の location / iCal の LOCATION）。無ければ空。</summary>
    public string Location { get; set; } = "";

    /// <summary>説明・メモ（Google の description / iCal の DESCRIPTION）。無ければ空。</summary>
    public string Description { get; set; } = "";

    public DateTime Start { get; set; }
    public DateTime End { get; set; }
    public bool IsAllDay { get; set; }

    /// <summary>繰り返し予定の回のとき、その親（マスター）予定のID。単発なら空。</summary>
    public string RecurringEventId { get; set; } = "";

    /// <summary>繰り返し予定の回の本来の開始日時（親の繰り返し基準）。単発なら null。</summary>
    public DateTime? OriginalStart { get; set; }

    /// <summary>繰り返し予定かどうか（回・親のどちらでも true）。</summary>
    public bool IsRecurring => !string.IsNullOrEmpty(RecurringEventId) || HasRecurrenceRule;

    /// <summary>この予定自身に繰り返しルールが付いているか（親予定のとき true）。</summary>
    public bool HasRecurrenceRule { get; set; }

    /// <summary>Google 連携の予定かどうか（iCal は読み取り専用なので false）。書き込み可否の判定に使う。</summary>
    public bool IsGoogleEvent => !string.IsNullOrEmpty(AccountId);

    /// <summary>この予定が属するカレンダーの表示色（#RRGGBB）。</summary>
    public string ColorHex { get; set; } = "#3B82F6";
}

/// <summary>オフライン用キャッシュファイル（events-cache.json）の中身。</summary>
public sealed class EventCache
{
    public DateTime SavedAt { get; set; }
    public List<CalendarEventItem> Events { get; set; } = new();
}
