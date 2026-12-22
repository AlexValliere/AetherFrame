namespace AetherFrame;

public record Scene(string Name, string Place);

static class Scenes
{
    /// <summary>Position, facing and level of each place.</summary>
    public static readonly Scene[] Places =
    [
        new("Studio", "0 0 0 0 ffxiv/zon_z1/chr/room/level/room"),
        new("Stripes", "0 0 0 0 ffxiv/zon_z1/chr/bars/level/room"),
        .. Shipped(
            new("Salon", "0 0 0 0 ffxiv/zon_z1/chr/sal3/level/sal3"),
            new("Lake", "0 0 0 0 ffxiv/zon_z1/chr/lake/level/lake")),
        new("Tuliyollal", "-33 0.02 4 -1.2 ex5/02_ykt_y6/twn/y6t1/level/y6t1"),
        new("New Gridania", "36.6 1.2 37.2 0.47 ffxiv/fst_f1/twn/f1t1/level/f1t1"),
        new("Urqopacha", "337.7 -159.4 -407 0.6 ex5/02_ykt_y6/fld/y6f1/level/y6f1"),
        new("Kozama'uka", "-169.5 6.23 -492.4 3.1 ex5/02_ykt_y6/fld/y6f2/level/y6f2"),
        new("Yak T'el", "-387.6 24.055 -429.8 1.5 ex5/02_ykt_y6/fld/y6f3/level/y6f3"),
        new("Dark ruins", "-108 11 119 0 ex5/02_ykt_y6/dun/y6d2/level/y6d2"),
        new("Meadow", "0 0 0 0 ffxiv/zon_z1/chr/z1c5/level/z1c5"),
        new("Forest", "0 0 0 0 ffxiv/zon_z1/chr/z1c2/level/z1c2"),
        new("Savanna", "0 0 0 0 ffxiv/zon_z1/chr/z1c3/level/z1c3"),
        new("Indoors", "0 -0.03 0 0 ffxiv/zon_z1/chr/z1c4/level/z1c4"),
        new("Starlight", "0 0 0 0 ffxiv/zon_z1/chr/z1c1/level/z1c1"),
    ];

    public static Scene Default => Places[0];

    /// <summary>The rooms that this copy can show.</summary>
    static IEnumerable<Scene> Shipped(params Scene[] rooms) => rooms.Where(r => Rooms.Here.Has(r.Name));

    public static Scene Restore(string name)
    {
        return Places.FirstOrDefault(s => s.Name == name) ?? Default;
    }
}
