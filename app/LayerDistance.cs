using System.Numerics;

namespace AetherFrame;

/// <summary>Unsigned Euclidean separation of two sets of posed triangles in millimetres.
/// Both sides of every face count, including faces hidden from the camera.</summary>
internal static partial class LayerDistance
{
    public readonly record struct Triangle(Vector3 A, Vector3 B, Vector3 C, int Draw, int Face);
    public sealed record Result(double DistanceMm, Triangle First, Triangle Second,
        Vector3 FirstPoint, Vector3 SecondPoint, long ContactPairs, int FirstCount, int SecondCount,
        Vector3 FirstWeights, Vector3 SecondWeights);

    // One pair per submitted face pair within this tolerance, even along a shared edge.
    // The reported distance is unsnapped. It does not measure penetration depth.
    public const double ContactToleranceMm = .00001;
    const double Contact2 = ContactToleranceMm * ContactToleranceMm;

    public static Result Measure(Triangle[] a, Triangle[] b)
    {
        var left = new Tree(a, nameof(a));
        var right = new Tree(b, nameof(b));
        double best = double.PositiveInfinity;
        long contacts = 0;
        Triangle first = default, second = default;
        V firstPoint = default, secondPoint = default;
        Visit(0, 0);
        return new(Math.Sqrt(best), first, second, firstPoint.Point, secondPoint.Point, contacts,
            left.Faces.Length, right.Faces.Length, new Face(first).Weights(firstPoint), new Face(second).Weights(secondPoint));

        // Visit the nearer child first. Even after an intersection, keep every
        // branch that might contribute another contact to the count.
        void Visit(int i, int j)
        {
            ref readonly var x = ref left.Nodes[i];
            ref readonly var y = ref right.Nodes[j];
            if (Gap2(x.Box, y.Box) > Math.Max(best, Contact2)) return;
            if (x.Child != 0 && (y.Child == 0 || x.Count >= y.Count))
            {
                int k = x.Child;
                int near = Gap2(left.Nodes[k].Box, y.Box) <= Gap2(left.Nodes[k + 1].Box, y.Box) ? 0 : 1;
                Visit(k + near, j);
                Visit(k + 1 - near, j);
            }
            else if (y.Child != 0)
            {
                int k = y.Child;
                int near = Gap2(x.Box, right.Nodes[k].Box) <= Gap2(x.Box, right.Nodes[k + 1].Box) ? 0 : 1;
                Visit(i, k + near);
                Visit(i, k + 1 - near);
            }
            else
            {
                for (int p = x.Start; p < x.Start + x.Count; ++p)
                for (int q = y.Start; q < y.Start + y.Count; ++q)
                {
                    ref readonly var u = ref left.Faces[p];
                    ref readonly var v = ref right.Faces[q];
                    if (Gap2(Bounds(u), Bounds(v)) > Math.Max(best, Contact2)) continue;
                    var gap = Nearest(u, v);
                    if (gap.Squared <= Contact2) contacts++;
                    if (gap.Squared >= best) continue;
                    best = gap.Squared;
                    first = u;
                    second = v;
                    firstPoint = gap.P;
                    secondPoint = gap.Q;
                }
            }
        }
    }

    readonly record struct Box(Vector3 Low, Vector3 High);
    readonly record struct Node(Box Box, int Start, int Count, int Child);
    static Box Bounds(in Triangle t) => new(Vector3.Min(t.A, Vector3.Min(t.B, t.C)), Vector3.Max(t.A, Vector3.Max(t.B, t.C)));

    static double Gap2(in Box a, in Box b)
    {
        // Subtract in double so a rounded-up float gap cannot exclude a closer pair.
        var lo = Vector3.Max(a.Low, b.Low);
        var hi = Vector3.Min(a.High, b.High);
        double x = Math.Max(0, (double)lo.X - hi.X);
        double y = Math.Max(0, (double)lo.Y - hi.Y);
        double z = Math.Max(0, (double)lo.Z - hi.Z);
        return x*x + y*y + z*z;
    }

    internal static bool Usable(Triangle triangle)
    {
        double n = new Face(triangle).Normal.Length2;
        return n > 0 && double.IsFinite(n);
    }

    sealed class Tree
    {
        public readonly Triangle[] Faces;
        public readonly Node[] Nodes;
        int next = 1;

        public Tree(Triangle[] faces, string parameter)
        {
            ArgumentNullException.ThrowIfNull(faces, parameter);
            Faces = Array.FindAll(faces, Usable);
            if (Faces.Length == 0)
                throw new ArgumentException("No finite, non-degenerate triangles in the selected surface.", parameter);
            Nodes = new Node[2 * Faces.Length];
            Build(0, 0, Faces.Length, 0);
        }

        void Build(int id, int start, int end, int depth)
        {
            Vector3 low = new(float.PositiveInfinity), high = new(float.NegativeInfinity);
            for (int i = start; i < end; i++)
            {
                var box = Bounds(Faces[i]);
                low = Vector3.Min(low, box.Low);
                high = Vector3.Max(high, box.High);
            }
            int child = 0;
            if (end - start > 5 && depth < 48)
            {
                var size = high - low;
                int axis = size.Y > size.X ? 1 : 0;
                if (size.Z > size[axis]) axis = 2;
                double split = ((double)low[axis] + high[axis]) * .5;
                int mid = start;
                for (int i = start; i < end; i++)
                {
                    ref readonly var t = ref Faces[i];
                    if (((double)t.A[axis] + t.B[axis] + t.C[axis]) / 3 < split)
                    {
                        (Faces[mid], Faces[i]) = (Faces[i], Faces[mid]);
                        mid++;
                    }
                }
                if (mid == start || mid == end) mid = start + (end - start) / 2;
                child = next;
                next += 2;
                Build(child, start, mid, depth + 1);
                Build(child + 1, mid, end, depth + 1);
            }
            Nodes[id] = new(new(low, high), start, end - start, child);
        }
    }

    // Promote before subtracting camera-relative coordinates. Tiny seams and
    // almost parallel edges are common on the two sides of a metal frame.
    readonly record struct V(double X, double Y, double Z)
    {
        public V(Vector3 v) : this(v.X, v.Y, v.Z) { }
        public Vector3 Point => new((float)X, (float)Y, (float)Z);
        public static V operator +(V a, V b) => new(a.X + b.X, a.Y + b.Y, a.Z + b.Z);
        public static V operator -(V a, V b) => new(a.X - b.X, a.Y - b.Y, a.Z - b.Z);
        public static V operator *(V a, double s) => new(a.X * s, a.Y * s, a.Z * s);
        public double Dot(V v) => X*v.X + Y*v.Y + Z*v.Z;
        public V Cross(V v) => new(Y*v.Z - Z*v.Y, Z*v.X - X*v.Z, X*v.Y - Y*v.X);
        public double Length2 => Dot(this);
    }

    readonly struct Face
    {
        public readonly V A, B, C, Normal;

        public Face(in Triangle t)
        {
            A = new(t.A);
            B = new(t.B);
            C = new(t.C);
            Normal = (B - A).Cross(C - A);
        }

        public V this[int i] => i switch { 0 => A, 1 => B, _ => C };
        // Keep the witness and the normal in double precision until projection.
        // On a thin triangle the single-precision cross product can round to zero.
        public Vector3 Weights(V p)
        {
            double b = (p - A).Cross(C - A).Dot(Normal) / Normal.Length2;
            double c = (B - A).Cross(p - A).Dot(Normal) / Normal.Length2;
            return new((float)(1 - b - c), (float)b, (float)c);
        }

        public bool Contains(V p) => (B - A).Cross(p - A).Dot(Normal) >= 0
                                 && (C - B).Cross(p - B).Dot(Normal) >= 0
                                 && (A - C).Cross(p - C).Dot(Normal) >= 0;
    }

    struct Pair
    {
        public V P, Q;
        public double Squared;

        public void Consider(V p, V q, bool reverse)
        {
            double d = (p - q).Length2;
            if (d >= Squared) return;
            Squared = d;
            P = reverse ? q : p;
            Q = reverse ? p : q;
        }
    }

    static Pair Nearest(in Triangle first, in Triangle second)
    {
        var a = new Face(first);
        var b = new Face(second);
        var best = new Pair { Squared = double.PositiveInfinity };
        CornersAndCrossings(a, b, false, ref best);
        if (best.Squared > 0) CornersAndCrossings(b, a, true, ref best);
        if (best.Squared == 0) return best;

        // Both nearest points can lie strictly inside edges. The parallel case
        // always has a minimiser at an endpoint, already covered above.
        for (int i = 0; i < 3; i++)
        for (int j = 0; j < 3; j++)
        {
            var p = a[i];
            var q = b[j];
            var u = a[(i + 1) % 3] - p;
            var v = b[(j + 1) % 3] - q;
            var n = u.Cross(v);
            double det = n.Length2;
            if (det == 0) continue;
            var w = q - p;
            double s = w.Cross(v).Dot(n) / det;
            double t = w.Cross(u).Dot(n) / det;
            if (s >= 0 && s <= 1 && t >= 0 && t <= 1)
                best.Consider(p + u*s, q + v*t, false);
        }
        return best;
    }

    static void CornersAndCrossings(in Face a, in Face b, bool reverse, ref Pair best)
    {
        for (int i = 0; i < 3; i++)
        {
            var p = a[i];
            var q = a[(i + 1) % 3];
            double d = (p - b.A).Dot(b.Normal);
            double e = (q - b.A).Dot(b.Normal);
            if ((d < 0 && e > 0) || (d > 0 && e < 0))
            {
                var hit = p + (q - p) * (d / (d - e));
                if (b.Contains(hit))
                {
                    best.Consider(hit, hit, reverse);
                    return;
                }
            }

            Corner(p, b, d, reverse, ref best);
            if (best.Squared == 0) return;
        }
    }

    // Includes containment in a coplanar face. For an outside
    // projection the nearest point lies on one of the three edges.
    static void Corner(V p, in Face b, double d, bool reverse, ref Pair best)
    {
        var projection = p - b.Normal * (d / b.Normal.Length2);
        if (b.Contains(projection)) best.Consider(p, projection, reverse);
        else for (int j = 0; j < 3; j++)
        {
            var start = b[j];
            var edge = b[(j + 1) % 3] - start;
            double t = Math.Clamp((p - start).Dot(edge) / edge.Length2, 0, 1);
            best.Consider(p, start + edge*t, reverse);
        }
    }
}
