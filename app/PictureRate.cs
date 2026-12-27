namespace AetherFrame;

/// <summary>How many pictures a second the game believes it draws while she moves up to a moment. Each has a pose of its own.</summary>
internal static class PictureRate
{
    /// <summary>What screens are set to. From 60 up the physics take one step for each picture.</summary>
    public static readonly int[] All = [60, 90, 144];

    public static int Parse(string[] args) =>
        args is [var one] && int.TryParse(one, out int rate) && All.Contains(rate) ? rate :
            throw new ArgumentException("Give --rate 60, 90 or 144.");

    /// <summary>Sent by every job, because an earlier one may have left another rate.</summary>
    public static string Command(int? rate) => rate is { } n ? $"rate {n}" : "rate off";
}
