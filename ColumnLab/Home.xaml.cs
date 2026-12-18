using System.Windows;
namespace ColumnLab;
public partial class Home : System.Windows.Controls.UserControl
{
    public Home() => InitializeComponent();
    public event Action? Choose;
    public event Action<bool>? TryDemo;
    private void BrowseClick(object sender, RoutedEventArgs e) => Choose?.Invoke();
    private void DemoClick(object sender, RoutedEventArgs e) => TryDemo?.Invoke(false);
    private void RiskDemoClick(object sender, RoutedEventArgs e) => TryDemo?.Invoke(true);
}
