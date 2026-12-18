using System.IO;
using System.Text.Json;

namespace ColumnLab;

internal sealed record HistoryEntry(string Id, Report Report);

internal sealed class HistoryStore(string directory)
{
    private readonly string folder = Path.GetFullPath(directory);
    private static readonly JsonSerializerOptions Json = new()
    {
        RespectNullableAnnotations = true,
        RespectRequiredConstructorParameters = true,
        AllowDuplicateProperties = false
    };

    public HistoryStore() : this(Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ColumnLab", "History")) { }

    public HistoryEntry Save(Report report)
    {
        // 磁盘记录仅含结果和来源名称，ID 取自文件名。
        var snapshot = report with { FileName = Path.GetFileName(report.FileName), Lines = [.. report.Lines] };
        if (!IsValid(snapshot)) throw new InvalidDataException("计算记录不完整，无法保存。");
        Directory.CreateDirectory(folder);
        string id = Guid.CreateVersion7().ToString("N");
        string temp = Path.Combine(folder, id + ".tmp");
        var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        try
        {
            using (output)
            {
                JsonSerializer.Serialize(output, snapshot, Json);
                output.Flush(flushToDisk: true);
            }
            // 同目录发布，不覆盖既有记录，其他窗口不会读到写了一半的 JSON。
            File.Move(temp, Path.Combine(folder, id + ".json"));
        }
        catch
        {
            try { File.Delete(temp); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            throw;
        }
        return new(id, snapshot);
    }

    public List<HistoryEntry> Load(out int skipped)
    {
        skipped = 0;
        var list = new List<HistoryEntry>();
        string[] files;
        try { files = Directory.GetFiles(folder, "*.json"); }
        catch (DirectoryNotFoundException) { return list; }

        foreach (string file in files)
        {
            string id = Path.GetFileNameWithoutExtension(file);
            if (!IsId(id)) { skipped++; continue; }
            try
            {
                using var input = File.Open(file, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
                var report = JsonSerializer.Deserialize<Report>(input, Json);
                if (report is null || !IsValid(report)) { skipped++; continue; }
                list.Add(new(id, report));
            }
            catch (JsonException) { skipped++; }
            catch (FileNotFoundException) { /* 另一个窗口已删除此记录。 */ }
        }
        list.Sort((left, right) =>
        {
            int order = right.Report.Time.CompareTo(left.Report.Time);
            return order != 0 ? order : string.CompareOrdinal(right.Id, left.Id);
        });
        return list;
    }

    public void Delete(string id)
    {
        if (!IsId(id)) throw new ArgumentException("无效的记录编号。", nameof(id));
        File.Delete(Path.Combine(folder, id + ".json"));
    }

    private static bool IsId(string id) => id is { Length: 32 } && Guid.TryParseExact(id, "N", out _);

    private static bool IsValid(Report report) =>
        !string.IsNullOrWhiteSpace(report.FileName) && report.FileName == Path.GetFileName(report.FileName)
        && !string.IsNullOrWhiteSpace(report.SheetName) && !string.IsNullOrWhiteSpace(report.Operation)
        && report.Lines.Length > 0 && report.Lines.All(line =>
            line is { Valid: >= 0, Blanks: >= 0, Invalid: >= 0 }
            && (line.Value is not double value || double.IsFinite(value)));
}
