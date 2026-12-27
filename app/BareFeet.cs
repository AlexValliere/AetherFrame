using System.Buffers.Binary;
using System.Globalization;
using System.IO;
using System.Numerics;
using System.Text;

namespace AetherFrame;

/// <summary>
/// The soles of feet without shoes. The game has none: its own bare feet stand in sandals. Bibo+, and socks made for it, leave out the
/// sandals, and the feet two centimetres over the ground. The engine lets the character down onto these soles.
/// </summary>
internal static class BareFeet
{
    const float Least = .015f, Most = .035f;        // the game's own feet are 10 to 29 mm up in their sandals, and those are at 0
    const string FitTable = "chara/xls/bonedeformer/human.pbd";

    /// <summary>The soles as the engine's lift command takes them: how high they are at rest, then points with their bones. Nothing with shoes.</summary>
    /// <param name="made">The people that the model is made for, as in 201.</param>
    /// <param name="read">Reads a file of the benchmark copy.</param>
    public static string Soles(byte[] model, int made, int wearer, Func<string, byte[]?> read)
    {
        try
        {
            var fits = made == wearer || read(FitTable) is not { } table ? [] : Fits(table, made, wearer);
            var (low, soles) = new MeshParts(model, "sho").Soles((bone, at) =>
            {
                foreach (var fit in fits) if (fit.TryGetValue(bone, out var m)) at = Vector3.Transform(at, m);
                return at;
            });
            return low is < Least or > Most ? "" : string.Create(CultureInfo.InvariantCulture, $" {low:0.#####} ") +
                string.Join(' ', soles.Select(s => string.Create(CultureInfo.InvariantCulture, $"{s.Bone} {s.At.X:0.#####} {s.At.Y:0.#####} {s.At.Z:0.#####}")));
        }
        catch (InvalidDataException) { return ""; }
    }

    /// <summary>
    /// How the game fits a model made for one people onto another, bone by bone, in the order to apply. The table is a tree: each people says how
    /// to get there from the one above it. Nothing if the model's people isn't above the wearer.
    /// </summary>
    internal static List<Dictionary<string, Matrix4x4>> Fits(byte[] table, int made, int wearer)
    {
        int I32(int at) => BinaryPrimitives.ReadInt32LittleEndian(table.AsSpan(at));
        int U16(int at) => BinaryPrimitives.ReadUInt16LittleEndian(table.AsSpan(at));
        List<Dictionary<string, Matrix4x4>> fits = [];
        try
        {
            int count = I32(0), tree = 4 + 12 * count;
            int people = Enumerable.Range(0, count).Select(i => 4 + 12 * i).First(at => U16(at) == wearer);
            while (U16(people) != made)
            {
                if (I32(people + 4) is > 0 and var start) fits.Insert(0, Bones(start));
                int above = U16(tree + 8 * U16(people + 2));
                if (above == ushort.MaxValue || fits.Count > count) return [];
                people = 4 + 12 * U16(tree + 8 * above + 6);
            }
            return fits;
        }
        catch (Exception e) when (e is ArgumentOutOfRangeException or InvalidOperationException) { throw new InvalidDataException("Unknown table of fits.", e); }

        Dictionary<string, Matrix4x4> Bones(int start)
        {
            int count = I32(start), rows = start + 4 + (2 * count + 3 & ~3);
            Dictionary<string, Matrix4x4> bones = [];
            for (int i = 0; i < count; i++)
            {
                var name = table.AsSpan(start + U16(start + 4 + 2 * i));
                float V(int k) => BitConverter.ToSingle(table, rows + 48 * i + 4 * k);
                // three rows for columns on the right. Vector3.Transform takes the opposite
                bones[Encoding.ASCII.GetString(name[..name.IndexOf((byte)0)])] = new(V(0), V(4), V(8), 0, V(1), V(5), V(9), 0, V(2), V(6), V(10), 0, V(3), V(7), V(11), 1);
            }
            return bones;
        }
    }
}
