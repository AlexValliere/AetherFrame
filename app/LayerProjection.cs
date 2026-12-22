using System.Numerics;

namespace AetherFrame;

/// <summary>Project the two measured islands through occluders. This mask never contributes to the gap.</summary>
internal sealed class LayerProjection(int width, int height)
{
    readonly byte[] mask = new byte[checked(width * height)];

    public void Add(byte side, Vector4 a, Vector4 b, Vector4 c)
    {
        if (a.W <= 0 || b.W <= 0 || c.W <= 0) return;
        Vector2 Project(Vector4 p) => new((1 + p.X / p.W) * width / 2 - .5f, (1 - p.Y / p.W) * height / 2 - .5f);
        var p = Project(a); var q = Project(b); var r = Project(c);
        var low = Vector2.Max(Vector2.Zero, Vector2.Min(p, Vector2.Min(q, r)));
        var high = Vector2.Min(new(width - 1, height - 1), Vector2.Max(p, Vector2.Max(q, r)));
        if (low.X > high.X || low.Y > high.Y) return;
        var u = q - p; var v = r - p;
        static float Cross(Vector2 x, Vector2 y) => x.X * y.Y - x.Y * y.X;
        float area = Cross(u, v);
        if (!float.IsFinite(area) || Math.Abs(area) < 1e-8f) return;
        for (int y = (int)MathF.Ceiling(low.Y); y <= high.Y; ++y)
        for (int x = (int)MathF.Ceiling(low.X); x <= high.X; ++x)
        {
            var offset = new Vector2(x, y) - p;
            float s = Cross(offset, v) / area, t = Cross(u, offset) / area;
            if (s >= 0 && t >= 0 && s + t <= 1) mask[y * width + x] |= side;
        }
    }

    public uint[] Colours()
    {
        var colours = new uint[mask.Length];
        for (int i = 0; i < mask.Length; ++i)
        {
            byte side = mask[i];
            if (side == 0) continue;
            bool edge = i < width || i >= mask.Length - width || i % width == 0 || i % width == width - 1 ||
                mask[i-width] != side || mask[i+width] != side || mask[i-1] != side || mask[i+1] != side;
            uint rgb = side switch { 1 => 0x40E0D0u, 2 => 0xFFD700u, _ => 0xFFFFFFu };
            colours[i] = rgb | (edge ? 0xF0000000u : 0x38000000u);
        }
        return colours;
    }
}
