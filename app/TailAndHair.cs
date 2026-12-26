using System.Numerics;

namespace AetherFrame;

/// <summary>Separate from the skin totals. Reuse the same visible pixels and index, but pass through
/// underwear and ornaments on the way to the nearest piece of the outfit.</summary>
internal sealed class TailAndHair
{
    internal sealed record Piece(string Id, string? Mesh, string? Material, int Pixels, int X, int Y);
    /// <param name="Pixels">Null when nothing is known, and never 0 beside a reason.</param>
    /// <param name="Unmeasured">Why nothing is known, or beside a count, why there may be more.</param>
    internal sealed record Result(int Seen, int? Pixels, Piece[] Pieces, string? Unmeasured)
    {
        /// <summary>Without all of the clothes, finding nothing says nothing.</summary>
        internal Result Without(string? why) => why == null || Seen == 0 ? this : this with { Pixels = Pixels > 0 ? Pixels : null, Unmeasured = why };
    }

    public Result Tail { get; private set; }
    public Result Hair { get; private set; }
    public Piece[] Underwear { get; }
    public const uint TailColour = 0x19E6FF, HairColour = 0x70F497;
    readonly byte[] marks;
    public uint ColourAt(int i) => marks[i] switch { 1 => TailColour, 2 => HairColour, _ => 0 };

    /// <summary>The engine couldn't show some of the clothes.</summary>
    public void PartsMissing()
    {
        Tail = Tail.Without("parts are missing");
        Hair = Hair.Without("parts are missing");
    }

    public IEnumerable<(uint Colour, string Text)> Lines => Say(brief: false);
    /// <summary>For the picture, where a long line would be too small to read.</summary>
    public IEnumerable<(uint Colour, string Text)> Brief => Say(brief: true);

    IEnumerable<(uint Colour, string Text)> Say(bool brief)
    {
        if (Tail.Pixels > 0) yield return (TailColour, TailLine(Tail, brief));
        if (Unknown("tail", Tail) is { } tail) yield return (0, tail);
        foreach (var mesh in Hair.Pieces.GroupBy(p => p.Mesh ?? p.Id).OrderByDescending(m => m.Sum(p => p.Pixels)))
            yield return (HairColour, $"hair lies in or on {mesh.Key}, {mesh.Sum(p => p.Pixels):N0} px");
        if (Unknown("hair", Hair) is { } hair) yield return (0, hair);
        foreach (var piece in Underwear)
            yield return (0, $"of the skin overlap, {piece.Pixels:N0} px through underwear ({piece.Id})");
    }

    // Only for what is in the picture.
    static string? Unknown(string what, Result result) => result is { Seen: > 0, Unmeasured: { } why } ?
        $"{what} not {(result.Pixels > 0 ? "fully " : "")}measured: {why}" : null;

    internal static string TailLine(Result result, bool brief = false)
    {
        var meshes = result.Pieces.GroupBy(p => (Id: p.Mesh ?? p.Id, p.Material))
            .Select(g => (g.Key.Id, g.Key.Material, Pixels: g.Sum(p => p.Pixels)))
            .OrderByDescending(m => m.Pixels).ToArray();
        const int most = 2;
        brief &= meshes.Length > most;
        string[] labels = [.. meshes.Take(brief ? most : meshes.Length).Select(m =>
        {
            string material = !brief && m.Material is { Length: > 0 } name ? $" ({DrawnParts.MaterialName(name)})" : "";
            string count = meshes.Length > 1 ? $"{m.Pixels:N0} " : "";
            return $"{count}through {m.Id}{material}";
        })];
        return $"tail {result.Pixels:N0} px" + (labels.Length > 1 ? ": " : " ") + string.Join(", ", labels) + (brief ? $" and {meshes.Length - most} more" : "");
    }

    sealed class Count(int width)
    {
        public int Seen;
        readonly Dictionary<string, (DrawNames.Info Part, int Pixels, int Peak, float Depth)> hits = [];
        public void Add(DrawNames.Info target, int index, float depth)
        {
            string id = target.Piece ?? target.Mesh ?? "unknown";
            var previous = hits.GetValueOrDefault(id);
            hits[id] = (target, previous.Pixels + 1, depth > previous.Depth ? index : previous.Peak, Math.Max(depth, previous.Depth));
        }
        public Piece[] Pieces => [.. hits.OrderByDescending(h => h.Value.Pixels).Select(h =>
            new Piece(h.Key, h.Value.Part.Mesh, h.Value.Part.Material, h.Value.Pixels, h.Value.Peak % width, h.Value.Peak / width))];
        public Result Finish(bool dressed, bool unnamed)
        {
            string? why = Seen == 0 ? "No identified surface visible" : !dressed && !unnamed ? "no clothing to check" : null;
            var pieces = Pieces;
            return new Result(Seen, why == null ? pieces.Sum(p => p.Pixels) : null, pieces, why).Without(unnamed ? "some clothing has no name" : null);
        }
    }

    public TailAndHair(FitMap map, DrawNames names, SurfaceIndex index)
    {
        var tail = new Count(map.Width);
        var hair = new Count(map.Width);
        var underwear = new Count(map.Width);
        bool[] worn = [.. Enumerable.Range(0, map.Pieces.Length).Select(i => names[i].Worn && map.Pieces[i].Kind == FitMap.Surface.Garment)];
        bool dressed = worn.Contains(true);
        // It may be what the tail goes through. A draw that is hidden altogether has no name either, and isn't there.
        bool unnamed = map.Pieces.Where((p, i) => names[i].Name == "unknown" && p.Kind == FitMap.Surface.Garment && (p.Bind == null || DrawNames.HasTriangle(p.Bind))).Any();
        marks = new byte[map.Visible.Length];
        for (int i = 0; i < map.Visible.Length; ++i)
        {
            ref readonly var pixel = ref map.Visible[i];
            if (pixel.InverseW <= 0) continue;
            if (map.Target[i] is >= 0 and var cloth && names[cloth].Name is "shorts" or "underwear")
            {
                var hit = map.ContactAt(i)!.Target;
                underwear.Add(names.At(cloth, hit.Triangle), i, map.Depth[i]);
            }
            var part = names[pixel.Draw].Name switch { "tail" => tail, "hair" => hair, _ => null };
            if (part == null) continue;
            ++part.Seen;
            if (!dressed) continue;
            var origin = map.Sample(pixel.Draw, pixel.Triangle, pixel.Weights, pixel.InverseW);
            if (!(Vector3.Dot(origin.Position, origin.Normal) < 0)) continue;
            if (!index.Hit(origin.Position, -origin.Normal, origin.Normal, FitMap.Limit, out float distance,
                out int draw, out var target, include: worn) || distance <= FitMap.Tolerance) continue;
            part.Add(names.At(draw, target.Triangle), i, distance);
            marks[i] = part == tail ? (byte)1 : (byte)2;
        }
        Tail = tail.Finish(dressed, unnamed);
        Hair = hair.Finish(dressed, unnamed);
        Underwear = underwear.Pieces;
    }
}
