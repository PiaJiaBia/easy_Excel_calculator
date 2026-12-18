using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
namespace ColumnLab;
public partial class ResultsTable : UserControl
{
    public ResultsTable() => InitializeComponent();
    public event Action<string>? Copy;
    internal void Show(Report? report, string operation, string hint)
    {
        MetricTitle.Text = operation;
        Data.ItemsSource = report?.Lines;
        Hint.Visibility = report == null ? Visibility.Visible : Visibility.Collapsed;
        Hint.Text = hint;
    }
    private void CopyOne(object sender, MouseButtonEventArgs e)
    {
        if (Data.SelectedItem is ResultLine item) Copy?.Invoke(item.Display);
    }
}
