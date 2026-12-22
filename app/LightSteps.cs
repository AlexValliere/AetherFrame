using System.Globalization;

namespace AetherFrame;

internal static class LightSteps
{
    // Keep the requested order and signs, including an angle visited again on the way back.
    public static double[] Parse(string[] words, string[] values)
    {
        int count = words.Count(w => w.Equals("--light-steps", StringComparison.OrdinalIgnoreCase));
        if (count == 0) return [];
        if (count != 1 || values.Length < 2)
            throw new ArgumentException("Give --light-steps once with at least two angles in degrees, e.g. --light-steps -6 -3 0 3 6.");
        foreach (string flag in new[] { "light", "sweep", "regression", "list-meshes", "frames", "layers", "bend", "source", "keep-fit" })
            if (words.Contains("--" + flag, StringComparer.OrdinalIgnoreCase))
                throw new ArgumentException($"--light-steps cannot be combined with --{flag}.");
        return values.Select(value =>
        {
            if (!double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var angle) || !double.IsFinite(angle))
                throw new ArgumentException($"Invalid --light-steps angle \"{value}\". Give finite degrees using a decimal point.");
            return angle;
        }).ToArray();
    }

    public static string Label(int index, double angle) =>
        FormattableString.Invariant($", light {index + 1:D3} ({angle:R} deg)");
}
