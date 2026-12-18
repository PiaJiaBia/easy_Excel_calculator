using System.Globalization;
using ColumnLab;

int checks = 0;
void Check(bool condition, string name)
{
    if (!condition) throw new Exception(name);
    checks++;
}

static Stats Calc(params object?[] entries) => Statistics.Calculate(entries, true, default);

// 小数点和千位规则不应随 Windows 区域设置变化。
CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("de-DE");
object?[] mixed = [1.5, -2, 0, " 3.5 ", null, "", " \t", "说明", true, DateTime.Today, TimeSpan.Zero];
var stats = Calc(mixed);
Check(stats == new Stats(4, 3, 4, .75, 3, .75, 3.5, -2), "mixed cells");
Check(Statistics.Calculate(mixed, false, default) ==
      new Stats(3, 3, 5, -.5 / 3, -.5, 0, 1.5, -2), "numeric cells only");
Check(stats.Get(Operation.Mean) == .75 && stats.Get(Operation.Sum) == 3 &&
      stats.Get(Operation.Median) == .75 && stats.Get(Operation.Max) == 3.5 &&
      stats.Get(Operation.Min) == -2 && stats.Get(Operation.Count) == 4, "operation mapping");
Check(Calc() == new Stats(0, 0, 0, null, null, null, null, null), "empty");
var empty = Calc(DBNull.Value, "　", null, "NaN", double.NaN, double.PositiveInfinity, float.NegativeInfinity);
Check(empty == new Stats(0, 3, 4, null, null, null, null, null) && empty.Get(Operation.Count) == 0,
      "no numeric cells");
Check(Calc(2.5m, (byte)3, -1f, 6L, (short)2) == new Stats(5, 0, 0, 2.5, 12.5, 2.5, 6, -1),
      "numeric types");
foreach (var (input, expected) in new (string, double)[] {
    ("+1,234,567.25", 1234567.25), ("-1,000.5e2", -100050), ("1e-3", .001),
    (" .5 ", .5), (" 12.5 % ", .125), ("-50％", -.5), ("-1,000%", -10)
})
    Check(Statistics.TryNumber(input, true, out double actual) && actual == expected, input);
foreach (var input in new[] { "1,23", "1,,000", "1234,000", "1.0,000", "12%", "1 000", "1e310",
                              "3 / 4", "1.0.0", "1\0", "2%%", "100元", "Infinity" })
{
    Check(!Statistics.TryNumber(input, false, out _), $"text disabled {input}");
    if (input != "12%") Check(!Statistics.TryNumber(input, true, out _), $"invalid {input}");
}

double max = double.MaxValue, eps = double.Epsilon;
Check(Calc(1e30, 1, -1e30).Sum == 1, "cancellation");
Check(Calc(max, max) == new Stats(2, 0, 0, max, null, max, max, max), "overflowing sum");
Check(Calc(-max, -max) == new Stats(2, 0, 0, -max, null, -max, -max, -max), "negative overflow");
Check(Calc(max, max, -max, -max, 5).Mean == 1, "temporary overflow");
Check(Calc(-max, max).Median == 0, "opposite extremes");
Check(Calc(eps, eps).Median == eps && Calc(eps, eps).Mean == eps, "subnormal");
Check(Calc(0, eps).Mean == 0 && Calc(eps, 2 * eps).Mean == 2 * eps, "nearest even at zero");
Check(Calc(1, Math.BitIncrement(1)).Mean == 1, "nearest even at one");
Check(Calc(Enumerable.Repeat<object?>(.1, 100_000).ToArray()).Sum == 10_000, "large repeated series");
try
{
    Statistics.Calculate([], true, new CancellationToken(true));
    throw new Exception("cancellation not observed");
}
catch (OperationCanceledException)
{
    checks++;
}
Console.WriteLine($"Statistics: {checks} checks passed.");
