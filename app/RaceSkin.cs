using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace AetherFrame;

/// <summary>Skin materials picked by the wearer, even when the equipment model is shared.</summary>
internal static class RaceSkin
{
    static readonly Dictionary<string, bool> Bare = [];

    // Read the name block only. In particular, a dress can carry its own skin even
    // when the bare models in a stock benchmark use the game's ordinary material.
    static bool UsesBibo(Stream model)
    {
        using var reader = new BinaryReader(model);
        model.Position = 12;
        int names = 68 + reader.ReadUInt16() * 136 + 8;
        model.Position = names - 4;
        int length = reader.ReadInt32();
        if (length < 0 || length > model.Length - names) throw new InvalidDataException("Invalid body model name table.");
        return Regex.IsMatch(Encoding.Latin1.GetString(reader.ReadBytes(length)),
            @"/mt_c\d{4}b\d{4}_bibo\.mtrl", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    }

    static byte[]? Baked(string path)
    {
        try { return MeshVisibility.Benchmark.Value.GetFile(path)?.Data; }
        catch (FileNotFoundException) { return null; }
    }

    static bool UsesBibo(Dictionary<string, string> files, string model)
    {
        if (files.TryGetValue(model, out string? disk)) return UsesBibo(File.OpenRead(disk));
        if (Bare.TryGetValue(model, out bool cached)) return cached;
        byte[]? bytes = Baked(model);
        return Bare[model] = bytes != null && UsesBibo(new MemoryStream(bytes, writable: false));
    }

    public static void Apply(Dictionary<string, string> files, string[] models, int wearer, byte clan)
    {
        // Outfit overrides and the installed benchmark/body files are already in files.
        // A stock fit must not depend on a Bibo+ installation.
        if (!models.Skip(1).Take(4).Any(path => UsesBibo(files, path))) return;
        int skin = wearer switch
        {
            201 or 601 or 801 => 201,
            401 or 1401 or 1801 => wearer,
            _ => throw new InvalidDataException($"No Bibo+ skin route for c{wearer:d4}.")
        };
        int body = wearer == 1401 && clan == 12 ? 101 : 1;
        string prefix = $"chara/human/c{skin:d4}/obj/body/b{body:d4}/material/v0001/mt_c{skin:d4}b{body:d4}";
        string path = prefix + "_bibo.mtrl";
        byte[] material = files.TryGetValue(path, out string? supplied) ? File.ReadAllBytes(supplied) : Baked(path) ?? throw Missing(path);
        foreach (Match map in Regex.Matches(Encoding.Latin1.GetString(material), @"chara/[\w./-]+\.tex"))
        {
            string texture = map.Value.ToLowerInvariant();
            if (files.ContainsKey(texture) || MeshVisibility.Benchmark.Value.FileExists(texture)) continue;
            files[texture] = Wardrobe.Vanilla(texture) ?? throw Missing(texture);
        }
    }

    static InvalidDataException Missing(string path) => new(
        $"Missing skin asset {path}. Install the Bibo+ base package for this clan or provide its skin with the outfit.");

}
