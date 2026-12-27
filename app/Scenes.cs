using Microsoft.Win32;

namespace AetherFrame;

public record Scene(string Name, string Place, PhotoSet? Set = null);

/// <summary>What a place made for pictures asks of the engine. Its own light is all found beforehand, it has one best side, and a lens and film finish the picture.</summary>
/// <param name="Front">From this angle, in degrees, the best side is behind the character.</param>
/// <param name="Ground">How the character darkens the polished floor.</param>
/// <param name="Photo">The lens and the film.</param>
/// <param name="Behind">What can be behind the character, and how far everything is turned for it.</param>
public sealed record PhotoSet(double Front, string Ground, string Photo, params (int Turn, string Name)[] Behind)
{
    /// <summary>What is behind the character is so large that --showcase takes a picture from further away, too.</summary>
    public bool Wide { get; init; }
    /// <summary>And one from near the ground, where the floor shows it a second time.</summary>
    public bool Low { get; init; }

    /// <summary>How far everything has to turn, in degrees, so that a camera at this angle has the best side behind the character and the light beside itself.</summary>
    public double Facing(double angle) => Front - angle;

    // Measured in the Winter Garden from 1.3 to 11.8 million dots: 1.27 GB and 0.72 GB more for each million. The lens and the polished
    // floor need pictures of their own. Windows and other programs keep a part of the card, too.
    const double Base = 1270, PerMillion = 724, Others = 2900;
    /// <summary>The graphics memory in MB that pictures of so many dots need here, without other programs.</summary>
    public static double Needs(long dots) => Base + PerMillion * dots / 1e6;

    /// <summary>More dots than this don't fit on this graphics card. With 21 million the engine closed on a card with 16 GB.</summary>
    public static int MostDots { get; } = Most(Card());
    internal static int Most(double memory) => (int)Math.Clamp((memory == 0 ? 8192 - Others - Base : memory - Others - Base) / PerMillion * 1e6, 1_000_000, 15_000_000);

    /// <summary>The memory of the largest graphics card in MB, or 0 when Windows doesn't say.</summary>
    static double Card()
    {
        double most = 0;
        try
        {
            using var cards = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}");
            foreach (string name in cards?.GetSubKeyNames().Where(n => n.All(char.IsAsciiDigit)) ?? [])
            {
                using var card = cards!.OpenSubKey(name);
                if (card?.GetValue("HardwareInformation.qwMemorySize") is long bytes) most = Math.Max(most, bytes / 1048576.0);
            }
        }
        catch (Exception e) when (e is System.IO.IOException or UnauthorizedAccessException or System.Security.SecurityException) { }
        return most;
    }
}

static class Scenes
{
    /// <summary>Position, facing and level of each place. The heights are measured to the ground one sees. What the game takes for solid is 32 mm higher in Yak T'el and 10 mm in the Dark ruins.</summary>
    public static readonly Scene[] Places =
    [
        .. Shipped(
            new Scene("Winter Garden", "0 0 0 -0.2617994 ffxiv/zon_z1/chr/glas/level/glas", new(15,
                "ground 8.1 0.35 0.4 0.5 0 -3 3 3 0.8 0 0.8 0 1 0 5 4 3",
                "photo 1.4 0.55 0.15 0.06 1.15 1.05 1 1 1 0 0 0 0.28 0 1",
                (0, "Garden"), (90, "Windows"), (180, "Doors"))),
            new("Eclipse", "0 0 0 0 ffxiv/zon_z1/chr/ecli/level/ecli", new(15,
                "ground open 5 0.06 0.08 0.11 2 -1.967 2.8 -7.341 2.434 0 -0.652 0 2.52 0 6 4.6 3.2 0 -2.6 3.2 2.03 0.43 0 0.34 0 0.55 0 20 18 16",
                "photo 2 0.55 0.12 0.05 1.06 1.1 1 1 1 0 0.0008 0.0025 0.24 0 1",
                (0, "Eclipse"), (90, "Stones"), (180, "Dawn")) { Wide = true }),
            new("Sun Court", "0 0 0 0 ffxiv/zon_z1/chr/sunc/level/sunc", new(15,
                "ground water 5 0.35 0.28 0.44 sun -0.10385 0.1132 -0.98812 0.00785 0.97 1 0.52",
                "photo 2.8 0.55 0 0.03 1.1 1.02 0.985 1 1.03 0 0 0 0.22 0 1",
                (0, "Opening"), (342, "Sun"), (90, "Stair"), (180, "Shadow"), (270, "Desert")) { Wide = true, Low = true }),
            new("Neon Rain", "0 0 0 0 ffxiv/zon_z1/chr/neon/level/neon", new(15,
                "ground open 5 0.35 0.3 0.4 0 -1.835 3.4 2.621 0.41 0 0.287 0.209 0.343 -0.298 12 10.6 9.6 lens lamps 15",
                "photo 1.8 0.55 0.2 0.055 1.07 1.06 1 1 1 0.002 0.004 0.009 0.24 0 1 4",
                (0, "Street"), (90, "Noodle bar"), (180, "Tea bar"), (270, "Screen")) { Wide = true, Low = true })),
        new("Studio", "0 0 0 0 ffxiv/zon_z1/chr/room/level/room"),
        new("Stripes", "0 0 0 0 ffxiv/zon_z1/chr/bars/level/room"),
        .. Shipped(
            new("Salon", "0 0 0 0 ffxiv/zon_z1/chr/sal3/level/sal3"),
            new("Lake", "0 0 0 0 ffxiv/zon_z1/chr/lake/level/lake")),
        new("Tuliyollal", "-33 0 4 -1.2 ex5/02_ykt_y6/twn/y6t1/level/y6t1"),
        new("New Gridania", "36.6 1.2 37.2 0.47 ffxiv/fst_f1/twn/f1t1/level/f1t1"),
        new("Urqopacha", "337.7 -159.3933 -407 0.6 ex5/02_ykt_y6/fld/y6f1/level/y6f1"),
        new("Kozama'uka", "-169.5 6.277 -492.4 3.1 ex5/02_ykt_y6/fld/y6f2/level/y6f2"),
        new("Yak T'el", "-387.6 24.0623 -429.8 1.5 ex5/02_ykt_y6/fld/y6f3/level/y6f3"),
        new("Dark ruins", "-108 10.99 119 0 ex5/02_ykt_y6/dun/y6d2/level/y6d2"),
        new("Meadow", "0 0 0 0 ffxiv/zon_z1/chr/z1c5/level/z1c5"),
        new("Forest", "0 0 0 0 ffxiv/zon_z1/chr/z1c2/level/z1c2"),
        new("Savanna", "0 0 0 0 ffxiv/zon_z1/chr/z1c3/level/z1c3"),
        new("Indoors", "0 0 0 0 ffxiv/zon_z1/chr/z1c4/level/z1c4"),
        new("Starlight", "0 0 0 0 ffxiv/zon_z1/chr/z1c1/level/z1c1"),
    ];

    public static Scene Default => Places.First(p => p.Name == "Studio");

    /// <summary>The rooms that this copy can show.</summary>
    static IEnumerable<Scene> Shipped(params Scene[] rooms) => rooms.Where(r => Rooms.Here.Has(r.Name.ToLowerInvariant().Replace(' ', '-')));

    public static Scene Restore(string name)
    {
        return Places.FirstOrDefault(s => s.Name == name) ?? Default;
    }
}
