namespace AetherFrame;

/// <summary>Each word of --one-cloth names meshes or materials to count together within a slot.</summary>
internal sealed class ClothGroups
{
    public string[] Words { get; }
    readonly HashSet<string>[] groups;

    public ClothGroups(string[] words)
    {
        Words = words;
        groups = [.. words.Select(word => word.Split('+', StringSplitOptions.TrimEntries).ToHashSet(StringComparer.OrdinalIgnoreCase))];
        if (groups.Any(g => g.Contains("")))
            throw new ArgumentException("Give --one-cloth material or mesh names separated by +, such as top.2+top.3.");
    }

    /// <summary>A name can occur in either version. A join needs two meshes on the same wearer in one version.</summary>
    public void Validate(IEnumerable<IEnumerable<MeshParts.Part>> outfits, Action<string> note, bool allowMissing = false)
    {
        if (groups.Length == 0) return;
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var joined = new bool[groups.Length];
        foreach (var parts in outfits)
        {
            var meshes = parts.Where(p => p.Region == "").DistinctBy(p => p.Group)
                .Select(p => (p.Group, Material: DrawnParts.MaterialName(p.Material))).ToArray();
            foreach (var (mesh, material) in meshes)
            {
                names.Add(mesh);
                if (material != "") names.Add(material);
            }
            foreach (var slot in meshes.GroupBy(m => m.Group.Split('.')[0]))
                for (int i = 0; i < groups.Length; ++i)
                    joined[i] |= slot.Where(m => groups[i].Contains(m.Group) || groups[i].Contains(m.Material)).Skip(1).Any();
        }
        foreach (string member in groups.SelectMany(g => g).Except(names, StringComparer.OrdinalIgnoreCase))
        {
            string message = $"No garment mesh or material matches '{member}' in --one-cloth.";
            if (allowMissing) note("Note: " + message);
            else throw new ArgumentException(message + (names.Count == 0 ? " No garment names are available." :
                $" Choose from {string.Join(", ", names.Order(StringComparer.OrdinalIgnoreCase))}."));
        }
        for (int i = 0; i < groups.Length; ++i)
            if (!joined[i] && groups[i].IsSubsetOf(names))
                note($"Note: --one-cloth {Words[i]} joins no meshes. It needs two different meshes in the same slot.");
    }

    public bool Same(DrawnParts.Part a, DrawnParts.Part b)
    {
        if (a.Slot != b.Slot) return false;
        if (a.Layer == b.Layer) return true;
        static bool Matches(HashSet<string> group, DrawnParts.Part part) =>
            group.Contains(part.Layer) || group.Contains(DrawnParts.MaterialName(part.Material));
        return groups.Any(g => Matches(g, a) && Matches(g, b));
    }
}
