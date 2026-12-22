using System.Text.RegularExpressions;
using System.Windows.Media;
using Lumina.Data;
using Lumina.Excel;

namespace AetherFrame;

/// <summary>One menu of the game's character creator. Field is the value it sets: the appearance byte, except 9 = both eyes (bytes 9 and 15), 15 = iris size (byte 16, top bit), 0 = voice.</summary>
public record CharaMenu(string Name, int Field, int Type, int Count, int Default, uint[] Params);

/// <summary>A hairstyle or a face paint: the value to write, its icon, and whether the creator offers it or an item unlocks it.</summary>
public record CharaChoice(int Value, uint Icon, bool Creation, string Item)
{
    /// <summary>The name of the item that unlocks it, without "Modern Aesthetics -", or its number.</summary>
    public string Name => Item == "" ? $"Hairstyle {Value}" : Regex.Replace(Item, @"^[^:]*?(\s[-\u2013\u2014]\s|\s?:\s)", "");
    /// <summary>Its name with its number.</summary>
    public string Label => Item == "" ? Name : $"{Name} ({Value})";
    public string Hint => Item == "" ? (Creation ? $"Hairstyle {Value}, offered when creating a character" : $"Hairstyle {Value}") : $"{Item}, hairstyle {Value}";
    public ImageSource? Picture => GameFiles.Icon((int)Icon);
}

/// <summary>
/// The game's character creator for a female Miqo'te of either clan, read from the installed game: the benchmark lacks the
/// list of hairstyles and has only some of them. Sheets are read by column number, in the order of their headers.
/// </summary>
static class CharaMake
{
    public const int Seekers = 7, Keepers = 8;
    public const int List = 0, Icons = 1, Colours = 2, EyeColours = 3, Toggles = 4, Slider = 5;

    static uint RowOf(int tribe, int sex = 1) => (uint)((tribe - 1) * 2 + sex);

    /// <summary>
    /// Columns of the menus. CharaMakeType has 28 menus, HairMakeType 9, and each field of a menu is stored for all the menus
    /// in turn. A menu holds 106 values in the game and 100 in the benchmark, so the column count says how many.
    /// </summary>
    readonly record struct Columns(int Menus, int Params, bool Voices)
    {
        public static Columns Of(ExcelSheet<RawRow> sheet, int menus, bool voices) => new(menus, (sheet.Columns.Count - 3 - 56 - (voices ? 12 + 21 : 0)) / menus - 17, voices);
        public int Menu(int m) => 3 + m;                                  // title, a Lobby row
        public int Default(int m) => 3 + Menus + m;                       // a place in the list, a colour or a slider's value
        public int Type(int m) => 3 + 2 * Menus + m;
        public int Count(int m) => 3 + 3 * Menus + m;
        public int Field(int m) => 3 + 6 * Menus + m;
        public int Param(int m, int i) => 3 + 7 * Menus + i * Menus + m;  // an icon, a CharaMakeCustomize row or a Lobby row
        public int Feature(int face, int bit) => 3 + (17 + Params) * Menus + (Voices ? 12 : 0) + bit * 8 + face;
    }

    static ExcelSheet<RawRow> Sheet(string name) => GameFiles.Game.Excel.GetSheet<RawRow>(null, name);
    static uint[] Params(RawRow row, Columns c, int m) => [.. Enumerable.Range(0, Math.Min((int)row.ReadUInt8Column(c.Count(m)), c.Params)).Select(i => row.ReadUInt32Column(c.Param(m, i)))];
    static int MenuFor(RawRow row, Columns c, int field)
    {
        for (int m = 0; m < c.Menus; m++)
            if (row.ReadUInt32Column(c.Menu(m)) != 0 && row.ReadUInt32Column(c.Field(m)) == field) return m;
        return -1;
    }

    /// <summary>A line of the creator's text, such as a menu's title.</summary>
    public static string Text(uint row) => GameFiles.Game.Excel.GetSheet<RawRow>(GameFiles.Names, "Lobby").TryGetRow(row, out var text) ? text.ReadStringColumn(3).ExtractText() : "";

    /// <summary>All the creator's menus for the clan, in its order.</summary>
    public static List<CharaMenu> Menus(int tribe, int sex = 1)
    {
        var sheet = Sheet("CharaMakeType");
        var c = Columns.Of(sheet, 28, true);
        var row = sheet.GetRow(RowOf(tribe, sex));
        List<CharaMenu> menus = [];
        for (int m = 0; m < c.Menus; m++)
            if (row.ReadUInt32Column(c.Menu(m)) is > 0 and var title)
                menus.Add(new(Text(title), (int)row.ReadUInt32Column(c.Field(m)), row.ReadUInt8Column(c.Type(m)), row.ReadUInt8Column(c.Count(m)), row.ReadUInt8Column(c.Default(m)), Params(row, c, m)));
        return menus;
    }

    /// <summary>
    /// Every hairstyle (field 6) or face paint (field 24) the clan can wear in the game, in the game's order: what the creator offers,
    /// then what items unlock. HairMakeType has them all, CharaMakeType only the creator's.
    /// </summary>
    public static List<CharaChoice> Choices(int tribe, int field, int sex = 1)
    {
        var hair = Sheet("HairMakeType");
        var make = Sheet("CharaMakeType");
        var customize = Sheet("CharaMakeCustomize");
        var items = GameFiles.Game.Excel.GetSheet<RawRow>(GameFiles.Names, "Item");
        Columns ch = Columns.Of(hair, 9, false), cm = Columns.Of(make, 28, true);
        RawRow hrow = hair.GetRow(RowOf(tribe, sex)), mrow = make.GetRow(RowOf(tribe, sex));
        var creation = Params(mrow, cm, MenuFor(mrow, cm, field)).ToHashSet();
        List<CharaChoice> list = [];
        foreach (uint id in Params(hrow, ch, MenuFor(hrow, ch, field)))
        {
            if (id == uint.MaxValue || !customize.TryGetRow(id, out var x)) continue;
            // CharaMakeCustomize: 0 the value, 1 icon, 3 bought, 5 the item that unlocks it
            uint item = x.ReadUInt32Column(5);
            string name = item > 0 && items.TryGetRow(item, out var it) ? it.ReadStringColumn(9).ExtractText() : "";
            list.Add(new(x.ReadUInt8Column(0), x.ReadUInt32Column(1), creation.Contains(id), name));
        }
        return [.. list.Where(c => c.Creation), .. list.Where(c => !c.Creation)];
    }

    /// <summary>Icons of the 7 facial-feature toggles (byte 12, bits 0 to 6) for faces 1 to 4: [face - 1, bit].</summary>
    /// <remarks>Bits 0 to 4 are facial features. Bits 5 and 6 are tattoos for the Seekers, ear clasps for the Keepers.</remarks>
    public static uint[,] FeatureIcons(int tribe)
    {
        var sheet = Sheet("CharaMakeType");
        var c = Columns.Of(sheet, 28, true);
        var row = sheet.GetRow(RowOf(tribe));
        var icons = new uint[4, 7];
        for (int face = 0; face < 4; face++)
            for (int bit = 0; bit < 7; bit++) icons[face, bit] = (uint)row.ReadInt32Column(c.Feature(face, bit));
        return icons;
    }

    public enum Palette { Skin, Hair, Highlights, Eyes, Features, LipsDark, LipsLight, FacePaintDark, FacePaintLight }

    /// <summary>
    /// The colours (0xRRGGBB) an appearance byte picks from, in chara/xls/charamake/human.cmp: entries of 4 bytes, R, G, B, A.
    /// Two blocks of shared colours (as drawn, then as the creator shows them), then blocks of 1280 for each clan and sex
    /// (skin, hair, skin as shown, hair as shown). A shared block has 2304 entries in the game and 1280 in the benchmark,
    /// with the same colours. Light lips and face paint are the values from 128.
    /// </summary>
    public static uint[] Colors(Palette palette, int tribe)
    {
        byte[] cmp = GameFiles.Read("chara/xls/charamake/human.cmp")!;
        int block = ((cmp.Length - 8 * 10 * 56) / 4 - 32 * 1280) / 2;
        int clan = 2 * block + ((tribe - 1) * 2 + 1) * 1280;
        var (start, count) = palette switch
        {
            Palette.Skin => (clan + 768, 192),
            Palette.Hair => (clan + 1024, 192),
            Palette.Eyes => (block + 0, 192),
            Palette.Highlights => (block + 256, 192),
            Palette.Features => (block + 768, 192),
            Palette.LipsDark => (512, 96),          // as drawn, as Glamourer shows them: the creator's block has other alphas
            Palette.FacePaintDark => (640, 96),
            Palette.LipsLight => (1024, 96),
            _ => (1152, 96),
        };
        return [.. Enumerable.Range(start, count).Select(i => (uint)(cmp[4 * i] << 16 | cmp[4 * i + 1] << 8 | cmp[4 * i + 2]))];
    }

    /// <summary>The voices of the creator's menu, in its order.</summary>
    public static int[] Voices(int tribe)
    {
        var sheet = Sheet("CharaMakeType");
        var c = Columns.Of(sheet, 28, true);
        var row = sheet.GetRow(RowOf(tribe));
        return [.. Enumerable.Range(0, 12).Select(v => (int)row.ReadUInt8Column(3 + (17 + c.Params) * c.Menus + v))];
    }
}
