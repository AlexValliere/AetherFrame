using System.Globalization;
using System.IO;

namespace AetherFrame;

/// <summary>Angles in degrees, lengths in millimetres. Axes rotate with the character.</summary>
internal sealed record CameraPose(double Yaw, double Pitch, double Distance, double X, double Y, double Z, bool Follow)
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
    }

    public string Command()
    {
        Validate();
        return FormattableString.Invariant($"camera {Angle(Yaw)*Rad:R} {Pitch*Rad:R} {Distance/1000:R} {X/1000:R} {Y/1000:R} {Z/1000:R} {(Follow ? 1 : 0)}");
    }

    public static CameraPose Parse(string[] values)
    {
        if (values.Length is not (6 or 7) || (values.Length == 7 && !values[6].Equals("follow", StringComparison.OrdinalIgnoreCase)))
            throw new ArgumentException("Use --camera yaw pitch distance x y z [follow] in degrees and millimetres.");
        double N(int i) => double.Parse(values[i], NumberStyles.Float, CultureInfo.InvariantCulture);
        var pose = new CameraPose(N(0), N(1), N(2), N(3), N(4), N(5), values.Length == 7);
        pose.Validate();
        return pose;
    }

    public static CameraPose Read(string reply)
    {
        var a = reply.Split(' ');
        if (a.Length != 7 || a[6] is not ("0" or "1"))
            throw new InvalidDataException($"The renderer did not return a camera position. {reply}");
        double N(int i) => double.Parse(a[i], NumberStyles.Float, CultureInfo.InvariantCulture);
        // The native minimum distance of 0.03f rounds to just under 30 mm.
        var pose = new CameraPose(Angle(N(0)/Rad), N(1)/Rad, Math.Clamp(N(2)*1000, 30, 40000),
            N(3)*1000, N(4)*1000, N(5)*1000, a[6] == "1");
        pose.Validate();
        return pose;
    }

    public void Verify(CameraPose actual)
    {
        if (Math.Abs(Angle(Yaw - actual.Yaw)) > .0001 || Math.Abs(Pitch - actual.Pitch) > .0001 ||
            Math.Abs(Distance - actual.Distance) > .01 || Math.Abs(X - actual.X) > .01 ||
            Math.Abs(Y - actual.Y) > .01 || Math.Abs(Z - actual.Z) > .01 || Follow != actual.Follow)
            throw new InvalidDataException($"Camera readback differs from the requested view. Received {actual}.");
    }
}
