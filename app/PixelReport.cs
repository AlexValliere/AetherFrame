using System.IO;
using System.Text.Json;

namespace AetherFrame;

/// <summary>One or more pixel centres in the same frame. Distances use the projection, including on eye draws.</summary>
internal static class PixelReport
{
    static readonly JsonSerializerOptions Json = new() { IncludeFields = true, WriteIndented = true };
    public const string Limits = "Opaque character geometry before texture discard. A texture may have holes. " +
        "Transparent clothing and transparent hair passes can be missing. Scenery does not occlude these surfaces.";

    public static (int X, int Y)[] Parse(string[] words, int width, int height)
    {
        if (words.Length == 0 || words.Length % 2 != 0)
            throw new ArgumentException("Give --what X Y [X Y] ... in whole pixels, counting from the upper left.");
        var pixels = new (int, int)[words.Length / 2];
        for (int i = 0; i < words.Length; i += 2)
        {
            if (!int.TryParse(words[i], out int x) || !int.TryParse(words[i + 1], out int y) ||
                (uint)x >= width || (uint)y >= height)
                throw new ArgumentException($"--what {words[i]} {words[i + 1]} is outside the {width} × {height} picture. Use 0–{width - 1}, 0–{height - 1}.");
            pixels[i / 2] = (x, y);
        }
        return pixels;
    }

    public static void SaveDraws(string path, FitMap.Piece[] pieces, DrawNames names)
    {
        var draws = pieces.Select((piece, i) => new
        {
            Draw = i, Kind = piece.Kind.ToString(), Triangles = piece.Vertices.Length / 3,
            names[i].Name, names[i].Model, names[i].Mesh, names[i].Material
        });
        File.WriteAllText(path, JsonSerializer.Serialize(new { Draws = draws, names.Notes }, Json));
    }

    static string Label(DrawNames.Info part)
    {
        string region = part.Region is { Length: > 0 } r ? ", " + r.Replace('-', ' ') : "";
        string id = part.Piece ?? part.Mesh ?? "";
        string material = "";
        if (part.Material is { Length: > 0 } m)
        {
            string name = DrawnParts.MaterialName(m);
            if (part.Name is "shorts" or "underwear" && part.Mesh is { } mesh)
            {
                string slot = mesh.Split('.')[0];
                if (m.EndsWith($"_{slot}_{name}.mtrl")) name = $"{slot}_{name}";
            }
            material = $" ({name})";
        }
        string who = part.Name switch { "outfit" => "", "shorts" or "underwear" => "the game's " + part.Name + region, _ => part.Name + region };
        return string.Join(", ", new[] { who, id }.Where(s => s != "")) + material;
    }

    public static void Save(string file, string picture, int width, int height, FitMap.Piece[] pieces,
        DrawNames names, (int X, int Y)[] requests, string[] hidden, string[] choices, TextWriter output)
    {
        if (hidden.Length != 0 || choices.Length != 0)
            output.WriteLine($"{picture}   " + string.Join("   ", new[] {
                hidden.Length > 0 ? "hidden or left out: " + string.Join(", ", hidden.Take(8)) +
                    (hidden.Length > 8 ? $" and {hidden.Length - 8} more in JSON" : "") : "",
                choices.Length > 0 ? "options: " + string.Join(", ", choices) : ""
            }.Where(s => s != "")));
        var pixels = new List<object>();
        bool holes = false;
        foreach (var (x, y) in requests)
        {
            output.WriteLine($"{picture}   at {x}, {y}");
            var stack = FitMap.Stack(width, height, pieces, x, y, names);
            var surfaces = new List<object>();
            int shown = Array.FindIndex(stack, h => !h.Culled);
            if (stack.Length == 0) output.WriteLine("      nothing of the character here, only the background");
            else if (shown < 0) output.WriteLine("      the game hides every surface here");
            foreach (var hit in stack)
            {
                var (draw, triangle) = (hit.Pixel.Draw, hit.Pixel.Triangle);
                var part = names.At(draw, triangle);
                float behind = hit.DistanceMm - stack[0].DistanceMm;
                string depth = surfaces.Count > 0 ? $"+{behind:F1} mm" : hit.Culled ? "nearest" : "front";
                string side = hit.Front ? "front" : "back";
                if (hit.Culled) side += ", which the game hides";
                else if (shown > 0 && surfaces.Count == shown) side += ", first side shown";
                holes |= part.AlphaTest == true;
                output.WriteLine($"      {depth,-12}{Label(part),-44}  {side}");
                surfaces.Add(new
                {
                    hit.DistanceMm, BehindMm = behind, Kind = pieces[draw].Kind.ToString(), part.Name, part.Region,
                    part.Piece, part.Mesh, part.Material, part.Model, Draw = draw, Triangle = triangle,
                    hit.PositionMm, RestMm = hit.BindMm, hit.Front, hit.Culled, part.AlphaTest
                });
            }
            pixels.Add(new { X = x, Y = y, Surfaces = surfaces });
        }
        // Nearly every material declares a threshold, so the mark on each row said nothing.
        if (holes) output.WriteLine("      A texture can have holes, and this list doesn't know them. If something behind shows in Real, there is one.");
        File.WriteAllText(file, JsonSerializer.Serialize(new
        {
            Width = width, Height = height, Limits = Limits + " Culled marks sides the game hides, even if they are nearest.",
            Units = "Millimetres. Depth along the camera axis from clip W. BehindMm starts at the nearest surface, including culled sides. " +
                "Position relative to camera, rest in model space. " +
                "Pixels from the upper left. Draw and triangle count from zero. Missing positions and unknown alpha tests are null.",
            Hidden = hidden, Options = choices, names.Notes, Pixels = pixels
        }, Json));
    }
}
