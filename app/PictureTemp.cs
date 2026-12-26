using System.IO;

namespace AetherFrame;

/// <summary>
/// Unpacked packages and raw pictures of one picture command. A long list can need 20 GB here, and a command that is stopped
/// or a crash of the PC leaves them behind, so the next command deletes them.
/// </summary>
internal sealed class PictureTemp : IDisposable
{
    // The motion viewer and the studio's checks have names of their own, and look after their folders themselves.
    const string Prefix = "AetherFrame-Run-", Mark = ".in-use";

    // Windows closes it when the command ends, however it ends. The file itself is deleted last, because a folder without one isn't known to be ours.
    readonly FileStream mark;

    public string Folder { get; } = Directory.CreateTempSubdirectory(Prefix).FullName;

    public PictureTemp() => mark = new(Path.Combine(Folder, Mark), FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None);

    public void Dispose()
    {
        // What is open in another program is deleted by a later command.
        try { Delete(Folder, mark, Patience.Longest); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    static void Delete(string folder, FileStream mark, int wait)
    {
        using (mark)
            Patience.Try(() =>
            {
                Exception? refused = null;
                foreach (var entry in new DirectoryInfo(folder).GetFileSystemInfos())
                    try
                    {
                        if (entry is DirectoryInfo inner) inner.Delete(true);
                        else if (entry.Name != Mark) entry.Delete();
                    }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException) { refused = e; }
                if (refused != null) throw refused;
            }, wait);
        // From here on another command may be deleting it too.
        Directory.Delete(folder, true);
    }

    static long Size(string folder) =>
        Directory.Exists(folder) ? new DirectoryInfo(folder).EnumerateFiles("*", SearchOption.AllDirectories).Sum(f => f.Length) : 0;

    /// <summary>Deletes what commands have left that no longer run.</summary>
    public static void TidyUp()
    {
        int runs = 0;
        long bytes = 0;
        string[] folders;
        // A folder for temporary files that isn't there yet is made together with ours.
        try { folders = Directory.GetDirectories(Path.GetTempPath(), Prefix + "*"); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return; }
        foreach (string left in folders)
            try
            {
                string file = Path.Combine(left, Mark);
                if (!File.Exists(file))
                {
                    // A command made it a moment ago, or was stopped in that moment, and then it is empty. Any other is somebody's own.
                    if (Directory.GetLastWriteTimeUtc(left) < DateTime.UtcNow.AddHours(-1)) Directory.Delete(left);
                    continue;
                }
                using var mark = File.Open(file, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
                long size = Size(left);
                bool all = false;
                try { Delete(left, mark, 0); all = true; }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }     // the rest is open in another program
                size -= Size(left);
                if (all || size > 0) runs++;
                bytes += size;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }     // in use
        if (runs > 0) Console.WriteLine(FormattableString.Invariant($"Deleted the temporary files of {runs} stopped run{(runs == 1 ? "" : "s")}, {bytes / 1e9:F1} GB."));
    }
}
