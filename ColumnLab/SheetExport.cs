using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;

namespace ColumnLab;

/// <summary>逐行导出当前视图的值。所有坐标均为零基，rows 包含实际写出的表头。</summary>
internal static class SheetExport
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
    private const string Main = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
    private const string Rel = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
    private static readonly XmlWriterSettings Settings = new()
    {
        Encoding = new UTF8Encoding(false),
        NewLineHandling = NewLineHandling.Entitize
    };

    public static void Write(string path, string name, int rows, int columns, bool header,
        Func<int, int, object?> raw, Func<int, int, bool> percent, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (rows < 1 || columns < 1) throw new InvalidDataException("当前工作表没有可导出的数据。");
        if (rows > 1_048_576) throw new InvalidDataException("导出行数超过 Excel 上限（含表头 1,048,576 行），请拆分数据后重试。");
        if (columns > 16_384) throw new InvalidDataException("导出列数超过 Excel 上限（含计算列 16,384 列），请减少列数后重试。");
        if ((long)rows * columns > 200_000_000)
            throw new InvalidDataException("导出区域超过两亿个单元格，请拆分数据或去除多余空行和空列后重试。");
        if (string.IsNullOrWhiteSpace(name) || name.Length > 31 || name.IndexOfAny([':', '\\', '/', '?', '*', '[', ']']) >= 0
            || name.StartsWith('\'') || name.EndsWith('\''))
            throw new InvalidDataException("工作表名称无效，请使用不超过 31 个字符的有效 Excel 工作表名称。");

        string target = Path.GetFullPath(path);
        string temp = Path.Combine(Path.GetDirectoryName(target)!, Path.GetRandomFileName());
        var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        try
        {
            using (output)
            {
                using (var zip = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true))
                {
                    WriteParts(zip, name);
                    using var part = zip.CreateEntry("xl/worksheets/sheet1.xml", CompressionLevel.Fastest).Open();
                    using var xml = XmlWriter.Create(part, Settings);
                    WriteData(xml, rows, columns, header, raw, percent, token);
                }
                output.Flush(flushToDisk: true);
            }
            token.ThrowIfCancellationRequested();
            File.Move(temp, target, overwrite: true);
        }
        catch
        {
            try { File.Delete(temp); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            throw;
        }
    }

    private static string ColumnName(int index)
    {
        string name = "";
        for (int n = index + 1; n > 0; n = (n - 1) / 26)
            name = (char)('A' + (n - 1) % 26) + name;
        return name;
    }

    private static void WriteData(XmlWriter xml, int rows, int columns, bool header,
        Func<int, int, object?> raw, Func<int, int, bool> percent, CancellationToken token)
    {
        string[] letters = Enumerable.Range(0, columns).Select(ColumnName).ToArray();
        string range = "A1:" + letters[^1] + rows.ToString(Inv);
        xml.WriteStartElement("worksheet", Main);
        xml.WriteStartElement("dimension");
        xml.WriteAttributeString("ref", range);
        xml.WriteEndElement();
        if (header)
            xml.WriteRaw("""
                <sheetViews><sheetView workbookViewId="0">
                  <pane ySplit="1" topLeftCell="A2" activePane="bottomLeft" state="frozen"/>
                </sheetView></sheetViews>
                """);
        xml.WriteRaw("""<sheetFormatPr defaultRowHeight="18" defaultColWidth="25"/>""");
        xml.WriteStartElement("sheetData");
        for (int r = 0; r < rows; r++)
        {
            bool title = header && r == 0;
            string number = (r + 1).ToString(Inv);
            xml.WriteStartElement("row");
            xml.WriteAttributeString("r", number);
            if (title)
            {
                xml.WriteAttributeString("ht", "32");
                xml.WriteAttributeString("customHeight", "1");
            }
            for (int c = 0; c < columns; c++)
            {
                if ((c & 1023) == 0) token.ThrowIfCancellationRequested();
                object? value = raw(r, c);
                // 保留真实地址。空行不挤占下一行，末尾为空的列也保留范围。
                if (value is null or DBNull && !title && (c != columns - 1 || r != 0)) continue;
                WriteCell(xml, letters[c] + number, value, title, percent, r, c);
            }
            xml.WriteEndElement();
        }
        xml.WriteEndElement();
        if (header && rows > 1)
        {
            xml.WriteStartElement("autoFilter");
            xml.WriteAttributeString("ref", range);
            xml.WriteEndElement();
        }
        xml.WriteEndElement();
    }

    private static void WriteCell(XmlWriter xml, string address, object? raw, bool title,
        Func<int, int, bool> percent, int row, int column)
    {
        string? value = null, type = null;
        int style = 0;
        switch (raw)
        {
            case null or DBNull:
                break;
            case bool flag:
                type = "b";
                value = flag ? "1" : "0";
                break;
            case DateTime date:
                style = date.TimeOfDay == TimeSpan.Zero ? 2 : 3;
                if (date.Year < 1900)
                {
                    // Excel 时间列也可能以 1899-12-30 为基准日期。
                    if (date.Date != new DateTime(1899, 12, 30))
                        throw new InvalidDataException($"{address} 的日期早于 Excel 可表示的起始日期，无法按原值导出。");
                    style = 4;
                }
                double serial = date.ToOADate();
                // 1900-03-01 以前的日期需扣除 Excel 兼容的虚构闰日。
                if (date.Year == 1900 && date.Month < 3) serial--;
                value = serial.ToString("R", Inv);
                break;
            case DateTimeOffset offset:
                type = "d";
                style = 3;
                value = offset.ToString("yyyy-MM-dd'T'HH:mm:ss.fffzzz", Inv);
                break;
            case TimeSpan duration:
                style = 4;
                value = duration.TotalDays.ToString("R", Inv);
                break;
            case double or float or decimal or int or long or short or byte or uint or ulong or ushort or sbyte:
                if (!double.IsFinite(Convert.ToDouble(raw, Inv)))
                    throw new InvalidDataException($"{address} 的数值超出 Excel 可表示的范围，无法导出。");
                if (percent(row, column)) style = 1;
                value = Convert.ToString(raw, Inv);
                break;
            default:
                type = "inlineStr";
                value = Convert.ToString(raw, Inv) ?? "";
                if (value.Length > 32767)
                    throw new InvalidDataException($"{address} 的文字超过 Excel 单元格上限 32,767 个字符，无法完整导出。");
                break;
        }

        xml.WriteStartElement("c");
        xml.WriteAttributeString("r", address);
        if (title) style += 5;
        if (style != 0) xml.WriteAttributeString("s", style.ToString(Inv));
        if (type != null) xml.WriteAttributeString("t", type);
        if (type == "inlineStr")
        {
            // 文本即使以等号开头也不能变成公式。保留前后空格、换行和字面量 _xHHHH_。
            xml.WriteStartElement("is");
            xml.WriteStartElement("t");
            xml.WriteAttributeString("xml", "space", null, "preserve");
            xml.WriteString(Escape(value!));
            xml.WriteEndElement();
            xml.WriteEndElement();
        }
        else if (value != null) xml.WriteElementString("v", value);
        xml.WriteEndElement();
    }

    private static string Escape(string s) =>
        Regex.Replace(s, @"_(?=[xX][0-9a-fA-F]{4}_)|[\x00-\x08\x0B\x0C\x0E-\x1F\uFFFE\uFFFF]",
            m => "_x" + ((int)m.Value[0]).ToString("X4", Inv) + "_");

    private static void WriteParts(ZipArchive zip, string sheetName)
    {
        void Part(string name, string xml)
        {
            using var stream = zip.CreateEntry(name).Open();
            stream.Write(Encoding.UTF8.GetBytes(xml));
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
        Part("_rels/.rels", $"""
            <Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships">
              <Relationship Id="rId1" Type="{Rel}/officeDocument" Target="xl/workbook.xml"/>
            </Relationships>
            """);
        Part("xl/_rels/workbook.xml.rels", $"""
            <Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships">
              <Relationship Id="rId1" Type="{Rel}/worksheet" Target="worksheets/sheet1.xml"/>
              <Relationship Id="rId2" Type="{Rel}/styles" Target="styles.xml"/>
            </Relationships>
            """);
        using (var part = zip.CreateEntry("xl/workbook.xml").Open())
        using (var xml = XmlWriter.Create(part, Settings))
        {
            xml.WriteStartElement("workbook", Main);
            xml.WriteAttributeString("xmlns", "r", null, Rel);
            xml.WriteRaw("<bookViews><workbookView/></bookViews>");
            xml.WriteStartElement("sheets");
            xml.WriteStartElement("sheet");
            xml.WriteAttributeString("name", Escape(sheetName));
            xml.WriteAttributeString("sheetId", "1");
            xml.WriteAttributeString("r", "id", Rel, "rId1");
            xml.WriteEndDocument();
        }

        var formats = new StringBuilder();
        foreach (bool title in new[] { false, true })
        foreach (int fmt in new[] { 0, 164, 165, 166, 167 })
        {
            string style = title ? "fontId=\"1\" fillId=\"2\" applyFont=\"1\" applyFill=\"1\"" : "fontId=\"0\" fillId=\"0\"";
            string align = title ? "horizontal=\"center\" wrapText=\"1\"" : "";
            formats.Append(CultureInfo.InvariantCulture, $"""
                <xf xfId="0" numFmtId="{fmt}" borderId="0" {style} applyAlignment="1" applyNumberFormat="1">
                  <alignment vertical="center" {align}/>
                </xf>
                """);
        }
        Part("xl/styles.xml", $"""
            <styleSheet xmlns="{Main}">
              <numFmts count="4">
                <numFmt numFmtId="164" formatCode="0.0000%"/>
                <numFmt numFmtId="165" formatCode="yyyy-mm-dd"/>
                <numFmt numFmtId="166" formatCode="yyyy-mm-dd hh:mm:ss"/>
                <numFmt numFmtId="167" formatCode="[h]:mm:ss.000"/>
              </numFmts>
              <fonts count="2">
                <font><sz val="10"/><name val="Microsoft YaHei"/></font>
                <font><b/><sz val="10"/><color rgb="FFFFFFFF"/><name val="Microsoft YaHei"/></font>
              </fonts>
              <fills count="3">
                <fill><patternFill patternType="none"/></fill>
                <fill><patternFill patternType="gray125"/></fill>
                <fill><patternFill patternType="solid"><fgColor rgb="FF155747"/></patternFill></fill>
              </fills>
              <borders count="1"><border/></borders>
              <cellStyleXfs count="1"><xf numFmtId="0" fontId="0" fillId="0" borderId="0"/></cellStyleXfs>
              <cellXfs count="10">{formats}</cellXfs>
              <cellStyles count="1"><cellStyle name="Normal" xfId="0" builtinId="0"/></cellStyles>
            </styleSheet>
            """);
    }
}
