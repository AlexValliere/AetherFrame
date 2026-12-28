using System.IO;
using System.Security.Cryptography;
using System.Text.Json;

namespace AetherFrame;

/// <summary>
/// The Salon, the Winter Garden, the Eclipse, the Sun Court, Neon Rain, the Lake and the Golden Gallery: loose files in runtime/rooms, which come with a release and which the engine reads as if they were in the
/// benchmark's archives. The few that come from the game's own files, such as shaders, are made here, from this copy's benchmark, at each start.
/// </summary>
public sealed class Rooms(string root)
{
    sealed record Room(Dictionary<string, string> Files, Made[] Made);
    sealed record Made(string Path, string Template, string Sha256, ShareScenes.Part[] Parts);

    /// <summary>The rooms of this version. An update leaves the folders of rooms that it no longer has. The last one's water has the floors of all before it, see tools/showcase/place.py.</summary>
    static readonly string[] Names = ["salon", "winter-garden", "eclipse", "sun-court", "neon-rain", "lake", "golden-gallery"];

    /// <summary>Those of this copy.</summary>
    public static readonly Rooms Here = new(AppContext.BaseDirectory);

    // For each room that is complete: its folder, its loose files, and the ones made here.
    readonly Lazy<Dictionary<string, (string Folder, Dictionary<string, string> Files, List<(string Path, byte[] Bytes)> Made)>> ready = new(() =>
    {
        Dictionary<string, (string, Dictionary<string, string>, List<(string, byte[])>)> rooms = new(StringComparer.OrdinalIgnoreCase);
        using var stock = new ShareScenes.Archives(Path.Combine(root, "benchmark", "game", "sqpack"));
        foreach (string name in Names)
            try
            {
                string folder = Path.Combine(root, "runtime", "rooms", name);
                if (JsonSerializer.Deserialize<Room>(File.ReadAllBytes(Path.Combine(folder, "room.json")), JsonSerializerOptions.Web) is not { Files: { } files, Made: { } recipes }) continue;
                if (!files.Values.All(f => File.Exists(Path.Combine(folder, f)))) continue;
                List<(string, byte[])> made = [];
                foreach (var file in recipes)
                {
                    byte[] bytes = ShareScenes.Rebuild(ShareScenes.UnpackStandard(stock.Of(file.Template).Read(file.Template)), file.Parts);
                    if (Convert.ToHexStringLower(SHA256.HashData(bytes)) != file.Sha256) throw new InvalidDataException($"The benchmark copy has another {file.Template}.");
                    made.Add((file.Path, bytes));
                }
                rooms[name] = (folder, files, made);
            }
            // Files are missing or damaged, or the benchmark copy was changed. The other places are fine without this room.
            catch (Exception) { }
        return rooms;
    });

    /// <summary>Whether a room can be shown. The studio only offers those: the engine would wait forever for the others.</summary>
    public bool Has(string name) => ready.Value.ContainsKey(name);

    /// <summary>For the engine: which file of the disk to read for each path of the game.</summary>
    /// <param name="keep">Writes a file that was made here to the disk, and returns where.</param>
    public IEnumerable<string> Mappings(Func<byte[], string, string> keep) => ready.Value.Values.SelectMany(room =>
        room.Files.Select(f => $"{f.Key}|{Path.Combine(room.Folder, f.Value)}").Concat(room.Made.Select(m => $"{m.Path}|{keep(m.Bytes, m.Path)}")));
}
