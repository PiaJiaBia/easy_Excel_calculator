using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace ColumnLab;

/// <summary>只绘制视口中的单元格。行、列均为当前方向的零基索引。</summary>
public sealed class SheetGrid : Grid
{
    const double HeaderHeight = 40, RowHeight = 34, Bar = 16;
    static readonly Brush Rule = ColorBrush(0xe6ebef), Head = ColorBrush(0xf6f8fa),
        Ink = ColorBrush(0x1d2a39), Muted = ColorBrush(0x637386), Accent = ColorBrush(0x087e68),
        Mint = ColorBrush(0xe6f6f0), Deep = ColorBrush(0x08604e), SelectedHead = ColorBrush(0xd8f1e8),
        Hover = ColorBrush(0xecf1f5), Cross = ColorBrush(0xd3eee4);
    static readonly Typeface Regular = new("Microsoft YaHei UI"),
        Strong = new(new FontFamily("Microsoft YaHei UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal),
        Numeric = new("Segoe UI");
    static readonly Pen Tick = new(Accent, 1.8) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
    static readonly IReadOnlySet<int> Empty = new HashSet<int>();

    readonly ScrollBar vertical = new() { Width = Bar, HorizontalAlignment = HorizontalAlignment.Right, SmallChange = RowHeight };
    readonly ScrollBar horizontal = new() { Orientation = Orientation.Horizontal, Height = Bar,
        VerticalAlignment = VerticalAlignment.Bottom, SmallChange = 1 };
    readonly Dictionary<int, double> widths = new();
    readonly DispatcherTimer hintDelay = new() { Interval = TimeSpan.FromMilliseconds(550) };
    readonly ToolTip hint = new() { Placement = PlacementMode.Mouse, IsHitTestVisible = false };
    Func<int, string> name = _ => "";
    Func<int, int, string> text = (_, _) => "";
    Func<int, int, bool> numeric = (_, _) => false;
    int rows, columns, firstRow;
    double width, height, gutter, stretch;
    int deferredColumn = -1;
    IReadOnlySet<int> selectedRows = Empty, selectedColumns = Empty;
    readonly record struct Hit(int Row, int Column, bool Resize = false);
    Hit? hover;
    int dragging = -1;
    double dragX, dragWidth;
    bool customized;

    public event Action<bool, int, bool>? Picked;

    public SheetGrid()
    {
        ClipToBounds = Focusable = UseLayoutRounding = SnapsToDevicePixels = true;
        TextOptions.SetTextFormattingMode(this, TextFormattingMode.Display);
        Children.Add(vertical);
        Children.Add(horizontal);
        vertical.ValueChanged += (_, _) => ViewMoved();
        horizontal.ValueChanged += (_, _) => ViewMoved();
        SizeChanged += (_, _) => UpdateViewport();
        Unloaded += (_, _) => HideHint();
        hintDelay.Tick += (_, _) => ShowHint();
        UpdateViewport();
    }

    public void LoadSheet(int rows, int columns, int firstRow, Func<int, string> columnName,
        Func<int, int, string> cellText, Func<int, int, bool> isNumber)
    {
        this.rows = Math.Max(0, rows);
        this.columns = Math.Max(0, columns);
        this.firstRow = Math.Clamp(firstRow, 0, this.rows);
        (name, text, numeric) = (columnName, cellText, isNumber);
        selectedRows = selectedColumns = Empty;
        deferredColumn = -1;
        if (IsMouseCaptured) ReleaseMouseCapture();
        widths.Clear();
        customized = false;
        vertical.Value = horizontal.Value = 0;
        UpdateViewport();
    }

    public void SetSelection(IReadOnlySet<int> rows, IReadOnlySet<int> columns)
    {
        selectedRows = rows;
        selectedColumns = columns;
        InvalidateVisual();
    }

    public void RefreshView()
    {
        if (!customized) widths.Clear();
        UpdateViewport();
    }

    public void RevealColumn(int column)
    {
        if (column < 0 || column >= columns) return;
        if (width <= gutter) { deferredColumn = column; return; }
        if (column < horizontal.Value) horizontal.Value = column;
        else horizontal.Value = Math.Max(horizontal.Value, LeftForRightEdge(column));
    }

    public void RevealRow(int row)
    {
        if (row < firstRow || row >= rows) return;
        int visible = Math.Max(1,(int)(vertical.ViewportSize / RowHeight));
        if (row >= firstRow + visible)
            vertical.Value = Math.Min(vertical.Maximum, (row - firstRow - visible / 3) * RowHeight);
    }

    static SolidColorBrush ColorBrush(int rgb)
    {
        var b = new SolidColorBrush(Color.FromRgb((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb));
        b.Freeze();
        return b;
    }

    static string Letters(int index)
    {
        Span<char> buffer = stackalloc char[8];
        int pos = buffer.Length;
        do
        {
            buffer[--pos] = (char)('A' + index % 26);
            index = index / 26 - 1;
        } while (index >= 0);
        return new string(buffer[pos..]);
    }

    static int Estimate(string s)
    {
        int w = 0;
        foreach (char c in s)
        {
            w += c <= 127 ? 8 : 14;
            if (w >= 600) break;
        }
        return w;
    }

    // 转置后的列数可能超过一百万。按需测量，布局不必扫描每一列。
    double ColumnWidth(int column)
    {
        if (!widths.TryGetValue(column, out double w))
        {
            int sample = Estimate(name(column));
            w = sample + Letters(column).Length * 8 + 58;
            bool blank = sample == 0;
            for (int r = firstRow; r < Math.Min(rows, firstRow + 10); r++)
            {
                int content = Estimate(text(r, column));
                if (content > 0) blank = false;
                w = Math.Max(w, content + 28);
            }
            widths[column] = w = blank ? 84 : Math.Clamp(w, 122, 182);
        }
        return w + (w >= 122 ? stretch : 0);
    }

    // 横轴单位为列，允许左端只显示部分列，保证最后一列恰好贴住视口右侧。
    double LeftForRightEdge(int column)
    {
        double room = width - gutter;
        for (int c = column; c >= 0; c--)
        {
            double w = ColumnWidth(c);
            if (w >= room) return c + Math.Max(0, 1 - room / w);
            room -= w;
        }
        return 0;
    }

    // 只差少量空间时平摊给有内容的列，避免为十几个像素出现横向滚动条。
    bool FitColumns()
    {
        double room = width - gutter;
        if (columns == 0 || room <= 0) return true;
        if (customized) return LeftForRightEdge(columns - 1) == 0;
        if (columns * 84d > room) return false;
        int count = 0;
        for (int c = 0; c < columns; c++)
        {
            double w = ColumnWidth(c);
            room -= w;
            if (w >= 122) count++;
        }
        if (count == 0) return room >= 0;
        double adjustment = Math.Floor(room / count);
        if (adjustment < -12) return false;
        stretch = Math.Min(adjustment, 56);
        return true;
    }

    void UpdateViewport()
    {
        gutter = Math.Max(56, rows.ToString(CultureInfo.InvariantCulture).Length * 8 + 30);
        stretch = 0;
        double body = (rows - firstRow) * RowHeight;
        bool y = body + HeaderHeight > ActualHeight;
        width = Math.Max(0, ActualWidth - (y ? Bar : 0));
        bool x = !FitColumns();
        height = Math.Max(0, ActualHeight - (x ? Bar : 0));
        y = body + HeaderHeight > height;
        width = Math.Max(0, ActualWidth - (y ? Bar : 0));
        vertical.Visibility = y ? Visibility.Visible : Visibility.Collapsed;
        vertical.Margin = new Thickness(0, HeaderHeight, 0, x ? Bar : 0);
        horizontal.Visibility = x ? Visibility.Visible : Visibility.Collapsed;
        horizontal.Margin = new Thickness(gutter, 0, y ? Bar : 0, 0);
        vertical.ViewportSize = Math.Max(0, height - HeaderHeight);
        vertical.Maximum = Math.Max(0, body - vertical.ViewportSize);
        vertical.LargeChange = Math.Max(RowHeight, vertical.ViewportSize - RowHeight);
        horizontal.Maximum = x && width > gutter ? LeftForRightEdge(columns - 1) : 0;
        horizontal.ViewportSize = columns - horizontal.Maximum;
        horizontal.LargeChange = Math.Max(1, Math.Floor(horizontal.ViewportSize) - 1);
        if (deferredColumn >= 0 && width > gutter)
        {
            RevealColumn(deferredColumn);
            deferredColumn = -1;
        }
        ViewMoved();
    }

    IEnumerable<(int Column, double X, double Width)> VisibleColumns()
    {
        int first = (int)horizontal.Value;
        if (first >= columns) yield break;
        double left = gutter - Math.Round((horizontal.Value - first) * ColumnWidth(first));
        for (int c = first; c < columns && left < width; c++)
        {
            double w = ColumnWidth(c);
            yield return (c, left, w);
            left += w;
        }
    }

    void ViewMoved()
    {
        hover = null;
        HideHint();
        if (dragging == -1) Cursor = null;
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        dc.DrawRectangle(Brushes.White, null, new Rect(RenderSize));
        if (height <= HeaderHeight || width <= gutter) return;
        double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        int first = firstRow + (int)(vertical.Value / RowHeight);
        double top = HeaderHeight - Math.Round(vertical.Value % RowHeight);
        int last = Math.Min(rows, first + (int)Math.Ceiling((height - top) / RowHeight));
        double bottom = Math.Min(height, top + (last - first) * RowHeight);
        double right = gutter;
        var bands = VisibleColumns().ToArray();
        bool headerOnly = rows == firstRow;
        if (bands.Length != 0) right = Math.Min(width, bands[^1].X + bands[^1].Width);
        dc.DrawRectangle(Head, null, new Rect(0, 0, width, HeaderHeight));
        DrawText(dc, "#", Numeric, Muted, 0, 0, gutter, HeaderHeight, dpi, TextAlignment.Center);
        dc.PushClip(new RectangleGeometry(new Rect(gutter, 0, width - gutter, HeaderHeight)));
        foreach (var (c, x, w) in bands)
        {
            bool active = selectedColumns.Contains(c);
            if (active || hover?.Column == c)
                dc.DrawRectangle(active ? SelectedHead : Hover, null, new Rect(x, 0, w, HeaderHeight));
            if (active)
            {
                dc.DrawRectangle(Accent, null, new Rect(x, 0, w, 2));
                DrawTick(dc, x + w - 18, HeaderHeight / 2);
            }
            double available = w - (active ? 38 : 24);
            string key = Letters(c);
            double codeWidth = Math.Min(available, key.Length * 10 + 4);
            DrawText(dc, key, Numeric, active ? Accent : Muted, x + 12, 0, codeWidth, HeaderHeight, dpi);
            DrawText(dc, name(c), Strong, active ? Deep : Ink,
                x + 18 + codeWidth, 0, available - codeWidth - 6, HeaderHeight, dpi);
            dc.DrawRectangle(Rule, null, new Rect(x + w - 1, 0, 1, HeaderHeight));
        }
        dc.Pop();
        dc.PushClip(new RectangleGeometry(new Rect(0, HeaderHeight, width, height - HeaderHeight)));
        for (int r = first; r < last; r++)
        {
            double y = top + (r - first) * RowHeight;
            bool active = selectedRows.Contains(r);
            dc.DrawRectangle(active ? SelectedHead : hover?.Row == r ? Hover : Head, null, new Rect(0, y, gutter, RowHeight));
            if (active)
            {
                dc.DrawRectangle(Accent, null, new Rect(0, y, 2, RowHeight));
                DrawTick(dc, 11, y + RowHeight / 2);
                dc.DrawRectangle(Mint, null, new Rect(gutter, y, right - gutter, RowHeight));
            }
            DrawText(dc, (r + 1).ToString(CultureInfo.InvariantCulture), Numeric, active ? Accent : Muted,
                active ? 17 : 0, y, gutter - (active ? 17 : 0), RowHeight, dpi, TextAlignment.Center);
        }
        dc.PushClip(new RectangleGeometry(new Rect(gutter, HeaderHeight, width - gutter, height - HeaderHeight)));
        foreach (var (c, x, w) in bands)
        {
            bool chosen = selectedColumns.Contains(c);
            if (chosen && !headerOnly)
                dc.DrawRectangle(Mint, null, new Rect(x, HeaderHeight, w, Math.Max(0, bottom - HeaderHeight)));
            for (int r = first; r < last; r++)
            {
                double y = top + (r - first) * RowHeight;
                bool rowChosen = selectedRows.Contains(r);
                if (rowChosen && chosen) dc.DrawRectangle(Cross, null, new Rect(x, y, w, RowHeight));
                string value = text(r, c);
                if (value.Length == 0) continue;
                bool number = numeric(r, c);
                DrawText(dc, value, number ? Numeric : Regular, chosen || rowChosen ? Deep : Ink,
                    x + 12, y, w - 24, RowHeight, dpi, number ? TextAlignment.Right : TextAlignment.Left);
            }
            if (!headerOnly)
                dc.DrawRectangle(Rule, null, new Rect(x + w - 1, HeaderHeight, 1, Math.Max(0, bottom - HeaderHeight)));
        }
        dc.Pop();
        for (int r = first; r < last; r++)
            dc.DrawRectangle(Rule, null, new Rect(0, top + (r - first + 1) * RowHeight - 1, right, 1));
        dc.Pop();
        dc.DrawRectangle(Rule, null, new Rect(0, HeaderHeight - 1, width, 1));
        dc.DrawRectangle(Rule, null, new Rect(gutter - 1, 0, 1, Math.Max(HeaderHeight, bottom)));
    }

    static void DrawText(DrawingContext dc, string s, Typeface face, Brush color, double x, double y,
        double w, double h, double dpi, TextAlignment alignment = TextAlignment.Left)
    {
        if (w < 8 || string.IsNullOrEmpty(s)) return;
        if (s.Length > 256) s = s[..256] + "…";
        s = s.Replace('\r', ' ').Replace('\n', ' ').Replace('\t', ' ');
        var run = new FormattedText(s, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
            face, face == Numeric ? 14 : 13, color, dpi)
        {
            MaxTextWidth = w, MaxLineCount = 1, Trimming = TextTrimming.CharacterEllipsis, TextAlignment = alignment
        };
        dc.DrawText(run, new Point(x, y + Math.Round((h - run.Height) / 2)));
    }

    static void DrawTick(DrawingContext dc, double x, double y)
    {
        dc.DrawLine(Tick, new Point(x - 4, y), new Point(x - 1, y + 3));
        dc.DrawLine(Tick, new Point(x - 1, y + 3), new Point(x + 5, y - 3));
    }

    Hit? Identify(Point p)
    {
        if (p.X < 0 || p.Y < 0 || p.X >= width || p.Y >= height) return null;
        bool header = p.Y < HeaderHeight;
        int row = header ? -1 : firstRow + (int)((p.Y - HeaderHeight + Math.Round(vertical.Value)) / RowHeight);
        if (row >= rows) return null;
        if (p.X < gutter) return header ? null : new Hit(row, -1);
        foreach (var (c, x, w) in VisibleColumns())
        {
            if (header && Math.Abs(p.X - x - w) <= 4) return new Hit(-1, c, true);
            if (p.X < x + w) return new Hit(row, c);
        }
        return null;
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        Point p = e.GetPosition(this);
        if (Identify(p) is not Hit hit) return;
        e.Handled = true;
        Focus();
        HideHint();
        if (hit.Resize)
        {
            if (!CaptureMouse()) return;
            dragging = hit.Column;
            dragX = p.X;
            dragWidth = ColumnWidth(dragging);
            if (stretch != 0)
                foreach (int c in widths.Keys.ToArray()) widths[c] = ColumnWidth(c);
            stretch = 0;
            customized = true;
            Cursor = Cursors.SizeWE;
            return;
        }
        bool row = hit.Column < 0;
        Picked?.Invoke(row, row ? hit.Row : hit.Column, Keyboard.Modifiers.HasFlag(ModifierKeys.Shift));
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        var p = e.GetPosition(this);
        if (dragging >= 0)
        {
            widths[dragging] = Math.Clamp(Math.Round(dragWidth + p.X - dragX), 80, 600);
            UpdateViewport();
            return;
        }
        Hit? next = Identify(p);
        if (next == hover) return;
        hover = next;
        HideHint();
        Cursor = next is null ? null : next.Value.Resize ? Cursors.SizeWE : Cursors.Hand;
        if (next is { Column: >= 0, Resize: false }) hintDelay.Start();
        InvalidateVisual();
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        if (dragging < 0) return;
        ReleaseMouseCapture();
        e.Handled = true;
    }

    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        base.OnLostMouseCapture(e);
        if (dragging < 0) return;
        dragging = -1;
        ViewMoved();
    }

    protected override void OnMouseLeave(MouseEventArgs e)
    {
        base.OnMouseLeave(e);
        ViewMoved();
    }

    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        base.OnMouseWheel(e);
        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) || vertical.Maximum == 0)
            horizontal.Value -= e.Delta / 120.0;
        else
        {
            int lines = SystemParameters.WheelScrollLines;
            vertical.Value -= e.Delta / 120.0 * (lines < 0 ? vertical.LargeChange : lines * RowHeight);
        }
        e.Handled = true;
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Handled) return;
        switch (e.Key)
        {
            case Key.Up: vertical.Value -= RowHeight; break;
            case Key.Down: vertical.Value += RowHeight; break;
            case Key.Left: horizontal.Value--; break;
            case Key.Right: horizontal.Value++; break;
            case Key.PageUp: vertical.Value -= vertical.LargeChange; break;
            case Key.PageDown: vertical.Value += vertical.LargeChange; break;
            case Key.Home: vertical.Value = horizontal.Value = 0; break;
            case Key.End: vertical.Value = vertical.Maximum; break;
            default: return;
        }
        e.Handled = true;
    }

    void HideHint()
    {
        hintDelay.Stop();
        hint.IsOpen = false;
    }

    void ShowHint()
    {
        hintDelay.Stop();
        if (hover is not Hit h || h.Column < 0 || !IsVisible) return;
        var value = h.Row < 0 ? name(h.Column) : text(h.Row, h.Column);
        double free = ColumnWidth(h.Column) - (h.Row < 0 ? 62 + Letters(h.Column).Length * 10 : 24);
        if (Estimate(value) <= free && value.IndexOfAny(['\r', '\n', '\t']) < 0) return;
        hint.Content = new TextBlock
        {
            Text = value.Length > 4096 ? value[..4096] + "…" : value,
            TextWrapping = TextWrapping.Wrap, MaxWidth = 460, MaxHeight = 360, FontSize = 13
        };
        hint.IsOpen = true;
    }
}
