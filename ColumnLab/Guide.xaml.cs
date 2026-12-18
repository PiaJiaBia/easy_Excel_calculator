using System.Windows;
using System.IO;
namespace ColumnLab;
public partial class Guide : Window
{
    public Guide()
    {
        InitializeComponent();
        using var input = new StreamReader(typeof(Guide).Assembly.GetManifestResourceStream("ColumnLab.ExcelDataReader-LICENSE.txt")!);
        License.Text = input.ReadToEnd();
    }
}
