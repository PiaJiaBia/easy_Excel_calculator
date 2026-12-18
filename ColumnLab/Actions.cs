using System.IO;
using System.Windows;
using System.Windows.Input;
using Microsoft.Win32;

namespace ColumnLab;
public partial class MainWindow
{
    private void VarClick(object sender,RoutedEventArgs e)
    {
        if (view is not { } v || v.Columns == 0 || import != null) return;
        if (v.Columns > 16384 && v.Selected.Count == 0)
        {
            Notify("当前工作表列数较多，请先点击列头选择输入列。");
            return;
        }
        var dialog = new VarWindow(v, IsVarDemo) { Owner = this };
        if (dialog.ShowDialog() != true) return;
        var results = dialog.Calculated;
        v.Append(results);
        DisplaySheet();
        Preview.RevealColumn(v.Columns-1);
        Preview.RevealRow(results[^1].FirstResult);
        Notify($"已添加 {results.Length} 列 VaR  ·  首个结果在第 {results[^1].FirstResult+1} 行  ·  Ctrl + Z 可撤销");
    }
    private async void ExportSheetClick(object sender, RoutedEventArgs e)
    {
        if (view is not { } v || book == null || import != null || v.Columns == 0) return;
        var dialog = new SaveFileDialog
        {
            Title = "导出当前工作表的值和计算列", Filter = "Excel 工作簿|*.xlsx", AddExtension = true, DefaultExt = ".xlsx",
            FileName = Path.GetFileNameWithoutExtension(FileName) + (v.HasComputed ? "_含VaR_" : "_数据_") + DateTime.Now.ToString("yyyyMMdd_HHmmss"),
            OverwritePrompt = true
        };
        if (dialog.ShowDialog(this) != true) return;
        string destination = Path.GetFullPath(dialog.FileName);
        if (!Path.GetExtension(destination).Equals(".xlsx",StringComparison.OrdinalIgnoreCase) ||
            destination.Equals(book.Path,StringComparison.OrdinalIgnoreCase))
        {
            MessageBox.Show(this,"请另选一个 .xlsx 文件，避免覆盖原始工作簿。","请选择新文件名");
            return;
        }
        using var cts = new CancellationTokenSource();
        import = cts;
        Surface.IsEnabled = false;
        LoadText.Text = "正在导出工作表…";
        Loading.Visibility = Visibility.Visible;
        var name = book.Sheets[sheetIndex];
        try
        {
            await Task.Run(() => v.ExportValues(destination,name,cts.Token),cts.Token);
            if (!quitting) Notify("已导出当前工作表  " + destination);
        }
        catch (OperationCanceledException) { if (!quitting) Notify("已取消导出"); }
        catch (Exception ex)
        {
            if (!quitting) MessageBox.Show(this,ex.Message,"工作表导出失败",MessageBoxButton.OK,MessageBoxImage.Warning);
        }
        finally
        {
            import = null;
            Loading.Visibility = Visibility.Collapsed;
            Surface.IsEnabled = true;
        }
    }
    private void Copy(string text)
    {
        try { Clipboard.SetText(text); Notify("已复制到剪贴板"); }
        catch (Exception) { Notify("剪贴板正忙，请重试。"); }
    }
    private void CopyResultsClick(object sender, RoutedEventArgs e)
    {
        if (Current is { } r) Copy(r.Lines.Length == 1 ? r.Lines[0].Display : ResultExport.ToTsv(r));
    }
    private void SaveHistoryClick(object sender, RoutedEventArgs e)
    {
        if (Current is not { } r) return;
        try
        {
            store.Save(r with { Time = DateTime.Now });
            Notify("已保存，可从右上角的历史记录查看");
        }
        catch (Exception ex) { MessageBox.Show(this, "请检查本机存储空间和写入权限。\n" + ex.Message, "记录保存失败"); }
    }
    private void HistoryClick(object sender, RoutedEventArgs e)
    {
        new HistoryWindow(store, ExportReport) { Owner = this }.ShowDialog();
    }
    private void ExportClick(object sender, RoutedEventArgs e)
    {
        if (Current != null) ExportReport(this,Current with { Time = DateTime.Now });
    }
    private void ExportReport(Window parent, Report report)
    {
        var dialog = new SaveFileDialog
        {
            Title = "导出计算结果", Filter = "Excel 工作簿|*.xlsx", AddExtension = true, DefaultExt = ".xlsx",
            FileName = Path.GetFileNameWithoutExtension(report.FileName) + "_" + report.Operation + "_" + DateTime.Now.ToString("yyyyMMdd_HHmmss"),
            OverwritePrompt = true
        };
        if (dialog.ShowDialog(parent) != true) return;
        try
        {
            string path = Path.GetFullPath(dialog.FileName);
            if (!Path.GetExtension(path).Equals(".xlsx",StringComparison.OrdinalIgnoreCase) ||
                path.Equals(book?.Path,StringComparison.OrdinalIgnoreCase) ||
                Path.GetFileName(path).Equals(report.FileName,StringComparison.OrdinalIgnoreCase))
            {
                MessageBox.Show(parent,"请使用不同于原文件的新名称，并保留 .xlsx 扩展名。","请选择新文件名");
                return;
            }
            ResultExport.Write(path,report);
            if (parent == this) Notify("结果已导出到 " + path);
            else MessageBox.Show(parent,path,"结果已导出");
        }
        catch (Exception ex) { MessageBox.Show(parent, "请确认目标文件可写且未被占用。\n" + ex.Message, "导出失败", MessageBoxButton.OK, MessageBoxImage.Warning); }
    }
    private void Shortcut(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            if (import != null) import.Cancel();
            else if (view != null && !Sheets.IsDropDownOpen && !FormatMenu.ContextMenu.IsOpen) ClearClick(sender,e);
            return;
        }
        if (Keyboard.Modifiers == (ModifierKeys.Control | ModifierKeys.Shift) && e.Key == Key.S)
        {
            ExportSheetClick(sender,e);
            e.Handled = true;
            return;
        }
        if (Keyboard.Modifiers != ModifierKeys.Control || import != null) return;
        switch (e.Key)
        {
            case Key.O: Browse(); break;
            case Key.C: CopyResultsClick(sender,e); break;
            case Key.S: ExportClick(sender,e); break;
            case Key.Z when view?.CanUndo == true: UndoClick(sender,e); break;
            default: return;
        }
        e.Handled = true;
    }
    private void HelpClick(object sender, RoutedEventArgs e) => new Guide { Owner = this }.ShowDialog();
}
