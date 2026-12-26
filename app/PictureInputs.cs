using System.IO;
using System.Security.Cryptography;
using System.Text.Json;

namespace AetherFrame;

/// <summary>What one job sends to the engine and what it saves. Neither the package archive nor temporary paths identify the clothes.</summary>
sealed class PictureInputs
{
    readonly PictureMachine machine;
    public List<string> Lines { get; } = [];
    public string Fingerprint => Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(Lines)));
    public void Add(string line) => Lines.Add(line);

    public PictureInputs(PictureMachine machine, int width, int height, Dictionary<string, string[]> given, bool withMasks)
    {
        this.machine = machine;
        Add($"computer {machine.Computer}");
        Add($"graphics {machine.Graphics}");
        foreach (string file in new[] { Updates.Program, "dinput8.dll", "ffxiv_dx11.exe", "skin.bin" })
            Add($"{file} {machine.ProgramHash(file)}");
        string archive = Path.Combine(machine.Game, "sqpack");
        if (Directory.Exists(archive))
            foreach (string path in Directory.EnumerateFiles(archive, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal))
            {
                var file = new FileInfo(path);
                Add($"sqpack {Path.GetRelativePath(archive, path)}|{file.Length} {file.LastWriteTimeUtc.Ticks}");
            }
        foreach (string variable in new[] { "AETHERFRAME_NORMALS", "AETHERFRAME_SALON" })
            Add($"{variable} {JsonSerializer.Serialize(Environment.GetEnvironmentVariable(variable))}");
        Add($"size {width} {height}");
        Add($"masks {withMasks}");

        // The character, design, named views and masks count by what they do, regardless of how they were requested.
        foreach (var (name, values) in given.OrderBy(p => p.Key, StringComparer.Ordinal))
        {
            if (values.Length == 0 || name is "" or "before" or "character" or "design" or "views" or "comparison-masks" or "regression")
                continue;
            Add($"--{name} {JsonSerializer.Serialize(values)}");
        }
    }

    // Keep the order of start.txt (the last mapping wins), and the order in which outfits are worn.
    public void Start(IEnumerable<string> mappings) => Lines.AddRange(mappings.Select(m => "start " + ByContent(m)));

    public void Wear(byte[] look, IEnumerable<string> lines)
    {
        Add($"character {Convert.ToHexString(look)}");
        Lines.AddRange(lines.Select(line => line.StartsWith("file ", StringComparison.Ordinal) ? ByContent(line) : line)
            .Order(StringComparer.Ordinal));
    }

    string ByContent(string mapping)
    {
        int cut = mapping.IndexOf('|') + 1;
        if (cut == 0 || !Path.IsPathRooted(mapping[cut..])) return mapping;
        // The package names a file that it doesn't hold. Batch.Lacks tells.
        return mapping[..cut] + (File.Exists(mapping[cut..]) ? machine.Hash(mapping[cut..]) : "missing");
    }

    /// <summary>The first input that explains why this job must be taken again.</summary>
    public static string Difference(IEnumerable<string> previous, IEnumerable<string> current)
    {
        foreach (var (was, now) in previous.Zip(current))
        {
            if (was == now) continue;
            if (string.IsNullOrEmpty(was)) break;
            string key = now.Split(' ', 2)[0];
            if (key is "file" or "start" or "sqpack" && now.IndexOf('|') is > 0 and var split)
            {
                string path = now[(key.Length + 1)..split];
                if (was.StartsWith(now[..(split + 1)], StringComparison.Ordinal)) return $"{path} is another file";
                return $"the files changed at {path}";
            }
            if (was.StartsWith("--", StringComparison.Ordinal))
            {
                string option = was.Split(' ', 2)[0];
                if (!key.StartsWith("--", StringComparison.Ordinal) || string.CompareOrdinal(option, key) < 0)
                    return $"{option} was left out";
            }
            return key switch
            {
                "character" => "the character changed",
                "masks" => "the comparison mask setting changed",
                "graphics" => "the graphics card or driver changed",
                "wear" => "the gear or dyes changed",
                "view" => "a view or its name changed",
                "computer" => "it is from another computer",
                _ => $"{key} changed"
            };
        }
        return "the inputs changed";
    }
}
