using System.Globalization;
namespace ColumnLab;

internal sealed record VarColumn(string Name, int Source, VarOptions Options, int Start, double?[] Values)
{
    public bool AsPercent => Options.Source != VarSource.ProfitLoss && Options.Exposure == null;
    public bool Covers(int i) => i < Start + Values.Length;
    public object? At(int i) => i < Start ? Name : Covers(i) ? Values[i-Start] : null;
    public int FirstResult => Start + Array.FindIndex(Values, x => x.HasValue);
}

internal sealed partial class SheetView
{
    public bool HasComputed => addedColumns.Count > 0 || addedRows.Count > 0;
    private int BaseWidth => Transposed ? SourceRows : SourceCols;
    private List<VarColumn> Computed => Transposed ? addedRows : addedColumns;
    public void UseSampleFormats()
    {
        columnStyles[1] = new(new(Kind.Percent, 2),++version);
        columnStyles[2] = new(new(Kind.Number, 6),++version);
        columnStyles[3] = new(new(Kind.Number, 2),++version);
        Selected.Add(1);
    }
    public VarColumn? Generated(int column) => column >= BaseWidth ? Computed[column-BaseWidth] : null;

    // 弹窗期间主窗口只读。先在后台完成整批计算，成功后再在 UI 线程一次追加。
    public VarColumn[] EvaluateVar(int[] inputs, VarOptions options, CancellationToken token)
    {
        int count = Rows-Start;
        if (inputs.Length == 0 || inputs.Any(c => c < 0 || c >= Columns))
            throw new ArgumentException("请先选择有效的数据列。");
        if ((long)count * inputs.Length > 16_000_000)
            throw new InvalidOperationException("本次要生成的数据过多，请减少选择的列数后再试。");
        int required = options.Window + (options.Source == VarSource.Prices ? 2 : 1);
        if (count < required)
            throw new ArgumentException($"当前只有 {count} 行数据，至少需要 {required} 行。请缩短窗口。");

        var added = new List<VarColumn>();
        var known = new HashSet<string>(Computed.Select(v=>v.Name),StringComparer.OrdinalIgnoreCase);
        if (Header)
            for (int c=0; c<BaseWidth; c++)
            {
                if ((c & 2047)==0) token.ThrowIfCancellationRequested();
                if (Raw(0,c) is string text) known.Add(text.Trim());
            }
        foreach (int c in inputs)
        {
            token.ThrowIfCancellationRequested();
            var input = new double?[count];
            for (int i=0; i<count; i++)
            {
                if ((i & 2047)==0) token.ThrowIfCancellationRequested();
                if (StyleAt(Start+i,c).Kind is Kind.Text or Kind.Date) continue;
                var raw = Raw(Start+i,c);
                if (!Statistics.TryNumber(raw,true,out double x)) continue;
                // 带百分号的文本已由通用解析器除以 100。百分点模式仅缩放裸数字。
                if (options.Source == VarSource.PercentPoints && raw is string s &&
                    s.TrimEnd() is { Length: > 0 } t && t[^1] is '%' or '％') x *= 100;
                input[i] = x;
            }
            var values = VarCalculator.Calculate(input,options,token);
            if (!values.Any(x => x.HasValue))
            {
                string need = options.Source == VarSource.Prices
                    ? $"连续 {options.Window+1} 个大于零的价格或净值"
                    : $"连续 {options.Window} 个数值";
                throw new InvalidOperationException($"{Letter(c)} 列无法生成结果。预测行之前需有{need}，请检查输入类型、缺失值或缩短窗口。");
            }
            string confidence = (options.Confidence * 100).ToString("0.####",CultureInfo.InvariantCulture);
            string unit = options.Source == VarSource.ProfitLoss || options.Exposure.HasValue ? "金额" : "";
            var basic = $"VaR{unit} {confidence}% · {options.Window}期 · {Letter(c)}";
            if (options.Exposure is double exposure) basic += " · 本金 " + exposure.ToString("G15",Inv);
            string name = basic;
            for (int repeat=2; !known.Add(name); repeat++) name = basic + $" ({repeat})";
            added.Add(new(name,c,options,Start,values));
        }
        return added.ToArray();
    }

    public void Append(VarColumn[] columns)
    {
        if (columns.Length == 0) return;
        var axis = Transposed ? rowStyles : columnStyles;
        var prior = new Dictionary<int,Change>();
        ResetSelection();
        foreach (var item in columns)
        {
            int next = Columns;
            prior.Add(next,axis.GetValueOrDefault(next));
            axis[next] = new Change(item.AsPercent ? new(Kind.Percent,4) : new(Kind.Number,2),++version);
            Computed.Add(item);
            Selected.Add(next);
        }
        undo.Push(new(Transposed,prior,columns.Select(item=>item.Source).ToArray()));
    }

    public void ExportValues(string path,string sheetName,CancellationToken token)
    {
        int offset = Header ? 0 : 1;
        object? Value(int row,int col) => row == 0 ?
            Generated(col)?.Name ?? (Header ? Raw(0,col) : Letter(col)) : Raw(row-offset,col);
        bool Percent(int row,int col) => row > 0 && StyleAt(row-offset,col).Kind == Kind.Percent;
        SheetExport.Write(path,sheetName,Rows+offset,Columns,true,Value,Percent,token);
    }
}
