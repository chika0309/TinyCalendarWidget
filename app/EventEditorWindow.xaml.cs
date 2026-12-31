using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace CalendarWidget;

/// <summary>登録先カレンダーの選択肢（アカウント＋カレンダー）。</summary>
public sealed class CalendarChoice
{
    public required AccountSettings Account { get; init; }
    public required CalendarSettings Calendar { get; init; }
    public override string ToString() => $"{Account.Email} / {Calendar.Summary}";
}

/// <summary>
/// 予定の新規登録・編集を行う小窓。保存が押されたら Draft と Selected が確定する。
/// Esc = キャンセル、Enter = 保存（設定画面と同じ約束）。
/// </summary>
public partial class EventEditorWindow : Window
{
    public EventDraft Draft { get; private set; } = new();
    public CalendarChoice? Selected { get; private set; }

    private readonly bool _allowRecurrenceEdit;

    public EventEditorWindow(
        string windowTitle,
        List<CalendarChoice> calendars,
        CalendarChoice? preselected,
        EventDraft initial,
        bool allowCalendarSelect,
        bool allowRecurrenceEdit)
    {
        InitializeComponent();
        Title = windowTitle;
        _allowRecurrenceEdit = allowRecurrenceEdit;

        foreach (var t in TimeChoices()) { StartTimeBox.Items.Add(t); EndTimeBox.Items.Add(t); }

        CalendarBox.ItemsSource = calendars;
        CalendarBox.SelectedItem = preselected ?? calendars.FirstOrDefault();
        CalendarBox.IsEnabled = allowCalendarSelect;

        TitleBox.Text = initial.Title;
        LocationBox.Text = initial.Location;
        DescriptionBox.Text = initial.Description;
        AllDayCheck.IsChecked = initial.IsAllDay;
        StartDatePicker.SelectedDate = initial.Start.Date;
        EndDatePicker.SelectedDate = initial.IsAllDay
            ? initial.End.Date.AddDays(-1)
            : initial.End.Date;
        StartTimeBox.Text = initial.Start.ToString("HH:mm");
        EndTimeBox.Text = initial.End.ToString("HH:mm");

        SelectReminder(initial.ReminderMinutes);

        if (allowRecurrenceEdit)
        {
            SelectRecurFreq(initial.RecurFreq);
            RecurIntervalBox.SelectedIndex = Math.Clamp(initial.RecurInterval - 1, 0, 3);
            RecurUntilPicker.SelectedDate = initial.RecurUntil;
            RecurCountBox.Text = initial.RecurCount.ToString();
            switch (initial.RecurEndKind)
            {
                case 1: RecurEndUntilRadio.IsChecked = true; break;
                case 2: RecurEndCountRadio.IsChecked = true; break;
                default: RecurEndNoneRadio.IsChecked = true; break;
            }
            UpdateRecurEndVisibility();
        }
        else
        {
            RecurrencePanel.Visibility = Visibility.Collapsed;
            RecurrenceNote.Text = "この回だけの編集では、繰り返しの設定は変更できません。";
        }

        UpdateTimeVisibility();
        TitleBox.Focus();
    }

    private static IEnumerable<string> TimeChoices()
    {
        for (int h = 0; h < 24; h++)
        {
            yield return $"{h:00}:00";
            yield return $"{h:00}:30";
        }
    }

    private void SelectReminder(int? minutes)
    {
        string tag = minutes switch
        {
            -1 => "-1",
            null => "none",
            { } m => m.ToString(),
        };
        foreach (ComboBoxItem item in ReminderBox.Items)
        {
            if ((string)item.Tag == tag) { ReminderBox.SelectedItem = item; return; }
        }
        ReminderBox.SelectedIndex = 0;
    }

    private void SelectRecurFreq(string freq)
    {
        foreach (ComboBoxItem item in RecurFreqBox.Items)
        {
            if ((string)item.Tag == freq) { RecurFreqBox.SelectedItem = item; return; }
        }
        RecurFreqBox.SelectedIndex = 0;
    }

    private void AllDayCheck_Changed(object sender, RoutedEventArgs e) => UpdateTimeVisibility();

    private void UpdateTimeVisibility()
    {
        bool allDay = AllDayCheck.IsChecked == true;
        StartTimeBox.IsEnabled = !allDay;
        EndTimeBox.IsEnabled = !allDay;
    }

    private void RecurFreqBox_SelectionChanged(object sender, SelectionChangedEventArgs e) =>
        UpdateRecurEndVisibility();

    private void UpdateRecurEndVisibility()
    {
        if (!_allowRecurrenceEdit) return;
        bool has = RecurFreqBox.SelectedItem is ComboBoxItem item && (string)item.Tag != "";
        RecurEndPanel.Visibility = has ? Visibility.Visible : Visibility.Collapsed;
        RecurIntervalBox.IsEnabled = has;
    }

    private void Window_PreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            DialogResult = false;
            Close();
        }
        else if (e.Key == Key.Enter)
        {
            if (e.OriginalSource is System.Windows.Controls.Button || e.OriginalSource is DatePicker) return;
            if (e.OriginalSource is System.Windows.Controls.TextBox tb && tb.AcceptsReturn) return;
            e.Handled = true;
            SaveButton_Click(SaveButton, new RoutedEventArgs());
        }
    }

    private void CancelButton_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }

    private void SaveButton_Click(object sender, RoutedEventArgs e)
    {
        ErrorText.Text = "";

        if (CalendarBox.SelectedItem is not CalendarChoice choice)
        {
            ErrorText.Text = "登録先のカレンダーが選ばれていません。";
            return;
        }
        if (string.IsNullOrWhiteSpace(TitleBox.Text))
        {
            ErrorText.Text = "タイトルを入力してください。";
            return;
        }
        if (StartDatePicker.SelectedDate is not { } startDate || EndDatePicker.SelectedDate is not { } endDate)
        {
            ErrorText.Text = "日付を選んでください。";
            return;
        }

        bool allDay = AllDayCheck.IsChecked == true;
        var draft = new EventDraft
        {
            Title = TitleBox.Text.Trim(),
            Location = LocationBox.Text.Trim(),
            Description = DescriptionBox.Text.Trim(),
            IsAllDay = allDay,
        };

        if (allDay)
        {
            if (endDate < startDate)
            {
                ErrorText.Text = "終了日は開始日以降にしてください。";
                return;
            }
            draft.Start = startDate;
            draft.End = endDate.AddDays(1);
        }
        else
        {
            if (!TryParseTime(StartTimeBox.Text, out var st) || !TryParseTime(EndTimeBox.Text, out var et))
            {
                ErrorText.Text = "時刻は 9:00 のような形式で入力してください。";
                return;
            }
            draft.Start = startDate + st;
            draft.End = endDate + et;
            if (draft.End <= draft.Start)
            {
                ErrorText.Text = "終了日時は開始日時より後にしてください。";
                return;
            }
        }

        draft.ReminderMinutes = ReminderBox.SelectedItem is ComboBoxItem r
            ? ((string)r.Tag switch { "-1" => -1, "none" => (int?)null, var s => int.Parse(s) })
            : -1;

        if (_allowRecurrenceEdit && RecurFreqBox.SelectedItem is ComboBoxItem f)
        {
            draft.RecurFreq = (string)f.Tag;
            draft.RecurInterval = RecurIntervalBox.SelectedIndex >= 0 ? RecurIntervalBox.SelectedIndex + 1 : 1;
            if (draft.RecurFreq != "")
            {
                if (RecurEndUntilRadio.IsChecked == true)
                {
                    draft.RecurEndKind = 1;
                    draft.RecurUntil = RecurUntilPicker.SelectedDate ?? draft.Start.Date.AddMonths(3);
                }
                else if (RecurEndCountRadio.IsChecked == true)
                {
                    draft.RecurEndKind = 2;
                    draft.RecurCount = int.TryParse(RecurCountBox.Text, out var c) && c > 0 ? c : 10;
                }
                else
                {
                    draft.RecurEndKind = 0;
                }
            }
        }

        Draft = draft;
        Selected = choice;
        DialogResult = true;
        Close();
    }

    private static bool TryParseTime(string text, out TimeSpan result)
    {
        result = default;
        if (string.IsNullOrWhiteSpace(text)) return false;
        var parts = text.Trim().Split(':');
        if (parts.Length != 2) return false;
        if (!int.TryParse(parts[0], out int h) || !int.TryParse(parts[1], out int m)) return false;
        if (h < 0 || h > 23 || m < 0 || m > 59) return false;
        result = new TimeSpan(h, m, 0);
        return true;
    }
}
