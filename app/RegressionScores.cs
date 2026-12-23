namespace AetherFrame;

/// <summary>Compare repeated clipping captures for a single camera and region at a time.</summary>
internal static class RegressionScores
{
    public sealed record Sample(string Picture, string Original, int Pixels, float PeakMm, int? X, int? Y,
        string? Part, float? TargetMm = null, bool Unseen = false);
    public sealed record Row(string Test, string Motion, int Frame, string View, string Region, string Status,
        int BeforeMin, int BeforeMax, int AfterMin, int AfterMax, int Delta, Sample[] Before, Sample[] After);

    public static Row Score(string test, string motion, int frame, string view, string region,
        Sample[] before, Sample[] after)
    {
        ArgumentNullException.ThrowIfNull(before);
        ArgumentNullException.ThrowIfNull(after);
        if (before.Length == 0 || before.Length != after.Length)
            throw new ArgumentException("Expected the same positive number of captures on both sides.");
        ArgumentOutOfRangeException.ThrowIfNegative(frame);

        static (int Min, int Max) Range(Sample[] samples)
        {
            int min = int.MaxValue, max = 0;
            foreach (var s in samples)
            {
                if (s == null || s.Pixels < 0 || !float.IsFinite(s.PeakMm) || s.PeakMm < 0 ||
                    s.X.HasValue != s.Y.HasValue || s.X < 0 || s.Y < 0 ||
                    (s.TargetMm is float mm && (!float.IsFinite(mm) || mm < 0)))
                    throw new ArgumentException("Invalid clipping count, depth or peak coordinates.");
                min = Math.Min(min, s.Pixels);
                max = Math.Max(max, s.Pixels);
            }
            return (min, max);
        }

        var (bMin, bMax) = Range(before);
        var (aMin, aMax) = Range(after);
        // Even a single shared endpoint can be normal motion in the unchanged control.
        string status;
        if (aMin > bMax) status = bMax == 0 ? "New" : "Worse";
        else if (aMax < bMin) status = aMax == 0 ? "Cleared" : "Improved";
        else if (bMin != bMax || aMin != aMax) status = "Variable";
        else status = aMax > 0 ? "Stable" : before.Concat(after).Any(s => s.Unseen) ? "Unseen" : "Clear";       // clothes that aren't in the picture have no contact either

        return new(test, motion, frame, view, region, status, bMin, bMax, aMin, aMax, aMax - bMax,
            [.. before], [.. after]);
    }

    // Keep every camera. The first occurrence of each (test, motion, frame, region)
    // is its worst view. Summing views would count the same patch repeatedly.
    public static Row[] Rank(IEnumerable<Row> rows) => rows
        .OrderBy(r => r.Status switch
        {
            "New" or "Worse" => 0,
            "Variable" => 1,
            "Stable" => 2,
            "Improved" => 3,
            "Cleared" => 4,
            "Unseen" => 5,
            "Clear" => 6,
            _ => throw new ArgumentException($"Unknown clipping status '{r.Status}'.")
        })
        .ThenByDescending(r => r.Delta)
        .ThenByDescending(r => r.AfterMin - r.BeforeMax)
        .ThenByDescending(r => r.After.Max(s => s.PeakMm))
        .ThenByDescending(r => r.AfterMax)
        .ThenBy(r => r.Test, StringComparer.Ordinal)
        .ThenBy(r => r.Motion, StringComparer.Ordinal)
        .ThenBy(r => r.Frame)
        .ThenBy(r => r.Region, StringComparer.Ordinal)
        .ThenBy(r => r.View, StringComparer.Ordinal)
        .ToArray();
}
