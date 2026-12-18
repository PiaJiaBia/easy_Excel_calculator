using System.Globalization;
namespace ColumnLab;

internal enum Kind { Auto, Number, Percent, Text, Date }
internal readonly record struct Format(Kind Kind, int Places = 2);
internal readonly record struct Change(Format Format, long Version);
internal sealed record SheetEdit(bool Row, Dictionary<int,Change> Before, int[]? Sources = null);
internal sealed record SheetSettings(bool Header, bool Transposed, int[] Selected, int[] Marked,
    Dictionary<int,Change> Rows, Dictionary<int,Change> Columns, long Version,
    Stack<SheetEdit> Undo, List<VarColumn> AddedRows, List<VarColumn> AddedColumns);

// 保存原工作表坐标上的行列格式，转置只是交换坐标。交叉处以最后一次操作为准。
internal sealed partial class SheetView(SheetData sheet)
{
    public bool Transposed { get; set; }
    public bool Header { get; set; } = true;
    private int SourceRows => sheet.RowCount;
    private int SourceCols => sheet.ColumnCount;
    public int Rows => Transposed ? SourceCols + addedColumns.Count : SourceRows + addedRows.Count;
    public int Columns => Transposed ? SourceRows + addedRows.Count : SourceCols + addedColumns.Count;
    public int Start => Header && Rows > 0 ? 1 : 0;
    public HashSet<int> Selected { get; } = [];
    public HashSet<int> MarkedRows { get; } = [];
    public Dictionary<int,Stats> Results { get; } = [];
    private Dictionary<int,Change> rowStyles = [], columnStyles = [];
    private Stack<SheetEdit> undo = new();
    private List<VarColumn> addedRows = [], addedColumns = [];
    private long version;
    public SheetSettings Settings
    {
        get => new(Header, Transposed, [..Selected], [..MarkedRows], rowStyles, columnStyles, version, undo, addedRows, addedColumns);
        set
        {
            (Header,Transposed,rowStyles,columnStyles,version,undo) =
                (value.Header,value.Transposed,value.Rows,value.Columns,value.Version,value.Undo);
            (addedRows,addedColumns) = (value.AddedRows,value.AddedColumns);
            ResetSelection();
            Selected.UnionWith(value.Selected);
            MarkedRows.UnionWith(value.Marked);
        }
    }
    public bool CanUndo => undo.Count > 0;
    public bool UndoAdds => undo.TryPeek(out var last) && last.Sources != null;
    public int Anchor { get; set; } = -1;
    public int RowAnchor { get; set; } = -1;
    public void ResetSelection()
    {
        Anchor = RowAnchor = -1;
        Selected.Clear();
        MarkedRows.Clear();
        Results.Clear();
    }

    public void Apply(Format format)
    {
        bool byRow = MarkedRows.Count > 0;
        var axis = byRow != Transposed ? rowStyles : columnStyles;
        var targets = byRow ? MarkedRows : Selected;
        if (targets.Count == 0) return;
        var old = new Dictionary<int,Change>();
        var change = new Change(format, ++version);
        foreach (int i in targets)
        {
            old[i] = axis.GetValueOrDefault(i);
            axis[i] = change;
        }
        undo.Push(new(byRow != Transposed, old));
        Results.Clear();
    }
    public void Undo()
    {
        if (!undo.TryPop(out var edit)) return;
        var axis = edit.Row ? rowStyles : columnStyles;
        if (edit.Sources is { } inputs)
        {
            var list = edit.Row ? addedRows : addedColumns;
            list.RemoveRange(list.Count - inputs.Length, inputs.Length);
            ResetSelection();
            if (edit.Row == Transposed) Selected.UnionWith(inputs);
        }
        foreach (var (i, before) in edit.Before)
            if (before.Version == 0) axis.Remove(i);
            else axis[i] = before;
        Results.Clear();
    }
    public Format TargetFormat()
    {
        bool byRow = MarkedRows.Count > 0;
        var axis = byRow != Transposed ? rowStyles : columnStyles;
        var targets = byRow ? MarkedRows : Selected;
        if (targets.Count == 0) return new(Kind.Auto);
        return axis.GetValueOrDefault(targets.First(), new Change(new(Kind.Auto), 0)).Format;
    }
    public object? Raw(int r, int c)
    {
        if (Transposed) (r,c) = (c,r);
        if (r < SourceRows && c < SourceCols) return sheet.Cell(r,c);
        // 两个方向都追加过计算列时，交叉格由较晚生成且覆盖该位置的列提供。
        if (c >= SourceCols && addedColumns[c-SourceCols].Covers(r))
            return addedColumns[c-SourceCols].At(r);
        return r >= SourceRows ? addedRows[r-SourceRows].At(c) : null;
    }
    private Format StyleAt(int r, int c)
    {
        if (Transposed) (r,c) = (c,r);
        var row = rowStyles.GetValueOrDefault(r);
        var column = columnStyles.GetValueOrDefault(c);
        return (row.Version > column.Version ? row : column).Format;
    }

    public static string Letter(int index)
    {
        string result = "";
        for (int n = index + 1; n > 0; n = (n - 1) / 26)
            result = (char)('A' + (n - 1) % 26) + result;
        return result;
    }
    static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
    public static string General(object? value) => value switch
    {
        null => "",
        double d => d.ToString("G15", Inv),
        DateTime dt => dt.ToString(dt.TimeOfDay == TimeSpan.Zero ? "yyyy-MM-dd" : "yyyy-MM-dd HH:mm:ss", Inv),
        bool b => b ? "TRUE" : "FALSE",
        _ => Convert.ToString(value, Inv) ?? ""
    };
    public string Title(int column) => Generated(column)?.Name ??
        (Header ? General(Raw(0,column)).Trim().ReplaceLineEndings(" ") : "");
    public string Label(int column) => (Letter(column)+"  "+Title(column)).TrimEnd();

    public string Text(int r,int c)
    {
        object? raw = Raw(r,c);
        if (raw is null) return "";
        var f = StyleAt(r,c);
        if (f.Kind is Kind.Number or Kind.Percent && Statistics.TryNumber(raw,true,out var x))
        {
            if (f.Kind == Kind.Percent)
                return (Math.Abs(x) > double.MaxValue / 100 ? x.ToString("G15",Inv) : (x*100).ToString("F"+f.Places,Inv)+"%");
            return x.ToString("F"+f.Places,Inv);
        }
        if (f.Kind == Kind.Date)
        {
            if (raw is DateTime d) return d.ToString("yyyy-MM-dd",Inv);
            if (Statistics.TryNumber(raw, true, out var serial) && serial is >= 1 and < 2958466)
            {
                try { return DateTime.FromOADate(serial < 60 ? serial+1 : serial).ToString("yyyy-MM-dd",Inv); }
                catch (ArgumentException) { }
            }
            if (raw is string s && DateTime.TryParse(s, CultureInfo.GetCultureInfo("zh-CN"),
                DateTimeStyles.AllowWhiteSpaces, out var date)) return date.ToString("yyyy-MM-dd",Inv);
        }
        return General(raw);
    }
    public bool IsNumber(int r, int c) => StyleAt(r,c).Kind is not (Kind.Text or Kind.Date)
        && Statistics.TryNumber(Raw(r,c),true,out _);

    // 后台计算使用样式快照。空白保留为空白，被指定为文本或日期的数据不作数值。
    public Func<CancellationToken, Dictionary<int,Stats>> Prepare(int[] columns)
    {
        var view = new SheetView(sheet)
        {
            Transposed = Transposed, Header = Header, rowStyles = new(rowStyles), columnStyles = new(columnStyles),
            addedRows = [..addedRows], addedColumns = [..addedColumns]
        };
        return token =>
        {
            var stats = new Dictionary<int,Stats>();
            var values = new object?[view.Rows - view.Start];
            for (int i = 0; i < columns.Length; i++)
            {
                token.ThrowIfCancellationRequested();
                int c = columns[i];
                for (int r = view.Start; r < view.Rows; r++)
                {
                    if ((r & 2047) == 0) token.ThrowIfCancellationRequested();
                    object? value = view.Raw(r,c);
                    if (value is not null && !(value is string s && string.IsNullOrWhiteSpace(s))
                        && view.StyleAt(r,c).Kind is Kind.Text or Kind.Date) value = false;
                    values[r - view.Start] = value;
                }
                stats.Add(c, Statistics.Calculate(values, true, token));
            }
            return stats;
        };
    }

    public Report BuildReport(string file, string name, Operation operation, string title)
    {
        var lines = Selected.Order().Select(c =>
        {
            var s = Results[c];
            var value = s.Get(operation);
            string display = value is null ? s.Valid == 0 ? "无有效数值" : "超出范围" : General(value);
            if (value is double x && operation != Operation.Count && Generated(c)?.AsPercent == true &&
                (Transposed ? rowStyles : columnStyles).GetValueOrDefault(c).Format.Kind == Kind.Percent)
                display = (x*100).ToString("0.0000", Inv) + "%";
            return new ResultLine(Label(c), value, display, s.Valid, s.Blanks, s.Invalid);
        }).ToArray();
        string scope = (Transposed ? "已转置 · " : "") +
            (Start < Rows ? $"第 {Start+1}–{Rows} 行" : "无数据行") + (Header ? " · 首行为列名" : " · 无表头");
        return new(DateTime.Now, file, name, title, scope, lines);
    }
}
