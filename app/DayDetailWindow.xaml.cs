using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace CalendarWidget;

/// <summary>
/// 1日分の予定をすべて表示する読み取り専用の小窓。
/// 日セルをクリックしたときに MainWindow から開く（モーダレス）。
/// 終日予定も必ず含め、「終日」と明記する。並びは終日予定を先に、次に開始時刻順。
/// </summary>
public partial class DayDetailWindow : Window
{
    public DayDetailWindow(DateTime date, List<CalendarEventItem> dayEvents)
    {
        InitializeComponent();

        string weekday = "日月火水木金土"[(int)date.DayOfWeek].ToString();
        Title = $"{date:M月d日}（{weekday}）の予定";

        var sorted = dayEvents
            .OrderBy(e => e.IsAllDay ? 0 : 1)
            .ThenBy(e => e.Start)
            .ToList();

        foreach (var ev in sorted)
        {
            EventsPanel.Children.Add(BuildRow(ev));
        }

        if (sorted.Count == 0)
        {
            EventsPanel.Children.Add(new TextBlock
            {
                Text = "予定はありません。",
                Foreground = System.Windows.Media.Brushes.Gray,
            });
        }
    }

    private static UIElement BuildRow(CalendarEventItem ev)
    {
        var grid = new Grid { Margin = new Thickness(0, 4, 0, 4) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(10) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var chip = new Border
        {
            Background = new SolidColorBrush(ParseColor(ev.ColorHex, Colors.SteelBlue)),
            CornerRadius = new CornerRadius(2),
            Margin = new Thickness(0, 2, 6, 2),
        };
        Grid.SetColumn(chip, 0);
        grid.Children.Add(chip);

        var texts = new StackPanel();
        Grid.SetColumn(texts, 1);

        texts.Children.Add(new TextBlock
        {
            Text = FormatTimeRange(ev),
            FontSize = 11,
            Foreground = System.Windows.Media.Brushes.Gray,
        });

        texts.Children.Add(new TextBlock
        {
            Text = ev.Title,
            FontSize = 13,
            TextWrapping = TextWrapping.Wrap,
        });

        if (!string.IsNullOrWhiteSpace(ev.CalendarName))
        {
            texts.Children.Add(new TextBlock
            {
                Text = ev.CalendarName,
                FontSize = 11,
                Foreground = System.Windows.Media.Brushes.Gray,
            });
        }

        if (!string.IsNullOrWhiteSpace(ev.Location))
        {
            texts.Children.Add(new TextBlock
            {
                Text = $"場所：{ev.Location.Trim()}",
                FontSize = 11,
                Foreground = System.Windows.Media.Brushes.Gray,
                TextWrapping = TextWrapping.Wrap,
            });
        }

        if (!string.IsNullOrWhiteSpace(ev.Description))
        {
            texts.Children.Add(new TextBlock
            {
                Text = ev.Description.Trim(),
                FontSize = 11,
                Foreground = System.Windows.Media.Brushes.Gray,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 2, 0, 0),
            });
        }

        grid.Children.Add(texts);
        return grid;
    }

    /// <summary>
    /// 終日予定は「終日」と明記する。時刻ありは HH:mm～HH:mm。
    /// 日またぎは終了側に日付も付けてそのまま表示する（例：12/17 01:00）。
    /// </summary>
    private static string FormatTimeRange(CalendarEventItem ev)
    {
        if (ev.IsAllDay) return "終日";
        string start = ev.Start.ToString("HH:mm");
        string end = ev.End.Date > ev.Start.Date
            ? ev.End.ToString("M/d HH:mm")
            : ev.End.ToString("HH:mm");
        return $"{start}～{end}";
    }

    private void CloseButton_Click(object sender, RoutedEventArgs e) => Close();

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
