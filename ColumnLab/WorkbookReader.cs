using System.IO;
using System.IO.Compression;
using System.Text;
using ExcelDataReader;
using ExcelDataReader.Exceptions;

namespace ColumnLab;

internal sealed record WorkbookInfo(string Path, string[] Sheets, long Length, DateTime LastWriteTimeUtc);

internal sealed record SheetData(int RowCount, int ColumnCount, object?[][] Rows)
{
    // 原始坐标从 0 开始，短行末尾不补齐内存中的空单元格。
    public object? Cell(int row, int column) =>
        (uint)row < (uint)Rows.Length && (uint)column < (uint)Rows[row].Length
            ? Rows[row][column] : null;
}

internal static class WorkbookReader
{
    private const long MemoryBudget = 512L * 1024 * 1024;
    private const string TooLarge = "工作簿过大或数据分布过于稀疏，请将需要的数据区域另存为较小的工作簿后打开。";
    private const string Changed = "原文件已发生变化，请重新打开文件以更新数据。";

    static WorkbookReader() => Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

    public static WorkbookInfo Open(string path, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (Path.GetExtension(path).ToLowerInvariant() is not (".xlsx" or ".xls" or ".xlsm" or ".xlsb"))
            throw new InvalidDataException("请选择 .xlsx、.xls、.xlsm 或 .xlsb 格式的 Excel 工作簿。");
        if (Path.GetFileName(path).StartsWith("~$", StringComparison.Ordinal))
            throw new InvalidDataException("这是 Excel 临时文件，请选择原工作簿。");

        var info = new FileInfo(path);
        if (!info.Exists) throw new FileNotFoundException("找不到工作簿，请检查文件位置和访问权限。");
        var file = new WorkbookInfo(info.FullName, [], info.Length, info.LastWriteTimeUtc);
        return Read(file, token, reader =>
        {
            var sheets = new List<string>();
            if (reader.ResultsCount == 0)
                throw new InvalidOperationException("工作簿中没有可读取的工作表。");
            do
            {
                token.ThrowIfCancellationRequested();
                sheets.Add(reader.Name ?? $"工作表 {sheets.Count + 1}");
            } while (reader.NextResult());
            return file with { Sheets = sheets.ToArray() };
        });
    }

    public static SheetData ReadSheet(WorkbookInfo file, int sheetIndex, CancellationToken token)
    {
        if ((uint)sheetIndex >= (uint)file.Sheets.Length)
            throw new ArgumentOutOfRangeException(nameof(sheetIndex), "请选择有效的工作表。");
        return Read(file, token, reader =>
        {
            for (int i = 0; i < sheetIndex; i++)
            {
                token.ThrowIfCancellationRequested();
                if (!reader.NextResult()) throw new InvalidOperationException(Changed);
            }

            var rows = new List<object?[]>();
            int rowNumber = 0, width = 0;
            long estimatedBytes = 0, scanned = 0;
            while (reader.Read())
            {
                token.ThrowIfCancellationRequested();
                // SinglePassMode 的 FieldCount 是至今遇到的最大宽度，不能直接用它分配整表。
                int length = reader.FieldCount;
                scanned += length;
                if (++rowNumber > 1_048_576 || length > 16_384 || scanned > 200_000_000)
                    throw new InvalidOperationException(TooLarge);
                while (length > 0 && IsBlank(Value(reader, length - 1))) length--;
                if (length == 0) continue;

                // 空行仅在下一个有内容的行出现时补入，保留真实行号并去掉尾部空行。
                while (rows.Count < rowNumber - 1) rows.Add([]);
                estimatedBytes += 32 + length * 8;
                var row = new object?[length];
                for (int i = 0; i < length; i++)
                {
                    row[i] = Value(reader, i);
                    estimatedBytes += row[i] switch
                    {
                        null => 0,
                        string s => 24L + s.Length * 2L,
                        _ => 24
                    };
                }
                if (estimatedBytes > MemoryBudget) throw new InvalidOperationException(TooLarge);
                rows.Add(row);
                width = Math.Max(width, length);
            }
            return new SheetData(rows.Count, width, rows.ToArray());
        });
    }

    private static bool IsBlank(object? value) => value is null || value is string s && string.IsNullOrWhiteSpace(s);

    // ExcelDataReader 只读公式缓存，不执行公式或宏。保留错误，避免把错误值当成 0。
    private static object? Value(IExcelDataReader reader, int i) =>
        reader.GetValue(i) ?? (reader.GetCellError(i) switch
        {
            CellError.NULL => "#NULL!",
            CellError.DIV0 => "#DIV/0!",
            CellError.VALUE => "#VALUE!",
            CellError.REF => "#REF!",
            CellError.NAME => "#NAME?",
            CellError.NUM => "#NUM!",
            CellError.NA => "#N/A",
            CellError.GETTING_DATA => "#GETTING_DATA",
            _ => null
        });

    private static T Read<T>(WorkbookInfo file, CancellationToken token, Func<IExcelDataReader, T> action)
    {
        token.ThrowIfCancellationRequested();
        try
        {
            using var stream = File.Open(file.Path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            CheckVersion(file);
            if (stream.Length > MemoryBudget) throw new InvalidOperationException(TooLarge);
            CheckPackage(stream, file.Sheets.Length == 0, token);
            stream.Position = 0;
            using var reader = ExcelReaderFactory.CreateReader(stream, new ExcelReaderConfiguration { SinglePassMode = true });
            var result = action(reader);
            token.ThrowIfCancellationRequested();
            CheckVersion(file);
            return result;
        }
        catch (InvalidPasswordException ex)
        {
            throw new InvalidDataException("无法打开加密工作簿，请先在 Excel 中另存一份未加密的副本。", ex);
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            throw new FileNotFoundException("找不到工作簿，请检查文件位置并重新打开。", ex);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException and not EndOfStreamException)
        {
            throw new IOException("无法读取工作簿，请检查文件访问权限或关闭独占该文件的程序后重试。", ex);
        }
        catch (Exception ex) when (ex is not (OperationCanceledException or InvalidOperationException or OutOfMemoryException))
        {
            throw new InvalidDataException("无法识别工作簿，请检查文件是否完整，或用 Excel 另存为 .xlsx 后重试。", ex);
        }
    }

    private static void CheckPackage(Stream input, bool openingWorkbook, CancellationToken token)
    {
        if (input.ReadByte() != 'P' || input.ReadByte() != 'K') return;
        using var zip = new ZipArchive(input, ZipArchiveMode.Read, leaveOpen: true);
        // 共享字符串表在工作表之前加载，提前拦截异常膨胀的条目。
        if (zip.GetEntry("xl/sharedStrings.xml")?.Length > MemoryBudget / 2 ||
            zip.GetEntry("xl/sharedStrings.bin")?.Length > MemoryBudget / 2)
            throw new InvalidOperationException(TooLarge);
        if (!openingWorkbook || zip.GetEntry("xl/workbook.bin") is null) return;

        // ExcelDataReader 3.9 会忽略某些 XLSB 的 BrtShort* 记录。
        // 仅在打开时检查一次，避免使用缺失列的工作表计算。
        Span<byte> buffer = stackalloc byte[4096];
        foreach (var entry in zip.Entries)
        {
            if (!entry.FullName.StartsWith("xl/worksheets/", StringComparison.OrdinalIgnoreCase) ||
                !entry.FullName.EndsWith(".bin", StringComparison.OrdinalIgnoreCase)) continue;
            using var reader = new BinaryReader(new BufferedStream(entry.Open()));
            int type;
            while ((type = reader.BaseStream.ReadByte()) != -1)
            {
                token.ThrowIfCancellationRequested();
                if (type is >= 12 and <= 18)
                    throw new InvalidOperationException("此 .xlsb 使用紧凑单元格格式，无法完整读取。请先用 Excel 另存为 .xlsx 后打开。");
                if (type >= 128) reader.ReadByte(); // 双字节记录类型
                int size = reader.Read7BitEncodedInt();
                if (size < 0 || size > 0x0FFFFFFF) throw new InvalidDataException();
                for (int n = size; n > 0; n -= buffer.Length)
                {
                    token.ThrowIfCancellationRequested();
                    reader.BaseStream.ReadExactly(buffer[..Math.Min(n, buffer.Length)]);
                }
            }
        }
    }

    private static void CheckVersion(WorkbookInfo file)
    {
        var current = new FileInfo(file.Path);
        if (!current.Exists || current.Length != file.Length || current.LastWriteTimeUtc != file.LastWriteTimeUtc)
            throw new InvalidOperationException(Changed);
    }
}
