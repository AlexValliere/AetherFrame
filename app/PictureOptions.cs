using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace AetherFrame;

/// <summary>Package choices for pictures and for both sides of a comparison.</summary>
public static class PictureOptions
{
    public static void Select(List<Outfit> outfits, string[] options, bool allowMissing = false, Action<string>? report = null)
    {
        foreach (var (group, on) in Resolve(outfits, options, allowMissing, report ?? Console.WriteLine))
            foreach (var one in group.Options) one.On = on.Contains(one);
    }

    static IEnumerable<(Group Group, List<Option> On)> Resolve(List<Outfit> outfits, string[] options, bool allowMissing, Action<string> report)
    {
        foreach (var choice in options.Select(o => o.Split('=', 2)).GroupBy(o => o[0], o => o[^1], StringComparer.OrdinalIgnoreCase))
        {
            Group group;
            try { group = Pictures.Pick(outfits.SelectMany(o => o.Groups), choice.Key, g => g.Name); }
            catch (ArgumentException) when (allowMissing)
            {
                report($"Before: no group named {choice.Key}.");
                continue;
            }
            if (!group.Multi && (choice.Contains("") || choice.Distinct(StringComparer.OrdinalIgnoreCase).Count() != 1))
            {
                if (allowMissing)
                {
                    // The group can have gained its checkboxes later. The earlier package always wears one of its choices.
                    var known = group.Options.Where(o => choice.Contains(o.Name, StringComparer.OrdinalIgnoreCase)).ToList();
                    report($"Before: {group.Name} takes one choice there, so {(known.Count == 1 ? $"it takes {known[0].Name}" : "its default stays")}.");
                    if (known.Count == 1) yield return (group, known);
                    continue;
                }
                throw new ArgumentException($"Choose exactly one option for \"{group.Name}\" from {string.Join(", ", group.Options.Select(o => o.Name))}.");
            }
            if (choice.Contains(""))
            {
                if (choice.Any(name => name != ""))
                    throw new ArgumentException($"Give {group.Name}= alone to clear the group, or name the options to turn on.");
                yield return (group, []);
                continue;
            }
            List<Option> on = [];
            foreach (var name in choice)
            {
                try { on.Add(Pictures.Pick(group.Options, name, o => o.Name)); }
                catch (ArgumentException) when (allowMissing)
                {
                    // A later version can add a checkbox to an existing group. Keep the matching choices.
                    report($"Before: skipping unavailable option {group.Name}={name}.");
                }
            }
            // An earlier checkbox group may have none of the requested choices. Its defaults still need clearing.
            if (group.Multi || on.Count > 0) yield return (group, on);
        }
    }

    /// <summary>Keep full selections, including fixed groups and the earlier package's actual choices.</summary>
    public static void Save(string folder, IEnumerable<(string Name, List<Outfit> Outfits)> versions)
    {
        var choices = versions.Select(v => new
        {
            Side = v.Name == "" ? "current" : v.Name.TrimStart(',', ' '),
            Packages = v.Outfits.Select(o => new
            {
                o.Name, o.Version,
                Options = o.Groups.Select(g => new
                {
                    g.Name, Enabled = g.Options.Where(p => p.On).Select(p => p.Name),
                    Combination = g.Combinations == null ? null : (string?)g.Chosen.Single()?["Name"]
                })
            })
        });
        File.WriteAllText(Path.Combine(folder, "options.json"), JsonSerializer.Serialize(choices, new JsonSerializerOptions { WriteIndented = true }));
    }

    /// <param name="New">Groups that only the current package has.</param>
    /// <param name="Gone">Groups that only the earlier package had.</param>
    internal sealed record Match(int Baseline, string Current, string Earlier, string[] New, string[] Gone);

    /// <summary>Folders of --every-option that no other folder is named like. The name starts with a hash of all choices, so another group in
    /// the package gives every folder a new one. Two folders match when they agree in each group that both know.</summary>
    internal static List<Match> Pair(string current, HashSet<string> now, string earlier, HashSet<string> then, int baseline)
    {
        List<Match> result = [];
        var old = Unmatched(earlier, then, now);
        if (old.Count == 0) return result;
        foreach (var (folder, choices) in Unmatched(current, now, then))
            foreach (var (before, had) in old)
            {
                if (!string.Equals(Path.GetDirectoryName(folder), Path.GetDirectoryName(before), StringComparison.OrdinalIgnoreCase)) continue;
                string[] both = [.. choices.Keys.Where(had.ContainsKey)], added = [.. choices.Keys.Except(both)], gone = [.. had.Keys.Except(both, StringComparer.OrdinalIgnoreCase)];
                // Without any groups on one side there was only one choice, and it goes with all of them.
                if ((both.Length > 0 || had.Count == 0 || choices.Count == 0) && both.All(g => choices[g].SetEquals(had[g]))) result.Add(new(baseline, folder, before, [.. added.Select(Name)], [.. gone.Select(Name)]));
            }
        return result;

        static string Name(string group) => group[(group.IndexOf('/') + 1)..];
        static List<(string Folder, Dictionary<string, HashSet<string>> Choices)> Unmatched(string root, HashSet<string> folders, HashSet<string> others) =>
            [.. folders.Where(f => f != "" && !others.Contains(f)).Order(StringComparer.OrdinalIgnoreCase)
                .Select(f => (f, Choices(Path.Combine(root, f, "options.json"))!)).Where(f => f.Item2 != null)];

        static Dictionary<string, HashSet<string>>? Choices(string file)
        {
            if (!File.Exists(file)) return null;
            try
            {
                Dictionary<string, HashSet<string>> choices = new(StringComparer.OrdinalIgnoreCase);
                // The last side is the package itself, also when an earlier one stands before it. Two packages can have a group of the same name.
                foreach (var (package, at) in JsonNode.Parse(File.ReadAllText(file))!.AsArray()[^1]!["Packages"]!.AsArray().Select((p, at) => (p, at)))
                    foreach (var group in package!["Options"]!.AsArray())
                        choices.Add($"{at}/{(string)group!["Name"]!}", new(group["Enabled"]!.AsArray().Select(o => (string)o!), StringComparer.OrdinalIgnoreCase));
                return choices;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException or NullReferenceException or ArgumentException) { return null; }
        }
    }

    internal static string Said(IEnumerable<Match> matches)
    {
        var all = matches.ToList();
        static string Named(string what, IEnumerable<string> groups) => groups.Distinct(StringComparer.OrdinalIgnoreCase).ToArray() is { Length: > 0 } names ? $" {what}: {string.Join(", ", names)}." : "";
        int count = all.Select(m => m.Current).Distinct(StringComparer.OrdinalIgnoreCase).Count();
        return $"  [{all[0].Baseline + 1}] {count} {(count == 1 ? "folder has another name and is" : "folders have other names and are")} paired by {(count == 1 ? "its" : "their")} options." +
            Named("New group", all.SelectMany(m => m.New)) + Named("Group only there", all.SelectMany(m => m.Gone));
    }

    /// <summary>One line of a command, and the folders of its combinations if it takes every one.</summary>
    internal sealed record Line(string Name, HashSet<string>? Folders, List<Outfit> Outfits);
    /// <param name="Stays">The packages still have this combination, but its pictures show an earlier build of them.</param>
    internal sealed record Left(string Line, string Name, string Folder, string Why, bool Stays = false);
    internal const string NoChoice = "The packages have no combination of this name now";
    internal const string Unreadable = "Their run.json can't be read, so nobody knows which build they show";
    internal const string Earlier = "Not asked for, so these still show an earlier build";

    // Every starts the names with twelve digits of a hash.
    const string Id = "[0-9A-F]{12}(?: [^\\\\/]*)?";
    /// <summary>Whether a job is one combination of a line.</summary>
    internal static bool IsChoice(string line, string job) => Regex.IsMatch(job, $@"\A{(line is "" or "." ? "" : Regex.Escape(line) + @"\\")}{Id}\z", RegexOptions.IgnoreCase);

    /// <summary>Finished sets that this line no longer makes, or didn't ask for and leaves behind the build it wears.</summary>
    /// <param name="common">The folder of the whole command.</param>
    /// <param name="listed">The line is from a job file. A plain command says nothing about other pictures in its folder.</param>
    internal static List<Left> Outdated(string common, Line line, bool listed)
    {
        List<Left> left = [];
        string root = Path.GetFullPath(Path.Combine(common, line.Name));
        if (!Directory.Exists(root)) return left;
        if (listed && line.Folders != null && File.Exists(Path.Combine(root, "run.json")))
            left.Add(new(line.Name, line.Name, root, "The line takes every combination now, each in a folder of its own"));
        if (line.Folders == null && !listed) return left;
        HashSet<string>? all = line.Folders == null ? null : All(line.Outfits);
        foreach (string folder in Directory.EnumerateDirectories(root).Order(StringComparer.OrdinalIgnoreCase))
        {
            string name = Path.GetFileName(folder);
            if (!IsChoice("", name) || !File.Exists(Path.Combine(folder, "run.json")) || line.Folders?.Contains(name) == true) continue;
            var saved = Read(folder, line.Outfits.Count);
            // A job of the user can have such a name, but none with "Fit=Slim" in it. One combination may have been taken again by itself.
            // A plain command says nothing about the pictures of another outfit.
            if (saved is not { Every: true } && !name.Contains('=') || !listed && saved != null && !line.Outfits.Any(o => saved.Packages.Any(p => IsSame(o, p)))) continue;
            bool there = line.Folders != null && (all?.Contains(name) ?? (saved != null && Offers(line.Outfits, saved.Packages)));
            if (!there) left.Add(new(line.Name, Path.Combine(line.Name, name), folder,
                line.Folders == null ? "The line has no --every-option now" : all == null && saved == null ? Unreadable : NoChoice));
            else if (saved != null && AnotherBuild(line.Outfits, saved.Packages))
                left.Add(new(line.Name, Path.Combine(line.Name, name), folder, Earlier, Stays: true));
        }
        return left;
    }

    /// <summary>The packages may stand in another order, and a folder has no checksum.</summary>
    static bool AnotherBuild(List<Outfit> outfits, Worn[] had)
    {
        HashSet<string> now = new(outfits.Select(o => o.Packed?.SHA256).OfType<string>(), StringComparer.OrdinalIgnoreCase),
            then = new(had.Select(p => p.SHA256).OfType<string>(), StringComparer.OrdinalIgnoreCase);
        return !now.IsSubsetOf(then) && !then.IsSubsetOf(now);
    }

    /// <summary>The folders of every combination, whatever --options holds in this command. Null if there are too many.</summary>
    static HashSet<string>? All(List<Outfit> outfits)
    {
        try { return Every(outfits, [], _ => { }).Select(r => r.Folder).ToHashSet(StringComparer.OrdinalIgnoreCase); }
        catch (ArgumentException) { return null; }
    }

    sealed record Worn(string Name, string? Version, string Path, string? SHA256, Dictionary<string, string[]> Choices);
    sealed record Set(bool Every, Worn[] Packages);

    /// <summary>What a saved record says of its packages. A design's own outfits stand before those of the command.</summary>
    static Set? Read(string folder, int packages)
    {
        try
        {
            using var json = JsonDocument.Parse(Patience.Read(Path.Combine(folder, "run.json")));
            bool Has(string option) => json.RootElement.GetProperty("Words").EnumerateArray().Any(w => option.Equals(w.GetString(), StringComparison.OrdinalIgnoreCase));
            var all = json.RootElement.GetProperty("Packages").EnumerateArray();
            return new(Has("--every-option"), [.. (Has("--design") ? all.TakeLast(packages) : all).Select(p => new Worn(p.GetProperty("Name").GetString()!,
                    p.TryGetProperty("Version", out var version) ? version.GetString() : null, p.GetProperty("Path").GetString()!, p.GetProperty("SHA256").GetString(),
                    p.GetProperty("Options").EnumerateObject().ToDictionary(g => g.Name, g => g.Value.EnumerateArray().Select(o => o.GetString()!).ToArray(), StringComparer.OrdinalIgnoreCase)))]);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException or KeyNotFoundException or ArgumentException) { return null; }
    }

    // The same file may hold the outfit under a new name.
    static bool IsSame(Outfit outfit, Worn had) => had.Path.Equals(PictureRun.PathOf(outfit), StringComparison.OrdinalIgnoreCase) ||
        (had.Version is { } version ? had.Name.Equals($"{outfit.Name} {version}".TrimEnd(), StringComparison.OrdinalIgnoreCase) : IsNamed(outfit, had.Name));

    // Older records have the version only behind the name, and "Dress long 2" isn't a version of "Dress".
    static bool IsNamed(Outfit outfit, string recorded) => recorded.Equals(outfit.Name, StringComparison.OrdinalIgnoreCase) ||
        recorded.StartsWith(outfit.Name + " ", StringComparison.OrdinalIgnoreCase) && !recorded[(outfit.Name.Length + 1)..].Contains(' ');

    // No two of the packages have a group of the same name here, so their order doesn't matter.
    static bool Offers(List<Outfit> outfits, Worn[] had)
    {
        List<Group> groups = [.. outfits.SelectMany(o => o.Groups)];
        var choices = had.SelectMany(p => p.Choices).DistinctBy(c => c.Key, StringComparer.OrdinalIgnoreCase).ToDictionary(StringComparer.OrdinalIgnoreCase);
        return choices.Keys.ToHashSet(StringComparer.OrdinalIgnoreCase).SetEquals(groups.Select(g => g.Name)) &&
            groups.All(g => (g.Multi || choices[g.Name].Length == 1) && choices[g.Name].All(on => g.Options.Any(o => o.Name.Equals(on, StringComparison.OrdinalIgnoreCase))));
    }

    /// <summary>One run for each combination of choices in the groups left free by --options.</summary>
    public static IEnumerable<(string Folder, string[] Options)> Every(List<Outfit> outfits, string[] options, Action<string>? report = null)
    {
        if (outfits.Count == 0) throw new ArgumentException("Give --every-option a package to choose from.");
        report ??= Console.WriteLine;
        foreach (var outfit in outfits)
            foreach (var (name, type) in outfit.UnsupportedGroups)
                report($"Warning: --every-option skips the unsupported {type} group \"{name}\" in {outfit.Name}.");
        var fixedGroups = Resolve(outfits, options, false, report).ToDictionary(c => c.Group, c => c.On);
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        List<(Group Group, int Count)> groups = [];
        List<string> fixedLabels = [];
        static string Label(Group group, string[] on, int pick)
        {
            string? label = (string?)group.Combinations?[pick]?["Name"];
            if (string.IsNullOrWhiteSpace(label)) label = on.Length == 0 ? "(none)" : string.Join(" + ", on.Order(StringComparer.OrdinalIgnoreCase));
            return $"{group.Name}={label}";
        }
        // All plans are prepared before the engine starts. Bound the product before shifting or multiplying.
        const int maxBoxes = 10, limit = 1 << maxBoxes;
        static ArgumentException TooMany() => new($"--every-option gives more than {limit} runs. Fix some groups with --options.");
        int total = 1;
        foreach (var group in outfits.SelectMany(o => o.Groups))
        {
            if (!names.Add(group.Name))
                throw new ArgumentException($"More than one group is called \"{group.Name}\". Give --every-option packages with distinct group names.");
            if (fixedGroups.TryGetValue(group, out var held))
            {
                int pick = group.Combinations == null ? 0 : group.Options.Select((o, bit) => held.Contains(o) ? 1 << bit : 0).Sum();
                fixedLabels.Add(Label(group, [.. held.Select(o => o.Name).Distinct()], pick));
                continue;
            }
            if (group.Name.Contains('=')) throw new ArgumentException($"--every-option can't select groups with '=' in the name, such as \"{group.Name}\".");
            int count = group.Options.Count;
            if (group.Options.Any(o => o.Name == "") || group.Options.DistinctBy(o => o.Name, StringComparer.OrdinalIgnoreCase).Count() != count)
                throw new ArgumentException($"--every-option needs distinct, nonempty option names in \"{group.Name}\".");
            if (group.Multi)
            {
                if (count > maxBoxes) throw TooMany();
                count = 1 << count;
            }
            if (count > limit / total) throw TooMany();
            if (group.Combinations is { } containers && containers.Count != count)
                throw new ArgumentException($"The group \"{group.Name}\" needs {count} combinations but has {containers.Count}.");
            groups.Add((group, count));
            total *= count;
        }

        var invalid = Path.GetInvalidFileNameChars();
        for (int i = 0; i < total; i++)
        {
            List<string> settings = [.. options], labels = [.. fixedLabels];
            int remaining = i;
            foreach (var (group, count) in groups)
            {
                int pick = remaining % count;
                remaining /= count;
                string[] on = [.. group.Options.Where((_, bit) => group.Multi ? (pick & (1 << bit)) != 0 : pick == bit).Select(o => o.Name)];
                foreach (string name in on.DefaultIfEmpty("")) settings.Add($"{group.Name}={name}");
                labels.Add(Label(group, on, pick));
            }
            string title = labels.Count > 0 ? string.Join(", ", labels.Order(StringComparer.OrdinalIgnoreCase)) : "Default";
            // Match across versions even when a new choice moves the run number. Hash the full settings before shortening or replacing characters.
            var key = settings.Select(s => s.ToUpperInvariant()).Distinct().Order(StringComparer.Ordinal);
            string id = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(key)))[..12];
            string safe = string.Concat(title.Take(120).Select(c => invalid.Contains(c) ? '_' : c));
            if (safe.Length > 0 && char.IsHighSurrogate(safe[^1])) safe = safe[..^1];
            yield return ($"{id} {safe}".TrimEnd(' ', '.'), [.. settings]);
        }
    }
}
