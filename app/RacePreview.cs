namespace AetherFrame;

/// <summary>Temporary outfit previews. These use creator samples and never replace the edited character.</summary>
internal static class RacePreview
{
    public static readonly Dictionary<int, string> Clans = new()
    {
        [1]="Midlander", [2]="Highlander", [3]="Wildwood", [4]="Duskwight", [7]="Seeker",
        [8]="Keeper", [11]="Raen", [12]="Xaela", [15]="Rava", [16]="Veena"
    };

    static readonly Dictionary<int, string> Races = new()
    {
        [1]="Hyur", [2]="Elezen", [4]="Miqo'te", [6]="Au Ra", [8]="Viera"
    };

    public static IEnumerable<string> Labels => Clans.Select(pair => $"{Races[(pair.Key + 1) / 2]}  ·  {pair.Value}");

    public static List<Appearance> Samples(string[] wanted)
    {
        Dictionary<int, Appearance> result = [];
        foreach (string text in wanted)
        {
            string key = text.Trim().Replace('’', '\'');
            bool Is(string name) => key.Equals(name, StringComparison.OrdinalIgnoreCase);
            bool found = false;
            foreach (var (clan, name) in Clans)
            {
                int race = (clan + 1) / 2;
                if (!Is("all") && !Is(name) && !Is(Races[race])) continue;
                found = true;
                var bytes = Appearance.Default.Bytes.ToArray();
                bytes[0] = (byte)race;
                bytes[4] = (byte)clan;
                bytes[6] = checked((byte)CharaMake.Choices(clan, 6, 1).First(c => c.Creation).Value);
                result[clan] = new(name, bytes);
            }
            if (!found)
                throw new ArgumentException($"No full-body sample matches '{text}'. Choose {string.Join(", ", Clans.Values)}, a race or all.");
        }
        return [.. result.Values];
    }

    // Leave room for Elezen feet and Viera ears. The automatic camera follows the hips.
    public static string FullView(string yaw, int wearer = 0)
    {
        if (wearer == 0) return yaw + " 0.06 3.5 0 1.02 0";  // desktop aims from the feet
        string height = wearer switch { 601 => "0.66", 1801 => "0.93", _ => "0.78" };
        return $"{yaw} 0.06 3.5 0 {height} 0 follow";
    }

    public static bool Supports(byte[] look) => look.Length == 26 && look[1] == 1 &&
        Clans.ContainsKey(look[4]) && look[0] == (look[4] + 1) / 2;
}
