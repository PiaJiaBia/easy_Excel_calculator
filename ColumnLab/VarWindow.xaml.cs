using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.ComponentModel;

namespace ColumnLab;

public partial class VarWindow : Window
{
    private readonly SheetView sheet;
    private readonly List<int[]> sources = [];
    private CancellationTokenSource? active;
    private bool ready;
    internal VarColumn[] Calculated { get; private set; } = [];
    internal VarWindow(SheetView data, bool demo)
    {
        sheet = data;
        InitializeComponent();
        Height = Math.Min(Height,SystemParameters.WorkArea.Height - 12);
        var choices = new List<string>();
        var selected = data.Selected.Order().ToArray();
        if (selected.Length > 1)
        {
            choices.Add($"所选 {selected.Length} 列分别计算（输入类型须相同）");
            sources.Add(selected);
        }
        // 超宽转置表只列出已选列，避免展开百万个菜单项。
        var offered = data.Columns <= 16384 ? Enumerable.Range(0,data.Columns) : selected.AsEnumerable();
        int first = 0;
        foreach (var index in offered)
        {
            if (selected.Length == 1 && index == selected[0]) first = choices.Count;
            string label = data.Label(index);
            choices.Add(label.Length > 45 ? label[..44] + "…" : label);
            sources.Add([index]);
        }
        ColumnChoice.ItemsSource = choices;
        SourceKind.ItemsSource = new[] {
            "收益率（0.01 或 1% 表示上涨 1%）",
            "价格或净值（用相邻两期计算简单收益率）",
            "盈亏金额（盈利为正，亏损为负）",
            "收益率百分点（数字 1 表示上涨 1%）"
        };
        int rows = data.Rows-data.Start;
        RowInfo.Text = $"{rows:N0} 行数据  ·  单期 VaR";
        Periods.Text = demo ? "5" : rows > 61 ? "60" : rows > 21 ? "20" : rows > 6 ? "5" : "2";
        ready = true;
        ColumnChoice.SelectedIndex = first;
    }
    private void ColumnChanged(object sender,RoutedEventArgs e)
    {
        if (!ready || ColumnChoice.SelectedIndex < 0) return;
        var columns = sources[ColumnChoice.SelectedIndex];
        var title = columns.Length == 1 ? sheet.Title(columns[0]) : "";
        SourceKind.SelectedIndex = title.Contains("价格") || title.Contains("净值") || title.Contains("收盘价") ? 1 :
            title.Contains("盈亏") || title.Contains("损益") ? 2 : title.Contains("百分点") ? 3 : 0;
        ParametersChanged(sender,e);
    }
    private VarOptions ReadOptions()
    {
        var source = (VarSource)SourceKind.SelectedIndex;
        string text = Level.Text.Trim().TrimEnd('%','％').Trim();
        if (!double.TryParse(text,NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture,out var pct)
            || pct is not (>50 and <100) || Math.Round(pct,4) != pct)
            throw new ArgumentException("置信度须大于 50 且小于 100，最多四位小数，例如 95 或 99.5。");
        if (!int.TryParse(Periods.Text.Trim(),NumberStyles.None,CultureInfo.InvariantCulture,out int n) || n is <2 or >1048576)
            throw new ArgumentException("窗口期数须为至少 2 的整数。");
        double? amount = null;
        if (source != VarSource.ProfitLoss && !string.IsNullOrWhiteSpace(Principal.Text))
        {
            if (Principal.Text.IndexOfAny(['%','％']) >= 0 || !Statistics.TryNumber(Principal.Text,true,out double x) || x<=0)
                throw new ArgumentException("本金须为正数，例如 100000。留空可输出风险比例。");
            amount=x;
        }
        return new(source,pct/100,n,amount);
    }

    private void ParametersChanged(object sender, RoutedEventArgs e)
    {
        if (!ready || SourceKind.SelectedIndex < 0 || ColumnChoice.SelectedIndex < 0) return;
        PrincipalField.Visibility = SourceKind.SelectedIndex == 2 ? Visibility.Collapsed : Visibility.Visible;
        Watermark.Visibility = Principal.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        ErrorNote.Visibility = Visibility.Collapsed;
        RunButton.IsEnabled = true;
        try
        {
            var options = ReadOptions();
            int number = sources[ColumnChoice.SelectedIndex].Length;
            int warm = options.Window + (options.Source == VarSource.Prices ? 1 : 0);
            string output = options.Exposure != null || options.Source == VarSource.ProfitLoss ? "风险金额" : "风险比例";
            Summary.Text = $"表格右侧新增 {number} 列  ·  {output}  ·  前 {warm} 行留空";
            Rule.Text = "请按时间从早到晚排列。每行只取之前的 " + options.Window +
                " 期，不含当期。窗口内有缺失则留空。" + (options.Source == VarSource.Prices ? "价格或净值须大于零。" : "损失为正，结果可为负。");
            if (warm >= sheet.Rows-sheet.Start)
                throw new ArgumentException($"当前数据不足。至少需要 {warm+1} 行数据，请缩短滚动窗口。");
        }
        catch (ArgumentException ex)
        {
            Summary.Text = "请检查计算参数";
            Rule.Text = ex.Message;
            RunButton.IsEnabled = false;
        }
    }
    private async void RunClick(object sender,RoutedEventArgs e)
    {
        if (active != null || !RunButton.IsEnabled || ColumnChoice.SelectedIndex < 0) return;
        ErrorNote.Visibility = Visibility.Collapsed;
        var inputs = sources[ColumnChoice.SelectedIndex];
        using var cts = new CancellationTokenSource();
        active = cts;
        Fields.IsEnabled = RunButton.IsEnabled = false;
        RunButton.Content = "正在计算…";
        try
        {
            var options = ReadOptions();
            var result = await Task.Run(()=>sheet.EvaluateVar(inputs,options,cts.Token),cts.Token);
            cts.Token.ThrowIfCancellationRequested();
            Calculated = result;
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            ErrorNote.Text = ex.Message;
            ErrorNote.Visibility = Visibility.Visible;
        }
        finally
        {
            Fields.IsEnabled = RunButton.IsEnabled = true;
            RunButton.Content = "计算并添加列";
            active = null;
        }
        if (Calculated.Length > 0) DialogResult = true;
        else if (cts.IsCancellationRequested) DialogResult = false;
    }
    private void CheckClose(object? sender,CancelEventArgs e)
    {
        if (active != null) { active.Cancel(); e.Cancel = true; }
    }
    private void CancelClick(object sender,RoutedEventArgs e) => Close();
    private void Keys(object sender,KeyEventArgs e)
    {
        if (e.Key != Key.Escape || SourceKind.IsDropDownOpen || ColumnChoice.IsDropDownOpen) return;
        e.Handled = true;
        Close();
    }
}
