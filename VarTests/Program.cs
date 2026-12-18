using System.Diagnostics;
using ColumnLab;

int checks = 0;
void Check(bool condition, string name)
{
    if (!condition) throw new Exception(name);
    checks++;
}

void Verify(double?[] data, VarOptions options, double?[] expected)
{
    var copy = data.ToArray();
    var actual = VarCalculator.Calculate(data, options, default);
    Check(actual.Length == expected.Length && data.SequenceEqual(copy), "row count or source modified");
    for (int i = 0; i < expected.Length; i++)
    {
        if (expected[i] is double x)
        {
            if (actual[i] is not double y || !double.IsFinite(y) ||
                Math.Abs(x - y) > 2e-12 * Math.Max(1, Math.Abs(x)))
                throw new Exception($"{options}, row {i}: {actual[i]} != {expected[i]}");
        }
        else if (actual[i].HasValue) throw new Exception($"{options}, row {i} should be blank");
        checks++;
    }
}

// 朴素参照算法，逐个窗口重建并排序。
static double?[] Reference(double?[] series, VarOptions options)
{
    var output = new double?[series.Length];
    bool prices = options.Source == VarSource.Prices;
    int n = options.Window;
    for (int end = n + (prices ? 1 : 0); end < series.Length; end++)
    {
        var losses = new List<double>(n);
        for (int i = end - n; i < end; i++)
        {
            if (series[i] is not double x || !double.IsFinite(x)) break;
            if (prices)
            {
                if (series[i - 1] is not double p || !double.IsFinite(p) || p <= 0 || x <= 0) break;
                x = x / p - 1;
            }
            if (!double.IsFinite(x)) break;
            if (options.Source == VarSource.PercentPoints) x /= 100;
            losses.Add(-x);
        }
        if (losses.Count < n) continue;
        losses.Sort();
        double rank = (n - 1) * options.Confidence;
        int k = (int)Math.Floor(rank);
        double q = losses[k] + (losses[(int)Math.Ceiling(rank)] - losses[k]) * (rank - k);
        if (options.Source != VarSource.ProfitLoss) q *= options.Exposure ?? 1;
        output[end] = q;
    }
    return output;
}

var baseline = new VarOptions(VarSource.Returns, .75, 2);
var prices = baseline with { Source = VarSource.Prices };
Verify([.1, -.2, null, .2, .3, .4], baseline, [null, null, .125, null, null, -.225]);
Verify([-.1, -.1, -.1, null], baseline with { Exposure = 100 }, [null, null, 10, 10]);
Verify([10, -20, 1], baseline with { Source = VarSource.PercentPoints, Exposure = 1000 },
       [null, null, 125]);
Verify([10, -20, 1], baseline with { Source = VarSource.ProfitLoss, Exposure = 1000 },
       [null, null, 12.5]);
Verify([1, 1, 2, 3, 4, 1], baseline with { Window = 5 }, [null, null, null, null, null, -1]);
Verify([100, 110, 88, null, 100, 110, 88, 0, 10, 10, 10, -1], prices,
       [null, null, null, .125, null, null, null, .125, null, null, null, 0]);
Verify([100, 110, 88, 55], prices with { Exposure = 1000 }, [null, null, null, 125]);
Verify([1, double.NaN, 1, double.PositiveInfinity, 2, 2, null], baseline,
       [null, null, null, null, null, null, -2]);
Verify([double.MaxValue, -double.MaxValue, 1], baseline, [null, null, double.MaxValue * .5]);
Verify([2, 2, 1], baseline with { Exposure = double.MaxValue }, [null, null, null]);
Verify([], baseline, []);
Verify([1, 2, 3], prices, [null, null, null]);
Verify([1, 2, 3], baseline with { Window = int.MaxValue }, [null, null, null]);

foreach (var bad in new[] {
    baseline with { Window = 1 }, baseline with { Window = -1 },
    baseline with { Confidence = .5 }, baseline with { Confidence = 1 },
    baseline with { Confidence = double.NaN }, baseline with { Confidence = double.PositiveInfinity },
    baseline with { Exposure = 0 }, baseline with { Exposure = double.NegativeInfinity },
    baseline with { Exposure = double.NaN }, baseline with { Source = (VarSource)99 }
})
{
    try { VarCalculator.Calculate([], bad, default); throw new Exception($"Should reject {bad}"); }
    catch (ArgumentOutOfRangeException) { checks++; }
}
try
{
    VarCalculator.Calculate([], baseline, new CancellationToken(true));
    throw new Exception("Cancellation not observed");
}
catch (OperationCanceledException) { checks++; }

var random = new Random(43);
foreach (VarSource source in Enum.GetValues<VarSource>())
foreach (double confidence in new[] { .51, .75, .95, .99, Math.BitDecrement(1d) })
foreach (int window in new[] { 2, 3, 5, 20, 21, 250 })
{
    var options = new VarOptions(source, confidence, window, 1000);
    var data = new double?[1400];
    for (int i = 0; i < data.Length; i++)
    {
        double value = i < 700 ? random.Next(-5, 6) : random.NextDouble() * 20 - 10;
        data[i] = source == VarSource.Prices ? 100 + value : value;
    }
    data[411] = null;
    data[600] = 0;
    data[872] = double.NegativeInfinity;
    data[1263] = double.NaN;
    Verify(data, options, Reference(data, options));
}

var million = new double?[1_000_000];
for (int i = 0; i < million.Length; i++) million[i] = random.NextDouble() / 50 - .01;
var clock = Stopwatch.StartNew();
var result = VarCalculator.Calculate(million, new(VarSource.Returns, .95, 250), default);
clock.Stop();
Check(result.Count(v => v.HasValue) == 999_750, "large sample count");
Verify(million[^251..], new(VarSource.Returns, .95, 250), result[^251..].Select((v,i) => i < 250 ? null : v).ToArray());
Console.WriteLine($"{checks:N0} checks passed. 1,000,000 rows / 250 samples: {clock.Elapsed.TotalSeconds:F3}s.");
