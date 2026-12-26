namespace AetherFrame;

/// <param name="Once">It isn't repeated by the game. Its first frame is still the pose from before it.</param>
public record Motion(string Kind, string Name, int Id, bool Once = false)
{
    public sealed override string ToString() => Name;

    internal static readonly Motion[] All =
    [
        new("Standing", "Idle", 3), new("Standing", "Pose 1", 3124), new("Standing", "Pose 2", 3126), new("Standing", "Pose 3", 3182), new("Standing", "Pose 4", 3184), new("Standing", "Pose 5", 7405), new("Standing", "Pose 6", 7407),
        new("Standing", "Pose 1 start", 3123, Once: true), new("Standing", "Pose 2 start", 3125, Once: true), new("Standing", "Pose 3 start", 3181, Once: true),
        new("Standing", "Pose 4 start", 3183, Once: true), new("Standing", "Pose 5 start", 7404, Once: true), new("Standing", "Pose 6 start", 7406, Once: true),
        new("Moving", "Walk", 13), new("Moving", "Walk left", 14), new("Moving", "Walk right", 15), new("Moving", "Walk back", 16),
        new("Moving", "Run start", 25, Once: true), new("Moving", "Turn left", 7), new("Moving", "Turn right", 8),
        new("Moving", "Run", 22), new("Moving", "Run left", 23), new("Moving", "Run right", 24), new("Moving", "Sprint", 30),
        new("Moving", "Jump", 31, Once: true), new("Moving", "In the air", 32, Once: true), new("Moving", "Landing", 33, Once: true),
        new("Sitting", "On a chair", 643), new("Sitting", "On the ground", 654), new("Sitting", "Kneel", 710, Once: true),
        new("Emotes", "Bow", 694, Once: true), new("Emotes", "Clap", 696, Once: true), new("Emotes", "Chuckle", 711, Once: true), new("Emotes", "Stretch", 734, Once: true),
        new("Dances", "Dance", 700, Once: true), new("Dances", "Harvest Dance", 572), new("Dances", "Bomb Dance", 3188), new("Dances", "Sundrop Dance", 3773), new("Dances", "Thavnairian Dance", 3775), new("Dances", "Gold Dance", 3777), new("Dances", "Moogle Dance", 4673), new("Dances", "Eastern Dance", 4783), new("Dances", "Moonlift Dance", 4810), new("Dances", "Yol Dance", 6231), new("Dances", "Box Step", 6258), new("Dances", "Side Step", 6260), new("Dances", "Get Fantasy", 6294), new("Dances", "Popoto Step", 6296), new("Dances", "Heel Toe", 6299), new("Dances", "Goobbue Do", 6301), new("Dances", "Manderville Mambo", 6305), new("Dances", "Bee's Knees", 7392), new("Dances", "Flame Dance", 7409), new("Dances", "Lali Hop", 7419), new("Dances", "Lop Hop", 8107),
    ];

    static readonly Dictionary<string, string> RecordedNames = new(StringComparer.OrdinalIgnoreCase)
    {
        ["standing idle"] = "Idle",
        ["jump start"] = "Jump",
        ["jump in the air"] = "In the air",
        ["jump landing"] = "Landing"
    };

    internal static Motion? Find(string name) =>
        All.FirstOrDefault(m => m.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) ??
        (RecordedNames.TryGetValue(name, out var clip) ? All.First(m => m.Name == clip) : null);

    /// <summary>Read a picture request before loading game data. With --frames only the name goes here.</summary>
    internal static (string Name, int Motion, int Frame, bool Exact) MomentOf(string text, bool scan)
    {
        // Try the whole name first. The number in "Pose 1" belongs to the name.
        string name = text;
        var clip = Find(name);
        int frame = 0, cut = text.LastIndexOf(' ');
        bool numbered = !scan && clip == null && cut > 0 && int.TryParse(text[cut..], out frame);
        if (numbered)
        {
            name = text[..cut];
            clip = Find(name);
        }
        if (clip == null)
            throw new ArgumentException($"\"{name}\" isn't one of: {string.Join(", ", All.Select(m => m.Name))}");
        if (frame < 0)
            throw new ArgumentException($"\"{text}\" needs a frame number of 0 or more.");
        if (clip.Once && !scan && !numbered)
            throw new ArgumentException($"\"{clip.Name}\" plays once and needs a frame number. Give the name and frame together, as in --moments \"Stretch 60\", " +
                $"or use --frames for a range. Use \"{clip.Name} 0\" for the starting pose.");
        // Keep the spelling of an ordinary request. Recordings must match the clip's own filenames for --compare-with.
        if (!clip.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) text = clip.Name + text[name.Length..];
        return (scan ? clip.Name : text, clip.Id, frame, scan || numbered);
    }
}
