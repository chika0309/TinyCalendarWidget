using System.Net.Http;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using WinForms = System.Windows.Forms;

namespace CalendarWidget;

public partial class SettingsWindow : Window
{
    private readonly AppSettings _settings;
    private readonly GoogleService _google;
    private readonly MainWindow? _mainWindow;

    public SettingsWindow(AppSettings settings, GoogleService google, MainWindow? mainWindow = null)
    {
        InitializeComponent();
        _settings = settings;
        _google = google;
        _mainWindow = mainWindow;

        // 色プレビューを各色テキストボックスの入力に連動させる
        // （この後に行う初期値の代入でも TextChanged が発火してプレビューが更新される）
        BgColorBox.TextChanged += (_, _) => UpdateColorPreview(BgColorPreview, BgColorBox.Text);
        FgColorBox.TextChanged += (_, _) => UpdateColorPreview(FgColorPreview, FgColorBox.Text);
        ICalColorBox.TextChanged += (_, _) => UpdateColorPreview(ICalColorPreview, ICalColorBox.Text);

        // 色見本パレットを構築する（クリックで対応する欄に色が入る）
        BuildPalette(BgPalettePanel, BgPresets, BgColorBox);
        BuildPalette(FgPalettePanel, FgPresets, FgColorBox);
        // ICal の色は XAML の既定値が入っているので、プレビューを一度明示更新する
        UpdateColorPreview(ICalColorPreview, ICalColorBox.Text);

        ClientIdBox.Text = _settings.ClientId;
        ClientSecretBox.Password = SettingsService.Unprotect(_settings.ClientSecretEncrypted);

        ViewModeBox.SelectedIndex = _settings.ViewMode == "list" ? 1 : 0;
        WeeksBox.SelectedIndex = _settings.Weeks switch { 3 => 1, 4 => 2, _ => 0 };
        RefreshBox.SelectedIndex = _settings.RefreshMinutes switch { 15 => 0, 60 => 2, _ => 1 };
        BgColorBox.Text = _settings.BackgroundColor;
        FgColorBox.Text = _settings.ForegroundColor;
        FontSizeBox.Text = _settings.FontSize.ToString("0");
        FontScaleBox.SelectedIndex = _settings.FontScalePercent switch { 125 => 1, 150 => 2, 175 => 3, _ => 0 };
        VersionText.Text = $"現在のバージョン： {UpdateChecker.CurrentVersion}";
        UpdateStatusText.Text = string.IsNullOrEmpty(_settings.LatestKnownVersion)
            ? ""
            : $"新しいバージョン {_settings.LatestKnownVersion} があります。";
        OpacitySlider.Value = Math.Clamp(_settings.Opacity, 0, 1) * 100;
        OpacityValueText.Text = $"{OpacitySlider.Value:0}%";
        ClickThroughCheck.IsChecked = _settings.ClickThrough;
        DesktopAttachCheck.IsChecked = _settings.UseDesktopAttach;
        AutoStartCheck.IsChecked = _settings.AutoStart;

        PosLeftBox.Text = _settings.WindowLeft?.ToString("0") ?? "";
        PosTopBox.Text = _settings.WindowTop?.ToString("0") ?? "";
        PosWidthBox.Text = _settings.WindowWidth.ToString("0");
        PosHeightBox.Text = _settings.WindowHeight.ToString("0");

        RefreshAccountsList();
        BuildICalPanel();
    }

    // ------------------------------------------------------------------
    // iCal カレンダー
    // ------------------------------------------------------------------
    private void BuildICalPanel()
    {
        ICalPanel.Children.Clear();

        foreach (var feed in _settings.ICalCalendars)
        {
            var row = new StackPanel { Orientation = System.Windows.Controls.Orientation.Horizontal, Margin = new Thickness(0, 2, 0, 2) };

            var check = new System.Windows.Controls.CheckBox
            {
                IsChecked = feed.Visible,
                VerticalAlignment = System.Windows.VerticalAlignment.Center,
                Tag = feed,
            };
            check.Checked += (s, _) => ((ICalCalendarSettings)((System.Windows.Controls.CheckBox)s).Tag).Visible = true;
            check.Unchecked += (s, _) => ((ICalCalendarSettings)((System.Windows.Controls.CheckBox)s).Tag).Visible = false;
            row.Children.Add(check);

            var nameBox = new System.Windows.Controls.TextBox
            {
                Text = feed.Name,
                Width = 100,
                VerticalAlignment = System.Windows.VerticalAlignment.Center,
                Margin = new Thickness(6, 0, 0, 0),
                Tag = feed,
                ToolTip = "表示名",
            };
            nameBox.TextChanged += (s, _) =>
            {
                var box = (System.Windows.Controls.TextBox)s;
                ((ICalCalendarSettings)box.Tag).Name = box.Text.Trim();
            };
            row.Children.Add(nameBox);

            var urlBox = new System.Windows.Controls.TextBox
            {
                // 編集できるよう復号した URL をそのまま表示し、変更時に再暗号化する
                Text = SettingsService.Unprotect(feed.UrlEncrypted),
                Width = 210,
                VerticalAlignment = System.Windows.VerticalAlignment.Center,
                Margin = new Thickness(6, 0, 0, 0),
                Tag = feed,
                ToolTip = "iCalアドレス",
            };
            urlBox.TextChanged += (s, _) =>
            {
                var box = (System.Windows.Controls.TextBox)s;
                ((ICalCalendarSettings)box.Tag).UrlEncrypted = SettingsService.Protect(box.Text.Trim());
            };
            row.Children.Add(urlBox);

            var colorBox = new System.Windows.Controls.TextBox
            {
                Text = feed.ColorHex,
                Width = 70,
                VerticalAlignment = System.Windows.VerticalAlignment.Center,
                Margin = new Thickness(6, 0, 0, 0),
                Tag = feed,
                ToolTip = "色（#RRGGBB）",
            };
            colorBox.TextChanged += (s, _) =>
            {
                var box = (System.Windows.Controls.TextBox)s;
                ((ICalCalendarSettings)box.Tag).ColorHex =
                    string.IsNullOrWhiteSpace(box.Text) ? "#4682B4" : box.Text.Trim();
            };
            row.Children.Add(colorBox);

            var deleteButton = new System.Windows.Controls.Button
            {
                Content = "削除",
                Padding = new Thickness(8, 2, 8, 2),
                Margin = new Thickness(6, 0, 0, 0),
                VerticalAlignment = System.Windows.VerticalAlignment.Center,
                Tag = feed,
            };
            deleteButton.Click += (s, _) =>
            {
                var target = (ICalCalendarSettings)((System.Windows.Controls.Button)s).Tag;
                _settings.ICalCalendars.Remove(target);
                SettingsService.Save(_settings);
                BuildICalPanel();
                StatusText.Text = "iCalカレンダーを削除しました。";
            };
            row.Children.Add(deleteButton);

            var testButton = new System.Windows.Controls.Button
            {
                Content = "テスト",
                Padding = new Thickness(8, 2, 8, 2),
                Margin = new Thickness(6, 0, 0, 0),
                VerticalAlignment = System.Windows.VerticalAlignment.Center,
                Tag = feed,
                ToolTip = "この iCal が取得できるかテストします",
            };
            testButton.Click += async (s, _) =>
            {
                var target = (ICalCalendarSettings)((System.Windows.Controls.Button)s).Tag;
                // 行の URL 欄の編集は TextChanged で target に反映済みなので、それを使う
                string url = SettingsService.Unprotect(target.UrlEncrypted);
                await TestICalAsync(url, target.Name);
            };
            row.Children.Add(testButton);

            ICalPanel.Children.Add(row);
        }

        if (_settings.ICalCalendars.Count == 0)
        {
            ICalPanel.Children.Add(new TextBlock
            {
                Text = "iCalカレンダーはまだ追加されていません。",
                Foreground = System.Windows.Media.Brushes.Gray,
            });
        }
    }

    private static bool IsValidICalUrl(string url) =>
        url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
        url.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ||
        url.StartsWith("webcal://", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// 入力欄（名前／URL／色）から iCal フィードを1件追加して即保存する。
    /// 「iCalを追加」ボタンと、「保存」時の未追加入力の自動取り込みの両方から使う。
    /// </summary>
    private bool TryAddICalFromInputs(out ICalCalendarSettings? added, out string error)
    {
        added = null;
        error = "";

        string url = ICalUrlBox.Text.Trim();
        if (url.Length == 0)
        {
            error = "iCal の URL を入力してください。";
            return false;
        }
        if (!IsValidICalUrl(url))
        {
            error = "iCal の URL は http:// / https:// / webcal:// で始まるものを入力してください。";
            return false;
        }

        var feed = new ICalCalendarSettings
        {
            Name = string.IsNullOrWhiteSpace(ICalNameBox.Text) ? "iCal" : ICalNameBox.Text.Trim(),
            UrlEncrypted = SettingsService.Protect(url),
            ColorHex = string.IsNullOrWhiteSpace(ICalColorBox.Text) ? "#4682B4" : ICalColorBox.Text.Trim(),
            Visible = true,
        };
        _settings.ICalCalendars.Add(feed);
        SettingsService.Save(_settings);
        BuildICalPanel();

        ICalNameBox.Text = "";
        ICalUrlBox.Text = "";
        ICalColorBox.Text = "#4682B4";
        added = feed;
        return true;
    }

    private void AddICalButton_Click(object sender, RoutedEventArgs e)
    {
        if (!TryAddICalFromInputs(out var feed, out var error))
        {
            StatusText.Text = error;
            return;
        }
        StatusText.Text = $"iCalカレンダー「{feed!.Name}」を追加しました。";
    }

    // ------------------------------------------------------------------
    // iCal 接続テスト（アプリの故障か設定ミスか切り分けるための診断）
    // ------------------------------------------------------------------
    private async void TestICalButton_Click(object sender, RoutedEventArgs e)
    {
        string url = ICalUrlBox.Text.Trim();
        if (url.Length == 0)
        {
            StatusText.Text = "テストする iCal の URL を入力してください。";
            return;
        }
        await TestICalAsync(url, ICalNameBox.Text.Trim());
    }

    /// <summary>
    /// 指定 URL を実際に取得し、VEVENT 総数・表示範囲内の件数・直近の予定を報告する。
    /// 入力欄の URL でも、登録済みフィードの URL でも使える。
    /// </summary>
    private async Task TestICalAsync(string url, string name)
    {
        string displayName = string.IsNullOrWhiteSpace(name) ? "iCal" : name;
        StatusText.Text = $"「{displayName}」の接続テスト中…";
        try
        {
            string raw = await ICalService.FetchRawAsync(url);
            int totalEvents = CountOccurrences(raw, "BEGIN:VEVENT");

            // パース用の仮フィード（保存はしない）
            var probe = new ICalCalendarSettings
            {
                Name = displayName,
                UrlEncrypted = SettingsService.Protect(url),
                ColorHex = "#4682B4",
                Visible = true,
            };

            var today = DateTime.Today;
            var anchor = today.AddDays(-(int)today.DayOfWeek); // 今週の日曜日
            var inRange = ICalService.Parse(raw, probe, anchor, anchor.AddDays(14));
            var wide = ICalService.Parse(raw, probe, today.AddDays(-370), today.AddDays(371));
            var upcoming = wide
                .Where(ev => ev.Start >= today)
                .OrderBy(ev => ev.Start)
                .Take(3)
                .ToList();

            var sb = new StringBuilder();
            sb.AppendLine($"「{displayName}」に接続できました。");
            sb.AppendLine($"予定の総数（VEVENT）：{totalEvents} 件");
            sb.AppendLine($"表示範囲（{anchor:M/d}〜{anchor.AddDays(13):M/d}）内の予定：{inRange.Count} 件");
            if (upcoming.Count > 0)
            {
                sb.AppendLine();
                sb.AppendLine("直近の予定：");
                foreach (var ev in upcoming)
                    sb.AppendLine($"・{ev.Start:M/d} {ev.Title}");
            }
            else
            {
                sb.AppendLine("直近の予定は見つかりませんでした（過去の予定だけのカレンダーの可能性があります）。");
            }

            string report = sb.ToString().Trim();
            StatusText.Text = report;
            System.Windows.MessageBox.Show(report, "接続テスト結果",
                MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (HttpRequestException ex)
        {
            string hint = ex.StatusCode is System.Net.HttpStatusCode.NotFound
                    or System.Net.HttpStatusCode.Unauthorized
                    or System.Net.HttpStatusCode.Forbidden
                ? "\n\nURL が違うか、非公開カレンダーの「公開アドレス」では取得できない可能性があります。" +
                  "Google カレンダーの設定にある「iCal形式の非公開アドレス」を使ってください。"
                : "";
            string msg = $"「{displayName}」の取得に失敗しました。\n\n{ex.Message}{hint}";
            StatusText.Text = msg;
            System.Windows.MessageBox.Show(msg, "接続テスト結果",
                MessageBoxButton.OK, MessageBoxImage.Error);
        }
        catch (Exception ex)
        {
            string msg = $"「{displayName}」の取得に失敗しました。\n\n{ex.Message}";
            StatusText.Text = msg;
            System.Windows.MessageBox.Show(msg, "接続テスト結果",
                MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private static int CountOccurrences(string text, string needle)
    {
        int count = 0, index = 0;
        while ((index = text.IndexOf(needle, index, StringComparison.Ordinal)) >= 0)
        {
            count++;
            index += needle.Length;
        }
        return count;
    }

    /// <summary>
    /// 「保存」を押した時点で、iCal 入力欄にまだ追加されていない URL が残っていたら処理する。
    /// 戻り値 false のときは保存を中断し、設定画面を開いたままにする。
    /// ※ 名前だけ入力されていて URL が空の場合は「何も入力されていない」扱いで警告しない。
    /// </summary>
    private bool HandlePendingICalInput()
    {
        string url = ICalUrlBox.Text.Trim();
        if (url.Length == 0) return true;

        // 既に登録済みのフィードと同じ URL なら、追加済みなので何もしない
        bool alreadyAdded = _settings.ICalCalendars.Any(f =>
            string.Equals(SettingsService.Unprotect(f.UrlEncrypted).Trim(), url,
                StringComparison.OrdinalIgnoreCase));
        if (alreadyAdded) return true;

        if (IsValidICalUrl(url))
        {
            // そのまま自動で追加してから保存に進む（追加の失敗時は保存を止める）
            if (TryAddICalFromInputs(out _, out var error))
                return true;
            StatusText.Text = error;
            return false;
        }

        // URL らしいが形式が不正：この iCal は保存されないことを明示して選んでもらう
        var result = System.Windows.MessageBox.Show(
            $"入力中の iCal の URL が正しくありません。\n\n「{url}」\n\n" +
            "このままでは、この iCal は保存されません。\n" +
            "・OK … iCal を追加せず、他の設定だけを保存して閉じます（iCalなしで保存）\n" +
            "・キャンセル … 入力に戻ります（保存しません）",
            "iCal の URL の確認",
            MessageBoxButton.OKCancel, MessageBoxImage.Warning);
        if (result == MessageBoxResult.OK)
            return true; // iCalなしで保存

        StatusText.Text = "iCal の URL を修正してから保存してください。";
        return false; // 入力に戻る
    }

    // ------------------------------------------------------------------
    // 色の選択（プレビュー／カラーダイアログ／見本パレット）
    // ------------------------------------------------------------------
    /// <summary>背景色の見本。ダーク系を中心に、明るい生成り・クリームも用意。</summary>
    private static readonly string[] BgPresets =
        { "#20242B", "#182A4A", "#0F766E", "#3F3F46", "#000000", "#FFFFFF", "#F5F0E6", "#FEF3C7" };

    /// <summary>文字色の見本。白・ゴールド寄り・暗色・ティール・赤。</summary>
    private static readonly string[] FgPresets =
        { "#FFFFFF", "#FDE68A", "#111827", "#20242B", "#0F766E", "#B91C1C" };

    private void BgColorPickButton_Click(object sender, RoutedEventArgs e) => PickColor(BgColorBox);
    private void FgColorPickButton_Click(object sender, RoutedEventArgs e) => PickColor(FgColorBox);
    private void ICalColorPickButton_Click(object sender, RoutedEventArgs e) => PickColor(ICalColorBox);

    /// <summary>
    /// Windows 標準のカラーダイアログを開き、選んだ色を対象テキストボックスへ
    /// #RRGGBB 形式で書き戻す（背景色・文字色・iCal の色で共通）。
    /// 書き戻しで TextChanged が発火し、プレビューも連動して更新される。
    /// </summary>
    private void PickColor(System.Windows.Controls.TextBox target)
    {
        var start = TryParseHexColor(target.Text, out var current)
            ? System.Drawing.Color.FromArgb(current.R, current.G, current.B)
            : System.Drawing.Color.Black;

        using var dlg = new WinForms.ColorDialog
        {
            FullOpen = true,
            AnyColor = true,
            Color = start,
        };
        if (dlg.ShowDialog() == WinForms.DialogResult.OK)
        {
            target.Text = $"#{dlg.Color.R:X2}{dlg.Color.G:X2}{dlg.Color.B:X2}";
            target.Focus();
            target.SelectAll();
        }
    }

    /// <summary>見本パレットを構築する。スウォッチをクリックすると対象欄にその色が入る。</summary>
    private void BuildPalette(
        StackPanel panel, IEnumerable<string> hexes, System.Windows.Controls.TextBox target)
    {
        panel.Children.Clear();
        foreach (var hex in hexes)
        {
            var swatch = new Border
            {
                Width = 28,
                Height = 28,
                Margin = new Thickness(2, 0, 2, 0),
                BorderBrush = System.Windows.Media.Brushes.Gray,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(3),
                Background = new System.Windows.Media.SolidColorBrush(
                    ParseColor(hex, System.Windows.Media.Colors.Transparent)),
                ToolTip = hex,
                Cursor = System.Windows.Input.Cursors.Hand,
                Tag = hex,
            };
            swatch.MouseLeftButtonUp += (s, _) =>
            {
                target.Text = (string)((Border)s).Tag;
                target.Focus();
                target.SelectAll();
            };
            panel.Children.Add(swatch);
        }
    }

    /// <summary>テキストボックスの内容が有効な色なら、プレビューの四角にその色を出す。</summary>
    private static void UpdateColorPreview(Border preview, string text)
    {
        if (preview == null) return;
        preview.Background = TryParseHexColor(text, out var color)
            ? new System.Windows.Media.SolidColorBrush(color)
            : System.Windows.Media.Brushes.Transparent;
    }

    private static bool TryParseHexColor(string? text, out System.Windows.Media.Color color)
    {
        color = default;
        try
        {
            if (string.IsNullOrWhiteSpace(text)) return false;
            var obj = System.Windows.Media.ColorConverter.ConvertFromString(text.Trim());
            if (obj is System.Windows.Media.Color c)
            {
                color = c;
                return true;
            }
        }
        catch
        {
            // 変換できない文字列は「無効な色」として扱う
        }
        return false;
    }

    private static System.Windows.Media.Color ParseColor(
        string hex, System.Windows.Media.Color fallback) =>
        TryParseHexColor(hex, out var c) ? c : fallback;

    // ------------------------------------------------------------------
    // アカウント / カレンダー
    // ------------------------------------------------------------------
    private AccountSettings? SelectedAccount =>
        AccountsList.SelectedItem is string label
            ? _settings.Accounts.FirstOrDefault(a => DisplayLabel(a) == label)
            : null;

    private static string DisplayLabel(AccountSettings a) =>
        string.IsNullOrEmpty(a.Email) ? "(メール不明)" : a.Email;

    private void RefreshAccountsList()
    {
        var selected = SelectedAccount;
        AccountsList.Items.Clear();
        foreach (var a in _settings.Accounts) AccountsList.Items.Add(DisplayLabel(a));
        if (selected != null)
        {
            int idx = _settings.Accounts.IndexOf(selected);
            if (idx >= 0) AccountsList.SelectedIndex = idx;
        }
        else if (AccountsList.Items.Count > 0)
        {
            AccountsList.SelectedIndex = 0;
        }
        BuildCalendarsPanel();
    }

    private void AccountsList_SelectionChanged(object sender, SelectionChangedEventArgs e) =>
        BuildCalendarsPanel();

    private void BuildCalendarsPanel()
    {
        CalendarsPanel.Children.Clear();
        var account = SelectedAccount;
        if (account == null)
        {
            CalendarsPanel.Children.Add(new TextBlock
            {
                Text = "アカウントが選択されていません。",
                Foreground = System.Windows.Media.Brushes.Gray,
            });
            return;
        }

        foreach (var cal in account.Calendars)
        {
            var row = new StackPanel { Orientation = System.Windows.Controls.Orientation.Horizontal, Margin = new Thickness(0, 2, 0, 2) };

            var check = new System.Windows.Controls.CheckBox
            {
                IsChecked = cal.Visible,
                VerticalAlignment = System.Windows.VerticalAlignment.Center,
                Tag = cal,
            };
            check.Checked += (s, _) => ((CalendarSettings)((System.Windows.Controls.CheckBox)s).Tag).Visible = true;
            check.Unchecked += (s, _) => ((CalendarSettings)((System.Windows.Controls.CheckBox)s).Tag).Visible = false;
            row.Children.Add(check);

            row.Children.Add(new TextBlock
            {
                Text = cal.Summary,
                Width = 280,
                VerticalAlignment = System.Windows.VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
                Margin = new Thickness(6, 0, 6, 0),
            });

            var colorBox = new System.Windows.Controls.TextBox
            {
                Text = cal.ColorOverride ?? "",
                Width = 84,
                Tag = cal,
                ToolTip = $"空欄なら Google の色（{cal.BackgroundColor}）を使います",
            };
            colorBox.TextChanged += (s, _) =>
            {
                var box = (System.Windows.Controls.TextBox)s;
                var target = (CalendarSettings)box.Tag;
                target.ColorOverride = string.IsNullOrWhiteSpace(box.Text) ? null : box.Text.Trim();
            };
            row.Children.Add(colorBox);

            CalendarsPanel.Children.Add(row);
        }

        if (account.Calendars.Count == 0)
        {
            CalendarsPanel.Children.Add(new TextBlock
            {
                Text = "カレンダーがまだ取得されていません。「カレンダー一覧を再取得」を押してください。",
                Foreground = System.Windows.Media.Brushes.Gray,
                TextWrapping = TextWrapping.Wrap,
            });
        }
    }

    /// <summary>OAuth に必要なクライアントID/シークレットを先に設定へ反映して保存する。</summary>
    private void PersistClientCredentials()
    {
        _settings.ClientId = ClientIdBox.Text.Trim();
        _settings.ClientSecretEncrypted = SettingsService.Protect(ClientSecretBox.Password);
        SettingsService.Save(_settings);
    }

    private async void AddAccountButton_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            AddAccountButton.IsEnabled = false;
            StatusText.Text = "ブラウザで Google にログインして許可してください…";
            PersistClientCredentials();

            var account = await _google.AuthorizeNewAccountAsync();

            // 同じメールアドレスが既にあれば差し替える（再連携）
            var existing = _settings.Accounts.FirstOrDefault(a => a.Email == account.Email && account.Email.Length > 0);
            if (existing != null)
            {
                account.Calendars = existing.Calendars;
                _settings.Accounts.Remove(existing);
            }
            _settings.Accounts.Add(account);
            SettingsService.Save(_settings);

            // カレンダー一覧を取得して取り込む
            await LoadCalendarsIntoAsync(account);
            SettingsService.Save(_settings);
            RefreshAccountsList();
            StatusText.Text = $"アカウント {account.Email} を連携しました。";
        }
        catch (Exception ex)
        {
            StatusText.Text = $"連携に失敗しました：{ex.Message}";
        }
        finally
        {
            AddAccountButton.IsEnabled = true;
        }
    }

    private void RemoveAccountButton_Click(object sender, RoutedEventArgs e)
    {
        var account = SelectedAccount;
        if (account == null) return;
        if (System.Windows.MessageBox.Show(
                $"アカウント {account.Email} の連携を削除しますか？",
                "確認", MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK)
            return;
        _settings.Accounts.Remove(account);
        SettingsService.Save(_settings);
        RefreshAccountsList();
        StatusText.Text = "アカウントを削除しました。";
    }

    private async void ReloadCalendarsButton_Click(object sender, RoutedEventArgs e)
    {
        var account = SelectedAccount;
        if (account == null) return;
        try
        {
            StatusText.Text = "カレンダー一覧を取得中…";
            await LoadCalendarsIntoAsync(account);
            SettingsService.Save(_settings);
            BuildCalendarsPanel();
            StatusText.Text = "カレンダー一覧を更新しました。";
        }
        catch (Exception ex)
        {
            StatusText.Text = $"取得に失敗しました：{ex.Message}";
        }
    }

    /// <summary>calendarList を取得し、既存の表示ON/OFFと色上書きを保持したままマージする。</summary>
    private async Task LoadCalendarsIntoAsync(AccountSettings account)
    {
        var fresh = await _google.GetCalendarListAsync(account);
        foreach (var cal in fresh)
        {
            var old = account.Calendars.FirstOrDefault(c => c.Id == cal.Id);
            if (old != null)
            {
                cal.Visible = old.Visible;
                cal.ColorOverride = old.ColorOverride;
            }
        }
        account.Calendars = fresh;
    }

    // ------------------------------------------------------------------
    // その他コントロール
    // ------------------------------------------------------------------
    private void OpacitySlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (OpacityValueText != null) OpacityValueText.Text = $"{e.NewValue:0}%";
    }

    private void ResetPositionButton_Click(object sender, RoutedEventArgs e)
    {
        PosLeftBox.Text = "40";
        PosTopBox.Text = "40";
        PosWidthBox.Text = "760";
        PosHeightBox.Text = "420";
    }

    private void CancelButton_Click(object sender, RoutedEventArgs e) => Close();

    /// <summary>
    /// Esc = 保存せずに閉じる、Enter = 保存して閉じる（確定）。
    /// ボタンにフォーカスがあるときの Enter は、そのボタンの既定動作に任せる
    /// （キャンセルにフォーカスして Enter したらキャンセルになる、という
    /// Windows の標準的な振る舞いを壊さないため）。
    /// </summary>
    private void Window_PreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == System.Windows.Input.Key.Escape)
        {
            e.Handled = true;
            Close();
        }
        else if (e.Key == System.Windows.Input.Key.Enter)
        {
            if (e.OriginalSource is System.Windows.Controls.Button) return;
            e.Handled = true;
            SaveButton_Click(SaveButton, new RoutedEventArgs());
        }
    }

    /// <summary>同梱の README（使い方）を開く。無ければ GitHub のリポジトリを開く。</summary>
    private void OpenGuideButton_Click(object sender, RoutedEventArgs e) =>
        OpenBundledDoc("README.txt", "https://github.com/chika0309/TinyCalendarWidget");

    /// <summary>同梱の Google 連携ガイドを開く。無ければ GitHub 上の同ファイルを開く。</summary>
    private void OpenGoogleGuideButton_Click(object sender, RoutedEventArgs e) =>
        OpenBundledDoc("SETUP-GOOGLE.txt",
            "https://github.com/chika0309/TinyCalendarWidget/blob/main/app/SETUP-GOOGLE.md");

    private void OpenBundledDoc(string fileName, string fallbackUrl)
    {
        string local = System.IO.Path.Combine(AppContext.BaseDirectory, fileName);
        string target = System.IO.File.Exists(local) ? local : fallbackUrl;
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
            {
                FileName = target,
                UseShellExecute = true,
            });
        }
        catch
        {
            StatusText.Text = $"手順を開けませんでした。場所: {target}";
        }
    }

    // ------------------------------------------------------------------
    // アップデート確認
    // ------------------------------------------------------------------
    private async void CheckUpdateButton_Click(object sender, RoutedEventArgs e)
    {
        CheckUpdateButton.IsEnabled = false;
        UpdateStatusText.Text = "確認中…";
        try
        {
            string? newer;
            if (_mainWindow != null)
            {
                newer = await _mainWindow.CheckForUpdateNowAsync();
            }
            else
            {
                var tag = await UpdateChecker.FetchLatestTagAsync();
                newer = UpdateChecker.NewerVersion(tag);
                _settings.LastUpdateCheckUtc = DateTime.UtcNow;
                _settings.LatestKnownVersion = newer ?? "";
                SettingsService.Save(_settings);
            }
            UpdateStatusText.Text = newer != null
                ? $"新しいバージョン {newer} があります。下のボタンからダウンロードページを開けます。"
                : "お使いのバージョンが最新です。";
        }
        finally
        {
            CheckUpdateButton.IsEnabled = true;
        }
    }

    private void OpenReleasesButton_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
            {
                FileName = UpdateChecker.ReleasesPageUrl,
                UseShellExecute = true,
            });
        }
        catch
        {
            UpdateStatusText.Text = $"ブラウザで開けませんでした。URL: {UpdateChecker.ReleasesPageUrl}";
        }
    }

    private void SaveButton_Click(object sender, RoutedEventArgs e)
    {
        // 入力欄に残ったままの iCal があれば、先に自動追加／警告を行う
        if (!HandlePendingICalInput()) return;

        PersistClientCredentials();

        _settings.ViewMode = ViewModeBox.SelectedIndex == 1 ? "list" : "calendar";
        _settings.Weeks = WeeksBox.SelectedIndex switch { 1 => 3, 2 => 4, _ => 2 };
        _settings.FontScalePercent = FontScaleBox.SelectedIndex switch { 1 => 125, 2 => 150, 3 => 175, _ => 100 };
        _settings.RefreshMinutes = RefreshBox.SelectedIndex switch { 0 => 15, 2 => 60, _ => 30 };
        _settings.BackgroundColor = string.IsNullOrWhiteSpace(BgColorBox.Text) ? "#20242B" : BgColorBox.Text.Trim();
        _settings.ForegroundColor = string.IsNullOrWhiteSpace(FgColorBox.Text) ? "#FFFFFF" : FgColorBox.Text.Trim();
        if (double.TryParse(FontSizeBox.Text, out var fs) && fs is >= 8 and <= 24)
            _settings.FontSize = fs;
        _settings.Opacity = Math.Clamp(OpacitySlider.Value / 100.0, 0.0, 1.0);
        _settings.ClickThrough = ClickThroughCheck.IsChecked == true;
        _settings.UseDesktopAttach = DesktopAttachCheck.IsChecked == true;
        _settings.AutoStart = AutoStartCheck.IsChecked == true;

        _settings.WindowLeft = double.TryParse(PosLeftBox.Text, out var l) ? l : null;
        _settings.WindowTop = double.TryParse(PosTopBox.Text, out var t) ? t : null;
        if (double.TryParse(PosWidthBox.Text, out var w) && w > 200) _settings.WindowWidth = w;
        if (double.TryParse(PosHeightBox.Text, out var h) && h > 150) _settings.WindowHeight = h;

        SettingsService.Save(_settings);
        SettingsService.ApplyAutoStart(_settings.AutoStart);
        Close();
    }
}
