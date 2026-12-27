using System.Diagnostics;
using System.IO;
using System.Text.Json;

namespace AetherFrame;

/// <summary>Another program may read a file for a moment, and Windows then refuses to move, replace or delete it.</summary>
internal static class Patience
{
    public const int Longest = 2000;

    public static bool Refused(Exception e) =>
        e is UnauthorizedAccessException || e is IOException and not (FileNotFoundException or DirectoryNotFoundException);

    public static byte[] Read(string file)
    {
        byte[] bytes = [];
        Try(() => bytes = File.ReadAllBytes(file));
        return bytes;
    }

    public static void Try(Action action, int longest = Longest)
    {
        var clock = Stopwatch.StartNew();
        while (true)
        {
            try { action(); return; }
            catch (Exception e) when (Refused(e) && clock.ElapsedMilliseconds < longest) { Thread.Sleep(10); }
        }
    }
}

/// <summary>Readers may briefly deny replacement of the old file on Windows.</summary>
internal static class PictureJson
{
    static readonly JsonSerializerOptions Options = new() { WriteIndented = true };

    public static bool Write(string file, object data, Action<string>? warning, int wait = Patience.Longest)
    {
        string temp = file + ".new";
        try
        {
            using (var stream = File.Create(temp))
            {
                JsonSerializer.Serialize(stream, data, Options);
                // Otherwise a crash of the PC can keep the new name and lose what was in the file.
                stream.Flush(flushToDisk: true);
            }
            Patience.Try(() => File.Move(temp, file, overwrite: true), wait);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            warning?.Invoke($"Warning: Couldn't save {file}. {e.Message}");
            return false;
        }
    }
}
