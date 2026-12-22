using System.IO;
using System.Numerics;
using Triangle = AetherFrame.LayerDistance.Triangle;
using Part = AetherFrame.MeshParts.Part;

namespace AetherFrame;

/// <summary>Match whole garment islands in the submitted draws, including their hidden sides.</summary>
internal sealed record LayerCheck(double DistanceMm, long ContactPairs, LayerCheck.Side First, LayerCheck.Side Second)
{
    internal sealed record Side(string Id, string Material, string Label, int ModelTriangles, int MeasuredTriangles,
        int Draw, int Triangle, int MeshFace, Vector3 PointMm, Vector3 RestMm, Vector2? Pixel)
    {
        public bool Complete => MeasuredTriangles == ModelTriangles;
    }

    public bool Complete => First.Complete && Second.Complete;
    public string Summary => $"{First.Id}   /   {Second.Id}     {DistanceMm:F5} mm     {ContactPairs:N0} contact pairs" +
        (Complete ? "" : "     Partial coverage");

    internal static Part[] Select(IReadOnlyList<Part> parts, string[] ids)
    {
        if (ids.Length != 2 || ids[0].Equals(ids[1], StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Choose two distinct garment island IDs from --list-meshes.");
        return ids.Select(id => parts.FirstOrDefault(p => p.Region.Length == 0 &&
            p.Id.Equals(id, StringComparison.OrdinalIgnoreCase)) ??
            throw new ArgumentException($"No garment island '{id}'. Check --list-meshes for this package and fit.")).ToArray();
    }

    public static LayerCheck Measure(FitMap.Piece[] pieces, SourceLookup index, Part[] parts, int width, int height,
        LayerProjection? projection = null)
    {
        var a = new List<Triangle>();
        var b = new List<Triangle>();
        for (int k = 0; k < pieces.Length; ++k)
        {
            var piece = pieces[k];
            if (piece.Kind != FitMap.Surface.Garment || piece.Bind is not { } bind) continue;
            var vertices = piece.Vertices;
            for (int j = 0; j < bind.Length; j += 3)
            {
                string? id = index.PartId(bind[j], bind[j+1], bind[j+2]);
                var target = id == parts[0].Id ? a : id == parts[1].Id ? b : null;
                if (target == null) continue;
                projection?.Add(target == a ? (byte)1 : (byte)2, vertices[j].Clip, vertices[j+1].Clip, vertices[j+2].Clip);
                target.Add(new(vertices[j].Place, vertices[j+1].Place, vertices[j+2].Place, k, j/3));
            }
        }
        if (a.Count == 0 || b.Count == 0)
            throw new InvalidDataException($"No uniquely matched triangles for {parts[a.Count == 0 ? 0 : 1].Id}. Check the visible islands, equipment and LOD.");

        Side Sample(Part part, int count, Triangle tri, Vector3 point, Vector3 weights)
        {
            var piece = pieces[tri.Draw];
            var v = piece.Vertices;
            var rest = piece.Bind!;
            int i = tri.Face * 3;
            var face = index.Lookup(rest[i], rest[i+1], rest[i+2])!;
            float wa = weights.X, wb = weights.Y, wc = weights.Z;
            var clip = wa * v[i].Clip + wb * v[i+1].Clip + wc * v[i+2].Clip;
            Vector2? pixel = clip.W > 0 ? new((1 + clip.X / clip.W) * width / 2 - .5f,
                (1 - clip.Y / clip.W) * height / 2 - .5f) : null;
            return new(part.Id, part.Material, part.Label, part.Triangles, count, tri.Draw, tri.Face, face.Triangle, point,
                1000 * (wa * rest[i] + wb * rest[i+1] + wc * rest[i+2]), pixel);
        }

        var gap = LayerDistance.Measure(a.ToArray(), b.ToArray());
        return new(gap.DistanceMm, gap.ContactPairs, Sample(parts[0], gap.FirstCount, gap.First, gap.FirstPoint, gap.FirstWeights),
            Sample(parts[1], gap.SecondCount, gap.Second, gap.SecondPoint, gap.SecondWeights));
    }
}
