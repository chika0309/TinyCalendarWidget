using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace CalendarWidget;

/// <summary>
/// 月を選んで大きくジャンプするための小窓。
/// ヘッダーの期間テキストをクリックしたときに MainWindow から
/// ダイアログとして開く。選ばれた月の1日を SelectedDate に返す。
/// 現在表示中の月（アンカーの月）を太字＋色付きで示す。
/// </summary>
public partial class MonthJumpWindow : Window
{
    private int _displayYear;
    private readonly int _anchorYear;
    private readonly int _anchorMonth;

    /// <summary>選ばれた月の1日。キャンセル時は null。</summary>
    public DateTime? SelectedDate { get; private set; }

    public MonthJumpWindow(DateTime anchor)
    {
        InitializeComponent();

        _displayYear = anchor.Year;
        _anchorYear = anchor.Year;
        _anchorMonth = anchor.Month;

        BuildMonths();
    }

    private void BuildMonths()
    {
        YearText.Text = $"{_displayYear}年";
        MonthsGrid.Children.Clear();

        for (int m = 1; m <= 12; m++)
        {
            int month = m;
            var button = new System.Windows.Controls.Button
            {
                Content = $"{month}月",
                Margin = new Thickness(3),
                Padding = new Thickness(6, 4, 6, 4),
            };
            // 現在表示中の月を目立たせる
            if (_displayYear == _anchorYear && month == _anchorMonth)
            {
                button.FontWeight = FontWeights.Bold;
                button.Background = new SolidColorBrush(
                    System.Windows.Media.Color.FromRgb(0xDB, 0xEA, 0xFE));
                button.BorderBrush = new SolidColorBrush(Colors.SteelBlue);
            }
            button.Click += (_, _) =>
            {
                SelectedDate = new DateTime(_displayYear, month, 1);
                DialogResult = true;
                Close();
            };
            MonthsGrid.Children.Add(button);
        }
    }

    private void PrevYearButton_Click(object sender, RoutedEventArgs e)
    {
        _displayYear--;
        BuildMonths();
    }

    private void NextYearButton_Click(object sender, RoutedEventArgs e)
    {
        _displayYear++;
        BuildMonths();
    }
}
