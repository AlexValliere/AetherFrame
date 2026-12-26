using System.Numerics;
using static AetherFrame.FitMap;

namespace AetherFrame;

/// <summary>Where a picture shows the wrong side of a surface. Black cloth hides all three.</summary>
internal sealed class BackMap
{
    /// <summary>Back: the back of a surface is seen. Through: the nearest surface turns its back, and the game leaves it out, so one sees
    /// what is behind it. That is right for a lining that comes a little through the cloth over it, and doesn't count there. Lit: the shading points to the other side than the surface does, so light falls on it from the wrong side.</summary>
    public enum Fault : byte { None, Back, Through, Lit }
    /// <param name="Pixels">With this fault.</param>
    /// <param name="All">In which this piece is the nearest, with or without a fault.</param>
    /// <param name="X">One of the pixels, in the middle row of them.</param>
    public sealed record Find(Fault Fault, DrawnParts.Part Part, int Pixels, int All, int X, int Y, DrawnParts.Location[] Where)
    {
        public double Share => Math.Round(Pixels / (double)All, 4);
    }
    /// <summary>One fault on all pieces of a mesh.</summary>
    /// <param name="Pieces">Those with this fault, the most pixels first.</param>
    /// <param name="All">In which this mesh is the nearest.</param>
    public sealed record Layer(Fault Fault, Find[] Pieces, int All)
    {
        public int Pixels => Pieces.Sum(p => p.Pixels);
        public DrawnParts.Location[] Where { get; } = DrawnParts.MergePlaces(Pieces.SelectMany(p => p.Where));
        public double Share => Math.Round(Pixels / (double)All, 4);
    }

    public Fault[] Faults { get; }
    /// <summary>The piece at each pixel, or -1.</summary>
    public int[] At { get; }
    /// <summary>The most pixels first.</summary>
    public List<Find> Finds { get; } = [];
    public List<Layer> Layers { get; } = [];
    /// <summary>The largest patches, to show where they are.</summary>
    public List<(int X, int Y, int Pixels)> Places { get; } = [];
    /// <summary>Loose pixels with a fault, that aren't in the others.</summary>
    public int Loose { get; }
    /// <summary>Meshes with a front and a back in the same place, of which the material shows both. Which one is seen is up to rounding in the game too.</summary>
    public List<(string Mesh, int Pixels)> Both { get; } = [];
    /// <summary>With more of a mesh than this, and this many, its loose pixels count too: a seam whose stitches are all inside out has only such.</summary>
    const double Much = .2;
    const int Many = 40;

    /// <param name="race">For which people a slot's model is made, as for <see cref="ClothMap"/>.</param>
    public BackMap(int width, int height, Piece[] pieces, DrawnParts parts, IReadOnlyDictionary<string, int>? race = null)
    {
        var fronts = Surfaces(width, height, pieces, (_, _, shown) => shown & ~Sides.Back);
        var backs = Surfaces(width, height, pieces, (_, _, shown) => shown & ~Sides.Front);
        // With what the game leaves out. Hair that it leaves out hides nothing that is checked.
        var nearest = Surfaces(width, height, pieces, (draw, triangle, shown) => parts.At(draw, triangle) < 0 ? shown : shown | Sides.Front | Sides.Back);
        Faults = new Fault[fronts.Length];
        At = new int[fronts.Length];
        var layer = parts.Layers;
        var all = new int[parts.Parts.Count];
        var whole = new int[layer.Length];
        var key = new int[fronts.Length];
        var both = new int[parts.Parts.Count];
        for (int i = 0; i < fronts.Length; i++)
        {
            At[i] = key[i] = -1;
            // Cloth with a back of its own has both in the same place. Rounding decides which one is nearer, so the front counts.
            var pixel = Nearer(backs[i], fronts[i]) ? backs[i] : fronts[i];
            bool through = Nearer(nearest[i], pixel) && !(parts.Together(nearest[i], pixel, race) && Under(pieces, nearest[i], pixel));
            if (through) pixel = nearest[i];
            if (pixel.InverseW <= 0 || parts.At(pixel.Draw, pixel.Triangle) is not (>= 0 and var part)) continue;
            if (!through && !Nearer(pixel, backs[i]) && parts.Parts[part].Garment && Twins(pieces, pixel, backs[i])) both[part]++;
            At[i] = part;
            all[part]++;
            whole[layer[part]]++;
            Faults[i] = through ? Fault.Through : Of(pieces[pixel.Draw], pixel.Triangle);
            if (Faults[i] != Fault.None)
            {
                key[i] = 4 * layer[part] + (int)Faults[i];
                // Keep the triangle responsible for the fault until loose pixels have been removed.
                // For Through this is the culled surface, even if a different one is visible behind it.
                nearest[i] = pixel;
            }
        }
        Both.AddRange(parts.Parts.Select((part, i) => (part.LayerName, Pixels: both[i])).Where(p => p.Pixels > 0).GroupBy(p => p.LayerName)
            .Select(g => (g.Key, g.Sum(p => p.Pixels))).Where(p => p.Item2 >= Many).OrderByDescending(p => p.Item2));
        var much = key.Where(k => k >= 0).GroupBy(k => k).Where(g => g.Count() >= Many && g.Count() > Much * whole[g.Key / 4]).Select(g => g.Key).ToHashSet();
        var with = new Dictionary<(Fault, int Part), List<int>>();
        foreach (var (patch, solid) in Patches.Of(width, key))
        {
            if (!solid && !much.Contains(key[patch[0]]))
            {
                Loose += patch.Count;
                foreach (int i in patch) Faults[i] = Fault.None;
                continue;
            }
            Places.Add((patch[0] % width, (patch[0] / width + patch[^1] / width) / 2, patch.Count));
            foreach (int i in patch)
            {
                if (!with.TryGetValue((Faults[i], At[i]), out var pixels)) with[(Faults[i], At[i])] = pixels = [];
                pixels.Add(i);
            }
        }
        Places.Sort((a, b) => b.Pixels.CompareTo(a.Pixels));
        foreach (var pixels in with.Values) pixels.Sort();
        Finds.AddRange(with.Select(f => new Find(f.Key.Item1, parts.Parts[f.Key.Part], f.Value.Count, all[f.Key.Part],
            f.Value[f.Value.Count / 2] % width, f.Value[f.Value.Count / 2] / width,
            DrawnParts.CountPlaces(f.Value.Select(i => parts.PlaceAt(nearest[i].Draw, nearest[i].Triangle)))))
            .OrderByDescending(f => f.Pixels).ThenBy(f => f.Part.Id, StringComparer.Ordinal));
        Layers.AddRange(Finds.GroupBy(f => (f.Fault, f.Part.Layer)).Select(g => new Layer(g.Key.Fault, [.. g], whole[parts.LayerOf(g.Key.Layer)]))
            .OrderByDescending(l => l.Pixels).ThenBy(l => l.Pieces[0].Part.Id, StringComparer.Ordinal));
    }

    static bool Nearer(in Pixel a, in Pixel b) => a.InverseW > b.InverseW * (1 + 2e-5f);

    /// <summary>Whether two triangles have the same corners. At the edge of a cord a front and a back only meet.</summary>
    static bool Twins(Piece[] pieces, in Pixel one, in Pixel two)
    {
        if (one.InverseW <= 0 || two.InverseW <= 0 || (one.Draw, one.Triangle) == (two.Draw, two.Triangle)) return false;
        var a = pieces[one.Draw].Vertices.AsSpan(3 * one.Triangle, 3);
        var b = pieces[two.Draw].Vertices.AsSpan(3 * two.Triangle, 3);
        foreach (var p in a)
        {
            bool found = false;
            foreach (var q in b) found |= Vector3.DistanceSquared(p.Place, q.Place) < 1e-6f;
            if (!found) return false;
        }
        return true;
    }

    /// <summary>Whether what the game leaves out belongs under the cloth that is seen right behind it, as a lining does. The resting model says so.</summary>
    static bool Under(Piece[] pieces, in Pixel hidden, in Pixel seen)
    {
        if (seen.InverseW <= 0 || pieces[seen.Draw] is not { Kind: Surface.Garment, Bind: { } rest } cloth || pieces[hidden.Draw].Bind is not { } other) return false;
        static Vector3 Mix(in Pixel at, Vector3 a, Vector3 b, Vector3 c) => (at.Weights.X * a + at.Weights.Y * b + at.Weights.Z * c) / at.InverseW;
        static Vector3 Place(Vertex[] v, in Pixel at) => Mix(at, v[3 * at.Triangle].Place, v[3 * at.Triangle + 1].Place, v[3 * at.Triangle + 2].Place);
        static Vector3 Home(Vector3[] p, in Pixel at) => 1000 * Mix(at, p[3 * at.Triangle], p[3 * at.Triangle + 1], p[3 * at.Triangle + 2]);
        static Vector3 Way(Vector3 a, Vector3 b, Vector3 c) => Vector3.Cross(b - a, c - a);
        int t = 3 * seen.Triangle;
        var place = Place(cloth.Vertices, seen);
        var apart = Home(other, hidden) - Home(rest, seen);
        if (Vector3.Distance(place, Place(pieces[hidden.Draw].Vertices, hidden)) > FitMap.Limit || apart.Length() > ClothMap.RestLimit) return false;
        // The side that is seen now, at rest. The camera is at the origin.
        var side = Way(rest[t], rest[t + 1], rest[t + 2]);
        if (Vector3.Dot(Way(cloth.Vertices[t].Place, cloth.Vertices[t + 1].Place, cloth.Vertices[t + 2].Place), place) > 0) side = -side;
        return Vector3.Dot(apart, side) < 0;
    }

    static Fault Of(Piece piece, int triangle)
    {
        ref readonly var a = ref piece.Vertices[3 * triangle];
        ref readonly var b = ref piece.Vertices[3 * triangle + 1];
        ref readonly var c = ref piece.Vertices[3 * triangle + 2];
        bool front = IsFront(a, b, c, piece.Shown);
        // The camera is at the origin. What is seen as a front faces it.
        var outward = Vector3.Cross(b.Place - a.Place, c.Place - a.Place);
        if (Vector3.Dot(outward, a.Place) > 0 == front) outward = -outward;
        if (Vector3.Dot(outward, a.Normal) < 0 && Vector3.Dot(outward, b.Normal) < 0 && Vector3.Dot(outward, c.Normal) < 0) return Fault.Lit;
        return front ? Fault.None : Fault.Back;
    }
}
