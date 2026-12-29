using System.Globalization;

namespace AetherFrame;

/// <summary>Temporary outfit previews. These use creator samples and never replace the edited character.</summary>
internal static class RacePreview
{
    // The clans supported by --faces and saved character files, for both sexes.
    public static readonly Dictionary<int, string> FaceClans = new()
    {
        [1]="Midlander", [2]="Highlander", [3]="Wildwood", [4]="Duskwight", [7]="Seeker",
        [8]="Keeper", [11]="Raen", [12]="Xaela", [15]="Rava", [16]="Veena"
    };

    public static readonly SortedDictionary<int, string> Clans = new(FaceClans)
    {
        [9]="Sea Wolves", [10]="Hellsguard", [13]="Helions", [14]="The Lost"
    };

    static readonly Dictionary<int, string> Races = new()
    {
        [1]="Hyur", [2]="Elezen", [4]="Miqo'te", [5]="Roegadyn", [6]="Au Ra", [7]="Hrothgar", [8]="Viera"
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
                if (race == 7)
                {
                    bytes[5] = 5;   // Female Hrothgar faces start at 5, with hairstyle 9.
                    bytes[20] = 1;  // First fur pattern, material v0001.
                }
                bytes[6] = checked((byte)CharaMake.Choices(clan, 6, 1).First(c => c.Creation).Value);
                result[clan] = new(name, bytes);
            }
            if (!found)
                throw new ArgumentException($"No full-body sample matches '{text}'. Choose {string.Join(", ", Clans.Values)}, a race or all.");
        }
        return [.. result.Values];
    }

    // In profile, leave room for outstretched legs when seated and for the tail in a sprint.
    public static double FullDistance(int wearer, double radians) =>
        wearer is 1001 or 1601 ? Math.Max(3.5, 4.9 * Math.Abs(Math.Sin(radians))) : 3.5;

    // Leave room for Elezen feet and Viera ears. The automatic camera follows the hips.
    public static string FullView(string yaw, int wearer, bool desktop = false)
    {
        string distance = FullDistance(wearer, double.Parse(yaw, CultureInfo.InvariantCulture)).ToString(CultureInfo.InvariantCulture);
        if (desktop) return $"{yaw} 0.06 {distance} 0 1.02 0";  // desktop aims from the feet
        string height = wearer switch { 601 => "0.66", 1801 => "0.93", _ => "0.78" };
        return $"{yaw} 0.06 {distance} 0 {height} 0 follow";
    }

    public static bool Supports(byte[] look) => look.Length == 26 && look[1] == 1 &&
        Clans.ContainsKey(look[4]) && look[0] == (look[4] + 1) / 2;
}
