using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace AetherFrame;

/// <summary>Skin materials picked by the wearer, even when the equipment model is shared.</summary>
public static class RaceSkin
{
    /// <summary>Where files are that no outfit brings: in the benchmark copy, or in the installed game.</summary>
    /// <param name="Read">A small file of the benchmark copy.</param>
    /// <param name="Game">Where a file of the installed game was put on the disk.</param>
    public sealed record Stock(Func<string, byte[]?> Read, Func<string, bool> Has, Func<string, string?> Game)
    {
        internal readonly Dictionary<string, string[]> Skins = [];      // of the benchmark's own models
    }

    static readonly Stock Installed = new(Baked, path => MeshVisibility.Benchmark.Value.FileExists(path), path => Wardrobe.Vanilla(path));

    internal static byte[]? Baked(string path)
    {
        try { return MeshVisibility.Benchmark.Value.GetFile(path)?.Data; }
        catch (FileNotFoundException) { return null; }
    }

    /// <summary>
    /// The skins in a model that aren't the game's own, by the end of their names, as in "bibo". The game's is "a": no gear of the
    /// game has another. A dress can carry its own skin even when the bare models in a stock benchmark use the ordinary one.
    /// </summary>
    static string[] Skins(Stream model)
    {
        using var reader = new BinaryReader(model);
        if (model.Length < 68) return [];
        model.Position = 12;
        int names = 68 + reader.ReadUInt16() * 136 + 8;
        if (names > model.Length) return [];
        model.Position = names - 4;
        int length = reader.ReadInt32();
        if (length < 0 || length > model.Length - names) return [];
        return [.. Regex.Matches(Encoding.Latin1.GetString(reader.ReadBytes(length)), @"/mt_c\d{4}b\d{4}_([\w.-]+)\.mtrl", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)
            .Select(m => m.Groups[1].Value.ToLowerInvariant()).Where(name => name != "a").Distinct()];
    }

    static string[] Skins(Dictionary<string, string> files, string model, Stock stock)
    {
        if (files.TryGetValue(model, out string? disk)) return Skins(File.OpenRead(disk));
        if (stock.Skins.TryGetValue(model, out var known)) return known;
        return stock.Skins[model] = stock.Read(model) is { } bytes ? Skins(new MemoryStream(bytes, writable: false)) : [];
    }

    /// <summary>A model with a skin that is nowhere.</summary>
    /// <param name="File">The texture that is nowhere, when the skin itself is there.</param>
    public readonly record struct Lack(string Model, string Skin, string File = "");

    /// <summary>
    /// Adds what the skin in the clothes needs on this character. Returns the models with a skin that is nowhere. The engine leaves
    /// such a model out, with the cloth, also when only a texture of the skin is missing.
    /// </summary>
    /// <param name="files">The outfits' files, and those of the installed body.</param>
    public static List<Lack> Apply(Dictionary<string, string> files, string[] models, int wearer, byte clan, Stock? stock = null)
    {
        stock ??= Installed;
        // A stock fit must not depend on a Bibo+ installation.
        var shown = models.Distinct().SelectMany(model => Skins(files, model, stock).Select(skin => (Model: model, Skin: skin))).ToList();
        if (shown.Count == 0) return [];
        int race = wearer switch
        {
            201 or 601 or 801 => 201,
            401 or 1001 => 401,
            1401 or 1601 or 1801 => wearer,
            _ => throw new InvalidDataException($"No skin route for c{wearer:d4}.")
        };
        int body = wearer == 1401 && clan == 12 ? 101 : 1;
        string prefix = $"chara/human/c{race:d4}/obj/body/b{body:d4}/material/v0001/mt_c{race:d4}b{body:d4}_";

        // What is nowhere: "" for the skin itself, a texture of it, or nothing.
        string? Add(string skin)
        {
            string path = prefix + skin + ".mtrl";
            byte[]? material = files.TryGetValue(path, out string? supplied) ? File.ReadAllBytes(supplied) : stock.Read(path);
            if (material == null) return "";
            string? missing = null;
            foreach (Match map in Regex.Matches(Encoding.Latin1.GetString(material), @"chara/[\w./-]+\.tex"))
            {
                string texture = map.Value.ToLowerInvariant();
                if (files.ContainsKey(texture) || stock.Has(texture)) continue;
                string? found = stock.Game(texture);
                if (found == null) missing ??= texture; else files[texture] = found;
            }
            return missing;
        }

        var missing = shown.Select(s => s.Skin).Distinct().ToDictionary(skin => skin, Add);
        return [.. shown.Where(s => missing[s.Skin] != null).Select(s => new Lack(s.Model, s.Skin, missing[s.Skin]!))];
    }

}
