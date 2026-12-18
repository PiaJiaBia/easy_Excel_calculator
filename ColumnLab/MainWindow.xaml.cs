using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Threading;
using Microsoft.Win32;

namespace ColumnLab;

public partial class MainWindow : Window
{
    private const string AppName = "列析 · Excel 列计算器";
    private const string Filter = "Excel 工作簿|*.xlsx;*.xls;*.xlsm;*.xlsb";
    private readonly string[] formats = ["常规", "数值", "百分比", "文本", "日期"];
    private readonly DispatcherTimer toastTimer = new() { Interval = TimeSpan.FromSeconds(2.6) };
    private readonly HistoryStore store;
    private CancellationTokenSource? import, compute;
    private bool binding, quitting;
    private Operation operation = Operation.Mean;
    private string metric = "均值";
    private string? demoPath;
    private int sheetIndex;
    private WorkbookInfo? book;
    private SheetView? view;
    private readonly Dictionary<int,SheetSettings> settings = [];
    internal Report? Current { get; private set; }
    private string FileName => book?.Path == demoPath ? "示例数据（虚构）.xlsx" : Path.GetFileName(book?.Path) ?? "";
    private bool IsVarDemo => book?.Path == demoPath && sheetIndex == 2;
    internal SheetView? ActiveSheet => view;

    public MainWindow() : this(new HistoryStore(), Environment.GetCommandLineArgs().Skip(1).FirstOrDefault()) { }
    internal MainWindow(HistoryStore history, string? startFile)
    {
        store = history;
        InitializeComponent();
        Height = Math.Min(Height, SystemParameters.WorkArea.Height - 8);
        Width = Math.Min(Width, SystemParameters.WorkArea.Width - 8);
        toastTimer.Tick += (_,_) => { toastTimer.Stop(); Toast.Visibility = Visibility.Collapsed; };
        Landing.Choose += Browse;
        Landing.TryDemo += Demo;
        Preview.Picked += Pick;
        Results.Copy += Copy;
        if (!string.IsNullOrEmpty(startFile)) Loaded += async (_,_) => await Import(startFile);
    }
    private void Notify(string text)
    {
        Message.Text = text;
        Toast.Visibility = Visibility.Visible;
        toastTimer.Stop();
        toastTimer.Start();
    }
    private void Browse()
    {
        var picker = new OpenFileDialog { Filter = Filter, Title = "打开 Excel 工作簿" };
        if (picker.ShowDialog(this) == true) _ = Import(picker.FileName);
    }
    private void OpenClick(object sender, RoutedEventArgs e) => Browse();
    private async void Demo(bool risk)
    {
        try
        {
            if (!File.Exists(demoPath))
            {
                demoPath = Path.Combine(Path.GetTempPath(), $"ColumnLab-{Guid.NewGuid():N}.xlsx");
                using var resource = Assembly.GetExecutingAssembly().GetManifestResourceStream("ColumnLab.Demo.xlsx")!;
                using var output = new FileStream(demoPath, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                resource.CopyTo(output);
            }
            await Import(demoPath, initialSheet: risk ? 2 : 0);
        }
        catch (Exception ex) { Notify("无法加载示例。" + ex.Message); }
    }
    private void DragFiles(object sender, DragEventArgs e)
    {
        bool ok = import == null && e.Data.GetDataPresent(DataFormats.FileDrop);
        e.Effects = ok ? DragDropEffects.Copy : DragDropEffects.None;
        DragPane.Visibility = ok ? Visibility.Visible : Visibility.Collapsed;
        e.Handled = true;
    }
    private void LeaveFiles(object sender, DragEventArgs e)
    {
        DragPane.Visibility = Visibility.Collapsed;
    }
    private void DropFile(object sender, DragEventArgs e)
    {
        e.Handled = true;
        DragPane.Visibility = Visibility.Collapsed;
        if (import != null || e.Data.GetData(DataFormats.FileDrop) is not string[] paths) return;
        if (paths.Length != 1) { Notify("请一次拖入一个 Excel 文件。"); return; }
        _ = Import(paths[0]);
    }
    private async void SheetChanged(object sender, SelectionChangedEventArgs e)
    {
        if (binding || book == null || Sheets.SelectedIndex < 0 || import != null) return;
        await Import(book.Path, Sheets.SelectedIndex);
    }
    internal async Task Import(string path, int? index = null, int initialSheet = 0)
    {
        if (import != null) return;
        using var cts = new CancellationTokenSource();
        import = cts;
        var token = cts.Token;
        Surface.IsEnabled = false;
        Loading.Visibility = Visibility.Visible;
        Toast.Visibility = Visibility.Collapsed;
        LoadText.Text = index.HasValue ? "正在切换工作表…" : "正在读取工作簿…";
        try
        {
            int target = index ?? initialSheet;
            var previous = book;
            var (file, data) = await Task.Run(() =>
            {
                var info = index.HasValue ? previous! : WorkbookReader.Open(path, token);
                return (info, WorkbookReader.ReadSheet(info, target, token));
            }, token);
            token.ThrowIfCancellationRequested();
            compute?.Cancel();
            if (index.HasValue && view != null) settings[sheetIndex] = view.Settings;
            else settings.Clear();
            sheetIndex = target;
            book = file;
            view = new SheetView(data);
            if (settings.TryGetValue(target, out var prefs)) view.Settings = prefs;
            else if (file.Path == demoPath && target == 0) view.Selected.UnionWith([1, 2]);
            else if (IsVarDemo) view.UseSampleFormats();
            binding = true;
            Sheets.ItemsSource = file.Sheets;
            Sheets.SelectedIndex = target;
            binding = false;
            BookTitle.Text = FileName;
            BookTitle.ToolTip = file.Path == demoPath ? "内置示例" : file.Path;
            Title = FileName + "  ·  列析";
            ShowWorkspace(true);
            DisplaySheet();
        }
        catch (OperationCanceledException) { if (!quitting) Notify("已取消读取"); }
        catch (Exception ex)
        {
            if (!quitting) MessageBox.Show(this, ex.Message, "无法打开工作表", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            binding = true;
            Sheets.SelectedIndex = book == null ? -1 : sheetIndex;
            binding = false;
            import = null;
            Loading.Visibility = Visibility.Collapsed;
            Surface.IsEnabled = true;
        }
    }
    private void CancelClick(object sender, RoutedEventArgs e) => import?.Cancel();
    private void ShowWorkspace(bool show)
    {
        Workspace.Visibility = Open.Visibility = BookBar.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        Landing.Visibility = Subtitle.Visibility = show ? Visibility.Collapsed : Visibility.Visible;
    }
    private void CloseBookClick(object sender, RoutedEventArgs e)
    {
        compute?.Cancel();
        view = null;
        book = null;
        Current = null;
        settings.Clear();
        Sheets.ItemsSource = null;
        Preview.LoadSheet(0,0,0,_ => "",(_,_) => "",(_,_) => false);
        Results.Show(null,metric,"");
        Title = AppName;
        ShowWorkspace(false);
    }
    private void Shutdown(object? sender, EventArgs e)
    {
        quitting = true;
        import?.Cancel();
        compute?.Cancel();
        toastTimer.Stop();
        if (demoPath != null)
            try { File.Delete(demoPath); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    private void DisplaySheet()
    {
        var v = view!;
        Header.IsChecked = v.Header;
        CalculateVar.IsEnabled = ExportSheet.IsEnabled = v.Columns > 0;
        Transpose.Background = (System.Windows.Media.Brush)(v.Transposed ? FindResource("Pale") : System.Windows.Media.Brushes.White);
        Transpose.ToolTip = v.Transposed ? "已转置，点击恢复原方向" : "互换行和列，格式跟随数据";
        SizeInfo.Text = (v.Transposed ? "已转置  ·  " : "") + $"{v.Rows-v.Start:N0} 行数据  ×  {v.Columns:N0} 列";
        EmptySheet.Visibility = v.Columns == 0 ? Visibility.Visible : Visibility.Collapsed;
        Preview.LoadSheet(v.Rows,v.Columns,v.Start,v.Title,v.Text,v.IsNumber);
        Refresh();
    }
    private void HeaderClick(object sender, RoutedEventArgs e)
    {
        if (view == null) return;
        view.Header = Header.IsChecked == true;
        view.Results.Clear();
        view.MarkedRows.Clear();
        view.RowAnchor = -1;
        DisplaySheet();
    }
    private void TransposeClick(object sender, RoutedEventArgs e)
    {
        if (view == null) return;
        view.Transposed = !view.Transposed;
        view.ResetSelection();
        DisplaySheet();
        Notify(view.Transposed ? "已互换行列，请重新选择要统计的列" : "已恢复原方向，请重新选择列");
    }
    internal void Pick(bool isRow, int index, bool shift)
    {
        if (view is not { } v) return;
        var set = isRow ? v.MarkedRows : v.Selected;
        int anchor = isRow ? v.RowAnchor : v.Anchor;
        if (!isRow) { v.MarkedRows.Clear(); v.RowAnchor = -1; }
        if (shift && anchor >= 0)
        {
            int count = Math.Abs(index - anchor) + 1;
            if (!isRow && count > 16384) { Notify("选中列过多，请分批选择。"); return; }
            set.UnionWith(Enumerable.Range(Math.Min(anchor,index),count));
        }
        else if (!set.Add(index)) set.Remove(index);
        if (isRow) v.RowAnchor = index; else v.Anchor = index;
        Refresh();
    }
    private void ClearClick(object sender, RoutedEventArgs e) { view?.ResetSelection(); Refresh(); }
    private void ClearRowsClick(object sender, RoutedEventArgs e)
    {
        if (view == null) return;
        view.MarkedRows.Clear();
        view.RowAnchor = -1;
        Refresh();
    }
    private void FormatMenuClick(object sender, RoutedEventArgs e)
    {
        FormatMenu.ContextMenu.PlacementTarget = FormatMenu;
        FormatMenu.ContextMenu.Placement = PlacementMode.Bottom;
        FormatMenu.ContextMenu.IsOpen = true;
    }
    private void FormatClick(object sender, RoutedEventArgs e) =>
        ApplyFormat(new((Kind)int.Parse((string)((MenuItem)sender).Tag)));
    private void DigitsClick(object sender, RoutedEventArgs e)
    {
        var current = view!.TargetFormat();
        var kind = current.Kind is Kind.Percent ? Kind.Percent : Kind.Number;
        int places = Math.Clamp(current.Places + (sender == More ? 1 : -1),0,15);
        ApplyFormat(new(kind,places));
    }
    private void ApplyFormat(Format format)
    {
        if (view is not { } v) return;
        v.Apply(format);
        Preview.RefreshView();
        Refresh();
        string unit = v.MarkedRows.Count > 0 ? $"{v.MarkedRows.Count} 行" : $"{v.Selected.Count} 列";
        Notify($"{unit}已设为{formats[(int)format.Kind]}" + (format.Kind is Kind.Text or Kind.Date ? "，这些单元格不计入数值统计" : ""));
    }
    private void UndoClick(object sender, RoutedEventArgs e)
    {
        if (view == null) return;
        bool removed = view.UndoAdds;
        view.Undo();
        if (removed)
        {
            DisplaySheet();
            if (view.Selected.Count != 0) Preview.RevealColumn(view.Selected.Min());
            Notify("已撤销新增的计算列");
            return;
        }
        Preview.RefreshView();
        Refresh();
    }
    private void OperationClick(object sender, RoutedEventArgs e)
    {
        var button = (RadioButton)sender;
        operation = (Operation)int.Parse((string)button.Tag);
        metric = button.Content.ToString()!;
        Refresh();
    }
    private void Present(Report? report,string hint = "")
    {
        Current = report;
        Actions.IsEnabled = report != null;
        Results.Show(report,metric,hint);
    }
    private async void Refresh()
    {
        compute?.Cancel();
        if (view is not { } v) return;
        Preview.SetSelection(v.MarkedRows,v.Selected);
        int nr = v.MarkedRows.Count, nc = v.Selected.Count;
        ClearRows.Visibility = nr > 0 ? Visibility.Visible : Visibility.Collapsed;
        Clear.IsEnabled = FormatTools.IsEnabled = nr + nc > 0;
        FormatTools.Opacity = nr + nc > 0 ? 1 : 0.75;
        Undo.IsEnabled = v.CanUndo;
        Undo.ToolTip = v.UndoAdds ? "撤销新增的计算列  Ctrl + Z" : "撤销上次格式修改  Ctrl + Z";
        FormatTarget.Text = nr > 0 ? $"设置 {nr} 行" : nc > 0 ? $"设置 {nc} 列" : "行列格式";
        FormatName.Text = formats[(int)v.TargetFormat().Kind];
        SelectionLabel.Text = (nc > 0 ? $"已选 {nc} 列" : "") + (nr > 0 ? $"   {nr} 行" : "");
        PickHint.Text = nr > 0 ? "当前格式作用于所选行，计算仍按整列进行" :
            nc > 0 ? "可继续选列，按住 Shift 可连续选择" : "点击列头可多选计算，点击行号可设置整行格式";
        if (nr == 0 && v.HasComputed)
            PickHint.Text = "计算列仅在当前窗口，点击“导出整表”保存";
        else if (nr == 0 && IsVarDemo && !v.Transposed)
            PickHint.Text = "点击“计算 VaR”，试算前 5 期的风险价值";
        if (nc == 0)
        {
            Present(null, v.Columns == 0 ? "暂无数据" : "点击上方列头，即可查看各列的计算结果");
            return;
        }
        var pending = v.Selected.Where(c => !v.Results.ContainsKey(c)).ToArray();
        if (pending.Length > 0)
        {
            using var cts = new CancellationTokenSource();
            compute = cts;
            var token = cts.Token;
            Present(null,"正在计算…");
            try
            {
                var run = v.Prepare(pending);
                var completed = await Task.Run(() => run(token), token);
                if (token.IsCancellationRequested || v != view) return;
                foreach (var item in completed) v.Results[item.Key] = item.Value;
            }
            catch (OperationCanceledException) { return; }
            catch (Exception ex) { if (!token.IsCancellationRequested) Present(null, "计算失败，" + ex.Message); return; }
            finally { if (cts == compute) compute = null; }
        }
        Present(v.BuildReport(FileName,book!.Sheets[sheetIndex],operation,metric));
    }
}
