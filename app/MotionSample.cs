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
        return new(time, Math.Max(1, (int)Math.Round(length * 30)), motion);
    }

    /// <summary>For the caption of a picture.</summary>
    public string Caption => $"frame {Frame} of 0–{Count - 1}";

    /// <summary>What to say when a picture doesn't show what was asked for, or shows less than it seems to. Nothing if all is well.</summary>
    /// <param name="asked">The words of the moment, as in "Kneel 40".</param>
    /// <param name="once">The game doesn't repeat this animation, and no frame was named.</param>
    public string? Remark(string asked, int motion, int frame, bool once)
    {
        if (Motion != motion) return $"{asked}: the engine played animation {Motion} in place of {motion}. The picture shows its frame {Frame}.";
        if (frame >= Count) return $"{asked}: this animation has frames 0 to {Count - 1}, and the picture shows frame {Frame}.";
        if (Frame != frame) return $"{asked}: the engine shows frame {Frame} in place of {frame}.";
        return once && Count > 1 ? $"{asked}: the picture shows frame 0, before anything has moved. Name another: this animation has frames 0 to {Count - 1}." : null;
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

    /// <summary>An animation by its name alone means where it starts. One that doesn't loop can be a frame further when the picture is taken.</summary>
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
