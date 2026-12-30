using System.Buffers.Binary;
using System.IO;
using System.Numerics;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Lumina;
using Lumina.Data;
using Lumina.Data.Files;
using Lumina.Data.Structs.Excel;
using Lumina.Excel;

namespace AetherFrame;

/// <summary>Reads the installed game's data files. The game itself is never started or changed.</summary>
static class GameFiles
{
    public static string Folder { get; private set; } = "";
    public static bool UseFolder(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return false;
        foreach (string folder in new[] { path, Path.Combine(path, "sqpack"), Path.Combine(path, "game", "sqpack") })
            if (File.Exists(Path.Combine(folder, "ffxiv", "0a0000.win32.index")))
            {
                Folder = Path.GetFullPath(folder);
                return true;
            }
        return false;
    }

    static readonly Lazy<GameData> Data = new(() => new GameData(Folder));
    public static GameData Game => Data.Value;
    static readonly Dictionary<string, byte[]?> Cache = [];
    /// <summary>The language of the gear's and the dyes' names.</summary>
    public static Language Names = Language.English;

    public static byte[]? Read(string path) => Cache.TryGetValue(path, out var bytes) ? bytes : Cache[path] = ReadOnce(path);

    /// <summary>For large files, which shouldn't stay in memory.</summary>
    public static byte[]? ReadOnce(string path)
    {
        try { return Data.Value.GetFile(path)?.Data; } catch (FileNotFoundException) { return null; }
    }

    /// <summary>The part each kind of item is worn on, from the game's EquipSlotCategory. Some cover others too, such as robes.</summary>
    static readonly int[] PartOf = [-1, -1, -1, 0, 1, 2, -1, 3, 4, 5, 6, 7, 8, -1, -1, 1, 1, -1, 3, 1, 1, 1, 1, 1, -1];

    /// <summary>All that a female Miqo'te can wear.</summary>
    public static IEnumerable<Gear> Gear()
    {
        foreach (var item in Data.Value.Excel.GetSheet<RawRow>(Names, "Item"))
            if (PartOf[item.ReadUInt8Column(17)] is >= 0 and var part && item.ReadUInt8Column(42) is 1 or 3 or 11 && item.ReadStringColumn(9) is { IsEmpty: false } name && item.ReadUInt64Column(47) is > 0 and var model)
                yield return new(name.ExtractText(), (int)item.RowId, part, (int)(model & 0xFFFF), (int)(model >> 16 & 0xFF), item.ReadUInt8Column(28), item.ReadUInt16Column(10));
    }

    public static BitmapSource? Icon(int id)
    {
        if (id == 0 || Data.Value.GetFile<TexFile>($"ui/icon/{id / 1000 * 1000:d6}/{id:d6}_hr1.tex") is not { } icon) return null;
        return BitmapSource.Create(icon.Header.Width, icon.Header.Height, 96, 96, PixelFormats.Bgra32, null, icon.ImageData, icon.Header.Width * 4);
    }

    public static readonly string[] DyeTables = ["chara/base_material/stainingtemplate.stm", "chara/base_material/stainingtemplate_gud.stm"];

    /// <summary>The dyes' names and colours, in the game's order. The benchmark has room for 127.</summary>
    public static IEnumerable<(string Name, int Id, uint Color)> Dyes()
    {
        var sheet = Data.Value.Excel.GetSheet<RawRow>(Names, "Stain");
        int name = sheet.Columns.ToList().FindIndex(c => c.Type == ExcelColumnDataType.String);
        return sheet.Where(r => r.RowId is > 0 and < 128 && !r.ReadStringColumn(name).IsEmpty)
            .OrderBy(r => r.ReadUInt8Column(1)).ThenBy(r => r.ReadUInt8Column(2))
            .Select(r => (r.ReadStringColumn(name).ExtractText().Trim(), (int)r.RowId, r.ReadUInt32Column(0)));
    }

    /// <summary>
    /// How each dye changes a material, rewritten for the benchmark. A table holds templates of several lists: the
    /// values used, then a byte per dye that picks one. The game has 254 dye numbers and 4-byte positions, the benchmark 128 and 2-byte ones.
    /// </summary>
    public static byte[] DyeTable(string path)
    {
        byte[] table = Read(path)!;
        int templates = table[4], lists = table[3] == 1 ? 5 : 12;
        MemoryStream keys = new(), places = new(), contents = new();
        void Add(MemoryStream to, int value) => to.Write(BitConverter.GetBytes((ushort)value));
        for (int t = 0; t < templates; t++)
        {
            Add(keys, BitConverter.ToInt32(table, 8 + 4 * t));
            Add(places, (int)contents.Length / 2);
            int from = 8 + 8 * templates + 2 * BitConverter.ToInt32(table, 8 + 4 * (templates + t)), start = 0, end = 0;
            MemoryStream values = new();
            for (int i = 0; i < lists; i++, start = end)
            {
                end = 2 * BitConverter.ToUInt16(table, from + 2 * i);
                if (end > start) values.Write(table, from + 2 * lists + start, end - start - 126);
                Add(contents, (int)values.Length / 2);
            }
            values.WriteTo(contents);
        }
        return [.. table[..2], (byte)(lists == 5 ? 1 : 0), .. table[3..8], .. keys.ToArray(), .. places.ToArray(), .. contents.ToArray()];
    }
}

/// <summary>The game's gear tables, with a package's edits applied on top.</summary>
static class GearTables
{
    public static readonly string[] Parts = ["met", "top", "glv", "dwn", "sho", "ear", "nek", "wrs", "rir", "ril"];
    public static readonly string[] Names = ["Head", "Body", "Hands", "Legs", "Feet", "Earrings", "Necklace", "Bracelets", "Right ring", "Left ring"];

    /// <summary>The gear replaced by files: the models name it, and a texture-only package names it in its other files.</summary>
    public static List<(int Set, int Part)> Replaced(IEnumerable<string> paths)
    {
        foreach (string pattern in new[] { @"/model/c\d{4}[ea](\d{4})_([a-z]{3})\.mdl$", @"[ea](\d{4})_([a-z]{3})_" })
        {
            var found = paths.Select(p => Regex.Match(p, pattern)).Where(m => m.Success)
                .Select(m => (Set: int.Parse(m.Groups[1].Value), Part: Array.IndexOf(Parts, m.Groups[2].Value)))
                .Where(x => x.Part >= 0 && x.Set > 0).Distinct().ToList();
            if (found.Count > 0) return found;
        }
        return [];
    }

    static readonly string[] Slots = ["Head", "Body", "Hands", "Legs", "Feet", "Ears", "Neck", "Wrists", "RFinger", "LFinger"];
    static readonly string[] Races = ["Midlander", "Highlander", "Elezen", "Miqote", "Roegadyn", "Lalafell", "AuRa", "Hrothgar", "Viera"];
    // The equipment codes count Highlander separately. Check the wearer's own model last.
    public static int RaceCode(byte[] look)
    {
        int group = look[0] switch { 1 => look[4], 2 => 3, 3 => 6, 4 => 4, 5 => 5, _ => look[0] + 1 };
        return (group * 2 - 1 + look[1]) * 100 + 1;
    }

    static IEnumerable<int> RaceCodes(int wearer) =>
        (wearer / 100 % 2 == 0 ? new[] { 101, 201, wearer } : new[] { 101, wearer }).Distinct();

    static int U16(byte[] d, int at) => BinaryPrimitives.ReadUInt16LittleEndian(d.AsSpan(at));
    static ulong U64(byte[] d, int at) => BinaryPrimitives.ReadUInt64LittleEndian(d.AsSpan(at));

    /// <summary>A package's edits of one kind to a set. Packages write the set as a number or as text.</summary>
    static IEnumerable<(string Slot, JsonNode Edit)> Of(IEnumerable<JsonNode> edits, int set, string type) =>
        edits.Where(e => (string?)e["Type"] == type && e["Manipulation"]!["SetId"]?.ToString() == set.ToString()).Select(e => ((string)e["Manipulation"]!["Slot"]!, e["Manipulation"]!));

    /// <summary>What a set shows and hides of the other parts, from the game's equipmentparameter.</summary>
    static ulong Shows(int set, IEnumerable<JsonNode> edits)
    {
        ulong value = 0;
        byte[] eqp = GameFiles.Read("chara/xls/equipmentparameter/equipmentparameter.eqp")!;
        ulong blocks = U64(eqp, 0);
        if ((blocks >> set / 160 & 1) != 0)
            value = U64(eqp, 8 * (BitOperations.PopCount(blocks & (1ul << set / 160) - 1) * 160 + set % 160));
        foreach (var (slot, e) in Of(edits, set, "Eqp"))
            value = value & ~(slot switch { "Body" => 0xFFFFul, "Legs" => 0xFFul << 16, "Hands" => 0xFFul << 24, "Feet" => 0xFFul << 32, _ => 0xFFFFFFul << 40 }) | (ulong)e["Entry"]!;
        return value;
    }

    /// <summary>Whether a suit or trousers with feet of their own hide what is worn on the feet.</summary>
    internal static bool HidesFeet(ulong[] gear, IEnumerable<JsonNode> edits)
    {
        const ulong ShowLegs = 0x100, ShowFeet = 0x20ul << 16;
        int body = (int)(gear[1] & 0xFFFF), legs = (int)(gear[3] & 0xFFFF);
        int decides = body > 0 && (Shows(body, edits) & ShowLegs) == 0 ? body : legs;
        return decides > 0 && (Shows(decides, edits) & ShowFeet) == 0;
    }

    public static IEnumerable<string> Commands(bool accessory, int set, IEnumerable<JsonNode> edits, int wearer = 801, bool hideTail = false)
    {
        if (!accessory)
        {
            ulong value = Shows(set, edits);
            const ulong BodyShowTail = 0x2000;
            if (hideTail) value &= ~BodyShowTail;
            yield return $"eqp {set} {value:x}";
        }
        foreach (int race in RaceCodes(wearer)) yield return $"eqdp {race} {(accessory ? 0x8000 : 0) | set} {Models(accessory, set, race, edits):x}";
    }

    static int EditRace(string? race, string? gender) =>
        (2 * Array.IndexOf(Races, race) + (gender == "Female" ? 2 : 1)) * 100 + 1;

    /// <summary>Which pieces of a set have a model made for a race.</summary>
    static int Models(bool accessory, int set, int race, IEnumerable<JsonNode> edits)
    {
        byte[] eqdp = GameFiles.Read($"chara/xls/charadb/{(accessory ? "accessory" : "equipment")}deformerparameter/c{race:d4}.eqdp")!;
        int size = U16(eqdp, 2), count = U16(eqdp, 4);
        int block = set / size < count ? U16(eqdp, 6 + 2 * (set / size)) : 0xFFFF;
        int value = block == 0xFFFF ? 0 : U16(eqdp, 6 + 2 * count + 2 * (block + set % size));
        foreach (var (slot, e) in Of(edits, set, "Eqdp"))
        {
            int index = Array.IndexOf(Slots, slot);
            int code = EditRace((string?)e["Race"], (string?)e["Gender"]);
            if (code == race && index >= 5 == accessory) value = value & ~(3 << 2 * (index % 5)) | (int)e["Entry"]!;
        }
        return value;
    }

    /// <summary>The race of the worn model after the outfits' Eqdp edits.</summary>
    static int ModelRace(int part, int set, IEnumerable<JsonNode> edits, int wearer) =>
        RaceCodes(wearer).LastOrDefault(r => (Models(part >= 5, set, r, edits) >> 2 * (part % 5) & 2) != 0);

    /// <summary>The model she wears for a piece.</summary>
    public static string Model(int part, int set, IEnumerable<JsonNode> edits, int wearer = 801)
    {
        int race = ModelRace(part, set, edits, wearer);
        string name = $"{(part >= 5 ? 'a' : 'e')}{set:d4}";
        return $"chara/{(part >= 5 ? "accessory" : "equipment")}/{name}/model/c{race:d4}{name}_{Parts[part]}.mdl";
    }

    /// <summary>Which moving-bone skeleton a haircut, a hat or a top uses.</summary>
    public static int Skeleton(string table, int race, int set)
    {
        byte[] est = GameFiles.Read($"chara/xls/charadb/{table}.est")!;
        int count = BinaryPrimitives.ReadInt32LittleEndian(est);
        for (int i = 0; i < count; i++)
            if (U16(est, 4 + 4 * i) == set && U16(est, 6 + 4 * i) == race) return U16(est, 4 + 4 * count + 2 * i);
        return 0;
    }

    /// <summary>The last readable edit for the worn model, if it differs from the game's table.</summary>
    public static (int Outfit, int Entry, int Game)? SkeletonEdit(List<JsonNode>[] edits, int part, int wearer, int set)
    {
        // A later outfit can change which race's Est row applies to an earlier one.
        List<JsonNode> eqdp = [];
        Dictionary<int, (int Outfit, int Entry)> last = [];
        for (int i = 0; i < edits.Length; i++)
            foreach (var change in edits[i].OfType<JsonObject>())
            {
                try
                {
                    string? type = (string?)change["Type"];
                    if (type is not ("Est" or "Eqdp") || change["Manipulation"] is not JsonObject edit ||
                        !ushort.TryParse(edit["SetId"]?.ToString(), out var id) || id != set) continue;
                    string? slot = (string?)edit["Slot"], race = (string?)edit["Race"], gender = (string?)edit["Gender"];
                    if (type == "Eqdp")
                    {
                        if (edit["Entry"] is JsonValue mask && mask.TryGetValue<int>(out _)) eqdp.Add(change);
                    }
                    else if (slot == Slots[part] && gender is "Male" or "Female" && ushort.TryParse(edit["Entry"]?.ToString(), out var entry))
                        last[EditRace(race, gender)] = (i, entry);
                }
                // JsonNode can discover duplicate keys or an unreadable field only when it is read.
                catch (Exception e) when (e is ArgumentException or InvalidOperationException) { continue; }
            }
        if (last.Count == 0) return null;
        int model = ModelRace(part, set, eqdp, wearer);
        if (!last.TryGetValue(model, out var request)) return null;
        int game = Skeleton("extra_" + Parts[part], model, set);
        return request.Entry == game ? null : (request.Outfit, request.Entry, game);
    }

    /// <summary>The set's variant table with the package's edits.</summary>
    public static byte[]? Variants(byte[]? imc, bool accessory, int set, IEnumerable<JsonNode> edits)
    {
        if (imc == null) return null;
        imc = [.. imc];
        foreach (var e in edits)
        {
            var m = e["Manipulation"]!;
            int part = Array.IndexOf(Slots, (string?)m["EquipSlot"]);
            if ((string?)e["Type"] != "Imc" || (int?)m["PrimaryId"] != set || part < 0 || part >= 5 != accessory) continue;
            int variant = (int)m["Variant"]!, count = U16(imc, 0);
            if (variant > count)
            {
                var first = imc[4..34];
                imc = [.. imc, .. Enumerable.Repeat(first, variant - count).SelectMany(x => x)];
                BinaryPrimitives.WriteUInt16LittleEndian(imc, (ushort)variant);
            }
            var x = m["Entry"]!;
            int at = 4 + (variant * 5 + part % 5) * 6;
            imc[at] = (byte)(int)x["MaterialId"]!;
            imc[at + 1] = (byte)(int)x["DecalId"]!;
            BinaryPrimitives.WriteUInt16LittleEndian(imc.AsSpan(at + 2), (ushort)((int)x["AttributeMask"]! | (int)x["SoundId"]! << 10));
            imc[at + 4] = (byte)(int)x["VfxId"]!;
            imc[at + 5] = (byte)(int)x["MaterialAnimationId"]!;
        }
        return imc;
    }

    /// <summary>The first variant that shows one of the package's material folders.</summary>
    public static int VariantFor(byte[]? imc, int part, ICollection<int> folders)
    {
        if (imc == null || folders.Count == 0) return 1;
        for (int v = 1; v <= U16(imc, 0); v++)
            if (folders.Contains(imc[4 + (v * 5 + part % 5) * 6])) return v;
        return 1;
    }
}
