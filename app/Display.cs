using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;

namespace AetherFrame;

public enum Display { Real, Parts, Grey, Mirror, Clipping, Clearance, Sections, Layers, Bend, Backs, Cloth, Gaps }
public enum Hair { Game, Natural, Glossy, Washed, WashedShiny, WashedMatte }

/// <summary>How the character's skin looks. The numbers behind each, but for the game's own, are in engine/skin.cpp.</summary>
public enum Skin { Game, Glowing, Matte, Natural, Smooth }

/// <summary>Swaps the outfits' materials for plain ones that make faults easier to see. The packages stay as they are.</summary>
static class Displays
{
    const string Folder = "chara/aetherframe/";

    public static void Apply(Display display, Dictionary<string, string> files)
    {
        if (display is not (Display.Parts or Display.Grey or Display.Mirror)) return;       // the others are measured on the real clothes
        files[Folder + "flat_n.tex"] = Wardrobe.Keep(Texture(1, _ => (128, 128, 255)), "flat_n.tex");
        files[Folder + "white_m.tex"] = Wardrobe.Keep(Texture(1, _ => (255, 255, 255)), "white_m.tex");
        // each texel picks one colour row: red chooses the pair, green the first or second of it
        files[Folder + "rows_id.tex"] = Wardrobe.Keep(Texture(32, i => (i / 2 * 17, i % 2 == 0 ? 255 : 0, 0)), "rows_id.tex");

        foreach (string path in files.Keys.Where(k => Regex.IsMatch(k, @"^chara/(equipment|accessory)/.*\.mtrl$")).ToList())
        {
            string text = Encoding.Latin1.GetString(File.ReadAllBytes(files[path]));
            if (!text.Contains("\0character")) continue;        // skin stays skin
            string normal = Regex.Match(text, @"[\w/.-]+_n(orm)?\.tex").Value;
            files[path] = Wardrobe.Keep(Material(display, normal == "" ? Folder + "flat_n.tex" : normal), path);
        }
        int large = 0, small = 0;
        if (display == Display.Parts)
            foreach (string path in files.Keys.Where(k => Regex.IsMatch(k, @"^chara/(equipment|accessory)/.*\.mdl$")).ToList())
                files[path] = Wardrobe.Keep(Mark(File.ReadAllBytes(files[path]), ref large, ref small), path);
    }

    /// <summary>Colours that differ from each other and from skin. Large pieces take them as they are, small ones paler.</summary>
    static readonly int[] Colors = [0x2F6BFF, 0xFFD800, 0x14A03C, 0xF02BD0, 0x28E0F0, 0x7A2BE0, 0xA8F000, 0xE01020, 0x14207A, 0x0E7A70, 0xF4F4F4, 0x7A1030, 0x50FFA0, 0x9A8200, 0x303030, 0x9090FF];

    static (float R, float G, float B) ColorOf(int row)
    {
        float Channel(int shift) => (Colors[row % 16] >> shift & 255) / 255f is var c && row < 16 ? c : c * 0.6f + 0.4f;
        return (Channel(16), Channel(8), Channel(0));
    }

    /// <summary>Points each piece's texture position at its own colour row.</summary>
    static byte[] Mark(byte[] model, ref int large, ref int small)
    {
        int U16(int at) => BitConverter.ToUInt16(model, at);
        int I32(int at) => BitConverter.ToInt32(model, at);
        int declarations = 68, names = declarations + U16(12) * 136 + 8, header = names + I32(names - 4);
        int lods = header + 56 + U16(header + 24) * 32, meshes = lods + 180 + ((model[header + 27] & 16) != 0 ? 120 : 0);
        int attributes = meshes + U16(header + 4) * 36, submeshes = attributes + U16(header + 6) * 4 + model[header + 26] * 20;
        // knees, shins and such are cut out only to hide them under other gear; "atr_dv_a" and the like are pieces of their own
        int zones = Enumerable.Range(0, U16(header + 6)).Where(i => model[names + I32(attributes + i * 4) + 5] != 'v').Sum(i => 1 << i);

        for (int lod = 0; lod < model[64]; lod++)
        {
            int start = U16(lods + lod * 60), vertices = I32(16 + lod * 4), indices = I32(28 + lod * 4);
            for (int mesh = meshes + start * 36, end = mesh + U16(lods + lod * 60 + 2) * 36; mesh < end; mesh += 36)
            {
                int uv = declarations + (mesh - meshes) / 36 * 136;
                while (model[uv] != 255 && (model[uv + 3] != 4 || model[uv + 4] != 0)) uv += 8;
                if (model[uv] == 255) continue;
                int stride = model[mesh + 32 + model[uv]], at = vertices + I32(mesh + 20 + model[uv] * 4) + model[uv + 1];
                for (int s = 0, row = 0; s < U16(mesh + 12); s++)
                {
                    int sub = submeshes + (U16(mesh + 10) + s) * 16;
                    if (s == 0 || (I32(sub + 8) & zones) == 0) row = I32(sub + 4) > 9000 ? large++ % 16 : 16 + small++ % 16;
                    float x = (row + 0.5f) / 32;
                    for (int i = I32(sub), last = i + I32(sub + 4); i < last; i++)
                    {
                        var to = model.AsSpan(at + stride * U16(indices + i * 2));
                        if (model[uv + 2] is 13 or 14) { BitConverter.TryWriteBytes(to, (Half)x); BitConverter.TryWriteBytes(to[2..], (Half)0.5f); }
                        else { BitConverter.TryWriteBytes(to, x); BitConverter.TryWriteBytes(to[4..], 0.5f); }
                    }
                }
            }
        }
        return model;
    }

    static byte[] Texture(int width, Func<int, (int R, int G, int B)> color)
    {
        var file = new BinaryWriter(new MemoryStream());
        foreach (int x in new[] { 0x800000, 0x1450, width | 4 << 16, 1 | 1 << 16, 0, 0, 0, 80 }) file.Write(x);
        file.Write(new byte[48]);
        for (int i = 0; i < width * 4; i++)
        {
            var (r, g, b) = color(i % width);
            file.Write((byte)b); file.Write((byte)g); file.Write((byte)r); file.Write((byte)255);
        }
        return ((MemoryStream)file.BaseStream).ToArray();
    }

    static byte[] Material(Display display, string normal)
    {
        string[] textures = [display == Display.Parts ? Folder + "flat_n.tex" : normal, Folder + "white_m.tex", Folder + "rows_id.tex"];
        string[] names = [.. textures, "map1", "map2", "colorSet1", "character.shpk"];
        string text = string.Concat(names.Select(n => n + '\0'));
        text = text.PadRight((text.Length + 3) / 4 * 4, '\0');
        int Offset(int name) => names.Take(name).Sum(n => n.Length + 1);

        var rows = new Half[32 * 32];
        for (int i = 0; i < 32; i++)
        {
            var (r, g, b) = display switch { Display.Parts => ColorOf(i), Display.Grey => (0.6f, 0.6f, 0.6f), _ => (0.95f, 0.95f, 0.95f) };
            (r, g, b) = (r * r, g * g, b * b);
            float glow = display == Display.Parts ? 0.08f : 0, rough = display == Display.Mirror ? 0.01f : 0.7f, metal = display == Display.Mirror ? 1 : 0;
            float[] row = [r, g, b, 1, 1, 1, 1, 0, r * glow, g * glow, b * glow, 1, 0, 0, 5, 0, rough, 0, metal, 0, 0, 0, 0, 0, 0, 0.0078f, 0, 0, 16, 0, 0, 16];
            for (int k = 0; k < 32; k++) rows[i * 32 + k] = (Half)row[k];
        }
        var file = new BinaryWriter(new MemoryStream());
        void Words(params int[] words) { foreach (int w in words) file.Write((ushort)w); }
        void Longs(params uint[] longs) { foreach (uint l in longs) file.Write(l); }
        Longs(0x01030000);
        Words(0, 2048, text.Length, Offset(6));
        file.Write([3, 2, 1, 4]);
        Words(Offset(0), 0, Offset(1), 0, Offset(2), 0, Offset(3), 0, Offset(4), 1, Offset(5), 0);
        file.Write(Encoding.Latin1.GetBytes(text));
        Longs(0x534);                       // 32 colour rows, no dyes
        file.Write(MemoryMarshal.AsBytes(rows.AsSpan()));
        Words(8, 2, 2, 3);
        Longs(0xC, 0xF52CCF05, 0xA7D2FF60, 0xD2777173, 0xF35F5131);
        Longs(0x29AC0223, 0x40000, 0xB5545FBB, 0x40004);       // how solid a texel must be, how strong the relief is
        Longs(0x0C5EC1F1, 0xF8355, 0, 0x8A4E82B6, 0xF8015, 1, 0x565F8FD8, 0xF8355, 2);
        file.Write(0.5f); file.Write(display == Display.Mirror ? 1f : 0f);
        file.Seek(4, SeekOrigin.Begin);
        file.Write((ushort)file.BaseStream.Length);
        return ((MemoryStream)file.BaseStream).ToArray();
    }
}
