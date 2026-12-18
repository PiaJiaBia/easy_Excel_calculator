namespace ColumnLab;

internal enum VarSource { Returns, Prices, ProfitLoss, PercentPoints }

internal sealed record VarOptions(VarSource Source, double Confidence, int Window, double? Exposure = null);

internal static class VarCalculator
{
    public static double?[] Calculate(double?[] input, VarOptions options, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(options);
        token.ThrowIfCancellationRequested();
        if (!Enum.IsDefined(options.Source))
            throw new ArgumentOutOfRangeException(nameof(options), "请选择有效的输入类型。");
        if (options.Confidence is not (> 0.5 and < 1))
            throw new ArgumentOutOfRangeException(nameof(options), "置信水平须大于 50% 且小于 100%。");
        if (options.Window < 2)
            throw new ArgumentOutOfRangeException(nameof(options), "窗口至少需要 2 个样本。");
        if (options.Exposure is double amount && (!double.IsFinite(amount) || amount <= 0))
            throw new ArgumentOutOfRangeException(nameof(options), "敞口金额须为正的有限数值。");

        var result = new double?[input.Length];
        int window = options.Window;
        int start = options.Source == VarSource.Prices ? 1 : 0;
        if (input.Length - start <= window) return result;

        double scale = options.Source == VarSource.ProfitLoss ? 1 : options.Exposure ?? 1;
        double rank = options.Confidence * (window - 1);
        int lowerCount = (int)rank + 1;
        double fraction = rank - Math.Floor(rank);

        // 两个有序集合维护分位点两侧的损失。行号用于区分相同损失，便于精确移出旧样本。
        // 每行更新 O(log N)，额外工作空间 O(N)，N 为窗口大小。
        var lower = new SortedSet<(double Loss, int Row)>();
        var upper = new SortedSet<(double Loss, int Row)>();
        var recent = new Queue<(double Loss, int Row)>(window);
        for (int i = start; i < input.Length - 1; i++)
        {
            if ((i & 1023) == 0) token.ThrowIfCancellationRequested();
            double loss = Loss(input, i, options.Source);
            if (!double.IsFinite(loss))
            {
                // 缺口后必须重新积满 N 个连续样本，绝不跨缺口回溯。
                recent.Clear();
                lower.Clear();
                upper.Clear();
                continue;
            }
            if (recent.Count == window)
            {
                var old = recent.Dequeue();
                if (!lower.Remove(old)) upper.Remove(old);
            }
            var item = (loss, i);
            recent.Enqueue(item);
            if (upper.Count > 0 && item.CompareTo(upper.Min) > 0) upper.Add(item);
            else lower.Add(item);

            if (lower.Count > lowerCount)
            {
                var edge = lower.Max;
                lower.Remove(edge);
                upper.Add(edge);
            }
            else if (lower.Count < lowerCount && upper.Count > 0)
            {
                var edge = upper.Min;
                upper.Remove(edge);
                lower.Add(edge);
            }
            if (recent.Count != window) continue;

            // PERCENTILE.INC 的线性插值。异号时分开加权，避免极值相减溢出。
            double value = lower.Max.Loss;
            if (fraction > 0)
            {
                double next = upper.Min.Loss;
                value = value < 0 && next > 0
                    ? value * (1 - fraction) + next * fraction
                    : value + (next - value) * fraction;
            }
            value *= scale;
            // 第 i 行的损失最早只能用于第 i+1 行，即使第 i+1 行的观测缺失也可预测。
            if (double.IsFinite(value)) result[i + 1] = value == 0 ? 0 : value;
        }
        token.ThrowIfCancellationRequested();
        return result;
    }

    private static double Loss(double?[] input, int i, VarSource source)
    {
        if (input[i] is not double x || !double.IsFinite(x)) return double.NaN;
        if (source == VarSource.Prices)
        {
            if (x <= 0 || input[i - 1] is not double prior || !double.IsFinite(prior) || prior <= 0)
                return double.NaN;
            return 1 - x / prior;
        }
        return source == VarSource.PercentPoints ? -x / 100 : -x;
    }
}
