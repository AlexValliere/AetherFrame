using System.Globalization;
using System.IO;

namespace AetherFrame;

/// <summary>Every frame of some movements, read for skin that comes through the clothes, and the worst of them to photograph.</summary>
internal sealed class ThroughScan
{
    public const string FileName = "through.json";
    /// <summary>How many frames of each movement are photographed.</summary>
    public const int Worst = 3;

    /// <param name="Camera">Words that show it from the side with the most skin.</param>
    public sealed record Frame(int Number, double Seconds, double? SeenCm2, double? WithoutHandsCm2, double? BeyondCm2, double? FurthestMm, double? OutsideCm2, double? AtEdgeCm2,
        string? Camera, ThroughMap.Place[] Places, string NotMeasured)
    {
        public List<string> Pictures { get; } = [];
        internal CameraPose? From { get; init; }
        /// <summary>The parts of the body that could be outside altogether without a sign of it (see <see cref="ThroughMap.Alone"/>).</summary>
        public string[] Alone { get; init; } = [];
        /// <summary>Some of the clothes that this is about, without opaque cloth in the recording.</summary>
        public string[] NotChecked { get; init; } = [];
        /// <summary>Tight clothes have a few square millimetres of skin at an edge or a seam in most poses.</summary>
        internal bool Large => SeenCm2 > 1;
        /// <summary>It came through, but other clothes hide it.</summary>
        internal bool Hidden => SeenCm2 <= 1 && OutsideCm2 + AtEdgeCm2 > 1;
    }
    public sealed record Movement(string Name, int Motion, int Count, Frame[] Frames)
    {
        public double AtRestCm2 { get; init; }
        internal int Read => Frames.Count(f => f.NotMeasured == "");
        internal string[] NotChecked => [.. Frames.SelectMany(f => f.NotChecked).Distinct()];
        /// <summary>What a hand does to a skirt no skirt can help, so hands decide last.</summary>
        internal Frame[] Pick => [.. Frames.Where(f => f.SeenCm2 > 0).OrderByDescending(f => f.WithoutHandsCm2).ThenByDescending(f => f.SeenCm2).ThenByDescending(f => f.OutsideCm2).ThenBy(f => f.Number).Take(Worst)];
    }

    /// <summary>What the first frame has read from the resting model, for all others and the pictures.</summary>
    public ThroughMap.Resting Resting { get; } = new();
    readonly List<Movement> movements = [];
    readonly string[] requested, leftOut;
    readonly CameraPose stand;

    /// <param name="requested">The slots of the clothes that this is about, as in sho.</param>
    /// <param name="leftOut">The pieces that the engine couldn't show.</param>
    /// <param name="stand">Where the camera of the pictures stands. They choose the side.</param>
    public ThroughScan(string[] requested, string[] leftOut, CameraPose stand) => (this.requested, this.leftOut, this.stand) = (requested, leftOut, stand);

    /// <summary>The frames come one after the other. While the engine moves on to the next, the last one is measured.</summary>
    /// <param name="take">Takes one frame: the time, the camera and the recording.</param>
    /// <param name="read">Finds the skin that came through in a recording.</param>
    public Movement Read(string name, int motion, int first, int? last, Func<int, (MotionSample Time, CameraPose Camera, FitMap.Piece[] Pieces)> take, Func<FitMap.Piece[], ThroughMap> read)
    {
        List<Frame> frames = [];
        Task<Frame>? measuring = null;
        int count = 0;
        double atRest = 0;
        for (int number = first; number <= (last ?? count - 1) || number == first; number++)
        {
            var (time, camera, pieces) = take(number);
            time.Verify(motion, number);
            count = time.Count;
            if (last >= count) throw new ArgumentException($"Last frame for {name} is {count - 1}.");
            if (measuring != null) frames.Add(measuring.GetAwaiter().GetResult());
            measuring = Task.Run(() => pieces.Length == 0 ? Unmeasured(time, "no character in this picture") : Measure(read(pieces), camera, time));
        }
        if (measuring != null) frames.Add(measuring.GetAwaiter().GetResult());
        var movement = new Movement(name, motion, count, [.. frames]) { AtRestCm2 = atRest };
        movements.Add(movement);
        return movement;

        static Frame Unmeasured(MotionSample time, string why) => new(time.Frame, time.Seconds, null, null, null, null, null, null, null, [], why);
        Frame Measure(ThroughMap map, CameraPose camera, MotionSample time)
        {
            var found = map.Scan(camera);
            string[] absent = [.. requested.Except(map.Worn)];
            string unknown = found.NotMeasured != "" ? found.NotMeasured : requested.Length > 0 && absent.Length == requested.Length ? "no matching opaque clothes" :
                leftOut.Length > 0 && found.SeenCm2 == 0 && found.OutsideCm2 == 0 && found.AtEdgeCm2 == 0 ? "parts are missing" : "";
            if (unknown != "") return Unmeasured(time, unknown);
            atRest = found.AtRestCm2;
            var from = found.From is { } side ? stand with { Yaw = side.Yaw, Pitch = side.Pitch } : null;
            return new(time.Frame, time.Seconds, found.SeenCm2, found.WithoutHandsCm2, found.BeyondCm2, found.FurthestMm, found.OutsideCm2, found.AtEdgeCm2,
                from == null ? null : FormattableString.Invariant($"--camera {from.Yaw} {from.Pitch} {from.Distance:0.#} {from.X:0.#} {from.Y:0.#} {from.Z:0.#}{(from.Follow ? " follow" : "")}"), found.Places, "") { From = from, Alone = map.Alone, NotChecked = absent };
        }
    }

    static string Cm2(double? area) => (area ?? 0).ToString(area is > 0 and < .95 ? "0.0#" : "0.#", CultureInfo.InvariantCulture) + " cm²";

    /// <summary>What to say of a movement. The first line has its name.</summary>
    public static IEnumerable<string> Say(Movement movement)
    {
        int found = movement.Frames.Count(f => f.SeenCm2 > 0), all = movement.Read;
        if (all == 0) yield break;
        string of = $"{all} frame{(all == 1 ? "" : "s")}";
        int large = movement.Frames.Count(f => f.Large);
        var hidden = movement.Frames.Where(f => f.Hidden).ToArray();
        yield return found == 0 ? $"{movement.Name}   No skin {(hidden.Length > 0 ? "is seen that " : "")}came through the clothes in {of}" :
            $"{movement.Name}   Skin came through the clothes in {found} of {of}, {(large == 0 ? "never more" : "more")} than 1 cm²{(large == 0 ? "" : $" in {large}")}";
        foreach (var f in movement.Pick)
        {
            string more = f.BeyondCm2 > 0 ? $", {Cm2(f.BeyondCm2)} of it further than {FitMap.Limit:0} mm" : "";
            string hands = f.SeenCm2 > f.WithoutHandsCm2 ? f.WithoutHandsCm2 > 0 ? $", {Cm2(f.WithoutHandsCm2)} without hands" : ", nothing but hands" : "";
            yield return $"      frame {f.Number}: {Cm2(f.SeenCm2)}, up to {FormattableString.Invariant($"{f.FurthestMm:0.#}")} mm out{more}{hands}. " +
                string.Join(", ", f.Places.Take(3).Select(p => $"{p.Region.Replace('-', ' ')} {Cm2(p.SeenCm2)} through {(2 * p.AtEdgeCm2 > p.SeenCm2 ? "an edge of " : "")}{p.Garment}")) +
                (f.Places.Length > 3 ? $", {f.Places.Length - 3} more" : "");
        }
        if (hidden.Length > 0) yield return $"      in {hidden.Length} frame{(hidden.Length == 1 ? "" : "s")} skin came through where other clothes hide it: up to {Cm2(hidden.Max(f => f.OutsideCm2 + f.AtEdgeCm2))}, in frame {hidden.MaxBy(f => f.OutsideCm2 + f.AtEdgeCm2)!.Number}";
        if (movement.NotChecked is { Length: > 0 } absent) yield return $"      {Sight.Said(absent)} see-through, hidden or only skin, so not checked";
        if (movement.AtRestCm2 >= .05) yield return $"      {Cm2(movement.AtRestCm2)} of skin lies outside the clothes on the resting model already, and doesn't count";
    }

    /// <summary>Why a movement, or a part of it, says nothing.</summary>
    public static string? Unknown(Movement movement)
    {
        var frames = movement.Frames.Where(f => f.NotMeasured != "").ToArray();
        if (frames.Length == 0) return null;
        string which = frames.Length == movement.Frames.Length ? "" : $" in {frames.Length} of {movement.Frames.Length} frames";
        return $"Warning: {movement.Name}   Not measured{which}: {string.Join(", ", frames.Select(f => f.NotMeasured).Distinct())}";
    }

    /// <summary>Which part of the body can have come through without being found.</summary>
    public static string? Unsure(Movement movement)
    {
        var frames = movement.Frames.Where(f => f.Alone.Length > 0).ToArray();
        if (frames.Length == 0) return null;
        return $"Warning: {movement.Name}   Not known for {string.Join(", ", frames.SelectMany(f => f.Alone).Distinct().Order())} in {frames.Length} of {movement.Frames.Length} frames: " +
            "the skin between there and the trunk was cut away, so it could be outside the clothes altogether. Look at Real";
    }

    public bool Save(string folder, int rate)
    {
        var report = new
        {
            Method = "Every frame has a lead-in of its own. The skin is walked over from the trunk outwards, and straight lines stand in for skin that was cut away. What hangs on nothing even so is in Alone. Where the skin passes the clothes and " +
                "they go on behind it, what lies further on is outside. A leg in a slit or a foot under a hem is reached without passing them. Skin that comes through as far as a hem or a slit is reached " +
                "round that edge. It counts as far as the clothes lie behind it. Skin with cloth up to 20 mm behind it counts too, if that cloth lay within 8 mm on it at rest, or up to 3 mm where the models have no common resting pose. " +
                "SeenCm2 is what one sees from the best of 36 sides, up to other clothes in front. BeyondCm2 is the share more than 20 mm from all cloth, and FurthestMm the furthest place. " +
                "OutsideCm2 is all skin outside that is reached only through the clothes, seen or not, and AtEdgeCm2 what is reached round an edge. In Places it is the share of what one sees.",
            Limits = "Opaque triangles before texture holes. Face, hair and tail aren't checked.",
            Rate = rate, Requested = requested, LeftOut = leftOut,
            Movements = movements.Select(m => new       // null is not known, 0 is clean
            {
                m.Name, m.Motion, m.Count, First = m.Frames[0].Number, Last = m.Frames[^1].Number, AtRestCm2 = m.Read == 0 ? null : (double?)m.AtRestCm2,
                FramesWithSkin = Count(m, f => f.SeenCm2 > 0), FramesOver1Cm2 = Count(m, f => f.Large), FramesHidden = Count(m, f => f.Hidden), FramesNotMeasured = m.Frames.Length - m.Read, m.NotChecked,
                Worst = m.Pick.Select(f => f.Number),
                Frames = m.Frames.Select(f => new
                {
                    Frame = f.Number, Seconds = Math.Round(f.Seconds, 4), SeenCm2 = Round(f.SeenCm2), WithoutHandsCm2 = Round(f.WithoutHandsCm2), BeyondCm2 = Round(f.BeyondCm2),
                    FurthestMm = Round(f.FurthestMm), OutsideCm2 = Round(f.OutsideCm2), AtEdgeCm2 = Round(f.AtEdgeCm2), f.Camera,
                    Places = f.Places.Select(p => new { p.Region, p.Garment, SeenCm2 = Round(p.SeenCm2), BeyondCm2 = Round(p.BeyondCm2), AtEdgeCm2 = Round(p.AtEdgeCm2), FurthestMm = Round(p.FurthestMm) }),
                    f.NotMeasured, f.Alone, f.Pictures
                })
            })
        };
        return PictureJson.Write(Path.Combine(folder, FileName), report, null);
        static int? Count(Movement movement, Func<Frame, bool> which) => movement.Read == 0 ? null : movement.Frames.Count(which);
        static double? Round(double? value) => value is { } v ? Math.Round(v, 2) : null;
    }
}
