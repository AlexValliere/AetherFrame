using System.Buffers.Binary;
using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using Lumina.Misc;

namespace AetherFrame;

/// <summary>Installs the shared scenes into Setup's disposable benchmark copy.</summary>
static class ShareScenes
{
    record Room(string Path, string? Blob, string? Template, Part[]? Parts);
    /// <summary>A piece of a file made from one of the game's: own bytes, a span of the original, or a table of the original renumbered.</summary>
    internal record Part(int Offset, int Length, string? Hex, int[]? Rows);
    static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public static int Run(string[] args)
    {
        try
        {
            if (args.Length != 2) throw new ArgumentException("Expected a staged benchmark folder and the installed game's sqpack folder.");
            var benchmark = new DirectoryInfo(args[0]);
            var stage = benchmark.Parent;
            if (benchmark.Name != "benchmark" || stage?.Parent is null || !stage.Name.StartsWith(".setup-") ||
                !Guid.TryParseExact(stage.Name[7..], "N", out _) ||
                !Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory).Equals(stage.Parent.FullName, StringComparison.OrdinalIgnoreCase))
                throw new IOException("Scene preparation needs the new benchmark copy created by Setup.");
            string stock = Path.Combine(benchmark.FullName, "game", "sqpack");
            string live = Path.TrimEndingDirectorySeparator(Path.GetFullPath(args[1]));
            if (live.Equals(stock, StringComparison.OrdinalIgnoreCase) || !Directory.Exists(live))
                throw new IOException("Select the installed game's sqpack folder as the scene source.");
            using var zip = ZipFile.OpenRead(Path.Combine(AppContext.BaseDirectory, "runtime", "scenes.zip"));
            Install(zip, stock, live);
            return 0;
        }
        catch (Exception e) { Console.Error.WriteLine(e.Message); return 1; }
    }

    static T ReadJson<T>(ZipArchive zip, string name)
    {
        using var entry = (zip.GetEntry(name) ?? throw new InvalidDataException($"Missing {name}")).Open();
        return JsonSerializer.Deserialize<T>(entry, Json) ?? throw new InvalidDataException($"Empty {name}");
    }

    static string Category(string path)
    {
        // All categories used by New Gridania and the rooms ship in the stock benchmark.
        return path.Split('/')[0] switch
        {
            "bgcommon" => "010000",
            "bg" when path.StartsWith("bg/ffxiv/", StringComparison.Ordinal) => "020000",
            "shader" => "050000",
            "sound" => "070000",
            "vfx" => "080000",
            _ => throw new InvalidDataException($"Unknown scene archive for {path}")
        };
    }

    /// <summary>The archives of one sqpack folder, each opened when a path first needs it.</summary>
    internal sealed class Archives(string root) : IDisposable
    {
        readonly Dictionary<string, SceneArchive> open = [];

        public SceneArchive Of(string path)
        {
            string category = Category(path);
            if (!open.TryGetValue(category, out var archive))
                open[category] = archive = new SceneArchive(Path.Combine(root, "ffxiv", category + ".win32"));
            return archive;
        }

        public void Save() { foreach (var archive in open.Values) archive.Save(); }
        public void Dispose() { foreach (var archive in open.Values) archive.Dispose(); }
    }

    internal static byte[] Rebuild(byte[] template, Part[] parts)
    {
        using var result = new MemoryStream();
        foreach (var piece in parts)
        {
            if (piece.Hex is not null) result.Write(Convert.FromHexString(piece.Hex));
            else if (piece.Rows is null) result.Write(template, piece.Offset, piece.Length);
            else
            {
                // Pairs of a key and a number: those with one of these numbers stay, and get its place in the list.
                var places = piece.Rows.Select((number, i) => (number, i)).ToDictionary(p => p.number, p => p.i);
                byte[] pair = new byte[8];
                for (int at = piece.Offset; at < piece.Offset + piece.Length; at += 8)
                {
                    if (!places.TryGetValue(Int(template, at + 4), out int place)) continue;
                    template.AsSpan(at, 4).CopyTo(pair);
                    SetInt(pair, 4, place);
                    result.Write(pair);
                }
            }
        }
        return result.ToArray();
    }

    static void Install(ZipArchive zip, string stock, string live)
    {
        using var sources = new Archives(live);
        using var targets = new Archives(stock);
        foreach (var room in ReadJson<Room[]>(zip, "rooms.json"))
        {
            byte[] packed;
            if (room.Blob is not null)
            {
                var entry = zip.GetEntry(room.Blob) ?? throw new InvalidDataException($"Missing {room.Blob}");
                using var data = entry.Open();
                packed = new byte[checked((int)entry.Length)];
                data.ReadExactly(packed);
            }
            else
            {
                if (room.Template is null || room.Parts is null) throw new InvalidDataException("Room has no template.");
                packed = PackStandard(Rebuild(UnpackStandard(targets.Of(room.Template).Read(room.Template)), room.Parts));
            }
            targets.Of(room.Path).Append(room.Path, packed);
        }
        foreach (string path in ReadJson<string[]>(zip, "gridania.json"))
        {
            var target = targets.Of(path);
            if (!target.Contains(path)) target.Append(path, sources.Of(path).Read(path));
        }
        targets.Save();
    }

    const int Alignment = 128;
    static int Aligned(int size) => checked((size + Alignment - 1) / Alignment * Alignment);
    static int Int(byte[] data, int at) => BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(at));
    static void SetInt(byte[] data, int at, int value) => BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(at), value);

    // The templates (level, environment, material and shaders) are standard SqPack files.
    internal static byte[] UnpackStandard(byte[] packed)
    {
        if (Int(packed, 4) != 2) throw new InvalidDataException("Unsupported room template type.");
        using var raw = new MemoryStream(Int(packed, 8));
        int header = Int(packed, 0), blocks = Int(packed, 20);
        for (int i = 0; i < blocks; i++)
        {
            int block = checked(header + Int(packed, 24 + i * 8));
            int compressed = Int(packed, block + 8), length = Int(packed, block + 12);
            int data = checked(block + Int(packed, block));
            if (compressed == 32000) raw.Write(packed, data, length);
            else
            {
                using var input = new MemoryStream(packed, data, compressed);
                using var deflate = new DeflateStream(input, CompressionMode.Decompress);
                deflate.CopyTo(raw);
            }
        }
        if (raw.Length != Int(packed, 8)) throw new InvalidDataException("Incomplete stock room template.");
        return raw.ToArray();
    }

    static byte[] PackStandard(byte[] raw)
    {
        const int blockSize = 16000;
        int count = (raw.Length + blockSize - 1) / blockSize;
        int header = Aligned(24 + count * 8);
        using var packed = new MemoryStream();
        packed.SetLength(header);
        packed.Position = header;
        for (int i = 0; i < count; i++)
        {
            int length = Math.Min(blockSize, raw.Length - i * blockSize);
            int block = (int)packed.Position, stored = Aligned(16 + length);
            packed.SetLength(block + stored);
            byte[] data = packed.GetBuffer();
            SetInt(data, 24 + 8 * i, block - header);
            BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(28 + 8 * i), (ushort)stored);
            BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(30 + 8 * i), (ushort)length);
            SetInt(data, block, 16);
            SetInt(data, block + 8, 32000);
            SetInt(data, block + 12, length);
            Array.Copy(raw, i * blockSize, data, block + 16, length);
            packed.Position = block + stored;
        }
        byte[] file = packed.ToArray();
        SetInt(file, 0, header);
        SetInt(file, 4, 2);
        SetInt(file, 8, raw.Length);
        SetInt(file, 12, (file.Length - header) / Alignment);
        SetInt(file, 16, (file.Length - header) / Alignment);
        SetInt(file, 20, count);
        return file;
    }

    /// <summary>A full-path index2 and its dat files. Only an Append call opens a file for writing.</summary>
    internal sealed class SceneArchive : IDisposable
    {
        readonly string prefix;
        readonly byte[] index;
        readonly int tableStart, tableSize;
        readonly SortedDictionary<uint, uint> entries = [];
        readonly Dictionary<int, FileStream> readers = [];
        FileStream? output;
        int last;

        public SceneArchive(string path)
        {
            prefix = path;
            index = File.ReadAllBytes(prefix + ".index2");
            tableStart = Int(index, 0x408);
            tableSize = Int(index, 0x40c);
            for (int i = tableStart; i < tableStart + tableSize; i += 8)
                entries[(uint)Int(index, i)] = (uint)Int(index, i + 4);
        }

        public bool Contains(string path) => entries.ContainsKey(Crc32.Get(path));

        public byte[] Read(string path)
        {
            if (!entries.TryGetValue(Crc32.Get(path), out uint record))
                throw new FileNotFoundException($"The game data does not contain {path}.");
            int number = (int)(record >> 1 & 7);
            if (!readers.TryGetValue(number, out var file))
                readers[number] = file = new FileStream(prefix + ".dat" + number, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            file.Position = (record & ~15u) * 8L;
            byte[] header = new byte[24];
            file.ReadExactly(header);
            long size = Int(header, 0) + Alignment * (long)Int(header, 16);
            if (size < header.Length || size - header.Length > file.Length - file.Position)
                throw new InvalidDataException($"Incomplete game data for {path}.");
            byte[] packed = new byte[checked((int)size)];
            header.CopyTo(packed, 0);
            file.ReadExactly(packed.AsSpan(header.Length));
            return packed;
        }

        public void Append(string path, byte[] packed)
        {
            if (output is null)
            {
                while (File.Exists(prefix + ".dat" + (last + 1))) last++;
                output = new FileStream(prefix + ".dat" + last, FileMode.Open, FileAccess.Write, FileShare.Read);
                output.Position = output.Length;
            }
            output.Position = (output.Position + Alignment - 1) / Alignment * Alignment;
            entries[Crc32.Get(path)] = checked((uint)(output.Position / 8)) | ((uint)last << 1);
            output.Write(packed);
        }

        public void Save()
        {
            if (output is null) return;
            long end = (output.Length + Alignment - 1) / Alignment * Alignment;
            output.SetLength(end);
            output.Position = 0x40c;
            output.Write(BitConverter.GetBytes(checked((uint)((end - 0x800) / Alignment))));
            output.Dispose();
            output = null;
            byte[] table = new byte[entries.Count * 8];
            int i = 0;
            foreach (var (hash, pointer) in entries)
            {
                SetInt(table, i, (int)hash);
                SetInt(table, i + 4, (int)pointer);
                i += 8;
            }
            SetInt(index, 0x40c, table.Length);
            foreach (int field in new[] { 0x454, 0x49c, 0x4e4 })
                if (Int(index, field) != 0) SetInt(index, field, checked(Int(index, field) + table.Length - tableSize));
            SHA1.HashData(table).CopyTo(index, 0x410);
            SHA1.HashData(index.AsSpan(0x400, 0x3c0)).CopyTo(index, 0x7c0);
            using var file = File.Create(prefix + ".index2");
            file.Write(index.AsSpan(0, tableStart));
            file.Write(table);
            file.Write(index.AsSpan(tableStart + tableSize));
        }

        public void Dispose()
        {
            output?.Dispose();
            foreach (var file in readers.Values) file.Dispose();
        }
    }
}
