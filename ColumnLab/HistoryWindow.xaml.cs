using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;

namespace ColumnLab;

public partial class HistoryWindow : Window
{
    readonly HistoryStore store;
    readonly Action<Window, Report> export;
    readonly ObservableCollection<HistoryEntry> records = [];
    readonly DispatcherTimer feedbackTimer = new() { Interval = TimeSpan.FromSeconds(2) };
    HistoryEntry? Current => Records.SelectedItem as HistoryEntry;

    internal HistoryWindow(HistoryStore store, Action<Window, Report> export)
    {
        this.store = store;
        this.export = export;
        InitializeComponent();
        Records.ItemsSource = records;
        Results.Copy += CopyText;
        feedbackTimer.Tick += (_, _) => ClearFeedback();
        Closed += (_, _) => feedbackTimer.Stop();
    }

    async void WindowReady(object sender, RoutedEventArgs e)
    {
        Loaded -= WindowReady;
        await ReadHistory();
    }

    async void RetryClick(object sender, RoutedEventArgs e) => await ReadHistory();

    async Task ReadHistory()
    {
        EmptyTitle.Text = "正在读取历史记录…";
        EmptyNote.Text = "";
        Retry.Visibility = Warning.Visibility = Visibility.Collapsed;
        try
        {
            var (items, skipped) = await Task.Run(() =>
            {
                var entries = store.Load(out int ignored);
                return (entries, ignored);
            });
            if (!IsVisible) return;
            if (skipped > 0)
            {
                WarningText.Text = $"已跳过 {skipped} 条格式异常或不完整的记录，原记录文件仍保留在本机。";
                Warning.Visibility = Visibility.Visible;
            }
            foreach (var entry in items) records.Add(entry);
            SelectRecord(0);
        }
        catch (Exception ex)
        {
            EmptyTitle.Text = "无法读取历史记录";
            EmptyNote.Text = ex.Message;
            Retry.Visibility = Visibility.Visible;
        }
    }

    void SelectRecord(int index)
    {
        CountNote.Text = $"本机保存了 {records.Count:N0} 条记录";
        bool empty = records.Count == 0;
        Placeholder.Visibility = empty ? Visibility.Visible : Visibility.Collapsed;
        Browser.Visibility = empty ? Visibility.Collapsed : Visibility.Visible;
        if (empty)
        {
            EmptyTitle.Text = Warning.IsVisible ? "暂无可读取的记录" : "还没有保存的记录";
            EmptyNote.Text = "在主窗口选好数据列和计算方式，点击「保存记录」即可在这里查看结果。";
            return;
        }
        Records.SelectedIndex = Math.Min(index, records.Count - 1);
        Records.ScrollIntoView(Records.SelectedItem);
    }

    void RecordChanged(object sender, SelectionChangedEventArgs e)
    {
        ClearFeedback();
        var report = Current?.Report;
        Details.DataContext = report;
        MeasureNote.Text = report is null ? "" : $"{report.Operation}  ·  {report.Lines.Length:N0} 列";
        Results.Show(report, report?.Operation ?? "结果", "请选择一条记录");
        if (report is not null) Results.Data.ScrollIntoView(report.Lines[0]);
    }

    void DeleteClick(object sender, RoutedEventArgs e)
    {
        if (Current is not HistoryEntry item) return;
        var report = item.Report;
        if (MessageBox.Show(this,
            $"确定删除这条本机记录吗？\n\n{report.FileName}  ·  {report.SheetName}\n{report.Operation}  ·  {report.Time:yyyy-MM-dd HH:mm:ss}\n\n删除后无法恢复。源工作簿和已导出的文件会保留。",
            "删除记录", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes)
            return;
        int index = Records.SelectedIndex;
        try
        {
            store.Delete(item.Id);
            records.RemoveAt(index);
            SelectRecord(index);
        }
        catch (Exception ex) { Problem("删除失败", ex); }
    }

    void ClearFeedback()
    {
        feedbackTimer.Stop();
        Feedback.Text = "";
    }

    void CopyText(string text)
    {
        ClearFeedback();
        try
        {
            Clipboard.SetText(text);
            Feedback.Text = "已复制";
            feedbackTimer.Start();
        }
        catch (Exception ex) { Problem("复制失败，请稍后重试", ex); }
    }

    void CopyClick(object sender, RoutedEventArgs e)
    {
        if (Current?.Report is Report report)
            CopyText(report.Lines.Length == 1 ? report.Lines[0].Display : ResultExport.ToTsv(report));
    }

    void ExportClick(object sender, RoutedEventArgs e)
    {
        if (Current?.Report is not Report report) return;
        try { export(this, report); }
        catch (Exception ex) { Problem("导出失败", ex); }
    }

    void Problem(string title, Exception ex) =>
        MessageBox.Show(this, ex.Message, title, MessageBoxButton.OK, MessageBoxImage.Warning);

    void CloseClick(object sender, RoutedEventArgs e) => Close();

    void Shortcut(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape) Close();
        else if (Keyboard.Modifiers == ModifierKeys.Control && e.Key == Key.C) CopyClick(sender, e);
        else if (Keyboard.Modifiers == ModifierKeys.Control && e.Key == Key.S) ExportClick(sender, e);
        else return;
        e.Handled = true;
    }
}
