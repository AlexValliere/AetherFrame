using System.Globalization;
using System.IO;
using System.Numerics;
using System.Text.Json;

namespace AetherFrame;

/// <summary>One submitted draw can contain several sewn panels. Find it again
/// by an island's bind triangles each frame, even when the draw order changes.</summary>
internal sealed record OpeningReport(string Part, int? Loop)
{
    const string Usage = "Use --openings-from <pose.fit> to list garment draws, or --openings-from <pose.fit> <new.json> <draw> [loop] to measure one.";
    static readonly JsonSerializerOptions Json = new() { WriteIndented = true, IncludeFields = true };

    static int Number(string word, string what) =>
        int.TryParse(word, NumberStyles.None, CultureInfo.InvariantCulture, out int n) ? n :
            throw new ArgumentException($"Give the {what} number, starting at zero.");

    public static OpeningReport Parse(string[] words)
    {
        if (words.Length > 1 && words[1..].Any(w => w.Contains('.')))
            throw new ArgumentException("--openings takes one piece. Give each piece a line of its own with --jobs.");
        if (words.Length is < 1 or > 2 || words[0].Split('.') is not [var slot, var mesh, var island] ||
            slot.Length == 0 || !slot.All(char.IsAsciiLetter) || !int.TryParse(mesh, out int m) || m < 1 ||
            !int.TryParse(island, out int i) || i < 1)
            throw new ArgumentException("Give --openings one island ID from --list-meshes, such as top.1.1, and optionally a loop number.");
        return new(words[0], words.Length == 1 ? null : Number(words[1], "loop"));
    }

    /// <summary>One garment draw, named after its largest island that no other draw has.</summary>
    internal sealed record Sheet(int Draw, MeshParts.Part Part, int Triangles)
    {
        public string Name => $"{Sight.Called(Part.Id.Split('.')[0])}   ·   {Path.GetFileNameWithoutExtension(Part.Material)}";
    }

    /// <summary>One opening in the window. Its numbers go by the length of the edge, however finely that is modelled.</summary>
    internal sealed record Row(OpeningCheck.Loop Loop)
    {
        readonly (double Gap, double Mm)[] gaps = [.. Loop.Reach().Where(s => s.Sample.Gap.HasValue).Select(s => (s.Sample.Gap!.Value, s.Mm)).OrderBy(s => s.Value)];
        public double? Least => gaps.Length == 0 ? null : gaps[0].Gap;
        public string Height => Loop.RestCentreMm.Y.ToString("F0", CultureInfo.InvariantCulture);
        public string Length => Loop.RestLengthMm.ToString("F0", CultureInfo.InvariantCulture);
        public string Closest => Said(Least);
        public string Middle => Said(Half());
        public string Widest => Said(gaps.Length == 0 ? null : gaps[^1].Gap);
        public string InSkin => gaps.Length == 0 ? "–" : Loop.InsideMm == 0 ? "no" : FormattableString.Invariant($"{Math.Max(1, 100 * Loop.InsideMm / gaps.Sum(g => g.Mm)):F0} %");

        static string Said(double? mm) => mm switch
        {
            null => "–",
            double.PositiveInfinity => FormattableString.Invariant($"over {FitMap.ClearanceLimit:F0}"),
            > -.05 and < 0 => "0.0",
            _ => mm.Value.ToString("F1", CultureInfo.InvariantCulture)
        };

        double? Half()
        {
            double left = gaps.Sum(g => g.Mm) / 2;
            foreach (var (gap, mm) in gaps)
                if ((left -= mm) <= 0) return gap;
            return gaps.Length == 0 ? null : gaps[^1].Gap;
        }
    }

    /// <summary>What can be measured in this capture, in the order of the island numbers.</summary>
    internal static Sheet[] Sheets(FitMap.Piece[] pieces, SourceLookup sources)
    {
        var draws = new Dictionary<MeshParts.Part, HashSet<int>>();
        var counts = new Dictionary<(int Draw, MeshParts.Part Part), int>();
        for (int d = 0; d < pieces.Length; d++)
        {
            if (pieces[d] is not { Kind: FitMap.Surface.Garment, Bind: { } p }) continue;
            for (int i = 0; i < p.Length; i += 3)
            {
                if (sources.PartOf(p[i], p[i+1], p[i+2]) is not { } part) continue;
                if (!draws.TryGetValue(part, out var on)) draws[part] = on = [];
                on.Add(d);
                counts[(d, part)] = counts.GetValueOrDefault((d, part)) + 1;
            }
        }
        static (string, int, int) Order(string id) => id.Split('.') is [var slot, var mesh, var island] ? (slot, int.Parse(mesh), int.Parse(island)) : (id, 0, 0);
        return [.. counts.Where(c => draws[c.Key.Part].Count == 1).GroupBy(c => c.Key.Draw)
            .Select(g => new Sheet(g.Key, g.OrderByDescending(c => c.Value).ThenBy(c => Order(c.Key.Part.Id)).First().Key.Part, pieces[g.Key].Vertices.Length / 3))
            .OrderBy(s => Array.IndexOf(GearOrder, s.Part.Id.Split('.')[0])).ThenBy(s => Order(s.Part.Id))];
    }
    static readonly string[] GearOrder = ["top", "dwn", "glv", "sho", "met", "nek", "ear", "wrs", "rir", "ril"];

    /// <summary>Where the samples of a loop are in the picture, and which of them something else is in front of. Nothing for what is behind the camera.</summary>
    internal static (float X, float Y, bool Hidden)?[] Project(FitMap.Piece sheet, OpeningCheck.Loop loop, FitMap scene)
    {
        var clips = new Dictionary<Vector3, Vector4>();
        foreach (var v in sheet.Vertices) clips.TryAdd(v.Place, v.Clip);
        int n = loop.Samples.Length;
        var clip = new Vector4[n];
        for (int i = 0; i < n; i += 2) clip[i] = clips[loop.Samples[i].PosedMm];
        for (int i = 1; i < n; i += 2) clip[i] = (clip[i - 1] + clip[(i + 1) % n]) / 2;       // clip space is linear, so the midpoint is too
        return [.. clip.Select(c =>
        {
            if (c.W <= 0) return ((float, float, bool)?)null;
            float x = (1 + c.X / c.W) * scene.Width / 2 - .5f, y = (1 - c.Y / c.W) * scene.Height / 2 - .5f;
            int col = (int)MathF.Round(x), row = (int)MathF.Round(y);
            bool inside = col >= 0 && row >= 0 && col < scene.Width && row < scene.Height;
            // The trim that covers an edge doesn't hide it, up to 8 mm in front.
            return (x, y, inside && scene.Visible[row * scene.Width + col].InverseW is > 0 and var near && c.W - 1 / near > .008f);
        })];
    }

    internal int DrawOf(FitMap.Piece[] pieces, SourceLookup? sources)
    {
        if (sources == null) throw new InvalidDataException("Opening checks by island need source triangles.");
        int? draw = null;
        for (int d = 0; d < pieces.Length; d++)
        {
            if (pieces[d] is not { Kind: FitMap.Surface.Garment, Bind: { } p }) continue;
            for (int i = 0; i < p.Length; i += 3)
            {
                if (!Part.Equals(sources.PartId(p[i], p[i+1], p[i+2]), StringComparison.OrdinalIgnoreCase)) continue;
                if (draw.HasValue) throw new InvalidDataException($"Island {Part} spans draws {draw} and {d}. Use --keep-fit and --openings-from to inspect them separately.");
                draw = d;
                break;
            }
        }
        return draw ?? throw new InvalidDataException($"{Part} can't be measured in this picture: the engine doesn't draw it, or each of its triangles is there twice.");
    }

    public void Capture(string path, FitMap.Piece[] pieces, SourceLookup? sources, string[] leftOut, bool unseen, Action<string> warn)
    {
        var check = OpeningCheck.Measure(pieces, DrawOf(pieces, sources), Loop);
        Write(path, check, Part, leftOut, sources?.MissingSlots, unseen, warn);
    }

    /// <summary>For the window. Its picture may show the clothes or not: whoever saves this has seen it.</summary>
    public static void Save(string path, OpeningCheck check, string part, SourceLookup sources) =>
        Write(path, check, part, [], sources.MissingSlots);

    static void Write(string path, OpeningCheck check, string? part = null, string[]? leftOut = null,
        string[]? missingSlots = null, bool? unseen = null, Action<string>? warn = null)
    {
        // A saved .fit has no package, view or equipment manifest. Leave those fields unknown.
        using var output = new FileStream(path, part == null ? FileMode.CreateNew : FileMode.Create, FileAccess.Write);
        JsonSerializer.Serialize(output, new
        {
            Part = part, check.Draw, check.BodyTriangles, check.FaceTriangles, LeftOut = leftOut,
            MissingSlots = missingSlots, Unseen = unseen, check.Method, check.LimitMm, check.Problems, check.Summary, check.Loops
        }, Json);
        void Print(string summary, bool unmeasured)
        {
            if (unmeasured && warn != null) warn(summary);
            else Console.WriteLine($"      {summary}");
        }
        Print(check.Summary, !check.Loops.Any(l => l.Measured > 0));
        foreach (var loop in check.Loops) Print(loop.Summary, loop.Measured == 0);
        Console.WriteLine(path);
    }

    public static int Replay(string[] words)
    {
        try
        {
            if (words.Length is not (1 or 3 or 4)) throw new ArgumentException(Usage);
            var pieces = FitMap.Read(words[0]);
            if (words.Length == 1)
            {
                int count = 0;
                for (int d = 0; d < pieces.Length; d++)
                    if (pieces[d].Kind == FitMap.Surface.Garment)
                    {
                        if (pieces[d].Bind == null) throw new InvalidDataException("Opening checks need an AFI3 capture.");
                        Console.WriteLine($"Draw {d}   {pieces[d].Vertices.Length/3} garment triangles");
                        count++;
                    }
                if (count == 0) throw new InvalidDataException("No garment draws in this capture.");
                return 0;
            }
            if (!Path.GetExtension(words[1]).Equals(".json", StringComparison.OrdinalIgnoreCase)) throw new ArgumentException(Usage);
            var check = OpeningCheck.Measure(pieces, Number(words[2], "draw"), words.Length == 4 ? Number(words[3], "loop") : null);
            Write(words[1], check);
            return check.Loops.Any(l => l.Measured > 0) ? 0 : 1;
        }
        catch (Exception e) { Console.WriteLine(e.Message); return 1; }
    }
}
