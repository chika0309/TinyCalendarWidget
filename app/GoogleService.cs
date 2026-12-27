using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace CalendarWidget;

/// <summary>
/// Google OAuth 2.0（ループバック + PKCE）と Calendar REST API を
/// HttpClient だけで実装する。Google.Apis 系 NuGet は使わない。
/// スコープは読み取り専用（calendar.readonly + userinfo.email）。
/// </summary>
public sealed class GoogleService
{
    private const string AuthEndpoint = "https://accounts.google.com/o/oauth2/v2/auth";
    private const string TokenEndpoint = "https://oauth2.googleapis.com/token";
    private const string UserInfoEndpoint = "https://openidconnect.googleapis.com/v1/userinfo";
    private const string CalendarBase = "https://www.googleapis.com/calendar/v3";

    private const string Scope =
        "https://www.googleapis.com/auth/calendar.readonly " +
        "https://www.googleapis.com/auth/userinfo.email openid";

    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(30) };

    private readonly AppSettings _settings;

    // アカウントID -> (アクセストークン, 有効期限) のメモリ内キャッシュ
    private readonly Dictionary<string, (string Token, DateTime ExpiresAt)> _accessTokens = new();

    public GoogleService(AppSettings settings)
    {
        _settings = settings;
    }

    private string ClientSecret => SettingsService.Unprotect(_settings.ClientSecretEncrypted);

    // ------------------------------------------------------------------
    // 初回認可：ブラウザを開き、ループバックで code を受け取りトークンに交換する
    // ------------------------------------------------------------------
    public async Task<AccountSettings> AuthorizeNewAccountAsync(CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(_settings.ClientId))
            throw new InvalidOperationException("先に設定画面でクライアントIDを入力して保存してください。");
        if (string.IsNullOrEmpty(ClientSecret))
            throw new InvalidOperationException("先に設定画面でクライアントシークレットを入力して保存してください。");

        // 空きポートでループバックリスナーを立てる
        var listener = new HttpListener();
        int port = GetFreePort();
        string redirectUri = $"http://127.0.0.1:{port}/";
        listener.Prefixes.Add(redirectUri);
        listener.Start();

        string verifier = GenerateRandomBase64Url(32);
        string challenge = Base64UrlEncode(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));
        string state = GenerateRandomBase64Url(16);

        var authUrl = AuthEndpoint + "?" + string.Join("&", new[]
        {
            "client_id=" + Uri.EscapeDataString(_settings.ClientId.Trim()),
            "redirect_uri=" + Uri.EscapeDataString(redirectUri),
            "response_type=code",
            "scope=" + Uri.EscapeDataString(Scope),
            "access_type=offline",
            "prompt=consent",
            "state=" + Uri.EscapeDataString(state),
            "code_challenge=" + Uri.EscapeDataString(challenge),
            "code_challenge_method=S256",
        });

        Process.Start(new ProcessStartInfo(authUrl) { UseShellExecute = true });

        string code;
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromMinutes(5));
            var context = await listener.GetContextAsync().WaitAsync(timeout.Token);
            var query = context.Request.QueryString;
            code = query["code"] ?? "";
            var returnedState = query["state"] ?? "";
            var error = query["error"] ?? "";

            string html = error.Length > 0
                ? "<html><meta charset='utf-8'><body>認可に失敗しました。このタブを閉じてください。</body></html>"
                : "<html><meta charset='utf-8'><body>連携が完了しました。このタブを閉じてアプリに戻ってください。</body></html>";
            var buffer = Encoding.UTF8.GetBytes(html);
            context.Response.ContentType = "text/html; charset=utf-8";
            context.Response.ContentLength64 = buffer.Length;
            await context.Response.OutputStream.WriteAsync(buffer, ct);
            context.Response.Close();

            if (error.Length > 0) throw new InvalidOperationException($"Google 認可エラー: {error}");
            if (code.Length == 0) throw new InvalidOperationException("認可コードが返ってきませんでした。");
            if (returnedState != state) throw new InvalidOperationException("state が一致しませんでした。");
        }
        finally
        {
            listener.Stop();
            listener.Close();
        }

        // code -> トークン交換
        var tokenJson = await PostTokenAsync(new Dictionary<string, string>
        {
            ["code"] = code,
            ["client_id"] = _settings.ClientId.Trim(),
            ["client_secret"] = ClientSecret,
            ["redirect_uri"] = redirectUri,
            ["grant_type"] = "authorization_code",
            ["code_verifier"] = verifier,
        }, ct);

        string accessToken = tokenJson.RootElement.GetProperty("access_token").GetString() ?? "";
        string refreshToken = tokenJson.RootElement.TryGetProperty("refresh_token", out var rt)
            ? rt.GetString() ?? "" : "";
        if (refreshToken.Length == 0)
            throw new InvalidOperationException(
                "リフレッシュトークンが返ってきませんでした。Google アカウントの「サードパーティ製アプリとサービス」から以前の許可を取り消してから、もう一度連携してください。");

        string email = await GetUserEmailAsync(accessToken, ct);

        var account = new AccountSettings
        {
            Email = email,
            RefreshTokenEncrypted = SettingsService.Protect(refreshToken),
        };
        CacheAccessToken(account.Id, tokenJson.RootElement);
        return account;
    }

    // ------------------------------------------------------------------
    // アクセストークン取得（期限内ならキャッシュ、切れていればリフレッシュ）
    // ------------------------------------------------------------------
    public async Task<string> GetAccessTokenAsync(AccountSettings account, CancellationToken ct = default)
    {
        if (_accessTokens.TryGetValue(account.Id, out var cached) && cached.ExpiresAt > DateTime.Now.AddMinutes(2))
            return cached.Token;

        string refreshToken = SettingsService.Unprotect(account.RefreshTokenEncrypted);
        if (refreshToken.Length == 0)
            throw new InvalidOperationException($"アカウント {account.Email} の再連携が必要です。設定画面から追加し直してください。");

        var tokenJson = await PostTokenAsync(new Dictionary<string, string>
        {
            ["client_id"] = _settings.ClientId.Trim(),
            ["client_secret"] = ClientSecret,
            ["refresh_token"] = refreshToken,
            ["grant_type"] = "refresh_token",
        }, ct);

        CacheAccessToken(account.Id, tokenJson.RootElement);
        return tokenJson.RootElement.GetProperty("access_token").GetString() ?? "";
    }

    private void CacheAccessToken(string accountId, JsonElement tokenElement)
    {
        string token = tokenElement.GetProperty("access_token").GetString() ?? "";
        int expiresIn = tokenElement.TryGetProperty("expires_in", out var e) ? e.GetInt32() : 3600;
        _accessTokens[accountId] = (token, DateTime.Now.AddSeconds(expiresIn));
    }

    private async Task<JsonDocument> PostTokenAsync(Dictionary<string, string> form, CancellationToken ct)
    {
        using var content = new FormUrlEncodedContent(form);
        using var res = await Http.PostAsync(TokenEndpoint, content, ct);
        string body = await res.Content.ReadAsStringAsync(ct);
        if (!res.IsSuccessStatusCode)
            throw new InvalidOperationException($"トークン取得に失敗しました ({(int)res.StatusCode}): {body}");
        return JsonDocument.Parse(body);
    }

    private async Task<string> GetUserEmailAsync(string accessToken, CancellationToken ct)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, UserInfoEndpoint);
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        using var res = await Http.SendAsync(req, ct);
        string body = await res.Content.ReadAsStringAsync(ct);
        if (!res.IsSuccessStatusCode) return "";
        using var doc = JsonDocument.Parse(body);
        return doc.RootElement.TryGetProperty("email", out var em) ? em.GetString() ?? "" : "";
    }

    // ------------------------------------------------------------------
    // カレンダー一覧
    // ------------------------------------------------------------------
    public async Task<List<CalendarSettings>> GetCalendarListAsync(AccountSettings account, CancellationToken ct = default)
    {
        string token = await GetAccessTokenAsync(account, ct);
        var result = new List<CalendarSettings>();
        string? pageToken = null;

        do
        {
            string url = CalendarBase + "/users/me/calendarList?maxResults=250&showHidden=false";
            if (pageToken != null) url += "&pageToken=" + Uri.EscapeDataString(pageToken);

            using var doc = await GetJsonAsync(url, token, ct);
            pageToken = null;
            if (doc.RootElement.TryGetProperty("nextPageToken", out var npt)) pageToken = npt.GetString();
            if (!doc.RootElement.TryGetProperty("items", out var items)) break;

            foreach (var item in items.EnumerateArray())
            {
                string id = item.TryGetProperty("id", out var v) ? v.GetString() ?? "" : "";
                if (id.Length == 0) continue;
                result.Add(new CalendarSettings
                {
                    Id = id,
                    Summary = item.TryGetProperty("summary", out var s) ? s.GetString() ?? id : id,
                    BackgroundColor = item.TryGetProperty("backgroundColor", out var bg)
                        ? bg.GetString() ?? "#3B82F6" : "#3B82F6",
                    Visible = true,
                });
            }
        } while (pageToken != null);

        return result;
    }

    // ------------------------------------------------------------------
    // 予定取得（表示範囲のみ）
    // ------------------------------------------------------------------
    public async Task<List<CalendarEventItem>> GetEventsAsync(
        AccountSettings account, CalendarSettings calendar, DateTime timeMin, DateTime timeMax,
        CancellationToken ct = default)
    {
        string token = await GetAccessTokenAsync(account, ct);
        var result = new List<CalendarEventItem>();
        string? pageToken = null;

        do
        {
            string url = CalendarBase + "/calendars/" + Uri.EscapeDataString(calendar.Id) + "/events" +
                "?singleEvents=true&orderBy=startTime&maxResults=2500" +
                "&timeMin=" + Uri.EscapeDataString(timeMin.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss'Z'")) +
                "&timeMax=" + Uri.EscapeDataString(timeMax.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss'Z'"));
            if (pageToken != null) url += "&pageToken=" + Uri.EscapeDataString(pageToken);

            using var doc = await GetJsonAsync(url, token, ct);
            pageToken = null;
            if (doc.RootElement.TryGetProperty("nextPageToken", out var npt)) pageToken = npt.GetString();
            if (!doc.RootElement.TryGetProperty("items", out var items)) break;

            foreach (var item in items.EnumerateArray())
            {
                if (item.TryGetProperty("status", out var st) && st.GetString() == "cancelled") continue;
                if (!item.TryGetProperty("start", out var startEl)) continue;

                var ev = new CalendarEventItem
                {
                    Id = item.TryGetProperty("id", out var iv) ? iv.GetString() ?? "" : "",
                    AccountId = account.Id,
                    CalendarId = calendar.Id,
                    CalendarName = calendar.Summary,
                    Title = item.TryGetProperty("summary", out var sm) ? sm.GetString() ?? "(無題)" : "(無題)",
                    Location = item.TryGetProperty("location", out var loc) ? loc.GetString() ?? "" : "",
                    Description = item.TryGetProperty("description", out var desc)
                        ? StripHtml(desc.GetString() ?? "") : "",
                    ColorHex = calendar.EffectiveColor,
                };

                if (startEl.TryGetProperty("dateTime", out var dt) &&
                    DateTimeOffset.TryParse(dt.GetString(), out var dto))
                {
                    ev.IsAllDay = false;
                    ev.Start = dto.LocalDateTime;
                    if (item.TryGetProperty("end", out var endEl) &&
                        endEl.TryGetProperty("dateTime", out var edt) &&
                        DateTimeOffset.TryParse(edt.GetString(), out var edto))
                        ev.End = edto.LocalDateTime;
                    else
                        ev.End = ev.Start;
                }
                else if (startEl.TryGetProperty("date", out var d) &&
                         DateTime.TryParse(d.GetString(), out var date))
                {
                    ev.IsAllDay = true;
                    ev.Start = date.Date;
                    ev.End = date.Date;
                }
                else
                {
                    continue;
                }

                result.Add(ev);
            }
        } while (pageToken != null);

        return result;
    }

    /// <summary>
    /// Google の説明文（description）は HTML で入っていることがあるため、
    /// タグを取り除いて素のテキストにする。&lt;br&gt; と段落の終わりは改行として残す。
    /// </summary>
    private static string StripHtml(string value)
    {
        if (string.IsNullOrEmpty(value)) return "";
        string s = Regex.Replace(value, @"(?i)<br\s*/?>|</p\s*>", "\n");
        s = Regex.Replace(s, "<[^>]+>", "");
        s = WebUtility.HtmlDecode(s);
        return s.Trim();
    }

    private async Task<JsonDocument> GetJsonAsync(string url, string accessToken, CancellationToken ct)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, url);
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        using var res = await Http.SendAsync(req, ct);
        string body = await res.Content.ReadAsStringAsync(ct);
        if (!res.IsSuccessStatusCode)
            throw new InvalidOperationException($"Google API エラー ({(int)res.StatusCode}): {body}");
        return JsonDocument.Parse(body);
    }

    // ------------------------------------------------------------------
    // ユーティリティ
    // ------------------------------------------------------------------
    private static int GetFreePort()
    {
        var l = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0);
        l.Start();
        int port = ((IPEndPoint)l.LocalEndpoint).Port;
        l.Stop();
        return port;
    }

    private static string GenerateRandomBase64Url(int byteCount)
    {
        var bytes = RandomNumberGenerator.GetBytes(byteCount);
        return Base64UrlEncode(bytes);
    }

    private static string Base64UrlEncode(byte[] bytes) =>
        Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}
