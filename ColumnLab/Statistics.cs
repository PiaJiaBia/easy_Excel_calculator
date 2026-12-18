using System.Globalization;
using System.Numerics;
using System.Text.RegularExpressions;

namespace ColumnLab;

internal enum Operation { Mean, Sum, Median, Max, Min, Count }

internal sealed record Stats(int Valid, int Blanks, int Invalid, double? Mean, double? Sum,
                             double? Median, double? Max, double? Min)
{
    public double? Get(Operation operation) => operation switch
    {
        Operation.Mean => Mean,
        Operation.Sum => Sum,
        Operation.Median => Median,
        Operation.Max => Max,
        Operation.Min => Min,
        Operation.Count => Valid,
        _ => throw new ArgumentOutOfRangeException(nameof(operation))
    };
}

internal static class Statistics
{
    // AllowThousands 本身也接受 1,2 和 1,,2，因此有逗号时先校验分组。
    private static readonly Regex GroupedNumber = new(
        @"\A[+-]?[0-9]{1,3}(?:,[0-9]{3})+(?:\.[0-9]*)?(?:[eE][+-]?[0-9]+)?\z");

    public static bool TryNumber(object? raw, bool includeNumericText, out double number)
    {
        number = 0;
        if (raw is string text && includeNumericText)
        {
            var s = text.AsSpan().Trim();
            bool percent = !s.IsEmpty && s[^1] is '%' or '％';
            if (percent) s = s[..^1].TrimEnd();
            if (s.Contains('\0') || (s.Contains(',') && !GroupedNumber.IsMatch(s)))
                return false;
            if (!double.TryParse(s, NumberStyles.Float | NumberStyles.AllowThousands,
                                 CultureInfo.InvariantCulture, out var value) || !double.IsFinite(value))
                return false;
            number = percent ? value / 100 : value;
            return true;
        }

        // 显式限制类型，防止把布尔或日期当作 0、1 或序列号。
        if (raw is not (double or float or decimal or int or long or short or byte
                        or uint or ulong or ushort or sbyte))
            return false;
        var numeric = Convert.ToDouble(raw, CultureInfo.InvariantCulture);
        if (!double.IsFinite(numeric)) return false;
        number = numeric;
        return true;
    }

    public static Stats Calculate(object?[] values, bool includeNumericText, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var sorted = new double[values.Length];
        var bins = new Int128[2046];
        int n = 0, blanks = 0;
        for (int i = 0; i < values.Length; i++)
        {
            if ((i & 1023) == 0) token.ThrowIfCancellationRequested();
            var raw = values[i];
            if (raw is null or DBNull || raw is string text && string.IsNullOrWhiteSpace(text))
            {
                blanks++;
                continue;
            }
            if (!TryNumber(raw, includeNumericText, out double x)) continue;
            sorted[n++] = x;
            Accumulate(bins, x);
        }
        int invalid = values.Length - n - blanks;
        if (n == 0) return new(0, blanks, invalid, null, null, null, null, null);

        BigInteger units = 0;
        for (int i = 0; i < bins.Length; i++)
            if (bins[i] != 0) units += (BigInteger)bins[i] << i;

        token.ThrowIfCancellationRequested();
        Array.Sort(sorted, 0, n);
        token.ThrowIfCancellationRequested();
        double median = sorted[n / 2];
        if (n % 2 == 0)
        {
            double a = sorted[n / 2 - 1], b = median;
            median = double.IsFinite(a + b) ? (a + b) / 2 : a / 2 + b / 2;
        }
        return new(n, blanks, invalid, RoundToDouble(units, n), RoundToDouble(units, 1),
                   median, sorted[n - 1], sorted[0]);
    }

    // 以最小正 double（2^-1074）为单位，按指数分组累加有符号有效位。
    // 每个分组最多 53 位 × int.MaxValue 个输入，Int128 足够，且无需逐行分配大整数。
    private static void Accumulate(Int128[] bins, double x)
    {
        long bits = BitConverter.DoubleToInt64Bits(x);
        int exponent = (int)((bits >> 52) & 0x7ff);
        long significand = bits & ((1L << 52) - 1);
        if (exponent != 0) significand |= 1L << 52;
        bins[Math.Max(0, exponent - 1)] += bits < 0 ? -significand : significand;
    }

    // 精确和先除以计数再舍入，避免总和溢出时连带丢失可表示的均值。
    private static double? RoundToDouble(BigInteger units, int count)
    {
        var abs = BigInteger.Abs(units);
        int shift = Math.Max(0, (int)(abs / count).GetBitLength() - 53);
        var denominator = (BigInteger)count << shift;
        var q = BigInteger.DivRem(abs, denominator, out var remainder);
        int midpoint = (remainder * 2).CompareTo(denominator);
        if (midpoint > 0 || midpoint == 0 && !q.IsEven) q++;
        double result = Math.ScaleB((double)q, shift - 1074);
        if (!double.IsFinite(result)) return null;
        return units.Sign < 0 ? -result : result;
    }
}
