using System.Threading;
using System.Windows;

namespace CalendarWidget;

public partial class App : System.Windows.Application
{
    private Mutex? _singleInstanceMutex;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        // 二重起動防止
        _singleInstanceMutex = new Mutex(true, "CalendarWidget_SingleInstance_Mutex", out bool createdNew);
        if (!createdNew)
        {
            System.Windows.MessageBox.Show("TinyCalendar Widget は既に起動しています。", "TinyCalendar Widget");
            Shutdown();
            return;
        }

        var main = new MainWindow();
        MainWindow = main;
        main.Show();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        try { _singleInstanceMutex?.ReleaseMutex(); } catch { /* 未取得時は無視 */ }
        _singleInstanceMutex?.Dispose();
        base.OnExit(e);
    }
}
