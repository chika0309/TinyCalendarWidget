using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using Microsoft.Win32;

namespace CalendarWidget;

/// <summary>
/// 設定とキャッシュの読み書き、および DPAPI（CryptProtectData の P/Invoke）による暗号化。
/// NuGet を増やさないため ProtectedData クラスではなく crypt32.dll を直接呼ぶ。
/// </summary>
public static class SettingsService
{
    // フォルダ名はアプリ表示名（TinyCalendar Widget）とは別に "CalendarWidget" のままにする。
    // 変えると v0.2 以前の設定・キャッシュが読まれず、既存ユーザーの設定が消えたように見えるため。
    public static string AppDataDir =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "CalendarWidget");

    public static string SettingsPath => Path.Combine(AppDataDir, "settings.json");
    public static string EventCachePath => Path.Combine(AppDataDir, "events-cache.json");

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    public static AppSettings Load()
    {
        try
        {
            if (File.Exists(SettingsPath))
            {
                var json = File.ReadAllText(SettingsPath, Encoding.UTF8);
                var s = JsonSerializer.Deserialize<AppSettings>(json, JsonOptions);
                if (s != null) return s;
            }
        }
        catch
        {
            // 壊れた設定ファイルで起動できなくならないように既定値で続行する
        }
        return new AppSettings();
    }

    public static void Save(AppSettings settings)
    {
        Directory.CreateDirectory(AppDataDir);
        var json = JsonSerializer.Serialize(settings, JsonOptions);
        File.WriteAllText(SettingsPath, json, Encoding.UTF8);
    }

    // ---------- オフライン用イベントキャッシュ ----------

    public static EventCache? LoadEventCache()
    {
        try
        {
            if (!File.Exists(EventCachePath)) return null;
            var json = File.ReadAllText(EventCachePath, Encoding.UTF8);
            return JsonSerializer.Deserialize<EventCache>(json, JsonOptions);
        }
        catch
        {
            return null;
        }
    }

    public static void SaveEventCache(List<CalendarEventItem> events)
    {
        try
        {
            Directory.CreateDirectory(AppDataDir);
            var cache = new EventCache { SavedAt = DateTime.Now, Events = events };
            File.WriteAllText(EventCachePath, JsonSerializer.Serialize(cache, JsonOptions), Encoding.UTF8);
        }
        catch
        {
            // キャッシュ保存の失敗は致命的ではない
        }
    }

    // ---------- 自動起動（HKCU Run、任意設定） ----------

    public static void ApplyAutoStart(bool enabled)
    {
        try
        {
            // OpenSubKey は Run キーが無いプロファイルでは null を返して
            // 無言で何もしないため、CreateSubKey（無ければ作る）を使う
            using var key = Registry.CurrentUser.CreateSubKey(
                @"Software\Microsoft\Windows\CurrentVersion\Run");
            if (key == null) return;
            // 旧バージョンが登録した値があれば掃除する（値は新しい名前に統一）
            key.DeleteValue("CalendarWidget", throwOnMissingValue: false);
            if (enabled)
            {
                var exe = Environment.ProcessPath ?? "";
                if (exe.Length > 0) key.SetValue("TinyCalendarWidget", $"\"{exe}\"");

                // タスクマネージャーの「スタートアップ」で一度無効にされると
                // StartupApproved に無効フラグが残り、Run に登録があっても
                // 起動しない。設定画面で明示的にオンにされたので、その
                // 無効フラグは消して有効に戻す
                try
                {
                    using var approved = Registry.CurrentUser.OpenSubKey(
                        @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run",
                        writable: true);
                    approved?.DeleteValue("TinyCalendarWidget", throwOnMissingValue: false);
                    approved?.DeleteValue("CalendarWidget", throwOnMissingValue: false);
                }
                catch { /* 無効フラグが無い環境では何もしない */ }
            }
            else
            {
                key.DeleteValue("TinyCalendarWidget", throwOnMissingValue: false);
            }
        }
        catch
        {
            // レジストリに書けなくてもアプリ本体は動かす
        }
    }

    /// <summary>HKCU Run に今登録されている自動起動コマンド（無ければ空文字）。</summary>
    public static string GetRegisteredAutoStart()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(
                @"Software\Microsoft\Windows\CurrentVersion\Run");
            return key?.GetValue("TinyCalendarWidget") as string ?? "";
        }
        catch
        {
            return "";
        }
    }

    /// <summary>
    /// 起動のたびに1行だけログを残す（自動起動が効かないときの切り分け用）。
    /// 設定がオンなのにログに「OS起動直後の行」が無ければ、Windows が
    /// そもそも起動していない（登録先パス切れ／無効化など）と分かる。
    /// 直近50行だけ保持する。
    /// </summary>
    public static void LogStartup(bool autoStartSetting) =>
        AppendLog($"start exe={Environment.ProcessPath} " +
                  $"autoStartSetting={(autoStartSetting ? "ON" : "OFF")} " +
                  $"registered={GetRegisteredAutoStart()}");

    /// <summary>
    /// ウィンドウ状態の異常（意図しない最大化など）と復帰操作を startup.log に残す。
    /// 「いつの間にか最大化していた」再発時に、時刻と経緯を切り分けられるようにする。
    /// </summary>
    public static void LogWindow(string message) => AppendLog($"window {message}");

    private static void AppendLog(string message)
    {
        try
        {
            Directory.CreateDirectory(AppDataDir);
            var path = Path.Combine(AppDataDir, "startup.log");
            var lines = File.Exists(path)
                ? File.ReadAllLines(path).TakeLast(49).ToList()
                : new List<string>();
            lines.Add($"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {message}");
            File.WriteAllLines(path, lines);
        }
        catch
        {
            // ログが書けなくてもアプリ本体は動かす
        }
    }

    // ---------- DPAPI ----------

    public static string Protect(string plainText)
    {
        if (string.IsNullOrEmpty(plainText)) return "";
        var bytes = Encoding.UTF8.GetBytes(plainText);
        var encrypted = Dpapi.CryptProtect(bytes);
        return Convert.ToBase64String(encrypted);
    }

    public static string Unprotect(string encryptedBase64)
    {
        if (string.IsNullOrEmpty(encryptedBase64)) return "";
        try
        {
            var bytes = Convert.FromBase64String(encryptedBase64);
            var plain = Dpapi.CryptUnprotect(bytes);
            return Encoding.UTF8.GetString(plain);
        }
        catch
        {
            return "";
        }
    }
}

/// <summary>crypt32.dll の CryptProtectData / CryptUnprotectData の薄いラッパー。</summary>
internal static class Dpapi
{
    [StructLayout(LayoutKind.Sequential)]
    private struct DataBlob
    {
        public int CbData;
        public IntPtr PbData;
    }

    [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CryptProtectData(
        ref DataBlob pDataIn, string? szDataDescr, IntPtr pOptionalEntropy,
        IntPtr pvReserved, IntPtr pPromptStruct, int dwFlags, out DataBlob pDataOut);

    [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CryptUnprotectData(
        ref DataBlob pDataIn, IntPtr ppszDataDescr, IntPtr pOptionalEntropy,
        IntPtr pvReserved, IntPtr pPromptStruct, int dwFlags, out DataBlob pDataOut);

    [DllImport("kernel32.dll")]
    private static extern IntPtr LocalFree(IntPtr hMem);

    private const int CryptprotectUiForbidden = 0x1;

    public static byte[] CryptProtect(byte[] data)
    {
        var inBlob = ToBlob(data);
        try
        {
            if (!CryptProtectData(ref inBlob, "CalendarWidget", IntPtr.Zero, IntPtr.Zero,
                    IntPtr.Zero, CryptprotectUiForbidden, out var outBlob))
                throw new InvalidOperationException("CryptProtectData に失敗しました。");
            try { return FromBlob(outBlob); }
            finally { LocalFree(outBlob.PbData); }
        }
        finally { Marshal.FreeHGlobal(inBlob.PbData); }
    }

    public static byte[] CryptUnprotect(byte[] data)
    {
        var inBlob = ToBlob(data);
        try
        {
            if (!CryptUnprotectData(ref inBlob, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero,
                    IntPtr.Zero, CryptprotectUiForbidden, out var outBlob))
                throw new InvalidOperationException("CryptUnprotectData に失敗しました。");
            try { return FromBlob(outBlob); }
            finally { LocalFree(outBlob.PbData); }
        }
        finally { Marshal.FreeHGlobal(inBlob.PbData); }
    }

    private static DataBlob ToBlob(byte[] data)
    {
        var ptr = Marshal.AllocHGlobal(data.Length);
        Marshal.Copy(data, 0, ptr, data.Length);
        return new DataBlob { CbData = data.Length, PbData = ptr };
    }

    private static byte[] FromBlob(DataBlob blob)
    {
        var result = new byte[blob.CbData];
        Marshal.Copy(blob.PbData, result, 0, blob.CbData);
        return result;
    }
}
