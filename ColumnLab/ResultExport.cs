using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;

namespace ColumnLab;

internal sealed record ResultLine(string Label, double? Value, string Display, int Valid, int Blanks, int Invalid);
internal sealed record Report(DateTime Time, string FileName, string SheetName, string Operation,
                              string Scope, ResultLine[] Lines);

internal static class ResultExport
{
    private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;
    private static string[] Headers(Report report) => ["数据列", report.Operation, "有效数值", "空白", "非数值"];

    public static string ToTsv(Report report)
    {
        // 粘贴时每项只占一个单元格。仅信任由程序生成的数值，不信任源文件中的列名。
        static string Text(string value)
        {
            string s = Regex.Replace(value, @"[\p{Cc}\p{Cf}\u2028\u2029]", " ").Trim();
            return s.Length > 0 && "=+-@\"＝＋－＠".Contains(s[0]) ? "'" + s : s;
        }

        var buffer = new StringBuilder(string.Join('\t', Headers(report).Select(Text)));
        foreach (var line in report.Lines)
        {
            string result = line.Value is double x && double.IsFinite(x)
                ? x.ToString("R", Invariant) : Text(line.Display);
            buffer.Append("\r\n").Append(Text(line.Label)).Append('\t').Append(result)
                .Append('\t').Append(line.Valid.ToString(Invariant))
                .Append('\t').Append(line.Blanks.ToString(Invariant))
                .Append('\t').Append(line.Invalid.ToString(Invariant));
        }
        return buffer.ToString();
    }

    public static void Write(string path, Report report)
    {
        string destination = Path.GetFullPath(path);
        string temp = Path.Combine(Path.GetDirectoryName(destination)!, Path.GetRandomFileName());
        // 同目录写好整个 ZIP 再替换，目标被占用或写入失败时不会截断旧文件。
        var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        try
        {
            using (stream)
            {
                using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
                    WriteWorkbook(zip, report);
                stream.Flush(flushToDisk: true);
            }
            File.Move(temp, destination, overwrite: true);
        }
        catch
        {
            try { File.Delete(temp); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            throw;
        }
    }

    private static void WriteWorkbook(ZipArchive zip, Report report)
    {
        void Part(string path, string content)
        {
            using var part = zip.CreateEntry(path).Open();
            part.Write(Encoding.UTF8.GetBytes(content));
        }

        Part("[Content_Types].xml", """
            <Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types">
              <Default Extension="rels" ContentType="application/vnd.openxmlformats-package.relationships+xml"/>
              <Default Extension="xml" ContentType="application/xml"/>
              <Override PartName="/xl/workbook.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml"/>
              <Override PartName="/xl/styles.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.styles+xml"/>
              <Override PartName="/xl/worksheets/sheet1.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml"/>
            </Types>
            """);
        Part("_rels/.rels", """
            <Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships">
              <Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument" Target="xl/workbook.xml"/>
            </Relationships>
            """);
        Part("xl/workbook.xml", """
            <workbook xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main" xmlns:r="http://schemas.openxmlformats.org/officeDocument/2006/relationships">
              <bookViews><workbookView/></bookViews>
              <sheets><sheet name="计算结果" sheetId="1" r:id="rId1"/></sheets>
            </workbook>
            """);
        Part("xl/_rels/workbook.xml.rels", """
            <Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships">
              <Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet" Target="worksheets/sheet1.xml"/>
              <Relationship Id="rId2" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/styles" Target="styles.xml"/>
            </Relationships>
            """);
        Part("xl/styles.xml", Styles);
        using var sheet = zip.CreateEntry("xl/worksheets/sheet1.xml").Open();
        using var xml = XmlWriter.Create(sheet, new XmlWriterSettings { Encoding = new UTF8Encoding(false) });
        WriteSheet(xml, report);
    }

    private static void WriteSheet(XmlWriter xml, Report report)
    {
        xml.WriteStartElement("worksheet", "http://schemas.openxmlformats.org/spreadsheetml/2006/main");
        xml.WriteRaw("""
            <sheetViews><sheetView workbookViewId="0" showGridLines="0">
              <pane ySplit="8" topLeftCell="A9" activePane="bottomLeft" state="frozen"/>
            </sheetView></sheetViews>
            <cols>
              <col min="1" max="1" width="36" customWidth="1"/>
              <col min="2" max="2" width="27" customWidth="1"/>
              <col min="3" max="5" width="16" customWidth="1"/>
            </cols>
            """);
        xml.WriteStartElement("sheetData");
        void Row(int row, int height, params (object Value, int Style)[] cells)
        {
            string number = row.ToString(Invariant);
            xml.WriteStartElement("row");
            xml.WriteAttributeString("r", number);
            xml.WriteAttributeString("ht", height.ToString(Invariant));
            xml.WriteAttributeString("customHeight", "1");
            for (int i = 0; i < cells.Length; i++)
            {
                var (value, style) = cells[i];
                xml.WriteStartElement("c");
                xml.WriteAttributeString("r", "ABCDE"[i] + number);
                xml.WriteAttributeString("s", style.ToString(Invariant));
                if (value is string text)
                {
                    // 用户提供的文本一律写为内联字符串，即使以 "=" 开头也不会被执行。
                    xml.WriteAttributeString("t", "inlineStr");
                    xml.WriteStartElement("is");
                    xml.WriteStartElement("t");
                    xml.WriteAttributeString("xml", "space", null, "preserve");
                    xml.WriteString(ExcelText(text));
                    xml.WriteEndElement();
                    xml.WriteEndElement();
                }
                else xml.WriteElementString("v", Convert.ToString(value, Invariant));
                xml.WriteEndElement();
            }
            xml.WriteEndElement();
        }

        Row(1, 34, ("计算结果", 1));
        Row(2, Height(report.FileName, 66), ("源文件", 2), (report.FileName, 3));
        Row(3, 23, ("工作表", 2), (report.SheetName, 3));
        Row(4, 23, ("计算方式", 2), (report.Operation, 3));
        Row(5, Height(report.Scope, 66), ("数据范围", 2), (report.Scope, 3));
        Row(6, 23, ("计算时间", 2), (report.Time.ToOADate(), 4));
        Row(7, 8);
        Row(8, 26, Headers(report).Select(s => ((object)s, 5)).ToArray());
        for (int i = 0; i < report.Lines.Length; i++)
        {
            var line = report.Lines[i];
            int style = i % 2 == 0 ? 6 : 9;
            object result = line.Value is double x && double.IsFinite(x) ? x : line.Display;
            Row(i + 9, Height(line.Label, 31), (line.Label, style), (result, style + 1),
                (line.Valid, style + 2), (line.Blanks, style + 2), (line.Invalid, style + 2));
        }
        xml.WriteEndElement();
        if (report.Lines.Length > 0)
        {
            xml.WriteStartElement("autoFilter");
            xml.WriteAttributeString("ref", "A8:E" + (8 + report.Lines.Length).ToString(Invariant));
            xml.WriteEndElement();
        }
        xml.WriteRaw("""
            <mergeCells count="6">
              <mergeCell ref="A1:E1"/><mergeCell ref="B2:E2"/><mergeCell ref="B3:E3"/>
              <mergeCell ref="B4:E4"/><mergeCell ref="B5:E5"/><mergeCell ref="B6:E6"/>
            </mergeCells>
            """);
        xml.WriteEndElement();
    }

    private static int Height(string s, int width)
    {
        int cells = 0;
        foreach (char c in s) cells += c <= 127 ? 1 : 2;
        return Math.Min(390, 23 + 17 * (cells / width));
    }

    private static string ExcelText(string text)
    {
        // 工作表的最大字符串长度为 32767 个 UTF-16 单元。避免截断代理对。
        var clean = new StringBuilder(Math.Min(text.Length, 32767));
        foreach (var rune in text.EnumerateRunes())
        {
            if (clean.Length + rune.Utf16SequenceLength > 32767) break;
            if (Rune.IsControl(rune) || rune.Value is 0xfffe or 0xffff) clean.Append(' ');
            else clean.Append(rune);
        }
        // 避免 Excel 把原样的 _xHHHH_ 字段名当作 XML 转义序列。
        return Regex.Replace(clean.ToString(), @"_(?=[xX][0-9a-fA-F]{4}_)", "_x005F_");
    }

    // 单元格格式依次为常规、标题、说明、说明值、日期、表头、两组交替的标签/结果/计数。
    private const string Styles = """
        <styleSheet xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main">
          <numFmts count="1"><numFmt numFmtId="164" formatCode="yyyy-mm-dd hh:mm:ss"/></numFmts>
          <fonts count="4">
            <font><sz val="10"/><color rgb="FF233B38"/><name val="Microsoft YaHei"/></font>
            <font><b/><sz val="15"/><color rgb="FFFFFFFF"/><name val="Microsoft YaHei"/></font>
            <font><b/><sz val="10"/><color rgb="FF155747"/><name val="Microsoft YaHei"/></font>
            <font><b/><sz val="10"/><color rgb="FFFFFFFF"/><name val="Microsoft YaHei"/></font>
          </fonts>
          <fills count="6">
            <fill><patternFill patternType="none"/></fill>
            <fill><patternFill patternType="gray125"/></fill>
            <fill><patternFill patternType="solid"><fgColor rgb="FF104A41"/></patternFill></fill>
            <fill><patternFill patternType="solid"><fgColor rgb="FFE6F4F0"/></patternFill></fill>
            <fill><patternFill patternType="solid"><fgColor rgb="FF176A59"/></patternFill></fill>
            <fill><patternFill patternType="solid"><fgColor rgb="FFF2F8F6"/></patternFill></fill>
          </fills>
          <borders count="1"><border/></borders>
          <cellStyleXfs count="1"><xf numFmtId="0" fontId="0" fillId="0" borderId="0"/></cellStyleXfs>
          <cellXfs count="12">
            <xf numFmtId="0" fontId="0" fillId="0" borderId="0" xfId="0"/>
            <xf fontId="1" fillId="2" xfId="0" applyAlignment="1" applyFont="1" applyFill="1"><alignment horizontal="left" indent="1" vertical="center"/></xf>
            <xf fontId="2" fillId="3" xfId="0" applyAlignment="1" applyFont="1" applyFill="1"><alignment horizontal="left" indent="1" vertical="center"/></xf>
            <xf xfId="0" applyAlignment="1"><alignment horizontal="left" indent="1" vertical="center" wrapText="1"/></xf>
            <xf numFmtId="164" xfId="0" applyNumberFormat="1" applyAlignment="1"><alignment horizontal="left" indent="1" vertical="center"/></xf>
            <xf fontId="3" fillId="4" xfId="0" applyAlignment="1" applyFont="1" applyFill="1"><alignment horizontal="center" vertical="center"/></xf>
            <xf xfId="0" applyAlignment="1"><alignment horizontal="left" indent="1" vertical="center" wrapText="1"/></xf>
            <xf fontId="2" xfId="0" applyAlignment="1" applyFont="1"><alignment horizontal="right" indent="1" vertical="center"/></xf>
            <xf numFmtId="3" xfId="0" applyNumberFormat="1" applyAlignment="1"><alignment horizontal="right" indent="1" vertical="center"/></xf>
            <xf fillId="5" xfId="0" applyAlignment="1" applyFill="1"><alignment horizontal="left" indent="1" vertical="center" wrapText="1"/></xf>
            <xf fontId="2" fillId="5" xfId="0" applyAlignment="1" applyFont="1" applyFill="1"><alignment horizontal="right" indent="1" vertical="center"/></xf>
            <xf numFmtId="3" fillId="5" xfId="0" applyNumberFormat="1" applyAlignment="1" applyFill="1"><alignment horizontal="right" indent="1" vertical="center"/></xf>
          </cellXfs>
          <cellStyles count="1"><cellStyle name="Normal" xfId="0" builtinId="0"/></cellStyles>
        </styleSheet>
        """;
}
