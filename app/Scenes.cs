using Microsoft.Win32;

namespace AetherFrame;

public record Scene(string Name, string Place, PhotoSet? Set = null)
{
    /// <summary>The hour of every picture that pictures.cmd takes. It says where the game's main light comes from.</summary>
    public const int Noon = 12;

    /// <summary>The times of day that one can choose here. Most places have none and go by the hour.</summary>
    public TimeOfDay[] Times { get; init; } = [];
    /// <summary>Which of them it is.</summary>
    public string Time { get; init; } = "";

    /// <summary>The same place at another time of day. One that it doesn't have changes nothing.</summary>
    public Scene At(string time) => Array.Find(Times, t => t.Name.Equals(time, StringComparison.OrdinalIgnoreCase)) is { } other
        ? this with { Time = other.Name, Place = other.Place, Set = other.Set } : this;
}

/// <summary>A place at one time of day: a level of its own with its own light, and what that asks of the engine.</summary>
public sealed record TimeOfDay(string Name, string Place, PhotoSet Set);

/// <summary>What a place made for pictures asks of the engine. Its own light is all found beforehand, it has one best side, and a lens and film finish the picture.</summary>
/// <param name="Front">From this angle, in degrees, the best side is behind the character.</param>
/// <param name="Ground">How the character darkens the polished floor, and the mirror on the wall if there is one.</param>
/// <param name="Photo">The lens and the film.</param>
/// <param name="Behind">What can be behind the character, and how far everything is turned for it.</param>
public sealed record PhotoSet(double Front, string Ground, string Photo, params (int Turn, string Name)[] Behind)
{
    /// <summary>What is behind the character is so large that --showcase takes a picture from further away, too.</summary>
    public bool Wide { get; init; }
    /// <summary>And one from near the ground, where the floor shows it a second time.</summary>
    public bool Low { get; init; }
    /// <summary>What the engine is told in place of Photo while the lens is off. The first number after it keeps the colour of a sky that would be all white. The second is how many times as bright the game may make the picture while the sun or the moon is behind the camera, or the character would be burnt out.</summary>
    public string Plain { get; init; } = "photo off";

    /// <summary>How far everything has to turn, in degrees, so that a camera at this angle has the best side behind the character and the light beside itself.</summary>
    public double Facing(double angle) => Front - angle;

    // Measured in the Winter Garden from 1.3 to 11.8 million dots: 1.27 GB and 0.72 GB more for each million. The lens and the polished
    // floor need pictures of their own. A mirror on a wall needs more of them: measured in the Golden Gallery at 1.3 and 5.2 million dots.
    // Windows and other programs keep a part of the card, too.
    (double Base, double PerMillion) Memory => Ground.Contains(" glass ") ? (1900, 1180) : (1270, 724);
    const double Others = 2900;
    /// <summary>The graphics memory in MB that pictures of so many dots need here, without other programs.</summary>
    public double Needs(long dots) => Memory.Base + Memory.PerMillion * dots / 1e6;

    /// <summary>More dots than this don't fit on this graphics card. With 21 million in the Winter Garden the engine closed on a card with 16 GB.</summary>
    public int MostDots => Most(OnCard);
    internal int Most(double memory) => (int)Math.Clamp(((memory == 0 ? 8192 : memory) - Others - Memory.Base) / Memory.PerMillion * 1e6, 1_000_000, 15_000_000);

    static readonly double OnCard = Card();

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
    /// <summary>The places made for pictures, also those whose files this copy lacks.</summary>
    internal static readonly Scene[] ForPictures =
    [
        new("Winter Garden", "0 0 0 -0.2617994 ffxiv/zon_z1/chr/glas/level/glas", new(15,
            "ground 8.1 0.35 0.4 0.5 0 -3 3 3 0.8 0 0.8 0 1 0 5 4 3",
            "photo 1.4 0.55 0.15 0.06 1.15 1.05 1 1 1 0 0 0 0.28 0 1",
            (0, "Garden"), (90, "Windows"), (180, "Doors"))),
        new Scene("Lake", "") { Times =
        [
            Lake("Morning", "mer0", "ground pool 0.24 0 0.35 0.35 0.35 sun 0.05162 0.165 -0.9849 0.01047 1.649 0.9594 0.48", "photo 2 0.55 -0.45 0.05 1.07 1.05 1 1 1 0 0 0 0.24 0 1", "photo off 0.5 0.62"),
            Lake("Day", "mer1", "ground pool 0.24 1 0.35 0.35 0.35 sun -0.4199 0.7314 0.5374 0.006981 2.065 1.024 0.4062", "photo 2 0.55 0.1 0.05 1.07 1.05 1 1 1 0 0 0 0.24 0 1"),
            Lake("Sunset", "mer2", "ground pool 0.24 2 0.35 0.35 0.35 sun -0.3892 0.08716 -0.917 0.008727 1.826 0.8977 0.3324", "photo 2 0.55 0.1 0.05 1.07 1.05 1 1 1 0 0 0 0.24 0 1"),
            Lake("Evening", "mer3", "ground pool 0.24 3 0.35 0.35 0.35", "photo 2 0.55 0.25 0.05 1.07 1.05 1 1 1 0 0 0 0.24 0 1"),
            Lake("Night", "mer4", "ground pool 0.24 4 0.35 0.35 0.35 sun -0.06512 0.3584 -0.9313 0.008727 1.308 1.06 0.6595", "photo 2 0.55 0.35 0.05 1.07 1.05 1 1 1 0 0 0 0.24 0 1", "photo off 0 1.4"),
        ] }.At("Sunset"),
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
            (0, "Street"), (90, "Noodle bar"), (180, "Tea bar"), (270, "Screen")) { Wide = true, Low = true }),
        new Scene("Golden Gallery", "") { Times =
        [
            Gallery("Morning", "gal0", "ground tiled 1.6971 0.4 0.37 0.33 time 0 glass 1 0 0 3.76 0.93 0.95 0.92 lamps -8 sun -0.8205 0.2756 0.5008 0.008727 0.9838 1.008 0.9791", "photo 2.8 0.55 0.1 0.05 1.07 1.05 1 1 1 0 0 0 0.24 0 1"),
            Gallery("Day", "gal1", "ground tiled 1.6971 0.4 0.37 0.33 time 1 glass 1 0 0 3.76 0.93 0.95 0.92 lamps -8 sun -0.6617 0.7314 -0.165 0.006981 1.005 1.014 0.8919", "photo 2.8 0.55 0 0.05 1.07 1.05 1 1 1 0 0 0 0.24 0 1"),
            Gallery("Sunset", "gal2", "ground tiled 1.6971 0.4 0.37 0.33 time 2 glass 1 0 0 3.76 0.93 0.95 0.92 lamps -8 sun -0.8333 0.2164 -0.5087 0.008727 0.9508 1.024 1.085", "photo 2.8 0.55 0.1 0.05 1.07 1.05 1 1 1 0 0 0 0.24 0 1"),
            Gallery("Evening", "gal3", "ground tiled 1.6971 0.4 0.37 0.33 time 3 glass 1 0 0 3.76 0.93 0.95 0.92 1 1.3 4.35 -7.2 0.5412 -0 0.09773 -0.04994 0.4728 0.2766 6.074 5.618 5.011 1 1.3 4.35 7.2 -0.5412 0 0.09773 -0.04994 0.4728 -0.2766 6.074 5.618 5.011 1 -3.5 4.35 -7.2 0.4947 0 -0.2405 0.1148 0.4833 0.2362 6.074 5.618 5.011 1 -3.5 4.35 7.2 -0.4947 0 -0.2405 0.1148 0.4833 -0.2362 6.074 5.618 5.011 lamps -8", "photo 2.8 0.55 0.1 0.05 1.07 1.05 1 1 1 0 0 0 0.24 0 1"),
            Gallery("Night", "gal4", "ground tiled 1.6971 0.4 0.37 0.33 time 4 glass 1 0 0 3.76 0.93 0.95 0.92 1 1.3 4.35 -7.2 0.5412 -0 0.09773 -0.04994 0.4728 0.2766 6.074 5.618 5.011 1 1.3 4.35 7.2 -0.5412 0 0.09773 -0.04994 0.4728 -0.2766 6.074 5.618 5.011 1 -3.5 4.35 -7.2 0.4947 0 -0.2405 0.1148 0.4833 0.2362 6.074 5.618 5.011 1 -3.5 4.35 7.2 -0.4947 0 -0.2405 0.1148 0.4833 -0.2362 6.074 5.618 5.011 lamps -8 sun -0.8008 0.454 -0.3906 0.008727 0.4986 1.086 3.141", "photo 2.8 0.55 0.1 0.05 1.07 1.05 1 1 1 0 0 0 0.24 0 1"),
        ] }.At("Sunset"),
    ];

    /// <summary>The Lake at one time of day. Only the light differs. The character stands on a jetty, 0.24 m over the water.</summary>
    static TimeOfDay Lake(string time, string level, string ground, string photo, string plain = "photo off") => new(time, $"0 0.24 0 0 ffxiv/zon_z1/chr/{level}/level/{level}",
        new(15, ground, photo, (0, "Lake"), (37, "Tree"), (292, "Island"), (180, "Woods")) { Wide = true, Low = true, Plain = plain });

    /// <summary>The Golden Gallery at one time of day. Only the light differs.</summary>
    static TimeOfDay Gallery(string time, string level, string ground, string photo) => new(time, $"0 0 0 -0.1919862 ffxiv/zon_z1/chr/{level}/level/{level}",
        new(15, ground, photo, (0, "Gallery"), (80, "Windows"), (180, "Doors"), (250, "Mirrors")) { Wide = true, Low = true });

    /// <summary>Position, facing and level of each place. The heights are measured to the ground one sees. What the game takes for solid is 32 mm higher in Yak T'el and 10 mm in the Dark ruins.</summary>
    public static readonly Scene[] Places =
    [
        .. Shipped(ForPictures),
        new("Studio", "0 0 0 0 ffxiv/zon_z1/chr/room/level/room"),
        new("Stripes", "0 0 0 0 ffxiv/zon_z1/chr/bars/level/room"),
        .. Shipped(new Scene("Salon", "0 0 0 0 ffxiv/zon_z1/chr/sal3/level/sal3")),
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

    /// <param name="time">The time of day there. A place that doesn't have it is as usual.</param>
    public static Scene Restore(string name, string time = "")
    {
        return (Places.FirstOrDefault(s => s.Name == name) ?? Default).At(time);
    }
}
