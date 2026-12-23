using System.IO;

namespace AetherFrame;

/// <summary>
/// At most two picture runs have an engine at once, because each engine takes gigabytes of memory and all share the graphics card. The others wait.
/// The studio takes no turn.
/// </summary>
public static class Turns
{
    /// <summary>Versions up to 1.3.1 know only the last one, so it is taken last.</summary>
    static readonly Mutex[] All = [new(false, "AetherFramePictures2"), new(false, "AetherFramePictures")];

    /// <summary>Waits for a turn. Windows gives it back when the program ends, however it ends.</summary>
    public static void Take() => Take(All, () => Console.WriteLine($"{All.Length} other picture runs are working. This one waits for its turn."));

    /// <param name="full">Called once if there is no turn at the moment.</param>
    /// <returns>Which turn it is, the first one if it was free.</returns>
    public static int Take(Mutex[] turns, Action full)
    {
        try
        {
            if (WaitHandle.WaitAny(turns, 0) is var free and not WaitHandle.WaitTimeout) return free;
            full();
            return WaitHandle.WaitAny(turns);
        }
        catch (AbandonedMutexException e) { return e.MutexIndex; }      // from a run that ended: the turn is taken all the same
    }

    /// <summary>
    /// Keeps other runs out of a folder until what this returns is closed, or the program ends. They would give their pictures the same names,
    /// and a sheet is made from the pictures in the folder.
    /// </summary>
    public static IDisposable Hold(string folder)
    {
        try { return new FileStream(Path.Combine(folder, ".in-use"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, 1, FileOptions.DeleteOnClose); }
        catch (IOException e) when ((e.HResult & 0xFFFF) == 32) { throw new IOException($"Another picture run is working in {folder}. Give each run a folder of its own."); }
    }
}
