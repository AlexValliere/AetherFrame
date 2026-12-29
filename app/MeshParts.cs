using System.Buffers.Binary;
using System.IO;
using System.Numerics;
using System.Text;
using System.Text.RegularExpressions;

namespace AetherFrame;

/// <summary>Selectable islands in an equipment MDL. Only the preview's triangle indices change.</summary>
internal sealed class MeshParts
{
    public sealed record Part(string Id, string Group, string Label, string Material, string Region, int Triangles)
    {
        /// <summary>"left" or "right" for what is all on one side of her, such as one shoe of a pair.</summary>
        public string Side => Label.Split(' ')[0] is "left" or "right" ? Label.Split(' ')[0] : "";
        public bool Is(string selector)
        {
            bool Same(string key) => key.Length > 0 && key.Equals(selector, StringComparison.OrdinalIgnoreCase);
            string slot = Id.Split('.')[0];
            return Same(Id) || Same(Group) || Same(slot) || Same(Region) || Same(Material.TrimStart('/')) || Same(Material) ||
                   Side.Length > 0 && (Same(Side) || Same($"{slot}.{Side}"));
        }
    }
    public IReadOnlyList<Part> Parts => parts;

    readonly byte[] source;
    readonly SkinSections? sections;
    readonly List<Part> parts = [];
    readonly List<List<int>> triangles = []; // byte offsets, including noncontiguous runs in a draw
    // Islands of a mesh share its layout. Wait for mesh selection before indexing corners.
    readonly List<Layout> layouts = [];
    (int Start, int Count, int Meshes, int Values) shapes;      // where the tables of the shapes begin, and how many entries each has

    public byte[] Hide(IReadOnlySet<string> ids)
    {
        var copy = (byte[])source.Clone();
        for (int i = 0; i < parts.Count; ++i)
            if (ids.Contains(parts[i].Id))
                foreach (int at in triangles[i])
                {
                    // Keep the draw, submesh offsets and numbering. The triangle has zero area.
                    copy[at + 2] = copy[at + 4] = copy[at];
                    copy[at + 3] = copy[at + 5] = copy[at + 1];
                }
        return copy;
    }

    static void Check(bool valid, string what)
    {
        if (!valid) throw new InvalidDataException($"Invalid equipment model {what}.");
    }

    static void Range(int start, int count, int end)
        => Check(start >= 0 && count >= 0 && start <= end - count, "range");

    int U16(int at) => BinaryPrimitives.ReadUInt16LittleEndian(source.AsSpan(at, 2));
    int Int(int at) => BinaryPrimitives.ReadInt32LittleEndian(source.AsSpan(at, 4));

    public MeshParts(byte[] model, string slot, SkinSections? sections = null, SourceLookup? sources = null)
    {
        source = model;
        this.sections = sections;
        try { Read(slot); }
        catch (OverflowException e) { throw new InvalidDataException("Equipment model offset overflow.", e); }
        if (sources != null) IndexSources(sources);
    }

    void Read(string slot)
    {
        checked
        {
            Range(0, 68, source.Length);
            int version = Int(0), declarations = U16(12);
            Check(version is 0x01000005 or 0x01000006 && source[64] is >= 1 and <= 3, "header");
            int runtime = 68 + Int(4), end = runtime + Int(8);
            Check(runtime >= 68 + declarations * 136 && end <= source.Length, "metadata");
            int names = 68 + declarations * 136 + 8;
            Range(names - 8, 8, end);
            int nameBytes = Int(names - 4), header = names + nameBytes;
            Range(names, nameBytes, end);
            Range(header, 56, end);
            int meshCount = U16(header + 4), materialCount = U16(header + 10);
            int boneCount = U16(header + 12), tableCount = U16(header + 14);
            int lods = header + 56 + 32 * U16(header + 24);
            int meshes = lods + 180 + ((source[header + 27] & 16) != 0 ? 120 : 0);
            int materials = meshes + 36 * meshCount + 4 * U16(header + 6) + 20 * source[header + 26]
                + 16 * U16(header + 8) + 12 * U16(header + 38);
            int bones = materials + 4 * materialCount, tables = bones + 4 * boneCount;
            bool legacy = version == 0x01000005;
            int tableEnd = tables + (legacy ? 132 * tableCount : 4 * tableCount + 2 * U16(header + 44));
            Range(lods, tableEnd - lods, end);
            shapes = (tableEnd, U16(header + 16), U16(header + 18), U16(header + 20));

            string Name(int at)
            {
                int offset = Int(at);
                Range(offset, 1, nameBytes);
                int start = names + offset, zero = Array.IndexOf(source, (byte)0, start, header - start);
                Check(zero >= start, "name");
                return Encoding.UTF8.GetString(source, start, zero - start);
            }

            string[] Palette(int index)
            {
                if (index == ushort.MaxValue || tableCount == 0) return [];
                Check(index < tableCount, "palette");
                // v5 has a fixed array of 64 shorts. v6 points into a shared pool in 4-byte units.
                int at = tables + (legacy ? 132 : 4) * index;
                int count = legacy ? Int(at + 128) : U16(at + 2);
                int start = legacy ? at : at + 4 * U16(at);
                Check(count >= 0 && count <= (legacy ? 64 : 256), "palette size");
                Range(start, count * 2, tableEnd);
                var result = new string[count];
                for (int i = 0; i < count; ++i)
                {
                    int bone = U16(start + 2 * i);
                    Check(bone < boneCount, "bone");
                    result[i] = Name(bones + 4 * bone);
                }
                return result;
            }

            for (int lod = 0; lod < source[64]; ++lod)
            {
                int first = U16(lods + lod * 60), count = U16(lods + lod * 60 + 2);
                Range(first, count, Math.Min(meshCount, declarations));
                if (count == 0) continue;
                int vertices = Int(16 + 4 * lod), vertexBytes = Int(40 + 4 * lod);
                int indices = Int(28 + 4 * lod), indexBytes = Int(52 + 4 * lod);
                Range(vertices, vertexBytes, source.Length);
                Range(indices, indexBytes, source.Length);
                Check(vertices >= end && indices >= vertices + vertexBytes, "LOD buffers");
                for (int i = first; i < first + count; ++i)
                {
                    int mesh = meshes + i * 36, size = Int(mesh + 4);
                    if (size == 0) continue;
                    int start = Int(mesh + 16) * 2, material = U16(mesh + 8);
                    Range(start, size * 2, indexBytes);
                    Check(size % 3 == 0 && material < materialCount, "triangle draw");
                    Split(slot, i, lod, mesh, 68 + 136 * i, vertices, vertexBytes, indices + start, size,
                        Name(materials + 4 * material), Palette(U16(mesh + 14)));
                }
            }
        }
    }

    // Skin in a top can include both arms, torso and neck. A UV seam often cuts one region in two.
    // Classify skin by summed weight on the three corners, never by material order or a coordinate box.
    internal static string RegionOf(string bone)
    {
        string side = bone.EndsWith("_l", StringComparison.Ordinal) ? "left-" :
                      bone.EndsWith("_r", StringComparison.Ordinal) ? "right-" : "";
        return (side.Length == 0 ? bone : bone[..^2]) switch
        {
            "j_kubi" or "j_kao" => "neck",
            "j_ude_a" or "n_hkata" => side + "upper-arm",
            "j_ude_b" or "n_hhiji" or "n_hte" => side + "forearm",
            "j_te" or "j_oya_a" or "j_oya_b" or "j_hito_a" or "j_hito_b" or "j_naka_a" or "j_naka_b"
                or "j_kusu_a" or "j_kusu_b" or "j_ko_a" or "j_ko_b" => side + "hand",
            "j_asi_a" or "j_asi_b" or "j_asi_c" or "n_hiza" or "n_hhiza" => side + "leg",
            "j_asi_d" or "j_asi_e" or "j_asi_f" => side + "foot",
            "j_kosi" or "j_sebo_a" or "j_sebo_b" or "j_sebo_c" or "j_sako" or "j_mune" => "torso",
            _ => "skin"
        };
    }

    readonly record struct Field(int Start, int Stride, int Type, int Size)
    {
        public int At(int vertex) => Start + vertex * Stride;
    }

    sealed record Layout(string Slot, int Mesh, int Lod, int VertexCount, int Start, int Indices,
        Field Position, Field Weights, Field Joints, string[] Palette);

    Vector3 Bind(Field position, int v)
    {
        int p = position.At(v);
        float Axis(int i) => position.Type == 14 ? (float)BitConverter.ToHalf(source, p + 2*i) : BitConverter.ToSingle(source, p + 4*i);
        return new(Axis(0), Axis(1), Axis(2));
    }

    SourceLookup.Corner Corner(Layout layout, int v)
    {
        var weights = new List<SourceLookup.Weight>();
        if (layout.Palette.Length != 0)
            for (int j = 0; j < layout.Weights.Size; ++j)
            {
                int w = source[layout.Weights.At(v) + j];
                if (w == 0) continue;
                int b = source[layout.Joints.At(v) + j];
                weights.Add(new(layout.Palette[b], w));
            }
        return new(v, weights.ToArray());
    }

    public void IndexSources(SourceLookup lookup, IReadOnlySet<string>? hidden = null)
    {
        Layout? last = null;
        SourceLookup.Corner?[] cache = [];
        for (int i = 0; i < parts.Count; ++i)
        {
            if (hidden?.Contains(parts[i].Id) == true) continue;
            var layout = layouts[i];
            if (!ReferenceEquals(last, layout))
            {
                cache = new SourceLookup.Corner?[layout.VertexCount];
                last = layout;
            }
            SourceLookup.Corner Get(int v) => cache[v] ??= Corner(layout, v);
            var draw = new SourceLookup.Source(layout.Slot, layout.Lod, layout.Mesh, parts[i]);
            foreach (int at in triangles[i])
            {
                int a = U16(at), b = U16(at + 2), c = U16(at + 4);
                lookup.Add(draw, (at - layout.Indices) / 6,
                    Bind(layout.Position, a), Bind(layout.Position, b), Bind(layout.Position, c),
                    Get(a), Get(b), Get(c));
            }
        }
    }

    /// <summary>
    /// Adds the triangles as the game changes them for another type of brows, eyes, nose, cheeks or mouth. Such a shape gives some corners
    /// another vertex of the same mesh. It can change every triangle of the brows, and then the game draws none that IndexSources knows.
    /// </summary>
    /// <remarks>One shape at a time. A triangle that two of them change stays unmatched, and the others still name its mesh.
    /// The corners come without their bones. Only names need these triangles, and Split has checked no vertex that a shape alone uses.</remarks>
    public void IndexShapes(SourceLookup lookup)
    {
        var (start, count, meshCount, valueCount) = shapes;
        int meshes = start + 16 * count, values = meshes + 12 * meshCount;
        if (count == 0 || values + 4 * valueCount > source.Length) return;
        var drawn = new Dictionary<(int Lod, int Start), Layout>();
        var owner = new Dictionary<int, int>();         // the island of each triangle
        for (int i = 0; i < parts.Count; ++i)
        {
            drawn[(layouts[i].Lod, layouts[i].Start)] = layouts[i];
            foreach (int at in triangles[i]) owner[at] = i;
        }
        for (int shape = start; shape < meshes; shape += 16)
            for (int lod = 0; lod < source[64]; ++lod)
            {
                int first = U16(shape + 4 + 2 * lod), last = Math.Min(first + U16(shape + 10 + 2 * lod), meshCount);
                for (int mesh = meshes + 12 * first; mesh < meshes + 12 * last; mesh += 12)
                {
                    int changes = Int(mesh + 4), from = Int(mesh + 8);
                    if (from < 0 || changes < 0 || from > valueCount - changes || !drawn.TryGetValue((lod, Int(mesh)), out var layout)) continue;
                    var changed = new Dictionary<int, int[]>();
                    for (int value = values + 4 * from; value < values + 4 * (from + changes); value += 4)
                    {
                        int index = U16(value), vertex = U16(value + 2), at = layout.Indices + index / 3 * 6;
                        if (vertex >= layout.VertexCount || !owner.TryGetValue(at, out int i) || !ReferenceEquals(layouts[i], layout)) continue;
                        if (!changed.TryGetValue(at, out var corners)) changed[at] = corners = [U16(at), U16(at + 2), U16(at + 4)];
                        corners[index % 3] = vertex;
                    }
                    foreach (var (at, corners) in changed)
                    {
                        Vector3 At(int corner) => Bind(layout.Position, corner);
                        Vector3 a = At(corners[0]), b = At(corners[1]), c = At(corners[2]);
                        // A shape can fold a triangle away, or change only its normals. The one that isn't changed is known already.
                        if (a == b || b == c || c == a || a == At(U16(at)) && b == At(U16(at + 2)) && c == At(U16(at + 4))) continue;
                        lookup.Add(new(layout.Slot, layout.Lod, layout.Mesh, parts[owner[at]]), (at - layout.Indices) / 6, a, b, c,
                            new(corners[0], []), new(corners[1], []), new(corners[2], []));
                    }
                }
            }
    }

    /// <summary>
    /// How high the lowest corner is, and what can touch the ground first when the foot turns: the lowest corner of each few centimetres
    /// of the sole, with the bone that it goes along with.
    /// </summary>
    /// <param name="fit">Where a bone takes a corner when the game fits the model onto another people.</param>
    public (float Low, List<(string Bone, Vector3 At)> Points) Soles(Func<string, Vector3, Vector3> fit)
    {
        const float Stretch = .03f, Curve = .02f;       // the heel and the toes curve up from the sole
        Dictionary<(string, int, int), Vector3> lowest = [];
        for (int i = 0; i < parts.Count; ++i)
        {
            var layout = layouts[i];
            if (layout.Lod != 0) continue;
            foreach (int v in triangles[i].SelectMany(at => new[] { U16(at), U16(at + 2), U16(at + 4) }).Distinct())
            {
                var at = Bind(layout.Position, v);
                var weights = Corner(layout, v).Weights;
                if (weights.Length == 0) continue;
                at = weights.Aggregate(Vector3.Zero, (sum, w) => sum + w.Packed * fit(w.Bone, at)) / weights.Sum(w => w.Packed);
                var key = (weights.MaxBy(w => w.Packed).Bone, (int)MathF.Floor(at.X / Stretch), (int)MathF.Floor(at.Z / Stretch));
                if (!lowest.TryGetValue(key, out var known) || at.Y < known.Y) lowest[key] = at;
            }
        }
        float low = lowest.Count == 0 ? 0 : lowest.Values.Min(p => p.Y);
        return (low, [.. lowest.Where(p => p.Value.Y < low + Curve).OrderBy(p => p.Value.Y).Select(p => (p.Key.Item1, p.Value))]);
    }

    sealed class Island
    {
        public readonly List<int> Faces = [];
        public readonly Dictionary<int, long> Support = [];
        public float MinX = float.PositiveInfinity, MaxX = float.NegativeInfinity;
        public double SumY;
    }

    void Split(string slot, int meshIndex, int lod, int mesh, int declaration, int vertices, int vertexBytes,
        int indices, int count, string material, string[] palette)
    {
        int vertexCount = U16(mesh);
        Field Element(int usage)
        {
            for (int i = declaration; i < declaration + 136 && source[i] != 255; i += 8)
            {
                if (source[i + 3] != usage || source[i + 4] != 0) continue;
                int stream = source[i], offset = source[i + 1], type = source[i + 2];
                Check(stream < 3, "vertex stream");
                int stride = source[mesh + 32 + stream], start = Int(mesh + 20 + 4 * stream);
                int size = usage == 0 ? type switch { 2 => 12, 3 => 16, 14 => 8, _ => 0 }
                                      : type switch { 5 or 8 => 4, 17 => 8, _ => 0 };
                Check(size != 0 && offset + size <= stride, "vertex format");
                Range(start, stride * vertexCount, vertexBytes);
                return new(vertices + start + offset, stride, type, size);
            }
            return default;
        }
        Field position = Element(0), weights = Element(1), joints = Element(2);
        Check(vertexCount > 0 && position.Size > 0 && weights.Size == joints.Size, "vertex declaration");
        bool skin = Regex.IsMatch(material, @"(?:^|/)mt_c\d{4}b\d{4}_[^/]+\.mtrl$", RegexOptions.IgnoreCase);
        var layout = new Layout(slot, meshIndex, lod, vertexCount, Int(mesh + 16), indices, position, weights, joints, palette);
        string group = $"{slot}.{meshIndex + 1}";
        var regions = palette.Select(RegionOf).ToArray();
        var keys = regions.Append("skin").Distinct().ToArray();
        var regionIds = regions.Select(r => Array.IndexOf(keys, r)).ToArray();
        int[] votes = new int[keys.Length];

        // Union only vertices actually shared by triangles in this mesh. Do not join touching layers.
        int[] parent = Enumerable.Range(0, vertexCount).ToArray();
        int Root(int v)
        {
            while (v != parent[v]) { parent[v] = parent[parent[v]]; v = parent[v]; }
            return v;
        }
        for (int at = indices; at < indices + count * 2; at += 6)
        {
            int a = U16(at), b = U16(at + 2), c = U16(at + 4);
            Check(a < vertexCount && b < vertexCount && c < vertexCount, "triangle index");
            if (!skin) { parent[Root(b)] = Root(a); parent[Root(c)] = Root(a); }
        }

        var islands = new Dictionary<int, Island>();
        var order = new List<int>();
        for (int at = indices; at < indices + count * 2; at += 6)
        {
            int key = Root(U16(at));
            if (skin)
            {
                Array.Clear(votes);
                key = Array.IndexOf(keys, "skin");
                for (int k = 0; k < 3; ++k)
                {
                    int v = U16(at + k * 2);
                    for (int j = 0; j < weights.Size; ++j)
                    {
                        int w = source[weights.At(v) + j], b = source[joints.At(v) + j];
                        if (w == 0 || palette.Length == 0) continue;
                        Check(b < palette.Length, "joint");
                        votes[regionIds[b]] += w;
                    }
                }
                for (int j = 0; j < votes.Length; ++j) if (votes[j] > votes[key]) key = j;
                sections?.Add(Bind(position, U16(at)), Bind(position, U16(at + 2)), Bind(position, U16(at + 4)), keys[key]);
            }
            if (!islands.TryGetValue(key, out var island))
            {
                islands[key] = island = new Island();
                order.Add(key);
            }
            island.Faces.Add(at);
            for (int k = 0; k < 3; ++k)
            {
                int v = U16(at + k * 2);
                var point = Bind(position, v);
                Check(float.IsFinite(point.X) && float.IsFinite(point.Y) && float.IsFinite(point.Z), "position");
                island.MinX = Math.Min(point.X, island.MinX);
                island.MaxX = Math.Max(point.X, island.MaxX);
                island.SumY += point.Y;
                for (int j = 0; j < weights.Size; ++j)
                {
                    int w = source[weights.At(v) + j], b = source[joints.At(v) + j];
                    if (w == 0 || palette.Length == 0) continue;
                    Check(b < palette.Length, "joint");
                    island.Support[b] = island.Support.GetValueOrDefault(b) + w;
                }
            }
        }
        for (int i = 0; i < order.Count; ++i)
        {
            var island = islands[order[i]];
            string region = skin ? keys[order[i]] : "";
            string where = skin ? region.Replace('-', ' ') : island.MinX > 0 ? "left" : island.MaxX < 0 ? "right" : "centre";
            string label = $"{where} · {island.SumY * 1000 / (3 * island.Faces.Count):F0} mm";
            if (island.Support.Count != 0) label += " · " + palette[island.Support.MaxBy(p => p.Value).Key];
            if (lod > 0) label += $" · LOD {lod}";
            parts.Add(new($"{group}.{i + 1}", group, label, material, region, island.Faces.Count));
            triangles.Add(island.Faces);
            layouts.Add(layout);
        }
    }
}
