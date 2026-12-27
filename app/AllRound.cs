using System.Numerics;
using static AetherFrame.FitMap;

namespace AetherFrame;

/// <summary>One recorded pose, seen from 36 sides without the engine.</summary>
internal sealed class AllRound
{
    public const int Sides = 36;
    /// <summary>18 level views, and as many from 20 degrees above.</summary>
    public static GapMap.Direction Side(int side) => new(15 + side % 18 * 20, side < 18 ? 0 : 20);

    const float far = 20000, Rad = MathF.PI / 180;
    const int PixelBudget = 16_000_000;
    public int Width { get; }
    public int Height { get; }
    /// <summary>A stray corner can put the bounds metres outside the character. No side can be seen then.</summary>
    public bool TooLarge { get; }
    readonly Piece[] pieces;
    readonly Vector3[][] points;
    readonly Vector3 mid;
    readonly float mm;

    internal static Matrix4x4 ToCharacter(CameraPose camera) =>
        Matrix4x4.CreateRotationX((float)-camera.Pitch * Rad) * Matrix4x4.CreateRotationY((float)camera.Yaw * Rad);

    /// <param name="mm">The width of a pixel.</param>
    public AllRound(Piece[] pieces, CameraPose camera, float mm = 1)
    {
        this.pieces = pieces;
        this.mm = mm;
        // Place is in the recorded camera's axes. Restore the character's axes, including
        // the pitch of the original camera, before choosing a fixed grid of --views angles.
        var restore = ToCharacter(camera);
        Vector3 low = new(float.PositiveInfinity), high = new(float.NegativeInfinity);
        points = new Vector3[pieces.Length][];
        for (int d = 0; d < pieces.Length; ++d)
        {
            var v = pieces[d].Vertices;
            // Screen-only draws (irises) have clips but no positions.
            if (pieces[d].Kind == Surface.Other && v.All(a => a.Place == default)) { points[d] = []; continue; }
            var p = points[d] = new Vector3[v.Length];
            for (int i = 0; i < v.Length; ++i)
            {
                p[i] = Vector3.Transform(v[i].Place, restore);
                if (pieces[d].Kind == Surface.Other) continue;
                low = Vector3.Min(low, p[i]);
                high = Vector3.Max(high, p[i]);
            }
        }
        mid = (low + high) / 2;
        var size = high - low;
        float across = new Vector2(size.X, size.Z).Length();
        float margin = far / (far - size.Length() / 2);
        // Avoid allocating an unbounded raster or silently changing the sampling.
        TooLarge = !(margin >= 1 && (across * margin / mm + 6) * (size.Length() * margin / mm + 6) <= PixelBudget);
        if (TooLarge) return;
        // Centre on a pixel boundary for every recording, with a little room for perspective.
        Width = 2 * (int)Math.Ceiling(across * margin / mm / 2) + 4;
        Height = 2 * (int)Math.Ceiling(size.Length() * margin / mm / 2) + 4;
    }

    public int Workers => Math.Min(4, PixelBudget / (Width * Height));
    public Pixel[] Buffer() => new Pixel[checked(Width * Height)];

    /// <summary>The surface that each pixel shows. What was in the buffer is replaced.</summary>
    public void See(GapMap.Direction direction, Pixel[] seen)
    {
        Array.Clear(seen);
        var (sy, cy) = MathF.SinCos(direction.Yaw * Rad);
        var (sp, cp) = MathF.SinCos(direction.Pitch * Rad);
        Vector3 back = new(sy * cp, sp, cy * cp), right = new(cy, 0, -sy), up = Vector3.Cross(back, right);
        float width = Width * mm, height = Height * mm;
        Vertex Turn(Vector3 p)
        {
            var q = p - mid;
            return new(new(2 * far * Vector3.Dot(q, right) / width, 2 * far * Vector3.Dot(q, up) / height,
                0, far - Vector3.Dot(q, back)), default, default);
        }
        for (int d = 0; d < points.Length; ++d)
        {
            var p = points[d];
            for (int i = 0; i < p.Length; i += 3)
                Raster(Turn(p[i]), Turn(p[i + 1]), Turn(p[i + 2]), d, i / 3, Width, Height, seen, shown: pieces[d].Shown);
        }
    }
}
