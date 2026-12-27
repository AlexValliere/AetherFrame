using System.Globalization;
using System.IO;
using System.Text.Json.Serialization;

namespace AetherFrame;

/// <summary>A longer lens stands further away and shows as much. The near end of a shoe then isn't drawn larger than its far end.</summary>
internal static class Lens
{
    /// <summary>The engine's angle of view from top to bottom, in degrees.</summary>
    public const double Usual = .7 * 180 / Math.PI;
    /// <summary>A long one, for proportions as in a photograph.</summary>
    public const double Long = 14;
    /// <summary>For the whole character with the place around. What is far behind has room in the picture, and is still large.</summary>
    public const double Around = 33;
    /// <summary>Wide and Low keep that one, and a view kept from them does, too: from as far away as a long lens needs, the camera of Low is under the floor, and that of Wide behind the wall of the Sun Court.</summary>
    public static bool Stays(double? angle) => angle is { } lens && Math.Abs(lens - Around) <= .1;
    static double Half(double angle) => Math.Tan(angle * Math.PI / 360);
    /// <summary>How many times further away it stands.</summary>
    public static double Further(double angle) => Half(Usual) / Half(angle);

    public static double? Parse(string[] values) => values switch
    {
        [] => null,
        [var value] when double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out double angle) && angle is >= 5 and <= 60 => angle,
        _ => throw new ArgumentException($"Give --lens one angle of view from 5 to 60 degrees. The usual one is {Usual.ToString("0", CultureInfo.InvariantCulture)}, and a smaller one is longer.")
    };

    /// <summary>The engine's view command through another lens.</summary>
    public static string Through(string view, double? angle)
    {
        if (angle is not { } lens) return view;
        string[] fields = view.Split(' ');
        fields[3] = (double.Parse(fields[3], CultureInfo.InvariantCulture) * Further(lens)).ToString("R", CultureInfo.InvariantCulture);
        return string.Join(' ', fields) + FormattableString.Invariant($" lens {lens * Math.PI / 180:R}");
    }
}

/// <summary>The words of a view: an angle or a side, then what to come closer to. The left and the right foot are two words.</summary>
internal static class ViewWords
{
    /// <summary>A saved name may itself end in "with chest" or "with hips". Try the whole name first.</summary>
    public static (string Name, CameraPose Camera) SavedCamera(string view, IReadOnlyDictionary<string, CameraPose> cameras)
    {
        string name = view[1..];
        var saved = cameras.FirstOrDefault(c => c.Key.Equals(name, StringComparison.OrdinalIgnoreCase));
        CameraPose.ValidateName(name);
        if (saved.Value == null)
        {
            string hint = name.EndsWith(" with chest", StringComparison.OrdinalIgnoreCase) || name.EndsWith(" with hips", StringComparison.OrdinalIgnoreCase)
                ? " A saved @camera already has its own angle. Use with chest or with hips on a side or an angle." : "";
            throw new ArgumentException($"Missing camera {view}.{hint} Saved cameras: {string.Join(", ", cameras.Keys)}");
        }
        return (saved.Key, saved.Value);
    }

    /// <summary>Separate the angle's reference from the shot. Leave ordinary view names exactly as given.</summary>
    public static (string View, string? Heading) SeparateHeading(string text)
    {
        const string separator = " with ";
        int at = text.IndexOf(separator, StringComparison.OrdinalIgnoreCase);
        if (at < 0 && !text.EndsWith(" with", StringComparison.OrdinalIgnoreCase)) return (text, null);
        string part = at < 0 ? "" : text[(at + separator.Length)..].ToLowerInvariant();
        if (part is not ("hips" or "chest"))
            throw new ArgumentException($"Only \"with chest\" and \"with hips\" can turn a view with the character. Check \"{text}\".");
        string view = text[..at];
        if (view.EndsWith("left foot", StringComparison.OrdinalIgnoreCase) || view.EndsWith("right foot", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Left foot and right foot already follow their own bone. Leave out with chest or with hips.");
        if (view.Split(' ').Length > 2)
            throw new ArgumentException($"Give one side or angle and at most one close view before \"with {part}\".");
        return (view, part);
    }

    /// <summary>Turn the angle and the target of an ordinary view by the chosen bone's heading.</summary>
    public static string Turn(string line, double? degrees)
    {
        if (degrees == null) return line;
        double radians = degrees.Value * Math.PI / 180;
        string[] fields = line.Split(' ');
        fields[1] = (double.Parse(fields[1], CultureInfo.InvariantCulture) + radians).ToString("R", CultureInfo.InvariantCulture);
        if (line.Contains(" neck"))
        {
            // Shoulders aims 25 mm forward of NECK. The engine subtracts NECK at z = -0.025 m.
            var (sin, cos) = Math.SinCos(radians);
            fields[4] = (.025 * sin).ToString("R", CultureInfo.InvariantCulture);
            fields[6] = (.025 * (cos - 1)).ToString("R", CultureInfo.InvariantCulture);
        }
        return string.Join(' ', fields);
    }

    public static string[] Split(string view)
    {
        if (view.Trim().ToLowerInvariant() is "left foot" or "right foot")
            throw new ArgumentException($"Put an angle or a side before {view.Trim()}, as in \"45 {view.Trim()}\".");
        string[] words = view.Split(' ');
        return words.Length == 3 && $"{words[1]} {words[2]}".ToLowerInvariant() is "left foot" or "right foot" ? [words[0], words[1] + " " + words[2]] : words;
    }
}

/// <summary>Angles in degrees, lengths in millimetres. Axes rotate with the character.</summary>
/// <param name="Lens">The angle of view from top to bottom, if it isn't the usual one.</param>
/// <param name="Foot">"left" or "right" goes along with that foot. X, Y and Z are then a point of the resting model: to her left, up and forward.</param>
internal sealed record CameraPose(double Yaw, double Pitch, double Distance, double X, double Y, double Z, bool Follow,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] double? Lens = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Foot = null)
{
    const double Rad = Math.PI / 180;
    static double Angle(double yaw) => Math.IEEERemainder(yaw, 360);

    public static void ValidateName(string name)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Length > 48 || name.Trim() != name || name.EndsWith('.') ||
            name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            throw new ArgumentException("Choose a name of 1–48 characters without filename symbols, outer spaces or a final period.");
    }

    public void Validate()
    {
        if (!double.IsFinite(Yaw) || !(Math.Abs(Pitch) <= 1.5 / Rad))
            throw new ArgumentException("Use finite angles. Pitch must be between −85.9436° and 85.9436°.");
        if (!(Distance >= 30 && Distance <= 40000))
            throw new ArgumentException("Distance must be between 30 and 40,000 mm.");
        if (!(Math.Abs(X) <= 1e6 && Math.Abs(Y) <= 1e6 && Math.Abs(Z) <= 1e6))
            throw new ArgumentException("Use finite target coordinates within 1,000 metres of the character.");
        if (Lens is { } lens && !(lens >= 2 && lens <= 90)) throw new ArgumentException("The angle of view must be between 2° and 90°.");
        if (Foot is not (null or "left" or "right") || Foot != null && !Follow) throw new ArgumentException("Follow the left or the right foot.");
    }

    public string Command()
    {
        Validate();
        return FormattableString.Invariant($"camera {Angle(Yaw)*Rad:R} {Pitch*Rad:R} {Distance/1000:R} {X/1000:R} {Y/1000:R} {Z/1000:R} {(Foot == "right" ? 3 : Foot == "left" ? 2 : Follow ? 1 : 0)}")
            + (Lens is { } lens ? FormattableString.Invariant($" {lens*Rad:R}") : "");
    }

    /// <summary>As much as this shows, from further away. A view that was kept may have a lens of its own.</summary>
    public CameraPose Through(double? angle)
    {
        if (angle is not { } lens) return this;
        var pose = this with { Distance = Distance * AetherFrame.Lens.Further(lens) / AetherFrame.Lens.Further(Lens ?? AetherFrame.Lens.Usual), Lens = lens };
        if (pose.Distance is < 30 or > 40000)
            throw new ArgumentException(FormattableString.Invariant($"With --lens {lens:0.##} the camera would stand {pose.Distance:0} mm away instead of {Distance:0}. It can stand 30 to 40,000 mm away: change the distance or the lens."));
        pose.Validate();
        return pose;
    }

    /// <summary>The same view, moved so that one dot of the picture is in its middle, and near. Through a longer lens, near is further away.</summary>
    /// <remarks>Not for a view that goes along with a foot: its target is a point of the character at rest.</remarks>
    public CameraPose Closer(FitMap map, int x, int y, double distance = 650)
    {
        double lens = Lens ?? AetherFrame.Lens.Usual;
        double depth = 1000 / map.Visible[y * map.Width + x].InverseW;       // straight ahead, in millimetres
        double half = Math.Tan(lens * Rad / 2) * depth, right = (2 * (x + .5) / map.Width - 1) * half * map.Width / map.Height, up = (1 - 2 * (y + .5) / map.Height) * half;
        double yaw = Yaw * Rad, pitch = Pitch * Rad, back = Distance - depth;
        double sy = Math.Sin(yaw), cy = Math.Cos(yaw), sp = Math.Sin(pitch), cp = Math.Cos(pitch);
        return this with
        {
            Distance = Math.Min(distance * AetherFrame.Lens.Further(lens), Distance),
            X = X + back * sy * cp + right * cy - up * sy * sp,
            Y = Y + back * sp + up * cp,
            Z = Z + back * cy * cp - right * sy - up * cy * sp,
        };
    }

    public static CameraPose Parse(string[] values)
    {
        string along = string.Join(' ', values.Skip(6)).ToLowerInvariant();
        if (values.Length < 6 || along is not ("" or "follow" or "follow left foot" or "follow right foot"))
            throw new ArgumentException("Use --camera yaw pitch distance x y z [follow [left foot | right foot]] in degrees and millimetres.");
        double N(int i) => double.TryParse(values[i], NumberStyles.Float, CultureInfo.InvariantCulture, out double n) ? n :
            throw new ArgumentException($"Give --camera a number in place of \"{values[i]}\".");
        var pose = new CameraPose(N(0), N(1), N(2), N(3), N(4), N(5), along != "", Foot: along.Contains("left") ? "left" : along.Contains("right") ? "right" : null);
        pose.Validate();
        return pose;
    }

    public static CameraPose Read(string reply)
    {
        var a = reply.Split(' ');
        if (a.Length is not (7 or 8) || a[6] is not ("0" or "1" or "2" or "3"))
            throw new InvalidDataException($"The renderer did not return a camera position. {reply}");
        double N(int i) => double.Parse(a[i], NumberStyles.Float, CultureInfo.InvariantCulture);
        // The native minimum distance of 0.03f rounds to just under 30 mm.
        var pose = new CameraPose(Angle(N(0)/Rad), N(1)/Rad, Math.Clamp(N(2)*1000, 30, 40000),
            N(3)*1000, N(4)*1000, N(5)*1000, a[6] != "0", a.Length == 8 ? N(7)/Rad : null, a[6] switch { "2" => "left", "3" => "right", _ => null });
        pose.Validate();
        return pose;
    }

    public void Verify(CameraPose actual)
    {
        if (Math.Abs(Angle(Yaw - actual.Yaw)) > .0001 || Math.Abs(Pitch - actual.Pitch) > .0001 ||
            Math.Abs(Distance - actual.Distance) > .01 || Math.Abs(X - actual.X) > .01 ||
            Math.Abs(Y - actual.Y) > .01 || Math.Abs(Z - actual.Z) > .01 || Follow != actual.Follow ||
            Foot != actual.Foot || Math.Abs((Lens ?? AetherFrame.Lens.Usual) - (actual.Lens ?? AetherFrame.Lens.Usual)) > .0001)
            throw new InvalidDataException($"Camera readback differs from the requested view. Received {actual}.");
    }
}
