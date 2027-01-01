using System.Drawing;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using WinForms = System.Windows.Forms;

namespace CalendarWidget;

public partial class MainWindow : Window
{
    private AppSettings _settings;
    private readonly GoogleService _google;
    private readonly DispatcherTimer _timer = new();
    private WinForms.NotifyIcon? _notifyIcon;
    private WinForms.ToolStripMenuItem? _clickThroughMenuItem;
    private WinForms.ToolStripMenuItem? _listViewMenuItem;

    /// <summary>実際に使うフォントサイズ（基本サイズ × 文字倍率）。</summary>
    private double EffFontSize =>
        _settings.FontSize * (_settings.FontScalePercent is 100 or 125 or 150 or 175
            ? _settings.FontScalePercent
            : 100) / 100.0;

    // ドラッグ完了直後のセルクリック（詳細窓が開く）を1回だけ抑止する
    private bool _suppressNextCellClick;

    private List<CalendarEventItem> _events = new();
    private Dictionary<DateOnly, string> _holidays = new();
    private DateTime _anchorSunday;
    private bool _refreshing;
    private bool _exitRequested;
    private bool _attachedToDesktop;
    // 最大化からの復帰処理中に Location/SizeChanged で保存済みの正常な
    // 位置・サイズを上書きしないためのガード
    private bool _restoringGeometry;

    public MainWindow()
    {
        InitializeComponent();

        _settings = SettingsService.Load();
        _google = new GoogleService(_settings);

        // 自動起動がオンなら、起動のたびに今の exe の場所で登録し直す。
        // バージョン更新やフォルダ移動で登録先パスが切れると、設定がオンでも
        // OS 起動時に起動しなくなるため、一度手動起動すれば自己修復する
        if (_settings.AutoStart) SettingsService.ApplyAutoStart(true);
        SettingsService.LogStartup(_settings.AutoStart);

        // 表示アンカーは「今週の日曜日」
        var today = DateTime.Today;
        _anchorSunday = today.AddDays(-(int)today.DayOfWeek);

        RestoreWindowPosition();
        EnsureOnScreen();
        ApplyVisualSettings();
        BuildWeekdayHeader();
        VersionText.Text = "v" + UpdateChecker.CurrentVersion;

        // オフラインキャッシュを先に描いて、起動直後から予定が見えるようにする。
        // ただし、すでに削除されたアカウントや、表示を外したカレンダーの予定は
        // キャッシュに残っていても表示しない（現在の設定に残っている分だけ使う）。
        var cache = SettingsService.LoadEventCache();
        if (cache != null) _events = FilterToConfiguredSources(cache.Events);
        BuildCalendar();

        StateChanged += MainWindow_StateChanged;
        Loaded += MainWindow_Loaded;
        Closing += MainWindow_Closing;
        LocationChanged += (_, _) => SaveWindowPosition();
        SizeChanged += (_, _) => SaveWindowPosition();
        // フォーカスを失ったら最背面へ沈める（貼り付けモード中は除く）
        Deactivated += (_, _) =>
        {
            if (!_attachedToDesktop) DesktopAttacher.SendToBottom(this);
        };

        _timer.Tick += async (_, _) => await RefreshAsync();
    }

    /// <summary>現在の設定に残っている取得元（表示中のカレンダー）の予定だけに絞る。
    /// アカウント削除やカレンダーの非表示化が、キャッシュ経由で表示に残らないようにするため。</summary>
    private List<CalendarEventItem> FilterToConfiguredSources(List<CalendarEventItem> events)
    {
        return events.Where(ev =>
        {
            if (!string.IsNullOrEmpty(ev.AccountId))
            {
                var account = _settings.Accounts.FirstOrDefault(a => a.Id == ev.AccountId);
                return account != null &&
                       account.Calendars.Any(c => c.Id == ev.CalendarId && c.Visible);
            }
            // iCal 由来（CalendarId は "ical:" + フィード名）
            return _settings.ICalCalendars.Any(f => f.Visible && ev.CalendarId == "ical:" + f.Name);
        }).ToList();
    }

    // ------------------------------------------------------------------
    // 起動・終了まわり
    // ------------------------------------------------------------------
    private async void MainWindow_Loaded(object sender, RoutedEventArgs e)
    {
        CreateTrayIcon();
        EnsureOnScreen();

        // 表示方式（v0.0.4〜）：
        // 既定は SetParent による貼り付けを行わず、通常のトップレベル
        // ウィンドウとして最背面に置く。透明ウィンドウを WorkerW の子に
        // すると環境によって一切描画されなくなる問題への対処。
        // 設定で UseDesktopAttach が有効な場合のみ、試験的な貼り付けを試し、
        // 失敗したら最背面方式にフォールバックする。
        Topmost = false;
        if (_settings.UseDesktopAttach)
        {
            _attachedToDesktop = DesktopAttacher.TryAttachToWorkerW(this);
            if (!_attachedToDesktop)
                DesktopAttacher.SendToBottom(this);
        }
        else
        {
            _attachedToDesktop = false;
            DesktopAttacher.SendToBottom(this);
        }
        if (_settings.ClickThrough)
            DesktopAttacher.SetClickThrough(this, true);

        StartTimer();
        await RefreshAsync();
        _ = CheckForUpdateThrottledAsync();
    }

    /// <summary>前回確認から12時間以上あいていれば、GitHub Releases で新版を確認する。</summary>
    private async Task CheckForUpdateThrottledAsync()
    {
        if (_settings.LastUpdateCheckUtc is { } last &&
            DateTime.UtcNow - last < TimeSpan.FromHours(12))
        {
            return;
        }
        await CheckForUpdateNowAsync();
    }

    /// <summary>今すぐアップデート確認を行い、結果を設定に残して ⚙ の色に反映する。</summary>
    public async Task<string?> CheckForUpdateNowAsync()
    {
        var tag = await UpdateChecker.FetchLatestTagAsync();
        _settings.LastUpdateCheckUtc = DateTime.UtcNow;
        var newer = UpdateChecker.NewerVersion(tag);
        _settings.LatestKnownVersion = newer ?? "";
        SettingsService.Save(_settings);
        ApplyVisualSettings();
        return newer;
    }

    private void MainWindow_Closing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        if (!_exitRequested)
        {
            // 閉じるボタン等では終了せず隠す（常駐アプリ）
            e.Cancel = true;
            Hide();
            return;
        }
        SaveWindowPosition();
        SettingsService.Save(_settings);
        _timer.Stop();
        if (_notifyIcon != null)
        {
            _notifyIcon.Visible = false;
            _notifyIcon.Dispose();
        }
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        // ハンドル確定後に位置を復元し直す（貼り付け前）
        RestoreWindowPosition();

        // OS の最大化（上端スナップ／Win+↑／ディスプレイ変化など）を無効にする
        DesktopAttacher.DisableMaximize(this);

        // 四辺・四隅のどこからでもリサイズできるよう WM_NCHITTEST を処理する
        var source = HwndSource.FromHwnd(new WindowInteropHelper(this).Handle);
        source?.AddHook(WndProc);
    }

    // ------------------------------------------------------------------
    // リサイズ（四辺・四隅のどこからでも）
    // ------------------------------------------------------------------
    private const int WmNcHitTest = 0x0084;
    private const int WmSysCommand = 0x0112;
    private const int ScMaximize = 0xF030;

    // WM_NCHITTEST の戻り値（リサイズ用）
    private const int HtLeft = 10;
    private const int HtRight = 11;
    private const int HtTop = 12;
    private const int HtTopLeft = 13;
    private const int HtTopRight = 14;
    private const int HtBottom = 15;
    private const int HtBottomLeft = 16;
    private const int HtBottomRight = 17;

    /// <summary>リサイズと判定する端からの距離（DIP）。</summary>
    private const double ResizeBorderDip = 8.0;

    /// <summary>
    /// ウィンドウの端 8 DIP 以内ならリサイズ用のヒットコードを返し、
    /// OS の標準リサイズ処理に乗せる。それ以外は既定処理に任せる。
    /// クリック透過中はマウス自体が素通りするので何もしない。
    /// </summary>
    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        // 最大化コマンド自体を握りつぶす（スタイル除去と合わせた二重の防止）。
        // 下位4bitはシステムが使うためマスクして比べる。最小化は止めない。
        if (msg == WmSysCommand && (wParam.ToInt64() & 0xFFF0) == ScMaximize)
        {
            SettingsService.LogWindow("SC_MAXIMIZE を抑止");
            handled = true;
            return IntPtr.Zero;
        }

        if (msg == WmNcHitTest &&
            WindowState == WindowState.Normal &&
            !_settings.ClickThrough)
        {
            // lParam はスクリーン座標（下位16bit=X、上位16bit=Y、符号付き）
            long lp = lParam.ToInt64();
            int screenX = (short)(lp & 0xFFFF);
            int screenY = (short)((lp >> 16) & 0xFFFF);
            // PointFromScreen で DIP（デバイス非依存）座標へ変換する（DPI 対応）
            var pt = PointFromScreen(new System.Windows.Point(screenX, screenY));

            double w = ActualWidth, h = ActualHeight;
            if (w > 0 && h > 0)
            {
                bool left = pt.X < ResizeBorderDip;
                bool right = pt.X >= w - ResizeBorderDip;
                bool top = pt.Y < ResizeBorderDip;
                bool bottom = pt.Y >= h - ResizeBorderDip;

                int code =
                    left && top ? HtTopLeft :
                    right && top ? HtTopRight :
                    left && bottom ? HtBottomLeft :
                    right && bottom ? HtBottomRight :
                    left ? HtLeft :
                    right ? HtRight :
                    top ? HtTop :
                    bottom ? HtBottom :
                    0;
                if (code != 0)
                {
                    handled = true;
                    return new IntPtr(code);
                }
            }
        }
        return IntPtr.Zero;
    }

    /// <summary>
    /// 防止をすり抜けて最大化された場合の自動復帰（最後の砦）。
    /// SaveWindowPosition は通常状態でしか保存しないので、保存済みの
    /// 位置・サイズは最大化前の正常な値のまま残っている。
    /// </summary>
    private void MainWindow_StateChanged(object? sender, EventArgs e)
    {
        if (WindowState == WindowState.Minimized)
        {
            SettingsService.LogWindow("最小化");
            return;
        }
        if (WindowState != WindowState.Maximized) return;

        SettingsService.LogWindow("最大化を検知、元のサイズ・位置へ自動復帰");
        // 状態変化の最中に戻すと再入するため、いったんキューに積む
        Dispatcher.BeginInvoke(new Action(() =>
        {
            if (WindowState == WindowState.Maximized) RestoreGeometry(log: false);
        }), DispatcherPriority.Background);
    }

    /// <summary>
    /// 終了せずに元のサイズ・位置へ戻す（右クリック／トレイメニュー用）。
    /// クリック透過はここでは解除しない（救済メニューの役割）。
    /// </summary>
    private void RestoreGeometry(bool log = true)
    {
        if (log) SettingsService.LogWindow("元のサイズ・位置に戻す（手動）");
        _restoringGeometry = true;
        try
        {
            if (!IsVisible) Show();
            WindowState = WindowState.Normal;
            Topmost = false;
            RestoreWindowPosition();
            EnsureOnScreen();
        }
        finally
        {
            _restoringGeometry = false;
        }
        if (!_attachedToDesktop) DesktopAttacher.SendToBottom(this);
    }

    private void ExitApp()
    {
        _exitRequested = true;
        Close();
        System.Windows.Application.Current.Shutdown();
    }

    // ------------------------------------------------------------------
    // トレイアイコン
    // ------------------------------------------------------------------
    private void CreateTrayIcon()
    {
        // トレイアイコンは実行ファイルに埋め込まれたアイコン（icon.ico）を使う。
        // 取れない環境では標準アイコンにフォールバックする。
        System.Drawing.Icon trayIcon;
        try
        {
            trayIcon = System.Drawing.Icon.ExtractAssociatedIcon(Environment.ProcessPath ?? "")
                       ?? SystemIcons.Application;
        }
        catch
        {
            trayIcon = SystemIcons.Application;
        }

        _notifyIcon = new WinForms.NotifyIcon
        {
            Icon = trayIcon,
            Text = "TinyCalendar Widget",
            Visible = true,
        };

        var menu = new WinForms.ContextMenuStrip();
        menu.Items.Add("表示/非表示", null, (_, _) => ToggleVisibility());
        menu.Items.Add("更新", null, async (_, _) => await RefreshAsync());
        menu.Items.Add("通常表示で前に出す（救済）", null, (_, _) => RescueShow());
        menu.Items.Add("元のサイズ・位置に戻す", null, (_, _) => RestoreGeometry());
        menu.Items.Add("設定", null, (_, _) => OpenSettings());
        _listViewMenuItem = new WinForms.ToolStripMenuItem("リスト表示")
        {
            Checked = _settings.ViewMode == "list",
            CheckOnClick = false,
        };
        _listViewMenuItem.Click += (_, _) => SetViewMode(_settings.ViewMode != "list");
        menu.Items.Add(_listViewMenuItem);
        _clickThroughMenuItem = new WinForms.ToolStripMenuItem("クリック透過 ON/OFF")
        {
            Checked = _settings.ClickThrough,
            CheckOnClick = false,
        };
        _clickThroughMenuItem.Click += (_, _) => ToggleClickThrough();
        menu.Items.Add(_clickThroughMenuItem);
        menu.Items.Add(new WinForms.ToolStripSeparator());
        menu.Items.Add("終了", null, (_, _) => ExitApp());

        // 開くたびに現在値へ同期する（右クリック／設定画面で変えられた場合に備えて）
        menu.Opening += (_, _) =>
        {
            if (_listViewMenuItem != null) _listViewMenuItem.Checked = _settings.ViewMode == "list";
            if (_clickThroughMenuItem != null) _clickThroughMenuItem.Checked = _settings.ClickThrough;
        };
        _notifyIcon.ContextMenuStrip = menu;
        // 左クリック（シングル）は表示/非表示の切り替え（ユーザーの選択）。
        // ダブルクリックに同じ処理を重ねると2回切り替わって打ち消し合うため、
        // DoubleClick ハンドラは付けない。
        // ボタンの種類を見るため Click ではなく MouseClick を使う。
        _notifyIcon.MouseClick += (_, args) =>
        {
            if (args.Button == WinForms.MouseButtons.Left)
                ToggleVisibility();
        };
    }

    /// <summary>表示アンカーを今週の日曜日に戻して再取得・再描画する。</summary>
    private async Task GoToTodayAsync()
    {
        var today = DateTime.Today;
        _anchorSunday = today.AddDays(-(int)today.DayOfWeek);
        await RefreshAsync();
    }

    private void ToggleVisibility()
    {
        if (IsVisible) Hide();
        else
        {
            Show();
            // 最小化されたまま隠れていた場合も通常状態で戻す
            if (WindowState != WindowState.Normal) WindowState = WindowState.Normal;
            Activate();
            // 再表示時も最背面方式なら沈めておく（貼り付け中は除く）
            if (!_attachedToDesktop) DesktopAttacher.SendToBottom(this);
        }
    }

    /// <summary>
    /// 救済表示：ウィンドウが見えなくなったとき（クリック透過で触れない、
    /// 画面外にずれた、最背面に沈んだ等）に、通常表示で必ず目に見える
    /// 位置・状態に戻す。クリック透過は解除し、位置が画面外なら 40,40 に戻し、
    /// 一時的に前面へ出す（その後フォーカスを失えば再び最背面へ沈む）。
    /// </summary>
    private void RescueShow()
    {
        if (_settings.ClickThrough)
        {
            _settings.ClickThrough = false;
            DesktopAttacher.SetClickThrough(this, false);
            if (_clickThroughMenuItem != null) _clickThroughMenuItem.Checked = false;
        }

        Show();
        WindowState = WindowState.Normal;

        if (!IntersectsAnyScreen())
        {
            Left = 40;
            Top = 40;
        }

        // 一時的に最前面へ出してユーザーが見つけられるようにする
        Topmost = true;
        Activate();
        Topmost = false;

        SettingsService.Save(_settings);
    }

    /// <summary>
    /// 現在のウィンドウ位置が、いずれかの画面の作業領域と
    /// 十分に（50×50 以上）重なっているかどうか。
    /// WPF の Left/Top は DIP、Screen の座標は物理ピクセルなので、
    /// 可能な範囲で TransformToDevice の倍率を使って概算変換する。
    /// </summary>
    private bool IntersectsAnyScreen()
    {
        try
        {
            double l = Left, t = Top;
            double w = ActualWidth > 0 ? ActualWidth : Width;
            double h = ActualHeight > 0 ? ActualHeight : Height;
            if (double.IsNaN(l) || double.IsNaN(t) ||
                double.IsNaN(w) || double.IsNaN(h) || w <= 0 || h <= 0)
                return true; // 位置が未確定なら触らない

            double scaleX = 1.0, scaleY = 1.0;
            var source = PresentationSource.FromVisual(this);
            if (source?.CompositionTarget != null)
            {
                scaleX = source.CompositionTarget.TransformToDevice.M11;
                scaleY = source.CompositionTarget.TransformToDevice.M22;
                if (scaleX <= 0) scaleX = 1.0;
                if (scaleY <= 0) scaleY = 1.0;
            }

            var rect = new System.Drawing.Rectangle(
                (int)(l * scaleX), (int)(t * scaleY),
                (int)(w * scaleX), (int)(h * scaleY));
            foreach (var screen in WinForms.Screen.AllScreens)
            {
                var inter = System.Drawing.Rectangle.Intersect(rect, screen.WorkingArea);
                if (inter.Width >= 50 && inter.Height >= 50) return true;
            }
            return false;
        }
        catch
        {
            return true; // 判定に失敗したら位置はいじらない
        }
    }

    /// <summary>画面外に保存されていたら、見える位置（40,40）に戻す。</summary>
    private void EnsureOnScreen()
    {
        if (!IntersectsAnyScreen())
        {
            Left = 40;
            Top = 40;
        }
    }

    private void ToggleClickThrough()
    {
        _settings.ClickThrough = !_settings.ClickThrough;
        DesktopAttacher.SetClickThrough(this, _settings.ClickThrough);
        if (_clickThroughMenuItem != null) _clickThroughMenuItem.Checked = _settings.ClickThrough;
        SettingsService.Save(_settings);
    }

    // ------------------------------------------------------------------
    // ヘッダーのボタン / ドラッグ
    // ------------------------------------------------------------------
    private async void RefreshButton_Click(object sender, RoutedEventArgs e) => await RefreshAsync();

    private void SettingsButton_Click(object sender, RoutedEventArgs e) => OpenSettings();

    // ------------------------------------------------------------------
    // 表示期間の前後移動（ヘッダーの「＜」「＞」は1週単位）
    // ------------------------------------------------------------------
    private async void PrevWeekButton_Click(object sender, RoutedEventArgs e) =>
        await NavigateAsync(-7);

    private async void NextWeekButton_Click(object sender, RoutedEventArgs e) =>
        await NavigateAsync(7);

    private async void TodayButton_Click(object sender, RoutedEventArgs e) =>
        await GoToTodayAsync();

    /// <summary>アンカー（表示開始の日曜日）をずらして再取得・再描画する。</summary>
    private async Task NavigateAsync(int days)
    {
        _anchorSunday = _anchorSunday.AddDays(days);
        await RefreshAsync();
    }

    /// <summary>
    /// 期間テキストのクリックで月ジャンプ窓を開く。
    /// 選ばれた月は、その月の1日を含む週の日曜日をアンカーにして表示する。
    /// </summary>
    private async void RangeText_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        var win = new MonthJumpWindow(_anchorSunday) { Owner = this };
        if (win.ShowDialog() == true && win.SelectedDate.HasValue)
        {
            var first = win.SelectedDate.Value;
            _anchorSunday = first.AddDays(-(int)first.DayOfWeek);
            await RefreshAsync();
        }
    }

    // ------------------------------------------------------------------
    // ウィジェットの右クリックメニュー（ヘッダーから外した機能の受け皿）
    // ------------------------------------------------------------------
    private void WidgetContextMenu_Opened(object sender, RoutedEventArgs e)
    {
        // ContextMenu 内の要素はウィンドウの名前スコープ外なので、
        // Tag でクリック透過メニュー項目を探してチェック状態を同期する
        if (sender is System.Windows.Controls.ContextMenu menu)
        {
            foreach (var item in menu.Items)
            {
                if (item is not System.Windows.Controls.MenuItem mi) continue;
                if ((mi.Tag as string) == "ClickThrough")
                    mi.IsChecked = _settings.ClickThrough;
                else if ((mi.Tag as string) == "ListView")
                    mi.IsChecked = _settings.ViewMode == "list";
            }
        }
    }

    private async void CtxRefresh_Click(object sender, RoutedEventArgs e) => await RefreshAsync();

    private void CtxAddEvent_Click(object sender, RoutedEventArgs e) => OpenEditorNew(DateTime.Today);

    private void CtxSettings_Click(object sender, RoutedEventArgs e) => OpenSettings();

    private async void CtxToday_Click(object sender, RoutedEventArgs e) => await GoToTodayAsync();

    private void CtxClickThrough_Click(object sender, RoutedEventArgs e)
    {
        // IsCheckable の MenuItem は Click 時点で IsChecked が切り替わっているので、
        // トグルではなくその値を設定として取り込む
        if (sender is System.Windows.Controls.MenuItem mi)
        {
            _settings.ClickThrough = mi.IsChecked;
            DesktopAttacher.SetClickThrough(this, _settings.ClickThrough);
            if (_clickThroughMenuItem != null) _clickThroughMenuItem.Checked = _settings.ClickThrough;
            SettingsService.Save(_settings);
        }
    }

    private void CtxListView_Click(object sender, RoutedEventArgs e)
    {
        // IsCheckable の MenuItem は Click 時点で IsChecked が切り替わっている
        if (sender is System.Windows.Controls.MenuItem mi)
            SetViewMode(mi.IsChecked);
    }

    /// <summary>表示形式（カレンダー／リスト）を切り替えて保存し、描き直す。</summary>
    private void SetViewMode(bool list)
    {
        _settings.ViewMode = list ? "list" : "calendar";
        if (_listViewMenuItem != null) _listViewMenuItem.Checked = list;
        SettingsService.Save(_settings);
        BuildCalendar();
    }

    private void CtxRestoreGeometry_Click(object sender, RoutedEventArgs e) => RestoreGeometry();

    private void CtxHide_Click(object sender, RoutedEventArgs e) => Hide();

    private void CtxExit_Click(object sender, RoutedEventArgs e) => ExitApp();

    private void OpenSettings()
    {
        var win = new SettingsWindow(_settings, _google, this) { Owner = this };
        win.ShowDialog();

        // 設定画面が同じインスタンスを書き換えて保存している前提で再適用する
        _settings = SettingsService.Load();
        RestoreWindowPosition();
        ApplyVisualSettings();
        if (_clickThroughMenuItem != null) _clickThroughMenuItem.Checked = _settings.ClickThrough;
        if (_listViewMenuItem != null) _listViewMenuItem.Checked = _settings.ViewMode == "list";
        DesktopAttacher.SetClickThrough(this, _settings.ClickThrough);
        StartTimer();
        BuildCalendar();
        _ = RefreshAsync();
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        // ヘッダー部分のドラッグで移動。
        // 注意：デスクトップ貼り付け中は SetParent の影響で DragMove が効かない/ずれる
        // 場合がある。その場合は設定画面の位置リセットを使う想定。
        if (e.OriginalSource is DependencyObject src && IsInHeader(src) && !_settings.ClickThrough)
        {
            try { DragMove(); } catch { /* 貼り付け中などは無視 */ }
        }
    }

    private bool IsInHeader(DependencyObject src)
    {
        DependencyObject? cur = src;
        while (cur != null)
        {
            // 期間テキストはクリックで月ジャンプを開くため、ドラッグ開始対象にしない
            // （MouseLeftButtonDown の DragMove と MouseLeftButtonUp のクリックが競合するため）
            if (cur == RangeText) return false;
            if (cur == HeaderGrid) return true;
            if (cur is System.Windows.Controls.Button) return false;
            cur = VisualTreeHelper.GetParent(cur);
        }
        return false;
    }

    // ------------------------------------------------------------------
    // 設定の適用
    // ------------------------------------------------------------------
    private void RestoreWindowPosition()
    {
        Width = _settings.WindowWidth > 0 ? _settings.WindowWidth : 760;
        Height = _settings.WindowHeight > 0 ? _settings.WindowHeight : 420;
        if (_settings.WindowLeft.HasValue && _settings.WindowTop.HasValue)
        {
            WindowStartupLocation = WindowStartupLocation.Manual;
            Left = _settings.WindowLeft.Value;
            Top = _settings.WindowTop.Value;
        }
    }

    private void SaveWindowPosition()
    {
        if (!IsLoaded || _restoringGeometry || WindowState != WindowState.Normal) return;
        // 貼り付け中（WorkerW の子）の座標は親基準の相対座標で、通常表示の
        // 位置として保存すると画面外に飛んでしまう。貼り付け中は Left/Top を
        // 保存せず、サイズだけを保存する。
        if (!_attachedToDesktop)
        {
            _settings.WindowLeft = Left;
            _settings.WindowTop = Top;
        }
        _settings.WindowWidth = ActualWidth > 0 ? ActualWidth : Width;
        _settings.WindowHeight = ActualHeight > 0 ? ActualHeight : Height;
    }

    private void ApplyVisualSettings()
    {
        var bg = ParseColor(_settings.BackgroundColor, Colors.Black);
        byte alpha = (byte)(Math.Clamp(_settings.Opacity, 0.0, 1.0) * 255);
        RootBorder.Background = new SolidColorBrush(
            System.Windows.Media.Color.FromArgb(alpha, bg.R, bg.G, bg.B));

        var fg = new SolidColorBrush(ParseColor(_settings.ForegroundColor, Colors.White));
        TitleText.Foreground = fg;
        TitleText.FontSize = EffFontSize + 2;
        RangeText.Foreground = fg;
        RangeText.FontSize = EffFontSize + 2;
        PrevWeekButton.Foreground = fg;
        NextWeekButton.Foreground = fg;
        TodayButton.Foreground = fg;
        RefreshButton.Foreground = fg;
        // 新版が見つかっている間は ⚙ を金色にする（他のアプリと同じ合図）
        bool hasUpdate = UpdateChecker.NewerVersion(
            string.IsNullOrEmpty(_settings.LatestKnownVersion) ? null : "v" + _settings.LatestKnownVersion) != null;
        SettingsButton.Foreground = hasUpdate
            ? new SolidColorBrush(System.Windows.Media.Color.FromRgb(0xFF, 0xD7, 0x00))
            : fg;
        SettingsButton.ToolTip = hasUpdate
            ? $"設定（新しいバージョン {_settings.LatestKnownVersion} があります）"
            : "設定";
        StatusText.Foreground = fg;
        StatusText.FontSize = Math.Max(9, EffFontSize - 2);

        // ラベルはアプリ名「TinyCalendarWidget」固定、期間は RangeText 側に分離する
        TitleText.Text = "TinyCalendarWidget";
        string from = _anchorSunday.ToString("M/d");
        string to = _anchorSunday.AddDays(_settings.Weeks * 7 - 1).ToString("M/d");
        RangeText.Text = $"{from}〜{to}";
    }

    private void StartTimer()
    {
        _timer.Stop();
        int minutes = _settings.RefreshMinutes is 15 or 30 or 60 ? _settings.RefreshMinutes : 30;
        _timer.Interval = TimeSpan.FromMinutes(minutes);
        _timer.Start();
    }

    // ------------------------------------------------------------------
    // 取得
    // ------------------------------------------------------------------
    public async Task RefreshAsync()
    {
        if (_refreshing) return;
        _refreshing = true;
        StatusText.Text = "更新中…";
        try
        {
            var from = _anchorSunday;
            var to = _anchorSunday.AddDays(_settings.Weeks * 7);

            // 祝日（失敗しても空で続行）
            _holidays = await HolidayService.GetHolidaysForRangeAsync(from, to.AddDays(-1));

            var fetched = new List<CalendarEventItem>();
            var errors = new List<string>();
            // 取得元ごとの件数サマリ（例：「iCal ○○: 12件」）。0件でも必ず表示し、
            // 「何も出ない＝アプリの故障か設定ミスか分からない」状態を作らない。
            var summaries = new List<string>();
            int sourceCount = 0;
            bool anySuccess = false;

            foreach (var account in _settings.Accounts)
            {
                foreach (var cal in account.Calendars.Where(c => c.Visible))
                {
                    sourceCount++;
                    try
                    {
                        var events = await _google.GetEventsAsync(account, cal, from, to);
                        fetched.AddRange(events);
                        anySuccess = true;
                        summaries.Add($"Google {cal.Summary}: {events.Count}件");
                    }
                    catch (Exception ex)
                    {
                        errors.Add($"{cal.Summary}: {ex.Message}");
                    }
                }
            }

            // iCal フィード（OAuth とは別経路。失敗しても全体は止めない）
            foreach (var feed in _settings.ICalCalendars.Where(f => f.Visible))
            {
                sourceCount++;
                try
                {
                    var events = await ICalService.GetEventsAsync(feed, from, to);
                    fetched.AddRange(events);
                    anySuccess = true;
                    summaries.Add($"iCal {feed.Name}: {events.Count}件");
                }
                catch (Exception ex)
                {
                    errors.Add($"iCal {feed.Name}: {ex.Message}");
                }
            }

            if (anySuccess)
            {
                _events = fetched;
                SettingsService.SaveEventCache(_events);
            }
            else if (sourceCount == 0)
            {
                // 取得元が1つも無い（アカウント削除・全カレンダー非表示など）場合は、
                // 前回の予定を残さず消す。残すと「連携を消したのに予定が見える」状態になる。
                _events = new List<CalendarEventItem>();
                SettingsService.SaveEventCache(_events);
            }

            BuildCalendar();

            if (!anySuccess)
            {
                if (_settings.Accounts.Count == 0 && _settings.ICalCalendars.Count == 0)
                {
                    StatusText.Text = "設定画面から Google アカウントを連携するか、iCal を追加してください。";
                }
                else if (sourceCount == 0)
                {
                    StatusText.Text = "表示するカレンダーが選択されていません。設定画面でカレンダーにチェックを入れてください。";
                }
                else
                {
                    StatusText.Text = $"取得に失敗しました：{string.Join(" / ", errors)}（前回の予定を表示しています）";
                }
            }
            else
            {
                var status = $"最終更新 {DateTime.Now:HH:mm}";
                if (summaries.Count > 0)
                    status += $"｜{string.Join(" / ", summaries)}";
                if (sourceCount > 0 && fetched.Count == 0)
                    status += "｜表示範囲内に予定がありません";
                if (errors.Count > 0)
                    status += $"（一部取得失敗：{string.Join(" / ", errors)}）";
                StatusText.Text = status;
            }
        }
        catch (Exception ex)
        {
            StatusText.Text = $"更新に失敗しました：{ex.Message}（前回の予定を表示しています）";
            BuildCalendar();
        }
        finally
        {
            _refreshing = false;
        }
    }

    // ------------------------------------------------------------------
    // カレンダー描画（グリッド／リスト）
    // ------------------------------------------------------------------
    private void BuildWeekdayHeader()
    {
        string[] names = { "日", "月", "火", "水", "木", "金", "土" };
        WeekdayGrid.Children.Clear();
        for (int i = 0; i < 7; i++)
        {
            var tb = new TextBlock
            {
                Text = names[i],
                HorizontalAlignment = System.Windows.HorizontalAlignment.Center,
                FontWeight = FontWeights.Bold,
                FontSize = EffFontSize,
                Foreground = i == 0
                    ? new SolidColorBrush(Colors.IndianRed)
                    : i == 6
                        ? new SolidColorBrush(Colors.SteelBlue)
                        : new SolidColorBrush(ParseColor(_settings.ForegroundColor, Colors.White)),
            };
            Grid.SetColumn(tb, i);
            WeekdayGrid.Children.Add(tb);
        }
    }

    /// <summary>予定を開始日ごとに寄せ、終日を先に・次に開始時刻順に並べる。</summary>
    private Dictionary<DateTime, List<CalendarEventItem>> GroupEventsByDate() =>
        _events
            .GroupBy(e => e.Start.Date)
            .ToDictionary(g => g.Key, g => g.OrderBy(e => e.IsAllDay ? 0 : 1).ThenBy(e => e.Start).ToList());

    private static string FormatEventTime(CalendarEventItem ev)
    {
        if (ev.IsAllDay) return "終日";
        string end = ev.End.Date > ev.Start.Date
            ? ev.End.ToString("M/d HH:mm")
            : ev.End.ToString("HH:mm");
        return $"{ev.Start:HH:mm}～{end}";
    }

    private void BuildCalendar()
    {
        ApplyVisualSettings();

        bool listMode = _settings.ViewMode == "list";
        WeekdayGrid.Visibility = listMode ? Visibility.Collapsed : Visibility.Visible;
        CalendarGrid.Visibility = listMode ? Visibility.Collapsed : Visibility.Visible;
        ListScroll.Visibility = listMode ? Visibility.Visible : Visibility.Collapsed;
        if (listMode)
        {
            BuildList();
            return;
        }

        BuildWeekdayHeader();
        CalendarGrid.Children.Clear();
        CalendarGrid.RowDefinitions.Clear();
        CalendarGrid.ColumnDefinitions.Clear();

        int weeks = _settings.Weeks is 2 or 3 or 4 ? _settings.Weeks : 2;
        for (int c = 0; c < 7; c++)
            CalendarGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        for (int r = 0; r < weeks; r++)
            CalendarGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        // 予定は開始日にだけ寄せる（日またぎ予定も開始日のみ表示）
        var byDate = GroupEventsByDate();

        bool needShadow = _settings.Opacity < 0.5;

        for (int i = 0; i < weeks * 7; i++)
        {
            var date = _anchorSunday.AddDays(i);
            int row = i / 7, col = i % 7;
            var cell = BuildDayCell(date, byDate, needShadow);
            Grid.SetRow(cell, row);
            Grid.SetColumn(cell, col);
            CalendarGrid.Children.Add(cell);
        }
    }

    /// <summary>
    /// リスト表示（アジェンダ形式）。期間・予定の寄せ方はカレンダー表示と同じで、
    /// 予定のある日・祝日・今日だけを日ごとの見出し付きで縦に並べる。
    /// 期間移動（＜＞⌂・月ジャンプ）と更新は BuildCalendar 経由でそのまま効く。
    /// </summary>
    private void BuildList()
    {
        ListPanel.Children.Clear();

        int weeks = _settings.Weeks is 2 or 3 or 4 ? _settings.Weeks : 2;
        var byDate = GroupEventsByDate();
        bool needShadow = _settings.Opacity < 0.5;
        var fgBrush = new SolidColorBrush(ParseColor(_settings.ForegroundColor, Colors.White));
        FrameworkElement? todayHeader = null;
        bool anySection = false;

        for (int i = 0; i < weeks * 7; i++)
        {
            var date = _anchorSunday.AddDays(i).Date;
            bool isToday = date == DateTime.Today;
            bool isHoliday = _holidays.TryGetValue(DateOnly.FromDateTime(date), out var holidayName);
            bool hasEvents = byDate.TryGetValue(date, out var dayEvents) && dayEvents.Count > 0;
            if (!hasEvents && !isHoliday && !isToday) continue;
            anySection = true;

            System.Windows.Media.Color dateColor =
                isHoliday || date.DayOfWeek == DayOfWeek.Sunday ? Colors.IndianRed :
                date.DayOfWeek == DayOfWeek.Saturday ? Colors.SteelBlue :
                ParseColor(_settings.ForegroundColor, Colors.White);

            // 日の見出し：「M/d（曜日）」＋（今日）＋祝日名
            var headerRow = new StackPanel
            {
                Orientation = System.Windows.Controls.Orientation.Horizontal,
            };
            string weekday = "日月火水木金土"[(int)date.DayOfWeek].ToString();
            var dateText = MakeText($"{date:M/d}（{weekday}）", EffFontSize + 1, needShadow);
            dateText.Foreground = new SolidColorBrush(dateColor);
            dateText.FontWeight = FontWeights.Bold;
            headerRow.Children.Add(dateText);

            if (isToday)
            {
                var todayText = MakeText("今日", EffFontSize, needShadow);
                todayText.Foreground = fgBrush;
                todayText.FontWeight = FontWeights.Bold;
                todayText.Margin = new Thickness(8, 0, 0, 0);
                headerRow.Children.Add(todayText);
            }
            if (isHoliday)
            {
                var h = MakeText(holidayName ?? "", EffFontSize, needShadow);
                h.Foreground = new SolidColorBrush(Colors.IndianRed);
                h.Margin = new Thickness(8, 0, 0, 0);
                headerRow.Children.Add(h);
            }

            var header = new Border
            {
                Background = isToday
                    ? new SolidColorBrush(System.Windows.Media.Color.FromArgb(70, 255, 200, 60))
                    : System.Windows.Media.Brushes.Transparent,
                CornerRadius = new CornerRadius(3),
                Padding = new Thickness(4, 2, 4, 2),
                Margin = new Thickness(0, 8, 0, 2),
                Child = headerRow,
            };
            if (hasEvents) AttachDayDetailClick(header, date, dayEvents!);
            if (isToday) todayHeader = header;
            ListPanel.Children.Add(header);

            if (!hasEvents)
            {
                if (isToday)
                {
                    var empty = MakeText("予定はありません", EffFontSize, needShadow);
                    empty.Foreground = fgBrush;
                    empty.Opacity = 0.65;
                    empty.Margin = new Thickness(14, 1, 0, 1);
                    ListPanel.Children.Add(empty);
                }
                continue;
            }

            foreach (var ev in dayEvents!)
            {
                var grid = new Grid();
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

                var bar = new Border
                {
                    Width = 4,
                    CornerRadius = new CornerRadius(2),
                    Background = new SolidColorBrush(ParseColor(ev.ColorHex, Colors.SteelBlue)),
                    Margin = new Thickness(4, 1, 7, 1),
                };
                Grid.SetColumn(bar, 0);
                grid.Children.Add(bar);

                var timeText = MakeText(FormatEventTime(ev), EffFontSize, needShadow);
                timeText.Foreground = fgBrush;
                // 「HH:mm～HH:mm」が収まる幅を確保してタイトルの左端を揃える
                // （日またぎの長い表記はこの幅を超えてその分だけ右へずれる）
                timeText.MinWidth = EffFontSize * 8.5;
                timeText.Margin = new Thickness(0, 0, 8, 0);
                timeText.VerticalAlignment = System.Windows.VerticalAlignment.Top;
                Grid.SetColumn(timeText, 1);
                grid.Children.Add(timeText);

                var titlePanel = new StackPanel();
                var titleText = MakeText(ev.Title, EffFontSize, needShadow);
                titleText.Foreground = fgBrush;
                titleText.TextWrapping = TextWrapping.Wrap;
                titlePanel.Children.Add(titleText);
                if (!string.IsNullOrWhiteSpace(ev.Location))
                {
                    var loc = MakeText($"📍 {ev.Location.Trim()}",
                        Math.Max(9, EffFontSize - 1), needShadow);
                    loc.Foreground = fgBrush;
                    loc.Opacity = 0.7;
                    loc.TextTrimming = TextTrimming.CharacterEllipsis;
                    titlePanel.Children.Add(loc);
                }
                Grid.SetColumn(titlePanel, 2);
                grid.Children.Add(titlePanel);

                var rowBorder = new Border
                {
                    // 透明でも背景が無いとマウスオーバー／クリックを拾えない
                    Background = System.Windows.Media.Brushes.Transparent,
                    Padding = new Thickness(2, 2, 2, 2),
                    Child = grid,
                };
                rowBorder.ToolTip = MakeDayToolTip(date, dayEvents!);
                ToolTipService.SetShowDuration(rowBorder, 30000);
                ToolTipService.SetInitialShowDelay(rowBorder, 350);
                ToolTipService.SetBetweenShowDelay(rowBorder, 100);
                AttachDayDetailClick(rowBorder, date, dayEvents!);
                ListPanel.Children.Add(rowBorder);
            }
        }

        if (!anySection)
        {
            var empty = MakeText("この期間の予定はありません", EffFontSize, needShadow);
            empty.Foreground = fgBrush;
            empty.Opacity = 0.65;
            empty.Margin = new Thickness(4, 8, 0, 0);
            ListPanel.Children.Add(empty);
            return;
        }

        // 今日が期間内にあれば、レイアウト後に今日の見出しまでスクロールする
        if (todayHeader != null)
        {
            var target = todayHeader;
            Dispatcher.BeginInvoke(new Action(() =>
            {
                try
                {
                    double y = target.TransformToAncestor(ListPanel)
                        .Transform(new System.Windows.Point(0, 0)).Y;
                    ListScroll.ScrollToVerticalOffset(Math.Max(0, y));
                }
                catch
                {
                    try { target.BringIntoView(); } catch { /* スクロールできなくても表示は続ける */ }
                }
            }), DispatcherPriority.Background);
        }
    }

    // ------------------------------------------------------------------
    // 予定の登録・編集・削除（Google カレンダーのみ。iCal は読み取り専用）
    // ------------------------------------------------------------------
    private List<CalendarChoice> WritableChoices()
    {
        var list = new List<CalendarChoice>();
        foreach (var account in _settings.Accounts)
            foreach (var cal in account.Calendars)
                list.Add(new CalendarChoice { Account = account, Calendar = cal });
        return list;
    }

    private AccountSettings? FindAccount(string accountId) =>
        _settings.Accounts.FirstOrDefault(a => a.Id == accountId);

    /// <summary>詳細窓を開き、追加・編集・削除のリクエストをここで処理する。</summary>
    private void OpenDayDetail(DateTime date, List<CalendarEventItem> dayEvents)
    {
        var win = new DayDetailWindow(date, dayEvents, WritableChoices().Count > 0) { Owner = this };
        win.AddRequested += d => { win.Close(); OpenEditorNew(d); };
        win.EditRequested += ev => { win.Close(); _ = OpenEditorEditAsync(ev); };
        win.DeleteRequested += ev => { win.Close(); _ = DeleteEventFlowAsync(ev); };
        win.Show();
    }

    private void OpenEditorNew(DateTime date)
    {
        var choices = WritableChoices();
        if (choices.Count == 0) return;
        var draft = new EventDraft
        {
            Start = date.AddHours(9),
            End = date.AddHours(10),
            ReminderMinutes = -1,
        };
        var editor = new EventEditorWindow("予定を追加", choices, choices[0], draft,
            allowCalendarSelect: true, allowRecurrenceEdit: true) { Owner = this };
        if (editor.ShowDialog() != true || editor.Selected == null) return;
        _ = InsertDraftAsync(editor.Selected, editor.Draft);
    }

    private async Task InsertDraftAsync(CalendarChoice choice, EventDraft draft)
    {
        try
        {
            await _google.InsertEventAsync(choice.Account, choice.Calendar.Id, draft.ToJson());
            await RefreshAsync();
        }
        catch (Exception ex)
        {
            System.Windows.MessageBox.Show(this, ex.Message, "予定を追加できませんでした",
                System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Warning);
        }
    }

    private async Task OpenEditorEditAsync(CalendarEventItem ev)
    {
        var account = FindAccount(ev.AccountId);
        if (account == null) return;

        bool all = false;
        if (ev.IsRecurring)
        {
            var scope = new RecurScopeWindow("編集") { Owner = this };
            if (scope.ShowDialog() != true) return;
            all = scope.AllInstances;
        }

        try
        {
            EventDraft draft;
            string targetId;
            bool recurEditable;
            if (all && !string.IsNullOrEmpty(ev.RecurringEventId))
            {
                var master = await _google.GetEventJsonAsync(account, ev.CalendarId, ev.RecurringEventId);
                draft = EventDraft.FromJson(master);
                targetId = ev.RecurringEventId;
                recurEditable = true;
            }
            else
            {
                draft = EventDraft.FromEventItem(ev);
                targetId = ev.Id;
                recurEditable = !ev.IsRecurring;
            }

            var choices = WritableChoices();
            var preselect = choices.FirstOrDefault(c =>
                c.Account.Id == ev.AccountId && c.Calendar.Id == ev.CalendarId);
            var editor = new EventEditorWindow("予定を編集", choices, preselect, draft,
                allowCalendarSelect: false, allowRecurrenceEdit: recurEditable) { Owner = this };
            if (editor.ShowDialog() != true || editor.Selected == null) return;

            var patch = editor.Draft;
            // この回だけの編集では、繰り返しルールを送ると親全体に影響するため送らない
            if (!recurEditable) patch.RecurFreq = "";
            await _google.PatchEventAsync(account, ev.CalendarId, targetId, patch.ToJson());
            await RefreshAsync();
        }
        catch (Exception ex)
        {
            System.Windows.MessageBox.Show(this, ex.Message, "予定を編集できませんでした",
                System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Warning);
        }
    }

    private async Task DeleteEventFlowAsync(CalendarEventItem ev)
    {
        var account = FindAccount(ev.AccountId);
        if (account == null) return;

        string targetId = ev.Id;
        if (ev.IsRecurring)
        {
            var scope = new RecurScopeWindow("削除") { Owner = this };
            if (scope.ShowDialog() != true) return;
            if (scope.AllInstances && !string.IsNullOrEmpty(ev.RecurringEventId))
                targetId = ev.RecurringEventId;
        }
        else
        {
            if (System.Windows.MessageBox.Show(this, $"「{ev.Title}」を削除しますか？", "予定の削除",
                    System.Windows.MessageBoxButton.OKCancel, System.Windows.MessageBoxImage.Question) != System.Windows.MessageBoxResult.OK)
                return;
        }

        try
        {
            await _google.DeleteEventAsync(account, ev.CalendarId, targetId);
            await RefreshAsync();
        }
        catch (Exception ex)
        {
            System.Windows.MessageBox.Show(this, ex.Message, "予定を削除できませんでした",
                System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Warning);
        }
    }

    /// <summary>ドラッグ＆ドロップで予定を別日へ移す（時刻と長さはそのまま）。</summary>
    private async Task MoveEventToDateAsync(CalendarEventItem ev, DateTime targetDate)
    {
        var account = FindAccount(ev.AccountId);
        if (account == null) return;
        var delta = (targetDate.Date - ev.Start.Date).Days;
        if (delta == 0) return;

        try
        {
            if (ev.IsRecurring)
            {
                var scope = new RecurScopeWindow("移動") { Owner = this };
                if (scope.ShowDialog() != true) return;
                if (scope.AllInstances && !string.IsNullOrEmpty(ev.RecurringEventId))
                {
                    var master = await _google.GetEventJsonAsync(account, ev.CalendarId, ev.RecurringEventId);
                    var d = EventDraft.FromJson(master);
                    d.Start = d.Start.AddDays(delta);
                    d.End = d.End.AddDays(delta);
                    await _google.PatchEventAsync(account, ev.CalendarId, ev.RecurringEventId, d.ToJson());
                }
                else
                {
                    var d = EventDraft.FromEventItem(ev);
                    d.Start = d.Start.AddDays(delta);
                    d.End = ev.IsAllDay ? d.Start.AddDays(1) : ev.End.AddDays(delta);
                    await _google.PatchEventAsync(account, ev.CalendarId, ev.Id, d.ToJson());
                }
            }
            else
            {
                var d = EventDraft.FromEventItem(ev);
                d.Start = d.Start.AddDays(delta);
                d.End = ev.IsAllDay ? d.Start.AddDays(1) : ev.End.AddDays(delta);
                await _google.PatchEventAsync(account, ev.CalendarId, ev.Id, d.ToJson());
            }
            await RefreshAsync();
        }
        catch (Exception ex)
        {
            System.Windows.MessageBox.Show(this, ex.Message, "予定を移動できませんでした",
                System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Warning);
        }
    }

    /// <summary>クリックでその日の詳細窓を開く（日セルと同じ挙動）。</summary>
    private void AttachDayDetailClick(FrameworkElement element, DateTime date, List<CalendarEventItem> dayEvents)
    {
        var clickDate = date.Date;
        var clickEvents = dayEvents.ToList();
        element.Cursor = System.Windows.Input.Cursors.Hand;
        element.MouseLeftButtonUp += (_, _) => OpenDayDetail(clickDate, clickEvents);
    }

    private UIElement BuildDayCell(
        DateTime date, Dictionary<DateTime, List<CalendarEventItem>> byDate, bool needShadow)
    {
        var isToday = date.Date == DateTime.Today;
        bool isHoliday = _holidays.TryGetValue(DateOnly.FromDateTime(date), out var holidayName);

        var border = new Border
        {
            BorderThickness = new Thickness(0.5),
            BorderBrush = new SolidColorBrush(System.Windows.Media.Color.FromArgb(60, 255, 255, 255)),
            Background = isToday
                ? new SolidColorBrush(System.Windows.Media.Color.FromArgb(70, 255, 200, 60))
                : System.Windows.Media.Brushes.Transparent,
            Padding = new Thickness(3),
            Margin = new Thickness(0.5),
        };

        var panel = new StackPanel();

        // 終日予定も含め、その日の予定すべてが対象（印の件数にも数える）
        bool hasEvents = byDate.TryGetValue(date.Date, out var cellEvents) && cellEvents.Count > 0;

        System.Windows.Media.Color dateColor =
            isHoliday || date.DayOfWeek == DayOfWeek.Sunday ? Colors.IndianRed :
            date.DayOfWeek == DayOfWeek.Saturday ? Colors.SteelBlue :
            ParseColor(_settings.ForegroundColor, Colors.White);

        // 上段：左に日付数字、予定がある日は右に「● 件数」の印
        var topRow = new Grid();
        topRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        topRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var dateText = MakeText(date.Day.ToString(), EffFontSize, needShadow);
        dateText.Foreground = new SolidColorBrush(dateColor);
        dateText.FontWeight = isToday ? FontWeights.Bold : FontWeights.Normal;
        Grid.SetColumn(dateText, 0);
        topRow.Children.Add(dateText);

        if (hasEvents)
        {
            var marker = new StackPanel
            {
                Orientation = System.Windows.Controls.Orientation.Horizontal,
                VerticalAlignment = System.Windows.VerticalAlignment.Center,
            };
            marker.Children.Add(new System.Windows.Shapes.Ellipse
            {
                Width = 7,
                Height = 7,
                Fill = new SolidColorBrush(ParseColor(cellEvents![0].ColorHex, Colors.SteelBlue)),
                VerticalAlignment = System.Windows.VerticalAlignment.Center,
            });
            var countText = MakeText(cellEvents!.Count.ToString(),
                Math.Max(8, EffFontSize - 2), needShadow);
            countText.Foreground = new SolidColorBrush(
                ParseColor(_settings.ForegroundColor, Colors.White));
            countText.Margin = new Thickness(3, 0, 0, 0);
            marker.Children.Add(countText);
            Grid.SetColumn(marker, 1);
            topRow.Children.Add(marker);
        }
        panel.Children.Add(topRow);

        if (isHoliday)
        {
            var h = MakeText(holidayName ?? "", Math.Max(8, EffFontSize - 3), needShadow);
            h.Foreground = new SolidColorBrush(Colors.IndianRed);
            h.TextTrimming = TextTrimming.CharacterEllipsis;
            panel.Children.Add(h);
        }

        if (hasEvents)
        {
            // byDate 側で「終日を先に、次に開始時刻順」に並んでいる。
            // 終日予定はタイトルだけ、時刻ありは「HH:mm タイトル」。
            // 時刻とタイトルの2段表示（CalendarDeck と同じ）。各段とも
            // セル幅を超えた後半は切り捨てる。
            var dayEvents = cellEvents!;
            const int maxLines = 3;
            foreach (var ev in dayEvents.Take(maxLines))
            {
                var chip = new Border
                {
                    Background = new SolidColorBrush(ParseColor(ev.ColorHex, Colors.SteelBlue)),
                    CornerRadius = new CornerRadius(2),
                    Margin = new Thickness(0, 1, 0, 0),
                    Padding = new Thickness(2, 0, 2, 0),
                };
                // CalendarDeck と同じく、時刻とタイトルを2段で表示する
                var chipPanel = new StackPanel();
                var timeLine = new TextBlock
                {
                    Text = ev.IsAllDay ? "終日" : $"{ev.Start:HH:mm}",
                    FontSize = Math.Max(8, EffFontSize - 3),
                    Foreground = System.Windows.Media.Brushes.White,
                    Opacity = 0.85,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                };
                var titleLine = new TextBlock
                {
                    Text = ev.Title,
                    FontSize = Math.Max(8, EffFontSize - 2),
                    Foreground = System.Windows.Media.Brushes.White,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                };
                chipPanel.Children.Add(timeLine);
                chipPanel.Children.Add(titleLine);
                chip.Child = chipPanel;
                // Google の予定チップはドラッグで別日へ動かせる（日付変更）
                if (ev.IsGoogleEvent)
                {
                    var dragEv = ev;
                    System.Windows.Point dragStart = default;
                    chip.PreviewMouseLeftButtonDown += (_, e) => dragStart = e.GetPosition(chip);
                    chip.MouseMove += (_, e) =>
                    {
                        if (e.LeftButton != MouseButtonState.Pressed) return;
                        var p = e.GetPosition(chip);
                        if (Math.Abs(p.X - dragStart.X) < 5 && Math.Abs(p.Y - dragStart.Y) < 5) return;
                        var result = System.Windows.DragDrop.DoDragDrop(chip, dragEv, System.Windows.DragDropEffects.Move);
                        if (result == System.Windows.DragDropEffects.Move) _suppressNextCellClick = true;
                    };
                }
                // 予定チップにマウスを乗せても、その日の全予定がフロート表示される
                // （ツールチップは要素ごとに別インスタンスが必要なので都度作る）
                chip.ToolTip = MakeDayToolTip(date.Date, dayEvents);
                ToolTipService.SetShowDuration(chip, 30000);
                ToolTipService.SetInitialShowDelay(chip, 350);
                ToolTipService.SetBetweenShowDelay(chip, 100);
                panel.Children.Add(chip);
            }
            if (dayEvents.Count > maxLines)
            {
                var more = MakeText($"+{dayEvents.Count - maxLines}件",
                    Math.Max(8, EffFontSize - 3), needShadow);
                more.Foreground = new SolidColorBrush(ParseColor(_settings.ForegroundColor, Colors.White));
                panel.Children.Add(more);
            }

            // セル自体のマウスオーバーでも、その日の全予定をフロート表示する
            border.ToolTip = MakeDayToolTip(date.Date, dayEvents);
            ToolTipService.SetShowDuration(border, 30000);
            ToolTipService.SetInitialShowDelay(border, 350);
            ToolTipService.SetBetweenShowDelay(border, 100);
        }

        border.Child = panel;

        // ドラッグしてきた予定のドロップ先（日付変更）。Google の予定だけが対象。
        border.AllowDrop = true;
        var dropDate = date.Date;
        border.DragOver += (_, e) =>
        {
            e.Effects = e.Data.GetDataPresent(typeof(CalendarEventItem))
                ? System.Windows.DragDropEffects.Move
                : System.Windows.DragDropEffects.None;
            e.Handled = true;
        };
        border.Drop += async (_, e) =>
        {
            if (e.Data.GetData(typeof(CalendarEventItem)) is CalendarEventItem dragEv)
                await MoveEventToDateAsync(dragEv, dropDate);
        };

        // セルクリック：予定がある日は詳細窓、無い日は（Google連携があれば）新規登録を開く。
        // セルはヘッダーではないので、OnMouseLeftButtonDown の DragMove 判定には入らない。
        var clickDate2 = date.Date;
        var clickEvents2 = hasEvents ? cellEvents!.ToList() : new List<CalendarEventItem>();
        border.Cursor = System.Windows.Input.Cursors.Hand;
        border.MouseLeftButtonUp += (_, _) =>
        {
            if (_suppressNextCellClick) { _suppressNextCellClick = false; return; }
            if (clickEvents2.Count > 0) OpenDayDetail(clickDate2, clickEvents2);
            else if (WritableChoices().Count > 0) OpenEditorNew(clickDate2);
        };

        return border;
    }

    /// <summary>
    /// その日の全予定（最大3行の表示に収まらない分も含む）を並べた
    /// マウスオーバー用ツールチップを作る。呼び出しごとに新しい
    /// インスタンスを返す（1つの ToolTip を複数要素で共有できないため）。
    /// </summary>
    private System.Windows.Controls.ToolTip MakeDayToolTip(
        DateTime date, List<CalendarEventItem> dayEvents)
    {
        var panel = new StackPanel { MaxWidth = 420 };

        string weekday = "日月火水木金土"[(int)date.DayOfWeek].ToString();
        panel.Children.Add(new TextBlock
        {
            Text = $"{date:M月d日}（{weekday}）",
            FontWeight = FontWeights.Bold,
            FontSize = EffFontSize + 1,
            Foreground = System.Windows.Media.Brushes.White,
            Margin = new Thickness(0, 0, 0, 4),
        });

        var grayBrush = new SolidColorBrush(System.Windows.Media.Color.FromRgb(0xBB, 0xBB, 0xBB));
        var lightBrush = new SolidColorBrush(System.Windows.Media.Color.FromRgb(0xDD, 0xDD, 0xDD));

        // dayEvents は「終日を先に、次に開始時刻順」で並んでいる前提。
        // 1予定を縦積みのブロックにし、場所・説明があればその下に続けて出す。
        foreach (var ev in dayEvents)
        {
            var block = new StackPanel { Margin = new Thickness(0, 2, 0, 4), MaxWidth = 420 };

            var row = new StackPanel
            {
                Orientation = System.Windows.Controls.Orientation.Horizontal,
            };
            row.Children.Add(new System.Windows.Shapes.Ellipse
            {
                Width = 8,
                Height = 8,
                Fill = new SolidColorBrush(ParseColor(ev.ColorHex, Colors.SteelBlue)),
                VerticalAlignment = System.Windows.VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 6, 0),
            });

            string time = FormatEventTime(ev);
            row.Children.Add(new TextBlock
            {
                Text = $"{time} {ev.Title}",
                FontSize = EffFontSize,
                Foreground = System.Windows.Media.Brushes.White,
            });

            if (!string.IsNullOrWhiteSpace(ev.CalendarName))
            {
                row.Children.Add(new TextBlock
                {
                    Text = ev.CalendarName,
                    FontSize = EffFontSize,
                    Foreground = grayBrush,
                    Margin = new Thickness(6, 0, 0, 0),
                });
            }
            block.Children.Add(row);

            if (!string.IsNullOrWhiteSpace(ev.Location))
            {
                block.Children.Add(new TextBlock
                {
                    Text = $"📍 {ev.Location.Trim()}",
                    FontSize = Math.Max(9, EffFontSize - 1),
                    Foreground = lightBrush,
                    TextWrapping = TextWrapping.Wrap,
                    MaxWidth = 380,
                    Margin = new Thickness(14, 1, 0, 0),
                });
            }

            if (!string.IsNullOrWhiteSpace(ev.Description))
            {
                string desc = ev.Description.Trim();
                if (desc.Length > 200) desc = desc[..200] + "…";
                block.Children.Add(new TextBlock
                {
                    Text = desc,
                    FontSize = Math.Max(9, EffFontSize - 1),
                    Foreground = grayBrush,
                    TextWrapping = TextWrapping.Wrap,
                    MaxWidth = 380,
                    Margin = new Thickness(14, 1, 0, 0),
                });
            }

            panel.Children.Add(block);
        }

        return new System.Windows.Controls.ToolTip
        {
            Content = panel,
            Background = new SolidColorBrush(
                System.Windows.Media.Color.FromArgb(245, 0x20, 0x24, 0x2B)),
            BorderBrush = new SolidColorBrush(
                System.Windows.Media.Color.FromArgb(120, 255, 255, 255)),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(8),
        };
    }

    private TextBlock MakeText(string text, double fontSize, bool shadow)
    {
        var tb = new TextBlock { Text = text, FontSize = fontSize };
        if (shadow)
        {
            tb.Effect = new System.Windows.Media.Effects.DropShadowEffect
            {
                Color = Colors.Black,
                BlurRadius = 3,
                ShadowDepth = 1,
                Opacity = 0.9,
            };
        }
        return tb;
    }

    private static System.Windows.Media.Color ParseColor(string hex, System.Windows.Media.Color fallback)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(hex)) return fallback;
            var obj = System.Windows.Media.ColorConverter.ConvertFromString(hex.Trim());
            return obj is System.Windows.Media.Color c ? c : fallback;
        }
        catch
        {
            return fallback;
        }
    }
}
