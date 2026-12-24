using System.IO;
using System.Text;
using System.Windows.Media;

namespace AetherFrame;

// The names are what a screen reader says in a list.
public record Weather(string Name, int Id) { public sealed override string ToString() => Name; }
/// <param name="Once">It isn't repeated by the game. Its first frame is still the pose from before it.</param>
public record Motion(string Kind, string Name, int Id, bool Once = false) { public sealed override string ToString() => Name; }
public record Dye(string Name, int Id, Brush Color) { public sealed override string ToString() => Name; }
/// <param name="Lens">An angle of view, for a shot that needs a longer lens. The distance is as with the usual one.</param>
/// <param name="Along">What the camera goes along with in any pose, as the engine calls it, if that isn't the hips.</param>
public record Shot(string Name, string View, double? Lens = null, string Along = "");
/// <summary>A character: her name, her 26 appearance bytes, and her voice when it is known (0 when it isn't).</summary>
public record Appearance(string Name, byte[] Bytes, int Voice = 0)
{
    public sealed override string ToString() => Name;
    // Female Seeker of the Sun with the first face and haircut, and midpoint body sliders.
    public static readonly Appearance Default = new("Default Miqo'te",
        [4, 1, 1, 50, 7, 1, 1, 0, 32, 25, 4, 4, 0, 0, 1, 25, 1, 1, 1, 1, 0, 50, 1, 50, 0, 0]);
}

/// <summary>What the benchmark's data offers.</summary>
static class Lists
{
    /// <summary>Yaw, pitch, distance, and the point looked at from the feet. For one foot, a point of the resting model.</summary>
    public static readonly Shot[] Shots =
    [
        new("Full", "0.25 0.08 3.2 0 0.85 0"), new("Back", "3.4 0.08 3.2 0 0.85 0"), new("Face", "0.2 0.03 0.7 0 1.42 0"),
        new("Chest", "0.25 0.05 0.95 0 1.15 0"), new("Hips", "0.25 0.05 1.1 0 0.8 0"), new("Feet", "0.6 0.2 0.9 0 0.12 0"),
        new("Shoulders", "0.25 0.12 0.62 0 1.27 0", Along: "neck"),
        new("Left foot", "0.6 0.12 0.9 0.095 0.07 0.03", Lens.Long, "left"), new("Right foot", "-0.6 0.12 0.9 -0.095 0.07 0.03", Lens.Long, "right"),
    ];

    public static readonly Motion[] Motions =
    [
        new("Standing", "Idle", 3), new("Standing", "Pose 1", 3124), new("Standing", "Pose 2", 3126), new("Standing", "Pose 3", 3182), new("Standing", "Pose 4", 3184), new("Standing", "Pose 5", 7405), new("Standing", "Pose 6", 7407),
        new("Moving", "Walk", 13), new("Moving", "Walk left", 14), new("Moving", "Walk right", 15), new("Moving", "Walk back", 16),
        new("Moving", "Run", 22), new("Moving", "Run left", 23), new("Moving", "Run right", 24), new("Moving", "Sprint", 30),
        new("Moving", "Jump", 31, Once: true), new("Moving", "In the air", 32, Once: true), new("Moving", "Landing", 33, Once: true),
        new("Sitting", "On a chair", 643), new("Sitting", "On the ground", 654), new("Sitting", "Kneel", 710, Once: true),
        new("Emotes", "Bow", 694, Once: true), new("Emotes", "Clap", 696, Once: true), new("Emotes", "Chuckle", 711, Once: true), new("Emotes", "Stretch", 734, Once: true),
        new("Dances", "Dance", 700, Once: true), new("Dances", "Harvest Dance", 572), new("Dances", "Bomb Dance", 3188), new("Dances", "Sundrop Dance", 3773), new("Dances", "Thavnairian Dance", 3775), new("Dances", "Gold Dance", 3777), new("Dances", "Moogle Dance", 4673), new("Dances", "Eastern Dance", 4783), new("Dances", "Moonlift Dance", 4810), new("Dances", "Yol Dance", 6231), new("Dances", "Box Step", 6258), new("Dances", "Side Step", 6260), new("Dances", "Get Fantasy", 6294), new("Dances", "Popoto Step", 6296), new("Dances", "Heel Toe", 6299), new("Dances", "Goobbue Do", 6301), new("Dances", "Manderville Mambo", 6305), new("Dances", "Bee's Knees", 7392), new("Dances", "Flame Dance", 7409), new("Dances", "Lali Hop", 7419), new("Dances", "Lop Hop", 8107),
    ];
    /// <summary>The engine's command to play one. It has to know which animations end, to reach a frame of them.</summary>
    public static string Play(int motion) => $"play {motion}{(Motions.Any(m => m.Id == motion && m.Once) ? " once" : "")}";

    static readonly Dictionary<int, string> WeatherNames = new()
    {
        [1] = "Clear skies", [2] = "Fair skies", [3] = "Clouds", [4] = "Fog", [5] = "Wind", [6] = "Gales", [7] = "Rain", [8] = "Showers",
        [9] = "Thunder", [10] = "Thunderstorms", [11] = "Dust storms", [12] = "Sandstorms", [13] = "Hot spells", [14] = "Heat waves",
        [15] = "Snow", [16] = "Blizzards", [17] = "Gloom", [59] = "Cutscene", [105] = "Fair skies (special)", [150] = "Apocalypse",
    };
    public static Weather WeatherOf(int id) => new(WeatherNames.GetValueOrDefault(id, $"Weather {id}"), id);

    public static readonly Dye[] Dyes = [new("No dye", 0, Brushes.Transparent), .. GameFiles.Dyes().Select(d => new Dye(d.Name, d.Id, Frozen($"{d.Color:x6}")))];

    /// <summary>The game's own gear, by its number in the game.</summary>
    public static readonly Dictionary<int, Gear> Gear = GameFiles.Gear().ToDictionary(g => g.Id);

    /// <summary>The studio character followed by the female Miqo'te saved by the game's and the benchmark's character creators, newest first.</summary>
    public static List<Appearance> Looks() => [Appearance.Default, .. Saves().Where(s => s.File.IsFemaleMiqote).Select(s => new Appearance(s.Name, s.File.Bytes, s.File.Voice))];

    /// <summary>The characters saved by the game's and the benchmark's character creators, newest first, with a name for each.</summary>
    public static List<(string Name, string Path, CharacterFile File)> Saves() =>
        [.. new[] { CharacterFile.GameFolder, CharacterFile.BenchmarkFolder }.Where(Directory.Exists)
            .SelectMany(folder => new DirectoryInfo(folder).GetFiles("FFXIV_CHARA_*.dat")).OrderByDescending(f => f.LastWriteTime)
            .Select(f => (f, Read: CharacterFile.Read(f.FullName))).Where(x => x.Read != null)
            .Select(x => (x.Read!.Name.Length > 1 ? x.Read.Name : $"Character {x.f.Name[12..^4]}", x.f.FullName, x.Read!))];

    static Brush Frozen(string hex)
    {
        var brush = (SolidColorBrush)new BrushConverter().ConvertFromInvariantString("#" + hex)!;
        brush.Freeze();
        return brush;
    }
}
