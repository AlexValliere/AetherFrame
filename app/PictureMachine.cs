using Microsoft.Win32;
using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace AetherFrame;

/// <summary>Shared by one command. Many jobs can use the same large package and the same engine.</summary>
sealed class PictureMachine(string root)
{
    public sealed record Program(string Version, string Exe, string Engine);

    readonly Dictionary<string, string> hashes = new(StringComparer.OrdinalIgnoreCase);
    readonly List<(string Name, string Path, long Length, DateTime Time)> programs = [];
    Program? program;
    public Program AetherFrame => program ??= new(Updates.This.ToString(), ProgramHash(Updates.Program), ProgramHash("dinput8.dll"));
    /// <summary>Tells one computer from another without its name. People show such folders to others.</summary>
    public string Computer { get; } = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes("AetherFrame " + Environment.MachineName)))[..16];
    public string Graphics { get; } = DisplayDrivers();
    public string Game { get; } = Path.Combine(root, "benchmark", "game");

    public string Hash(string path)
    {
        if (hashes.TryGetValue(path, out string? hash)) return hash;
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        return hashes[path] = Convert.ToHexStringLower(SHA256.HashData(file));
    }

    public string ProgramHash(string name)
    {
        // A release can still have the previous engine installed. FitEngine verifies or replaces it at startup.
        if (name is "dinput8.dll" or "skin.bin" && Updates.Fact(name) is { Length: > 0 } expected) return expected;
        string path = Path.Combine(name == Updates.Program ? root : Game, name);
        // Before reading it, so that a change in between isn't missed.
        if (programs.All(p => p.Name != name)) programs.Add(State(name, path));
        try { return Hash(path); }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException) { return ""; }
    }

    static (string Name, string Path, long Length, DateTime Time) State(string name, string path)
    {
        var file = new FileInfo(path);
        return file.Exists ? (name, path, file.Length, file.LastWriteTimeUtc) : (name, path, -1, default);
    }

    /// <summary>A program that is another one by now, although the records name the one before. A run can wait for its turn for minutes.</summary>
    public string? Replaced() => programs.Find(p => State(p.Name, p.Path) != p).Name;

    // Windows lists one entry per output, often several for one card.
    static string DisplayDrivers()
    {
        const string prefix = @"\Registry\Machine\";
        HashSet<string> drivers = [];
        try
        {
            using var video = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DEVICEMAP\VIDEO");
            if (video == null) return "";
            foreach (string value in video.GetValueNames())
            {
                if (video.GetValue(value) is not string path || !path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) continue;
                using var card = Registry.LocalMachine.OpenSubKey(path[prefix.Length..]);
                if (card?.GetValue("DriverDesc") is string name) drivers.Add($"{name} {card.GetValue("DriverVersion")}".TrimEnd());
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException) { }
        return string.Join(", ", drivers.Order(StringComparer.Ordinal));
    }
}
