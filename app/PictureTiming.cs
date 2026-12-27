namespace AetherFrame;

/// <summary>Seconds measured in picture runs. A range shares a lead-in, and all its views share each pose.</summary>
internal static class PictureTiming
{
    // Taking the same view cold and warm cost 37 vs 6 s and 34 vs 5 s.
    public const double Start = 30;
    const double Line = 1, OtherPlace = 1.5, LeadIn = 1.5;
    // Eight Clipping views took 33 s and 27 s with --keep-fit. Both capture the same geometry.
    const double Plain = 1.8, Inspection = 2.4, Clipping = 3.2, Cloth = 3.1, Gaps = 6.5, Bones = .5;

    public static double Estimate(bool studio, long changes, long picturesPerMaterial, int frames, List<Display> materials,
        bool withBones = false, int? rate = null)
    {
        double seconds = Line + (studio ? 0 : OtherPlace), leadIn = rate is { } n ? Steps(n) : LeadIn;
        foreach (var material in materials)
        {
            double perPicture = material switch
            {
                Display.Real or Display.Grey or Display.Mirror => Plain,
                Display.Clipping => Clipping,
                Display.Cloth => Cloth,
                _ => Inspection
            };
            if (withBones) perPicture += Bones;
            seconds += changes * leadIn + picturesPerMaterial * perPicture;
            if (material == Display.Gaps) seconds += changes * frames * Gaps;
        }
        return seconds;
    }

    // The lead-in is 80 frames of the animation, at 30 a second. With --rate the engine draws a picture for each step, 60 a second.
    static double Steps(int rate) => 80 / 30.0 * rate / 60;

    /// <summary>The frames that --through reads, each with its own lead-in. A run took 70 s for 20 of them at 60, and 168 s at 144.</summary>
    public static double Through(long frames, int rate) => frames * Steps(rate) * 1.3;

    public static double Remaining(double total, double predicted, double elapsed)
    {
        double factor = elapsed > 1.3 * predicted || predicted > 1.3 * elapsed
            ? Math.Clamp((elapsed + 30) / (predicted + 30), .5, 4) : 1;
        return Math.Max(0, total - predicted) * factor;
    }

    public static string About(double seconds) => seconds > 90
        ? $"about {Math.Round(seconds / 60, MidpointRounding.AwayFromZero)} minutes"
        : $"about {seconds:F0} s";
}
