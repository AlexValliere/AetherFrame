using System.ComponentModel;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Windows.Media;

namespace AetherFrame;

/// <summary>A piece of the game's own gear.</summary>
public record Gear(string Name, int Id, int Part, int Set, int Variant, int Dyes, int Icon)
{
    public static readonly Gear Nothing = new("Nothing", 0, -1, 0, 0, 0, 0);
    public ImageSource? Picture => GameFiles.Icon(Icon);
}

/// <summary>A part of the body, and the game's own piece worn there.</summary>
public sealed class Slot : Dyeing, INotifyPropertyChanged
{
    public int Item { get; set; }
    [JsonIgnore] public int Part => Array.IndexOf(GearTables.Names, Piece);
    [JsonIgnore] public Gear Gear => Lists.Gear.GetValueOrDefault(Item, Gear.Nothing);
    [JsonIgnore] public override int Dyes => Gear.Dyes;
    /// <summary>The outfit that covers it.</summary>
    [JsonIgnore] public string? Under { get; private set; }
    [JsonIgnore] public string Place => Under == null ? Piece : $"{Piece}, under {Under}";

    public event PropertyChangedEventHandler? PropertyChanged;
    public void Show(string? under)
    {
        Under = under;
        PropertyChanged?.Invoke(this, new(""));
    }
}

/// <summary>A look to come back to: the character, the game's gear and the outfits with their options.</summary>
public sealed class Design
{
    public string Name { get; set; } = "";
    public string Look { get; set; } = "";
    public List<Slot> Gear { get; set; } = [];
    public List<Outfit> Outfits { get; set; } = [];

    /// <summary>For every part of the body.</summary>
    public static List<Slot> Slots(params Slot[] worn) => [.. GearTables.Names.Select(n => Array.Find(worn, s => s.Piece == n) ?? new() { Piece = n })];

    public Design Copy() => JsonSerializer.Deserialize<Design>(JsonSerializer.Serialize(this))!;
}
