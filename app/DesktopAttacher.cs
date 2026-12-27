using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Interop;

namespace CalendarWidget;

/// <summary>
/// ウィンドウの表示レイヤーを制御する。
///
/// 既定の方式（v0.0.4〜）：SetParent による貼り付けは行わず、通常の
/// トップレベルウィンドウのまま Z オーダーの最背面に送る（SendToBottom）。
/// タスクバー／Alt+Tab に出さない WS_EX_TOOLWINDOW はトップレベルでも有効。
///
/// 試験的な貼り付け（TryAttachToWorkerW）：Progman に 0x052C を送って
/// WorkerW を生成させ、SHELLDLL_DefView を含まない WorkerW を探して
/// SetParent する定番の手法。ただし AllowsTransparency=True の
/// レイヤードウィンドウを子ウィンドウ化すると、環境によって
/// ウィンドウが一切描画されなくなることが確認されたため、既定では使わない。
/// </summary>
public static class DesktopAttacher
{
    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr FindWindow(string? lpClassName, string? lpWindowName);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SendMessageTimeout(
        IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam,
        uint fuFlags, uint uTimeout, out IntPtr lpdwResult);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);

    private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr FindWindowEx(IntPtr hwndParent, IntPtr hwndChildAfter, string? lpszClass, string? lpszWindow);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SetParent(IntPtr hWndChild, IntPtr hWndNewParent);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern int GetWindowLong(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern int SetWindowLong(IntPtr hWnd, int nIndex, int dwNewLong);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPos(
        IntPtr hWnd, IntPtr hWndInsertAfter, int x, int y, int cx, int cy, uint uFlags);

    private const int GwlStyle = -16;
    private const int WsMaximizeBox = 0x00010000;
    private const int WsMinimizeBox = 0x00020000;
    private const int GwlExStyle = -20;
    private const int WsExTransparent = 0x00000020;
    private const int WsExLayered = 0x00080000;
    private const int WsExToolWindow = 0x00000080;
    private const int WsExNoActivate = 0x08000000;

    // HWND_BOTTOM = (HWND)1 。最背面へ送るための挿入先。
    private static readonly IntPtr HwndBottom = new(1);

    private const uint SwpNoSize = 0x0001;
    private const uint SwpNoMove = 0x0002;
    private const uint SwpNoActivate = 0x0010;
    private const uint SwpNoZOrder = 0x0004;
    private const uint SwpFrameChanged = 0x0020;

    private const uint SmtoNormal = 0x0000;

    /// <summary>
    /// 既定の表示方式：親は変えず（トップレベルウィンドウのまま）、
    /// Z オーダーの最背面へ送る。タスクバー／Alt+Tab に出さない
    /// WS_EX_TOOLWINDOW もここで付ける（SetParent しなくても有効）。
    /// </summary>
    public static void SendToBottom(Window window)
    {
        try
        {
            var hwnd = new WindowInteropHelper(window).Handle;
            if (hwnd == IntPtr.Zero) return;

            int exStyle = GetWindowLong(hwnd, GwlExStyle);
            SetWindowLong(hwnd, GwlExStyle, exStyle | WsExToolWindow);

            SetWindowPos(hwnd, HwndBottom, 0, 0, 0, 0,
                SwpNoMove | SwpNoSize | SwpNoActivate);
        }
        catch
        {
            // 最背面化に失敗しても通常ウィンドウとして表示は続ける
        }
    }

    /// <summary>
    /// 試験的な貼り付け（WorkerW へ SetParent）。成功したら true。
    /// 失敗時は false（呼び出し側で SendToBottom 方式にフォールバックする）。
    /// </summary>
    public static bool TryAttachToWorkerW(Window window)
    {
        try
        {
            var hwnd = new WindowInteropHelper(window).Handle;
            if (hwnd == IntPtr.Zero) return false;

            var progman = FindWindow("Progman", null);
            if (progman == IntPtr.Zero) return false;

            // WorkerW をデスクトップアイコン層の後ろに生成させる
            SendMessageTimeout(progman, 0x052C, IntPtr.Zero, IntPtr.Zero, SmtoNormal, 1000, out _);
            SendMessageTimeout(progman, 0x052C, new IntPtr(0xD), new IntPtr(0x1), SmtoNormal, 1000, out _);

            IntPtr workerW = IntPtr.Zero;
            EnumWindows((topHandle, _) =>
            {
                var shellView = FindWindowEx(topHandle, IntPtr.Zero, "SHELLDLL_DefView", null);
                if (shellView != IntPtr.Zero)
                {
                    // アイコン層の次にある WorkerW が壁紙層
                    workerW = FindWindowEx(IntPtr.Zero, topHandle, "WorkerW", null);
                }
                return true;
            }, IntPtr.Zero);

            IntPtr parent = workerW != IntPtr.Zero ? workerW : progman;
            if (SetParent(hwnd, parent) == IntPtr.Zero) return false;

            // タスクバーに出さず、Alt+Tab にも出さない
            int exStyle = GetWindowLong(hwnd, GwlExStyle);
            SetWindowLong(hwnd, GwlExStyle, exStyle | WsExToolWindow | WsExNoActivate);
            return true;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// OS による最大化・最小化ボックスを無効にする（v0.0.10）。
    /// タイトルバーの無いウィジェットでも、ResizeMode=CanResize のままでは
    /// 画面上端へのドラッグ（スナップ）や Win+↑、ディスプレイ構成の変化などで
    /// OS が最大化できてしまい、タイトルバーが無いため元に戻す手がかりも無い。
    /// WS_THICKFRAME は残すので、四辺・四隅のリサイズはそのまま使える。
    /// </summary>
    public static void DisableMaximize(Window window)
    {
        try
        {
            var hwnd = new WindowInteropHelper(window).Handle;
            if (hwnd == IntPtr.Zero) return;
            int style = GetWindowLong(hwnd, GwlStyle);
            SetWindowLong(hwnd, GwlStyle, style & ~WsMaximizeBox & ~WsMinimizeBox);
            // スタイル変更をフレームへ反映させる（位置・サイズ・Zオーダーは変えない）
            SetWindowPos(hwnd, IntPtr.Zero, 0, 0, 0, 0,
                SwpNoMove | SwpNoSize | SwpNoZOrder | SwpNoActivate | SwpFrameChanged);
        }
        catch
        {
            // 失敗しても WM_SYSCOMMAND の握りつぶしと StateChanged の自動復帰が残る
        }
    }

    /// <summary>旧名の互換エイリアス（中身は TryAttachToWorkerW）。</summary>
    public static bool TryAttach(Window window) => TryAttachToWorkerW(window);

    /// <summary>クリック透過の ON / OFF。WS_EX_TRANSPARENT | WS_EX_LAYERED を付け外しする。</summary>
    public static void SetClickThrough(Window window, bool enabled)
    {
        try
        {
            var hwnd = new WindowInteropHelper(window).Handle;
            if (hwnd == IntPtr.Zero) return;
            int exStyle = GetWindowLong(hwnd, GwlExStyle);
            if (enabled)
                SetWindowLong(hwnd, GwlExStyle, exStyle | WsExTransparent | WsExLayered);
            else
                SetWindowLong(hwnd, GwlExStyle, exStyle & ~WsExTransparent);
        }
        catch
        {
            // 透過切替の失敗は無視（次回起動時に設定から再適用される）
        }
    }

    /// <summary>クラス名取得（デバッグ用）。</summary>
    internal static string GetClassName(IntPtr hwnd)
    {
        var sb = new StringBuilder(256);
        GetClassNameNative(hwnd, sb, sb.Capacity);
        return sb.ToString();
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassNameNative(IntPtr hWnd, StringBuilder lpClassName, int nMaxCount);
}
