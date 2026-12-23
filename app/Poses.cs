using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;

namespace AetherFrame;

/// <summary>A turn of a bone, in degrees about the character's own axes: X across her (from her right to her left), Y up, Z forward. See engine/pose.cpp.</summary>
public record BoneTurn(string Bone, double X, double Y, double Z);

/// <summary>A bone the editor can turn.</summary>
public record PoseBone(string Group, string Name, string Bone);

/// <summary>A ready pose, made of turns over the animation that plays.</summary>
public record Pose(string Name, string Hint, BoneTurn[] Turns)
{
    /// <summary>The engine's command for a set of turns. Bones left out lose their turn.</summary>
    public static string Command(IEnumerable<BoneTurn> turns) =>
        "pose clear" + string.Concat(turns.Where(t => t.X != 0 || t.Y != 0 || t.Z != 0).Select(t => FormattableString.Invariant($" {t.Bone} {t.X:0.#} {t.Y:0.#} {t.Z:0.#}")));
}

static class Poses
{
    /// <summary>The bones of a female Miqo'te that move her body, by part. Left and right are hers.</summary>
    public static readonly PoseBone[] Bones =
    [
        new("Body", "Waist", "j_kosi"), new("Body", "Lower back", "j_sebo_a"), new("Body", "Upper back", "j_sebo_b"),
        new("Body", "Base of the neck", "j_sebo_c"), new("Body", "Neck", "j_kubi"), new("Body", "Head", "j_kao"),
        .. Sides("Arm", ("Collarbone", "j_sako"), ("Upper arm", "j_ude_a"), ("Forearm", "j_ude_b"), ("Hand", "j_te")),
        .. Sides("Hand", ("Index", "j_hito_a"), ("Middle", "j_naka_a"), ("Ring", "j_kusu_a"), ("Little", "j_ko_a")),
        .. Sides("Leg", ("Thigh", "j_asi_a"), ("Knee", "j_asi_b"), ("Calf", "j_asi_c"), ("Foot", "j_asi_d"), ("Toes", "j_asi_e")),
        new("Tail", "Tail, base", "n_sippo_a"), new("Tail", "Tail, second", "n_sippo_b"), new("Tail", "Tail, middle", "n_sippo_c"),
        new("Tail", "Tail, fourth", "n_sippo_d"), new("Tail", "Tail, tip", "n_sippo_e"),
        new("Ears", "Left ear", "j_mimi_l"), new("Ears", "Right ear", "j_mimi_r"),
    ];

    static IEnumerable<PoseBone> Sides(string group, params (string Name, string Bone)[] bones) =>
        new[] { ("Left", "_l"), ("Right", "_r") }.SelectMany(side => bones.Select(b => new PoseBone($"{side.Item1} {group.ToLowerInvariant()}", b.Name, b.Bone + side.Item2)));

    // With the character's own axes, a turn of +X tips forward what points up and back what points down,
    // +Y turns to her left, and +Z tips to her left what points down.
    public static readonly Pose[] All =
    [
        new("Standing", "The animation as it is", []),
        new("Left leg forward", "The left leg raised in front, the knee a little bent",
            [new("j_asi_a_l", -70, 0, 0), new("j_asi_b_l", 20, 0, 0)]),
        new("Right leg forward", "The right leg raised in front, the knee a little bent",
            [new("j_asi_a_r", -70, 0, 0), new("j_asi_b_r", 20, 0, 0)]),
        new("Left knee up", "The left thigh level and the shin hanging down, as when climbing a high step",
            [new("j_asi_a_l", -95, 0, 0), new("j_asi_b_l", 95, 0, 0)]),
        new("Right knee up", "The right thigh level and the shin hanging down, as when climbing a high step",
            [new("j_asi_a_r", -95, 0, 0), new("j_asi_b_r", 95, 0, 0)]),
        new("High kick", "The right leg raised high in front, the hips and back leaning back",
            [new("j_asi_a_r", -110, 0, 0), new("j_kosi", -12, 0, 0), new("j_asi_a_l", 12, 0, 0), new("j_sebo_a", -6, 0, 0)]),
        new("Left leg out", "The left leg raised to the side",
            [new("j_asi_a_l", 0, 0, 50)]),
        new("Right leg out", "The right leg raised to the side",
            [new("j_asi_a_r", 0, 0, -50)]),
        new("Arms up", "Both arms raised above the head",
            [new("j_sako_l", 0, 0, 20), new("j_ude_a_l", 0, 0, 125), new("j_sako_r", 0, 0, -20), new("j_ude_a_r", 0, 0, -125)]),
        new("Arms forward", "Both arms held out in front",
            [new("j_ude_a_l", -75, 0, 0), new("j_ude_a_r", -75, 0, 0)]),
        new("Arms out", "Both arms held out to the sides",
            [new("j_ude_a_l", 0, 0, 65), new("j_ude_a_r", 0, 0, -65)]),
        new("Bend forward", "Bending at the hips with a straight back, the legs straight",
            [new("j_kosi", 40, 0, 0), new("j_asi_a_l", -40, 0, 0), new("j_asi_a_r", -40, 0, 0), new("j_sebo_a", 12, 0, 0), new("j_sebo_b", 10, 0, 0), new("j_sebo_c", 6, 0, 0)]),
        new("Lean back", "The back arched backwards",
            [new("j_sebo_a", -12, 0, 0), new("j_sebo_b", -12, 0, 0), new("j_sebo_c", -6, 0, 0)]),
        new("Twist", "The upper body turned to the character's left",
            [new("j_sebo_a", 0, 15, 0), new("j_sebo_b", 0, 15, 0), new("j_sebo_c", 0, 10, 0)]),
        new("Head left", "The head turned to the character's left",
            [new("j_kubi", 0, 20, 0), new("j_kao", 0, 25, 0)]),
        new("Head right", "The head turned to the character's right",
            [new("j_kubi", 0, -20, 0), new("j_kao", 0, -25, 0)]),
        new("Look up", "The head tipped back",
            [new("j_kubi", -15, 0, 0), new("j_kao", -25, 0, 0)]),
        new("Look down", "The chin down on the chest",
            [new("j_kubi", 20, 0, 0), new("j_kao", 25, 0, 0)]),
        new("Head tilted", "The head tipped onto the right shoulder",
            [new("j_kubi", 0, 0, 15), new("j_kao", 0, 0, 20)]),
    ];

    /// <summary>A ready pose by name, or turns written as "bone x y z, bone x y z". Her clothes and hair bring bones of their own, which Check looks for once she is dressed.</summary>
    public static BoneTurn[] Parse(string text)
    {
        if (All.FirstOrDefault(p => p.Name.Equals(text, StringComparison.OrdinalIgnoreCase)) is { } pose) return pose.Turns;
        var turns = new List<BoneTurn>();
        foreach (string part in text.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            string[] w = part.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            double[] angles = [.. w.Skip(1).Select(a => double.TryParse(a, CultureInfo.InvariantCulture, out double angle) ? angle : double.NaN)];
            if (w.Length != 4 || !Regex.IsMatch(w[0], "^[a-z]+_[a-z0-9_]+$") || !angles.All(double.IsFinite)) throw new ArgumentException($"\"{text}\" isn't one of: {string.Join(", ", All.Select(p => p.Name))}; nor turns written as \"j_asi_a_l -70 0 0, j_asi_b_l 20 0 0\"");
            turns.Add(new(w[0], angles[0], angles[1], angles[2]));
        }
        return [.. turns];
    }

    /// <summary>Stops where a turn names a bone she lacks as she is dressed now. The body's own bones pass: some wearers have no tail.</summary>
    public static async Task Check(IEnumerable<BoneTurn> turns, string wearing, Func<string, Task<string>> ask)
    {
        string[] others = [.. turns.Select(t => t.Bone).Except(Bones.Select(b => b.Bone))];
        if (others.Length == 0) return;
        string hers = "";
        for (int i = 0; hers == ""; i++)        // she has none until her new clothes have loaded
        {
            if (i == 600) throw new IOException("The skeleton didn't load.");
            if (i > 0) await Task.Delay(50).ConfigureAwait(false);       // the picture command waits on the window's thread
            hers = await ask("bones").ConfigureAwait(false);
        }
        if (Missing(others, hers) is { } missing) throw new ArgumentException(wearing == "" ? missing : $"{wearing}: {missing}");
    }

    /// <summary>What to say about the bones that aren't among hers, as the engine lists them: name:part:parent:place. Part 0 is her body, 1 her face, and the rest her hair and clothes, each starting with a copy of a body bone.</summary>
    internal static string? Missing(IEnumerable<string> asked, string hers)
    {
        var all = hers.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(b => b.Split(':')).ToList();
        string[] missing = [.. asked.Except(all.Select(b => b[0]))];
        if (missing.Length == 0) return null;
        string Of(Func<string, bool> part) => string.Join(", ", all.Where(b => part(b[1]) && (b[1] == "0" || b[2] != "")).Select(b => b[0]).Distinct()) is { Length: > 0 } names ? names : "none";
        return $"The character has no {string.Join(" or ", missing)} in this outfit. Bones of the clothes and hair: {Of(p => p is not ("0" or "1"))}. Of the body: {Of(p => p == "0")}. Of the face: {Of(p => p == "1")}.";
    }
}

/// <summary>How wet the character is: from rain, 0 to 1, and soaked up to a height in metres, 0 for not at all.</summary>
public record Wetness(string Name, string Hint, double Rain, double Depth)
{
    public static readonly Wetness Dry = new("Dry", "As the place and the weather decide", -1, 0);
    public static readonly Wetness[] All =
    [
        Dry,
        new("Drizzle", "Damp from light rain", 0.35, 0),
        new("Rain", "Wet all over from rain", 1, 0),
        new("Knee-deep", "Out of water up to the knees", 0, 0.5),
        new("Waist-deep", "Out of water up to the waist", 0, 1),
        new("Soaked", "Out of water that covered the whole body", 1, 2.2),
    ];

    public string Command => Rain < 0 ? "wet off" : FormattableString.Invariant($"wet {Rain:0.###} {(Depth > 0 ? 1 : 0)} {Depth:0.###}");

    public static Wetness Parse(string text)
    {
        if (All.FirstOrDefault(w => w.Name.Equals(text, StringComparison.OrdinalIgnoreCase)) is { } wet) return wet;
        string[] w = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (w.Length == 2 && double.TryParse(w[0], CultureInfo.InvariantCulture, out double rain) && double.TryParse(w[1], CultureInfo.InvariantCulture, out double depth))
            return new($"Wet {rain:0.##} {depth:0.##}", "", Math.Clamp(rain, 0, 1), Math.Max(depth, 0));
        throw new ArgumentException($"\"{text}\" isn't one of: {string.Join(", ", All.Select(x => x.Name))}; nor \"<rain 0-1> <depth in metres>\"");
    }
}
