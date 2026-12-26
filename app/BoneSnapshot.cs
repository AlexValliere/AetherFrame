using System.Globalization;
using System.IO;
using System.Text.Json;

namespace AetherFrame;

/// <summary>One picture's skeleton after physics. Positions are in native metres, rotations in XYZW order.</summary>
internal sealed record BoneSnapshot(MotionSample Time, float[] CharacterScale, BoneSnapshot.Bone[] Bones)
{
    internal sealed record Bone(string Name, int Partial, int Index, string? Parent, int? ParentIndex,
        float[] Position, float[] Rotation, float[] Scale);

    public byte[] Json(string? clip) => JsonSerializer.SerializeToUtf8Bytes(new
    {
        Clip = clip, Time.Motion, Time.Frame, Time.Count, Time.Seconds, CharacterScale, Bones
    });

    static int Integer(string text) =>
        int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int n) ? n :
            throw new InvalidDataException("Invalid bone index from the engine.");

    static float[] Vector(string[] fields, int start, int count = 3)
    {
        var values = new float[count];
        for (int i = 0; i < count; ++i)
            if (!float.TryParse(fields[start + i], NumberStyles.Float, CultureInfo.InvariantCulture, out values[i]) || !float.IsFinite(values[i]))
                throw new InvalidDataException("Invalid bone transform from the engine.");
        return values;
    }

    public static BoneSnapshot Parse(string payload)
    {
        var rows = payload.Split('|');
        if (rows.Length < 3 || rows[1].Split(' ') is not { Length: 3 } scale)
            throw new InvalidDataException("The engine returned an incomplete skeleton.");
        var time = MotionSample.Parse(rows[0]);
        if (rows[0].Contains(',') || time.Motion is < 0 or > ushort.MaxValue || time.Seconds * 30 > int.MaxValue)
            throw new InvalidDataException("Invalid animation in the bone snapshot.");
        var size = Vector(scale, 0);
        if (size.Any(s => s <= 0)) throw new InvalidDataException("Invalid character scale from the engine.");

        // The face and hair each have a copy of the head. Parents are indexed within each partial skeleton.
        var bones = new Bone[rows.Length - 2];
        int partial = 0, first = 0;
        for (int b = 0; b < bones.Length; ++b)
        {
            var fields = rows[b + 2].Split(' ', 14);     // a name may contain spaces
            if (fields.Length != 14 || string.IsNullOrWhiteSpace(fields[13]))
                throw new InvalidDataException("The engine returned an incomplete bone.");
            int p = Integer(fields[0]), index = Integer(fields[1]), parent = Integer(fields[2]);
            if (p != partial)
            {
                if (b == 0 || p < partial) throw new InvalidDataException("Invalid partial skeleton order from the engine.");
                partial = p;
                first = b;
            }
            if (index != b - first || parent < -1 || parent >= index)
                throw new InvalidDataException($"Invalid bone hierarchy for {fields[13]}.");
            bones[b] = new(fields[13], partial, index, parent < 0 ? null : bones[first + parent].Name, parent < 0 ? null : parent,
                Vector(fields, 3), Vector(fields, 6, 4), Vector(fields, 10));
        }
        return new(time, size, bones);
    }
}
