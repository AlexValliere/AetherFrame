using System.Buffers.Binary;
using System.IO;
using System.Text;
using Lumina;
using Lumina.Data;
using Lumina.Excel;

namespace AetherFrame;

/// <summary>How many frames each animation has for one race, read from the benchmark's own files. The engine isn't needed.</summary>
internal sealed class ClipLengths(Lazy<GameData> benchmark)
{
    readonly Dictionary<(int Motion, int Race), int?> counts = [];
    readonly Dictionary<string, Dictionary<string, double>?> animations = [];

    /// <summary>A range is valid only if its last frame exists on every wearer, even for a loop.</summary>
    public string Check(IEnumerable<(int Id, string Asked, int First, int Last)> ranges, (string Name, int Race)[] people,
        List<string> errors, Action<string> report)
    {
        List<string> shown = [], unknown = [];
        foreach (var (id, asked, first, last) in ranges)
        {
            string motion = Motion.All.First(m => m.Id == id).Name;
            string frames = first == last ? $"{first}" : $"{first}-{last}";
            foreach (var group in people.GroupBy(p => Frames(id, p.Race)))
            {
                string who = people.Length == 1 ? "" : $" for {string.Join(", ", group.Select(p => p.Name))}";
                if (group.Key is not { } count)
                {
                    unknown.Add(motion + who);
                    shown.Add($"{motion} {frames}{who} (length not checked)");
                }
                else if (last >= count) errors.Add($"\"{asked}\": {motion} has frames 0 to {count - 1}{who}.");
                else shown.Add($"{motion} {frames} of 0-{count - 1}{who}");
            }
        }
        if (unknown.Count > 0) report($"Note: Clip length not checked for {string.Join(", ", unknown.Distinct())}. The engine will check the frame.");
        return string.Join(", ", shown);
    }

    /// <summary>Frames as in MotionSample.Count. A missing or unreadable archive leaves verification to the engine.</summary>
    public int? Frames(int motion, int race)
    {
        if (counts.TryGetValue((motion, race), out int? known)) return known;
        try { known = Find(motion, race); }
        catch (Exception) { known = null; } // Even opening the archives can fail.
        return counts[(motion, race)] = known;
    }

    int? Find(int motion, int race)
    {
        var sheet = benchmark.Value.Excel.GetSheet<RawRow>(Language.None, "ActionTimeline");
        string key = sheet.GetRow((uint)motion).ReadStringColumn(6).ExtractText();
        if (benchmark.Value.GetFile($"chara/action/{key}.tmb")?.Data is not { } tmb || Clip(tmb) is not { } clip) return null;
        foreach (int r in Races(race))
            foreach (string pap in new[] { key, "resident/idle", "resident/move_a", "resident/move_b" })
            {
                string path = $"chara/human/c{r:d4}/animation/a0001/bt_common/{pap}.pap";
                if (Durations(path)?.TryGetValue(clip, out double seconds) == true)
                    return seconds is > 0 and < int.MaxValue / 30 ? Math.Max(1, (int)Math.Round(seconds * 30)) : null;
            }
        return null;
    }

    /// <summary>A race without a file of its own moves like its parent in human.pbd.</summary>
    static IEnumerable<int> Races(int race)
    {
        for (int r = race; ; r = r switch { 1201 => 1101, 1501 => 901, 201 => 101, _ => r / 100 % 2 == 0 ? 201 : 101 })
        {
            yield return r;
            if (r == 101) yield break;
        }
    }

    /// <summary>Use the timeline for the name of the body animation only. Its own duration can be for another race.</summary>
    static string? Clip(byte[] tmb)
    {
        if (!tmb.AsSpan().StartsWith("TMLB"u8)) return null;
        int count = I32(tmb, 8);
        for (int i = 0, at = 12; i < count; i++)
        {
            int size = I32(tmb, at + 4);
            if (size < 8 || size > tmb.Length - at) return null;
            if (tmb.AsSpan(at, size).StartsWith("C010"u8))
            {
                if (size < 36) return null;
                string name = Text(tmb, checked(at + 8 + I32(tmb, at + 32)));
                if (name.StartsWith("cb", StringComparison.Ordinal)) return name;
            }
            at += size;
        }
        return null;
    }

    /// <summary>A resident PAP often carries several motions. Its directory indexes bindings, not animation objects.</summary>
    Dictionary<string, double>? Durations(string path)
    {
        if (animations.TryGetValue(path, out var known)) return known;
        if (benchmark.Value.GetFile(path)?.Data is not { } pap) return animations[path] = null;
        if (!pap.AsSpan().StartsWith("pap "u8)) throw new InvalidDataException("Not a PAP file.");
        int count = BinaryPrimitives.ReadUInt16LittleEndian(pap.AsSpan(8)), info = I32(pap, 14), havok = I32(pap, 18);
        var lengths = new Tags(pap, havok).Durations();
        var found = new Dictionary<string, double>();
        for (int i = 0; i < count; i++)
            found[Text(pap, info + 40 * i)] = lengths[BinaryPrimitives.ReadUInt16LittleEndian(pap.AsSpan(info + 40 * i + 34))];
        return animations[path] = found;
    }

    static int I32(byte[] d, int at) => BinaryPrimitives.ReadInt32LittleEndian(d.AsSpan(at));
    static string Text(byte[] d, int at) => Encoding.ASCII.GetString(d, at, Array.IndexOf(d, (byte)0, at) - at);

    /// <summary>Havok's binary tag file. It describes its own types, so every value can be passed over without knowing it.</summary>
    sealed class Tags(byte[] data, int at)
    {
        sealed record Field(string Name, int Kind, int Size, string Type);
        sealed record Type(string Name, List<Field> Fields);

        readonly List<string> strings = ["", ""];
        readonly List<Type?> types = [null];
        readonly List<double?> durations = [null]; // indexed by object number, null for non-animations
        readonly Dictionary<int, int> bindings = []; // binding object to animation object
        int[] order = []; // binding objects in container order

        ReadOnlySpan<byte> Take(int size)
        {
            var bytes = data.AsSpan(at, size);
            at += size;
            return bytes;
        }

        public List<double> Durations()
        {
            if (BinaryPrimitives.ReadUInt64LittleEndian(Take(8)) != 0xD011FACECAB00D1E) throw new InvalidDataException("Not a Havok tag file.");
            for (; ; )
                switch (Int())
                {
                    case 1:
                        int version = Int();
                        if (version is not (3 or 5)) throw new InvalidDataException($"Havok tag file version {version}.");
                        if (version == 5) { String(); Take(6); }
                        break;
                    case 2:
                        string name = String();
                        Int();
                        var parent = types[Int()];
                        List<Field> fields = [.. parent?.Fields ?? []];
                        for (int n = Count(); n > 0; n--)
                        {
                            string field = String();
                            int kind = Int();
                            fields.Add(new(field, kind, (kind & 0x20) != 0 ? Count() : 0, (kind & 15) is 8 or 9 ? String() : ""));
                        }
                        types.Add(new(name, fields));
                        break;
                    case 4: Object(types[Int()]!); break;
                    case 7: return [.. order.Select(b => durations[bindings[b]]!.Value)];
                    case var tag: throw new InvalidDataException($"Unknown Havok tag {tag}.");
                }
        }

        void Object(Type type)
        {
            int number = durations.Count;
            durations.Add(null);
            foreach (var field in Given(type))
            {
                int start = at;
                int[] refs = Value(field);
                if (field.Name == "duration" && field.Kind == 3) durations[number] = BinaryPrimitives.ReadSingleLittleEndian(data.AsSpan(start));
                if (type.Name == "hkaAnimationBinding" && field.Name == "animation") bindings[number] = refs[0];
                if (type.Name == "hkaAnimationContainer" && field.Name == "bindings") order = refs;
            }
        }

        // A bit for each inherited and declared field tells whether it is present in this object.
        IEnumerable<Field> Given(Type type)
        {
            var all = type.Fields;
            int bits = at;
            Take((all.Count + 7) / 8);
            return all.Where((_, i) => (data[bits + i / 8] >> i % 8 & 1) != 0);
        }

        int[] Value(Field f, int depth = 0)
        {
            if ((f.Kind & 0x10) != 0) return Many(f, Count(), depth);
            if ((f.Kind & 0x20) != 0) return [.. Enumerable.Range(0, f.Size).SelectMany(_ => One(f, depth))];
            return One(f, depth);
        }

        int[] One(Field f, int depth)
        {
            if (depth > 64) throw new InvalidDataException("Invalid Havok nesting.");
            switch (f.Kind & 15)
            {
                case 1: Take(1); break;
                case 2: Int(); break;
                case 3: Take(4); break;
                case 4 or 5 or 6 or 7: Take(16 * ((f.Kind & 15) - 3)); break;
                case 8: return [Int()];
                case 9: foreach (var inner in Given(types.First(t => t?.Name == f.Type)!)) Value(inner, depth + 1); break;
                case 10: String(); break;
                case var kind: throw new InvalidDataException($"Unknown Havok value {kind}.");
            }
            return [];
        }

        /// <summary>An array holds each field of all its members together.</summary>
        int[] Many(Field f, int count, int depth)
        {
            if (depth > 64) throw new InvalidDataException("Invalid Havok nesting.");
            switch (f.Kind & 15)
            {
                case 1: Take(count); return [];
                case 2: Int(); for (int i = 0; i < count; i++) Int(); return [];
                case 4: Take(checked(4 * Count() * count)); return [];
                case 9:
                    foreach (var inner in Given(types.First(t => t?.Name == f.Type)!))
                        if ((inner.Kind & 0x30) == 0) Many(inner, count, depth + 1);
                        else for (int i = 0; i < count; i++) Value(inner, depth + 1);
                    return [];
                default: return [.. Enumerable.Range(0, count).SelectMany(_ => One(f, depth))];
            }
        }

        int Count()
        {
            int n = Int();
            return n >= 0 && n <= data.Length ? n : throw new InvalidDataException("Invalid Havok array size.");
        }

        /// <summary>The lowest bit is the sign, the highest says that more follows.</summary>
        int Int()
        {
            int b = data[at++], value = b >> 1 & 63, negative = b & 1;
            for (int shift = 6; (b & 128) != 0; shift += 7)
            {
                b = data[at++];
                if (shift > 27 || shift == 27 && b > 15) throw new InvalidDataException("Invalid Havok integer.");
                value |= (b & 127) << shift;
            }
            return negative != 0 ? -value : value;
        }

        string String()
        {
            int length = Int();
            if (length <= 0) return strings[-length];
            strings.Add(Encoding.ASCII.GetString(Take(length)));
            return strings[^1];
        }
    }
}
