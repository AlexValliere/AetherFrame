using System;
using System.Collections.Generic;
using System.Numerics;

namespace AetherFrame;

/// <summary>Read-only index of one posed surface. Positions and ray distances are in millimetres.</summary>
internal sealed class SurfaceIndex
{
    public readonly record struct Triangle(Vector3 A, Vector3 B, Vector3 C, Vector3 NA, Vector3 NB, Vector3 NC,
        int Piece, int Index = 0);

    // Keep the submitted triangle number through BVH partitioning and degenerate removal.
    public readonly record struct Intersection(int Triangle, float U, float V)
    {
        public Vector3 Barycentric => new(1 - U - V, U, V);
    }

    // Leaves refer to a run of triangles. Branches refer to two adjacent child nodes.
    readonly record struct Node(Vector3 Low, Vector3 High, int First, int Count, int Axis);
    readonly Triangle[] faces;
    readonly Node[] nodes;
    const int MaxDepth = 48;

    public SurfaceIndex(Triangle[] triangles)
    {
        faces = Array.FindAll(triangles, static t =>
        {
            float area2 = Vector3.Cross(t.B - t.A, t.C - t.A).LengthSquared();
            return area2 > 0 && float.IsFinite(area2);
        });
        nodes = new Node[Math.Max(1, 2 * faces.Length)];
        int next = 1;
        if (faces.Length > 0) Build(0, 0, faces.Length, 0, ref next);
    }

    static Vector3 Centre(in Triangle t) => (t.A + t.B + t.C) / 3;

    void Build(int index, int start, int end, int depth, ref int next)
    {
        Vector3 low = new(float.PositiveInfinity), high = new(float.NegativeInfinity);
        Vector3 first = low, last = high;
        for (int i = start; i < end; i++)
        {
            ref readonly var t = ref faces[i];
            low = Vector3.Min(low, Vector3.Min(t.A, Vector3.Min(t.B, t.C)));
            high = Vector3.Max(high, Vector3.Max(t.A, Vector3.Max(t.B, t.C)));
            Vector3 centre = Centre(t);
            first = Vector3.Min(first, centre);
            last = Vector3.Max(last, centre);
        }

        nodes[index] = new(low, high, start, end - start, 0);
        if (end - start <= 6 || depth == MaxDepth) return;
        Vector3 span = last - first;
        int axis = span.Y > span.X ? 1 : 0;
        if (span.Z > span[axis]) axis = 2;
        float split = (first[axis] + last[axis]) * .5f;
        int middle = start;
        for (int i = start; i < end; ++i)
            if (Centre(faces[i])[axis] < split)
            {
                (faces[middle], faces[i]) = (faces[i], faces[middle]);
                middle++;
            }
        if (middle == start || middle == end) return;
        int child = next;
        next += 2;
        nodes[index] = new(low, high, child, 0, axis);
        Build(child, start, middle, depth + 1, ref next);
        Build(child + 1, middle, end, depth + 1, ref next);
    }

    static bool Crosses(in Node node, Vector3 origin, Vector3 inverse, float far)
    {
        float near = 0;
        for (int k = 0; k < 3; k++)
        {
            float a = node.Low[k] - origin[k], b = node.High[k] - origin[k];
            if (float.IsInfinity(inverse[k]))
            {
                if (a > 0 || b < 0) return false;
                continue;
            }
            a *= inverse[k];
            b *= inverse[k];
            near = MathF.Max(near, MathF.Min(a, b));
            far = MathF.Min(far, MathF.Max(a, b));
            if (near > far) return false;
        }
        return true;
    }

    /// <summary>Closest hit in [0, limit] along a unit direction. The interpolated
    /// surface normal must face the same way as the query normal, irrespective of winding.</summary>
    public bool Hit(Vector3 origin, Vector3 direction, Vector3 facing, float limit, out float distance, out int piece)
        => Hit(origin, direction, facing, limit, out distance, out piece, out _);

    /// <summary>A hit, and which piece it is on.</summary>
    public readonly record struct Found(int Piece, float Distance, Intersection Hit);

    /// <summary>The closest hit of every piece but one, by the same rule as Hit. What was in the list is replaced.</summary>
    public void Hits(Vector3 origin, Vector3 direction, Vector3 facing, float limit, int except, List<Found> found, float agree = Agree)
    {
        found.Clear();
        Hit(origin, direction, facing, limit, out _, out _, out _, except: except, all: found, agree: agree);
    }

    /// <summary>Surfaces face the same way when the dot product of their normals is above this.</summary>
    const float Agree = .1f;

    /// <param name="only">Look for this piece alone, if it isn't -1.</param>
    /// <param name="except">Pass through this piece.</param>
    /// <param name="all">Takes the closest hit of each piece. The closest of all is then not looked for.</param>
    /// <param name="agree">How well the normals must agree, as their dot product.</param>
    public bool Hit(Vector3 origin, Vector3 direction, Vector3 facing, float limit,
        out float distance, out int piece, out Intersection hit, int only = -1, int except = -1, List<Found>? all = null, float agree = Agree,
        bool[]? include = null)
    {
        distance = limit;
        piece = -1;
        hit = default;
        if (faces.Length == 0 || !(limit >= 0)) return false;
        Vector3 inverse = Vector3.One / direction;
        float threshold = agree * facing.Length();
        bool found = false;
        // Depth-first traversal defers at most one sibling per level.
        Span<int> pending = stackalloc int[MaxDepth + 1];
        pending[0] = 0;
        int count = 1;
        while (count > 0)
        {
            ref readonly var node = ref nodes[pending[--count]];
            if (!Crosses(node, origin, inverse, distance)) continue;
            if (node.Count == 0)
            {
                int near = direction[node.Axis] < 0 ? 1 : 0;
                pending[count++] = node.First + 1 - near;
                pending[count++] = node.First + near;
                continue;
            }
            for (int i = node.First; i < node.First + node.Count; i++)
            {
                ref readonly var t = ref faces[i];
                if (only >= 0 && t.Piece != only || except >= 0 && t.Piece == except) continue;
                if (include != null && !include[t.Piece]) continue;
                Vector3 ab = t.B - t.A, ac = t.C - t.A;
                Vector3 p = Vector3.Cross(direction, ac);
                float det = Vector3.Dot(ab, p);
                if (det == 0) continue;
                Vector3 from = origin - t.A;
                float u = Vector3.Dot(from, p) / det;
                if (u < 0 || u > 1) continue;
                Vector3 q = Vector3.Cross(from, ab);
                float v = Vector3.Dot(direction, q) / det;
                if (v < 0 || u + v > 1) continue;
                float d = Vector3.Dot(ac, q) / det;
                if (!(d >= 0 && d <= distance)) continue;
                Vector3 normal = (1 - u - v) * t.NA + u * t.NB + v * t.NC;
                if (!(Vector3.Dot(normal, facing) > threshold * normal.Length())) continue;
                if (all != null)
                {
                    int known = 0;
                    while (known < all.Count && all[known].Piece != t.Piece) known++;
                    if (known == all.Count) all.Add(new(t.Piece, d, new(t.Index, u, v)));
                    else if (d < all[known].Distance) all[known] = new(t.Piece, d, new(t.Index, u, v));
                    continue;
                }
                distance = d;
                piece = t.Piece;
                hit = new(t.Index, u, v);
                found = true;
            }
        }
        return found;
    }
}
