using System.Globalization;
using System.IO;

namespace AetherFrame;

/// <summary>One readback from the playing clip. Seeks themselves return the previous time.</summary>
internal readonly record struct MotionSample(double Seconds, int Count, int Motion)
{
    public int Frame => (int)Math.Round(Seconds * 30) % Count;

    public static MotionSample Parse(string reply)
    {
        if (reply.Split(' ') is not [var t, var l, var id] ||
            !double.TryParse(t, CultureInfo.InvariantCulture, out double time) || !(time >= 0 && double.IsFinite(time)) ||
            !double.TryParse(l, CultureInfo.InvariantCulture, out double length) || !(length > 0 && length < int.MaxValue / 30) ||
            !int.TryParse(id, out int motion))
            throw new InvalidDataException($"No active animation. Engine reported '{reply}'.");
        int count = Math.Max(1, (int)Math.Round(length * 30));
        // A loop may report its duration (within float precision) at the first frame.
        if (Math.Round(time * 30) == count && !AetherFrame.Motion.All.Any(m => m.Id == motion && m.Once)) time = 0;
        return new(time, count, motion);
    }

    /// <summary>For the caption of a picture.</summary>
    public string Caption => $"frame {Frame} of 0–{Count - 1}";

    /// <summary>What to say when a picture doesn't show what was asked for. Nothing if all is well.</summary>
    /// <param name="asked">The words of the moment, as in "Kneel 40".</param>
    public string? Remark(string asked, int motion, int frame)
    {
        if (Motion != motion) return $"{asked}: the engine played animation {Motion} in place of {motion}. The picture shows its frame {Frame}.";
        if (frame >= Count) return $"{asked}: this animation has frames 0 to {Count - 1}, and the picture shows frame {Frame}.";
        if (Frame != frame) return $"{asked}: the engine shows frame {Frame} in place of {frame}.";
        return null;
    }

    public static string Seek(int frame, bool first) =>
        FormattableString.Invariant($"moment {frame / 30.0:R} {(first ? 80 : 1)}");

    public void Verify(int motion, int frame)
    {
        if (frame < 0 || frame >= Count)
            throw new ArgumentOutOfRangeException(nameof(frame), $"Animation {motion} has frames 0 to {Count - 1}.");
        if (Motion != motion || Frame != frame)
            throw new InvalidDataException($"Requested animation {motion} frame {frame}, but captured {Motion} frame {Frame} at {Seconds:F5} s.");
    }

    /// <summary>Only a loop requested by name alone can start a little later.</summary>
    public string Verify(int motion, int frame, bool exact)
    {
        if (exact || Motion != motion || Frame == frame) { Verify(motion, frame); return ""; }
        return $"Taken at frame {Frame}.";
    }

    public static (int First, int Last) Range(string[] args)
    {
        if (args is not [var a, var b] || !int.TryParse(a, out int first) || first < 0 ||
            !int.TryParse(b, out int last) || last < first || last == int.MaxValue)
            throw new ArgumentException("Give --frames a first and last frame, such as --frames 8 15.");
        return (first, last);
    }
}
