using System.Numerics;

namespace AetherFrame;

/// <summary>Finds which of many points is the closest.</summary>
internal sealed class NearestPoint
{
    // The middle point of a run splits it along one axis: what lies below comes before it, the rest after it.
    readonly Vector3[] points;
    readonly int[] order;
    readonly byte[] axes;

    public NearestPoint(Vector3[] points)
    {
        this.points = points;
        order = [.. Enumerable.Range(0, points.Length)];
        axes = new byte[points.Length];
        Split(0, points.Length, new float[points.Length]);
    }

    void Split(int start, int end, float[] keys)
    {
        if (end - start < 2) return;
        Vector3 low = new(float.PositiveInfinity), high = new(float.NegativeInfinity);
        for (int i = start; i < end; i++)
        {
            low = Vector3.Min(low, points[order[i]]);
            high = Vector3.Max(high, points[order[i]]);
        }
        var span = high - low;
        int axis = span.Y > span.X ? 1 : 0;
        if (span.Z > span[axis]) axis = 2;
        for (int i = start; i < end; i++) keys[i] = points[order[i]][axis];
        Array.Sort(keys, order, start, end - start);
        int middle = (start + end) / 2;
        axes[middle] = (byte)axis;
        Split(start, middle, keys);
        Split(middle + 1, end, keys);
    }

    /// <param name="counts">Which points may be the answer. All of them without it.</param>
    /// <returns>Its number, or -1 if none is within the limit.</returns>
    public int Of(Vector3 to, float limit = float.PositiveInfinity, Func<int, bool>? counts = null)
    {
        int best = -1;
        float near = limit * limit;
        Look(0, order.Length);
        return best;

        void Look(int start, int end)
        {
            if (start >= end) return;
            int middle = (start + end) / 2, at = order[middle];
            float distance = Vector3.DistanceSquared(points[at], to);
            if (distance <= near && (counts == null || counts(at))) (near, best) = (distance, at);
            float across = to[axes[middle]] - points[at][axes[middle]];
            bool below = across < 0;
            Look(below ? start : middle + 1, below ? middle : end);
            if (across * across <= near) Look(below ? middle + 1 : start, below ? end : middle);
        }
    }
}
