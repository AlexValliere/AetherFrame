using System.Buffers.Binary;
using System.IO;
using System.Text;

namespace AetherFrame;

/// <summary>
/// A character saved by the game's or the benchmark's character creator, FFXIV_CHARA_01.dat and the like: her 26 appearance
/// bytes, her voice and a note. The layout and the checksum are the benchmark's own (it writes them at 0x140825a10).
/// </summary>
public sealed class CharacterFile
{
    const uint Magic = 0x2013FF14;
    /// <summary>The benchmark loads files up to version 7 and the game reads them too. The game itself now writes 8, which the benchmark refuses.</summary>
    const uint Version = 7;
    const int Size = 0xD4, Look = 0x10, VoiceAt = 0x2A, Time = 0x2C, Note = 0x30;

    public byte[] Bytes { get; init; } = new byte[26];
    public int Voice { get; init; }
    public string Name { get; init; } = "";
    public DateTime Saved { get; init; }

    public static string GameFolder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "My Games", "FINAL FANTASY XIV - A Realm Reborn");
    public static string BenchmarkFolder => GameFolder + " (Benchmark)";

    /// <summary>Null if it isn't a character file, or if it is damaged.</summary>
    public static CharacterFile? Read(string path)
    {
        byte[] data;
        try { data = File.ReadAllBytes(path); } catch (IOException) { return null; } catch (UnauthorizedAccessException) { return null; }
        if (data.Length < Size || BinaryPrimitives.ReadUInt32LittleEndian(data) != Magic || BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(8)) != Checksum(data)) return null;
        return new()
        {
            Bytes = data[Look..(Look + 26)],
            Voice = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(VoiceAt)),
            Name = Encoding.UTF8.GetString(data, Note, Size - Note).Split('\0')[0].Trim(),
            Saved = DateTimeOffset.FromUnixTimeSeconds(BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(Time))).LocalDateTime,
        };
    }

    public bool IsFemaleMiqote => Bytes[0] == 4 && Bytes[1] == 1;

    public void Write(string path)
    {
        var data = new byte[Size];
        BinaryPrimitives.WriteUInt32LittleEndian(data, Magic);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(4), Version);
        Bytes.CopyTo(data, Look);
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(VoiceAt), (ushort)Voice);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(Time), (uint)DateTimeOffset.Now.ToUnixTimeSeconds());
        byte[] note = Encoding.UTF8.GetBytes(Name.Trim());
        int length = note.Length;
        while (length > Size - Note - 1) length--;      // room for the closing zero, without cutting a character in two
        while (length > 0 && length < note.Length && (note[length] & 0xC0) == 0x80) length--;
        note.AsSpan(0, length).CopyTo(data.AsSpan(Note));
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(8), Checksum(data));
        File.WriteAllBytes(path, data);
    }

    /// <summary>Each byte after the header, shifted by its place modulo 24.</summary>
    static uint Checksum(byte[] data)
    {
        uint sum = 0;
        for (int i = 0; i < Size - Look; i++) sum ^= (uint)data[Look + i] << i % 24;
        return sum;
    }

    /// <summary>The next free name in a folder, as the game numbers them.</summary>
    public static string NextFree(string folder, string prefix = "FFXIV_CHARA_")
    {
        for (int i = 1; ; i++)
            if (!File.Exists(Path.Combine(folder, $"{prefix}{i:d2}.dat"))) return Path.Combine(folder, $"{prefix}{i:d2}.dat");
    }
}
