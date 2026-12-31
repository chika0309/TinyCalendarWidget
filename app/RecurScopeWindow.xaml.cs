using System.Windows;

namespace CalendarWidget;

/// <summary>繰り返し予定の操作範囲（この回だけ／すべて）を選ぶ小さな窓。</summary>
public partial class RecurScopeWindow : Window
{
    /// <summary>true = すべての回、false = この回だけ。キャンセル時は DialogResult=false。</summary>
    public bool AllInstances { get; private set; }

    public RecurScopeWindow(string actionLabel)
    {
        InitializeComponent();
        MessageText.Text = $"この予定は繰り返し予定です。「{actionLabel}」をどちらの範囲に適用しますか？";
    }

    private void InstanceButton_Click(object sender, RoutedEventArgs e)
    {
        AllInstances = false;
        DialogResult = true;
        Close();
    }

    private void AllButton_Click(object sender, RoutedEventArgs e)
    {
        AllInstances = true;
        DialogResult = true;
        Close();
    }

    private void CancelButton_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }
}
