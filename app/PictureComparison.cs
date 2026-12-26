using System.Buffers.Binary;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace AetherFrame;

/// <summary>One set of pictures against each of several earlier sets. No engine or game files needed.</summary>
public sealed class PictureComparison
{
    internal const int Threshold = 24, ToneThreshold = 8;
    // Without a counted change, two runs of the same files had up to 0.19% over ToneThreshold.
    internal const double SlightPercent = .25;
    internal const string Slight = "Slightly different", Absent = "The character is in neither picture";
    static readonly StringComparer Names = StringComparer.OrdinalIgnoreCase;
    readonly string current;
    readonly string[] earlier;
    readonly HashSet<string>[] baselines;
    readonly HashSet<string> captured = new(Names);

    // This option belongs to the whole command, even when jobs have their own packages.
    internal static PictureComparison? Extract(ref string[] words)
    {
        int at = Array.FindIndex(words, w => Names.Equals(w, "--compare-with"));
        if (at < 0) return null;
        if (at == 0 || words[0].StartsWith("--")) throw new ArgumentException("Give the current picture folder first, then --compare-with <earlier folder>...");
        int end = at + 1;
        while (end < words.Length && !words[end].StartsWith("--")) end++;
        if (words[end..].Contains("--compare-with", Names)) throw new ArgumentException("List all earlier folders after one --compare-with.");
        var comparison = new PictureComparison(words[0], words[(at + 1)..end]);
        words = [.. words[..at], .. words[end..]];
        return comparison;
    }

    internal sealed record Crop(int X, int Y, int Left, int Top, int Width, int Height, string File);
    internal sealed record Pair(string Picture, int Baseline, string Status, string? Detail = null)
    {
        /// <summary>Where the earlier picture has another path, in a folder of --every-option.</summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? EarlierPicture { get; init; }
        internal string Earlier => EarlierPicture ?? Picture;
        public int Width { get; init; }
        public int Height { get; init; }
        public string Mask { get; init; } = "None";
        public int ComparedPixels { get; init; }
        public int RawChangedPixels { get; init; }
        public int ChangedPixels { get; init; }
        /// <summary>The two parts of ChangedPixels where only one side has a mask. Lamps and leaves count in the background.</summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public int? ChangedOnCharacter { get; init; }
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public int? ChangedInBackground { get; init; }
        public double PerMille => ComparedPixels == 0 ? 0 : 1000.0 * ChangedPixels / (Width * Height);
        internal bool Failed => ComparedPixels == 0 && Status != Absent;
        internal double Rank => ComparedPixels == 0 ? 0 : 1000.0 * (ChangedOnCharacter ?? ChangedPixels) / (Width * Height);
        internal string Said => ChangedOnCharacter is { } on
            ? FormattableString.Invariant($"{on} px on the character ({Rank:0.####} per mille), {ChangedInBackground} px in the background")
            : FormattableString.Invariant($"{ChangedPixels} px ({PerMille:0.####} per mille)");
        public int TonePixels { get; init; }
        public double TonePercent => ComparedPixels == 0 ? 0 : 100.0 * TonePixels / ComparedPixels;
        internal string Tone => TonePercent is > 0 and < .01 ? "<0.01%" : FormattableString.Invariant($"{TonePercent:0.##}%");
        public int UncroppedPixels { get; init; }
        public Crop[] Crops { get; init; } = [];
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public Pair? Heatmap { get; init; }
    }

    // Validate all earlier sets before starting a capture. A job name is part of the picture's identity.
    public PictureComparison(string folder, params string[] previous)
    {
        static string Full(string path) => Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        current = Full(folder);
        earlier = [.. previous.Select(Full)];
        if (earlier.Length == 0) throw new ArgumentException("Give --compare-with one or more earlier picture folders.");
        static bool Inside(string path, string folder) => path.StartsWith(Path.EndsInDirectorySeparator(folder) ? folder : folder + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
        bool Archive(string path) => Names.Equals(Path.GetDirectoryName(path), current) && JobList.IsEarlier(Path.GetFileName(path));
        if (earlier.Distinct(Names).Count() != earlier.Length || earlier.Any(e =>
                Names.Equals(e, current) || Inside(e, current) && !Archive(e) || Inside(current, e)))
            throw new ArgumentException("Give --compare-with separate folders or an earlier YYYYMMDD-HHMMSS folder of the current run.");
        baselines = [.. earlier.Select(Index)];
    }

    static HashSet<string> Index(string root)
    {
        if (!Directory.Exists(root)) throw new DirectoryNotFoundException($"No picture folder at {root}.");
        HashSet<string> pictures = new(Names);
        void Visit(string folder)
        {
            // Turns.Hold opens the marker exclusively. A leftover file alone is harmless.
            string marker = Path.Combine(folder, ".in-use");
            if (File.Exists(marker))
            {
                try { using var check = File.OpenRead(marker); }
                catch (FileNotFoundException) { } // The run just ended.
                catch (IOException e) when ((e.HResult & 0xFFFF) == 32)
                { throw new IOException($"A picture run is still working in {folder}.", e); }
            }
            foreach (string file in Directory.EnumerateFiles(folder, "*.png"))
            {
                string name = Path.GetFileName(file);
                if (Beside(name) || Names.Equals(name, "sheet.png") ||
                    name.StartsWith("sheet ", StringComparison.OrdinalIgnoreCase) && int.TryParse(Path.GetFileNameWithoutExtension(name)[6..], out _)) continue;
                pictures.Add(Path.GetRelativePath(root, file));
            }
            foreach (string child in Directory.EnumerateDirectories(folder))
                if (!JobList.IsEarlier(Path.GetFileName(child)) && !File.GetAttributes(child).HasFlag(FileAttributes.ReparsePoint) &&
                    !Path.GetFileName(child).StartsWith("picture-comparison-", StringComparison.OrdinalIgnoreCase)) Visit(child);
        }
        Visit(root);
        if (pictures.Count == 0) throw new ArgumentException($"No PNG pictures to compare in {root}.");
        return pictures;
    }

    // A mask, and a Parts picture without its key, belong to the picture beside them.
    static bool Beside(string name) => name.EndsWith(".mask.png", StringComparison.OrdinalIgnoreCase) || name.EndsWith(".plain.png", StringComparison.OrdinalIgnoreCase);

    // A folder reused for a capture may still contain pictures that weren't asked for this time.
    internal void Taken(string file) { if (!Beside(file)) captured.Add(Path.GetRelativePath(current, file)); }
    internal bool CompareCaptured() => Compare(captured);

    public bool Compare() => Compare(Index(current));

    // The picture command and regression runs name their unpainted views differently.
    internal static string? Inspection(string picture)
    {
        const string ordinary = ", original.png", regression = "-original.png";
        if (picture.EndsWith(ordinary, StringComparison.OrdinalIgnoreCase)) return picture[..^ordinary.Length] + ".png";
        // Any other name, such as boots-original.png, is a picture of its own.
        if (picture.EndsWith("-before" + regression, StringComparison.OrdinalIgnoreCase) || picture.EndsWith("-after" + regression, StringComparison.OrdinalIgnoreCase))
            return picture[..^regression.Length] + ".png";
        return null;
    }

    /// <summary>The same path on both sides first. Then folders of --every-option that are called something else because a group came or went.</summary>
    List<(string? Now, string? Then)> Match(HashSet<string> pictures, HashSet<string> then, List<PictureOptions.Match> folders)
    {
        List<(string? Now, string? Then)> found = [];
        HashSet<string> used = new(Names);
        foreach (string now in pictures)
        {
            string[] old = then.Contains(now) ? [now] : [.. folders.Where(f => Names.Equals(f.Current, Path.GetDirectoryName(now)))
                .Select(f => Path.Combine(f.Earlier, Path.GetFileName(now))).Where(then.Contains)];
            foreach (string? name in old.DefaultIfEmpty(null)) found.Add((now, name));
            used.UnionWith(old);
        }
        return [.. found.Concat(then.Where(t => !used.Contains(t)).Select(t => ((string?)null, (string?)t))).OrderBy(p => p.Item1 ?? p.Item2, Names)];
    }

    // Changed ones first, and last what couldn't be compared.
    const int Skipped = 5;
    static int Order(string status) => Array.IndexOf(["Changed", PictureFindings.Partly, Slight, PictureFindings.Near, "Equal"], status) is >= 0 and var at ? at : Skipped;

    bool Compare(HashSet<string> pictures)
    {
        string folder = Directory.CreateDirectory(Path.Combine(current, $"picture-comparison-{DateTime.Now:yyyyMMdd-HHmmss-fffffff}")).FullName;
        List<Pair> pairs = [];
        List<PictureFindings.Finding> findings = [];
        List<PictureOptions.Match> renamed = [];
        HashSet<string> parts = new(Names);
        var compared = new bool[earlier.Length];
        var checks = new PictureFindings();
        for (int i = 0; i < earlier.Length; i++)
        {
            static HashSet<string> Folders(HashSet<string> files) => files.Select(f => Path.GetDirectoryName(f)!).ToHashSet(Names);
            var folders = PictureOptions.Pair(current, Folders(pictures), earlier[i], Folders(baselines[i]), i);
            renamed.AddRange(folders);
            foreach (var (now, then) in Match(pictures, baselines[i], folders))
            {
                string name = (now ?? then)!;

                // What a check painted over its picture isn't a change of the clothes. Only its numbers say something.
                string? check = checks.Check(new[] { now == null ? null : Path.Combine(current, now), then == null ? null : Path.Combine(earlier[i], then) }.OfType<string>());
                if (check == "Parts")
                {
                    parts.Add(name);
                    compared[i] |= now != null && then != null;
                }
                else if (check != null)
                {
                    var finding = now == null || then == null ? new(name, i, check, now == null ? "Only earlier" : "Only current")
                        : checks.Compare(check, name, i, Path.Combine(earlier[i], then), Path.Combine(current, now));
                    findings.Add(finding with { EarlierPicture = Other(now, then) });
                    compared[i] |= Order(finding.Status) < Skipped;
                }
                else if (now == null || then == null) pairs.Add(new(name, i, now == null ? "Only earlier" : "Only current"));
                else
                {
                    var pair = ReadPair(now, then, pairs.Count + 1);
                    if (Inspection(now) is { } marked && Inspection(then) is { } old && pictures.Contains(marked) && baselines[i].Contains(old))
                        pair = pair with { Heatmap = ReadPair(marked, old, null) };
                    pairs.Add(pair);
                    compared[i] |= pair.ComparedPixels > 0 || pair.Status == Absent;
                }
            }

            static string? Other(string? now, string? then) => now == null || then == null || Names.Equals(now, then) ? null : then;
            Pair ReadPair(string now, string then, int? number)
            {
                Pair pair;
                try { pair = Measure(now, then, i, folder, number); }
                catch (Exception e) when (e is IOException or InvalidDataException or FileFormatException or NotSupportedException or UnauthorizedAccessException or OverflowException)
                {
                    pair = new(now, i, "Unreadable", e.Message);
                }
                return pair with { EarlierPicture = Other(now, then) };
            }
        }


        var ranked = pairs.OrderBy(p => Order(p.Status)).ThenByDescending(p => p.Rank).ThenByDescending(p => p.PerMille)
            .ThenByDescending(p => p.Status == Slight ? p.TonePercent : 0).ThenBy(p => p.Picture, Names).ThenBy(p => p.Baseline).ToArray();
        var found = findings.OrderBy(f => Order(f.Status)).ThenByDescending(f => f.ChangedPixels).ThenBy(f => f.Picture, Names).ThenBy(f => f.Baseline).ToArray();
        int changed = ranked.Count(p => p.Status == "Changed"), slight = ranked.Count(p => p.Status == Slight), equal = ranked.Count(p => p.Status == "Equal");
        int differ = found.Count(f => f.Status == "Changed"), partly = found.Count(f => f.Status == PictureFindings.Partly), near = found.Count(f => f.Status == PictureFindings.Near), same = found.Count(f => f.Status == "Equal");
        string[] usual = PictureFindings.Usual(found.Where(f => Order(f.Status) < Skipped).Select(f => f.Check));
        var report = new
        {
            Current = current, Earlier = earlier, Threshold, ToneThreshold, SlightPercent, Changed = changed, SlightlyDifferent = slight, Equal = equal,
            NotCompared = ranked.Length - changed - slight - equal,
            HeatmapsNotCompared = ranked.Count(p => p.Heatmap is { Failed: true }),
            FindingsChanged = differ, FindingsPartlyCompared = partly, FindingsNearlySame = near, FindingsEqual = same, FindingsNotCompared = found.Length - differ - partly - near - same,
            PartsLeftOut = parts.Count,
            Method = "Pairs are photographs. A pixel changes if any RGB channel differs by more than Threshold. PerMille is of the full frame. " +
                "TonePercent is the percentage of compared pixels over ToneThreshold. Without a changed pixel, more than SlightPercent is slightly different. " +
                "With one mask, ChangedOnCharacter ranks before ChangedInBackground. UncroppedPixels counts changes outside all crops. " +
                "Findings compares the numbers of the checks. Heatmap counts the pixels of a painted check with its caption, and ranks nothing. " +
                "X and Y start at the upper left. Baseline indexes Earlier from zero.",
            FindingsMethod = usual,
            Pairs = ranked, Findings = found, PairedByOptions = renamed
        };
        File.WriteAllText(Path.Combine(folder, "comparison.json"), JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true }));
        string[] options = [.. renamed.GroupBy(r => r.Baseline).Select(PictureOptions.Said)];
        string leftOut = parts.Count == 0 ? "" : $"{(parts.Count == 1 ? "1 Parts picture was" : $"{parts.Count} Parts pictures were")} left out. Parts only colours the pieces, so compare the photographs of the same views.";
        ComparisonPage.Write(folder, current, earlier, ranked, found, [.. options, .. leftOut == "" ? [] : new[] { leftOut }]);
        Console.WriteLine($"Compared with saved pictures, over {Threshold} RGB levels. Earlier on the left, current on the right.");
        for (int i = 0; i < earlier.Length; i++) Console.WriteLine($"  [{i + 1}] {earlier[i]}");
        foreach (string line in options) Console.WriteLine(line);
        foreach (var pair in ranked)
        {
            string result = pair.Crops is [var first, ..] ? $"{pair.Said} at {first.X},{first.Y}" : pair.Status;
            string note = pair.ComparedPixels > 0 ? $"mask: {pair.Mask}, {pair.Tone} over {ToneThreshold}" : pair.Detail ?? "";
            if (pair.UncroppedPixels > 0) note += $", {pair.UncroppedPixels} changed px outside crops";
            if (pair.EarlierPicture is { } other) note += $", earlier {Path.GetDirectoryName(other)}";
            Console.WriteLine($"  [{pair.Baseline + 1}] {result}  {pair.Picture}  {note}");
            if (pair.Heatmap is { Failed: true } heat) Console.WriteLine($"      {heat.Picture}  {heat.Status} {heat.Detail}");
        }
        if (ranked.Any(p => p.ComparedPixels > 0 && p.Mask != "Both"))
            Console.WriteLine("Some pairs lack one or both masks. Hair, tail and leaves may count. A single mask excludes hair and tail on its side and keeps the background.");
        if (found.Where(f => f.Status != "Equal" || f.Detail != null).ToArray() is { Length: > 0 } told)
        {
            Console.WriteLine("Findings of the checks, earlier -> current.");
            foreach (var finding in told)
            {
                bool counts = finding.Status == "Changed";
                // A small difference needs no line. What could not be compared does.
                var listed = finding.Faults.Where(f => f.Counts || f.Note != null).ToArray();
                string[] said = [counts ? "" : finding.Status, finding.Text == "" && counts ? "Same totals" : finding.Text, finding.Picture,
                    finding.EarlierPicture is { } other ? $"earlier {Path.GetDirectoryName(other)}" : "", finding.Detail ?? ""];
                Console.WriteLine($"  [{finding.Baseline + 1}] {string.Join("  ", said.Where(s => s != ""))}");
                foreach (var fault in listed.Take(6)) Console.WriteLine($"      {fault}");
                if (listed.Length > 6) Console.WriteLine($"      and {listed.Length - 6} more, in comparison.json");
            }
            foreach (string line in usual) Console.WriteLine(line);
        }
        if (leftOut != "") Console.WriteLine(leftOut);
        List<string> counted = [];
        if (ranked.Length > 0 || found.Length == 0)
            counted.Add($"{changed} {(changed == 1 ? "photograph" : "photographs")} changed, {(slight > 0 ? $"{slight} slightly different, " : "")}{equal} equal, {report.NotCompared} not compared.");
        if (found.Length > 0)
            counted.Add($"{differ} {(differ == 1 ? "finding differs" : "findings differ")}, {(partly > 0 ? $"{partly} partly compared, " : "")}{near} nearly the same, {same} equal, {report.FindingsNotCompared} not compared.");
        Console.WriteLine(string.Join(" ", counted));
        if (report.HeatmapsNotCompared is > 0 and var skipped)
            Console.WriteLine($"Could not read {skipped} {(skipped == 1 ? "picture of a check" : "pictures of checks")}.");
        Console.WriteLine(Path.Combine(folder, "comparison.html"));
        return report.HeatmapsNotCompared == 0 && compared.All(c => c) &&
            !ranked.Select(p => p.Status).Concat(found.Select(f => f.Status)).Any(s => s is "Unreadable" or "Different size" or "No comparable pixels");
    }

    internal static BitmapFrame ReadPng(FileStream file)
    {
        // WIC can silently fill in missing rows. Walk the chunks to the complete final IEND. Some programs write more behind it.
        ReadOnlySpan<byte> end = [0, 0, 0, 0, .. "IEND"u8, 0xae, 0x42, 0x60, 0x82];
        Span<byte> head = stackalloc byte[end.Length];     // length, name and at least a checksum
        for (long at = 8; ; at += 12L + BinaryPrimitives.ReadUInt32BigEndian(head))
        {
            if (at > file.Length - head.Length) throw new InvalidDataException($"Incomplete PNG at {file.Name}.");
            file.Position = at;
            file.ReadExactly(head);
            if (head.SequenceEqual(end)) break;
            if (head[4..8].ContainsAnyExceptInRange((byte)'A', (byte)'z')) throw new InvalidDataException($"Damaged PNG at {file.Name}.");
        }
        file.Position = 0;
        return new PngBitmapDecoder(file, BitmapCreateOptions.PreservePixelFormat | BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.OnDemand).Frames[0];
    }

    sealed record Image(int Width, int Height, byte[] Pixels, byte[]? Mask)
    {
        public static Image Open(string path)
        {
            using var file = File.OpenRead(path);
            var image = ReadPng(file);
            int width = image.PixelWidth, height = image.PixelHeight;
            var pixels = new byte[checked(width * height * 3)];
            new FormatConvertedBitmap(image, PixelFormats.Bgr24, null, 0).CopyPixels(pixels, width * 3, 0);
            return new(width, height, pixels, ComparisonMask.Read(path, width, height));
        }
    }

    Pair Measure(string name, string then, int baseline, string folder, int? number)
    {
        var a = Image.Open(Path.Combine(earlier[baseline], then));
        var b = Image.Open(Path.Combine(current, name));
        int w = a.Width, h = a.Height;
        if (w != b.Width || h != b.Height) return new(name, baseline, "Different size", $"{w} × {h} and {b.Width} × {b.Height}");
        string mask = a.Mask == null ? b.Mask == null ? "None" : "Current" : b.Mask == null ? "Earlier" : "Both";
        if (mask == "Both" && ComparisonMask.Empty(a.Mask!) && ComparisonMask.Empty(b.Mask!)) return new(name, baseline, Absent) { Width = w, Height = h, Mask = mask };
        // A single mask can't tell a lamp that swings from a ribbon that is gone. Count what lies on her apart.
        byte[]? hers = mask is "Current" or "Earlier" ? a.Mask ?? b.Mask : null, onHer = hers == null || number == null ? null : new byte[w * h];
        var changed = number.HasValue ? new byte[w * h] : null;
        int raw = 0, count = 0, her = 0, tone = 0, compared = 0;
        for (int i = 0, j = 0; i < w * h; i++, j += 3)
        {
            int delta = Math.Max(Math.Abs(a.Pixels[j] - b.Pixels[j]),
                Math.Max(Math.Abs(a.Pixels[j + 1] - b.Pixels[j + 1]), Math.Abs(a.Pixels[j + 2] - b.Pixels[j + 2])));
            if (delta > Threshold) raw++;
            if (!ComparisonMask.Include(a.Mask, b.Mask, i)) continue;
            compared++;
            if (delta > ToneThreshold) tone++;
            if (delta <= Threshold) continue;
            if (changed != null) changed[i] = 1;
            count++;
            if (hers == null || !ComparisonMask.OnHer(hers, i)) continue;
            if (onHer != null) onHer[i] = 1;
            her++;
        }
        List<Crop> crops = [];
        int remaining = count;
        while (changed != null && remaining > 0 && crops.Count < 3)
        {
            var (x, y) = Densest(her > 0 && crops.Count == 0 ? onHer! : changed, w, h);
            int size = Math.Min(Math.Min(w, h), Math.Clamp(w / 3, 256, 576));
            int left = Math.Clamp(x - size / 2, 0, w - size), top = Math.Clamp(y - size / 2, 0, h - size);
            string file = $"pair-{number:D4}-{crops.Count + 1}.png";
            crops.Add(new(x, y, left, top, size, size, file));
            var joined = new byte[size * size * 6];
            for (int row = 0; row < size; row++)
            {
                int start = (top + row) * w + left;
                Buffer.BlockCopy(a.Pixels, start * 3, joined, row * size * 6, size * 3);
                Buffer.BlockCopy(b.Pixels, start * 3, joined, row * size * 6 + size * 3, size * 3);
                for (int i = start; i < start + size; i++) { remaining -= changed[i]; changed[i] = 0; }
            }
            var image = BitmapSource.Create(2 * size, size, 96, 96, PixelFormats.Bgr24, null, joined, size * 6);
            using var output = File.Create(Path.Combine(folder, file));
            new PngBitmapEncoder { Frames = [BitmapFrame.Create(image)] }.Save(output);
        }
        return new(name, baseline, compared == 0 ? "No comparable pixels" : count > 0 ? "Changed" : 100.0 * tone / compared > SlightPercent ? Slight : "Equal")
        {
            Width = w, Height = h, ComparedPixels = compared, ChangedPixels = count, RawChangedPixels = raw,
            ChangedOnCharacter = hers == null ? null : her, ChangedInBackground = hers == null ? null : count - her,
            TonePixels = tone, UncroppedPixels = remaining, Crops = [.. crops], Mask = mask
        };
    }

    // Slide a square over the changes, keeping only the last few rows' column sums.
    // The centre of mass within the busiest square also locates a single changed pixel exactly.
    static (int X, int Y) Densest(byte[] dots, int width, int height)
    {
        int side = Math.Min(Math.Min(width, height), Math.Max(9, width / 16));
        int best = 0, left = 0, top = 0;
        var columns = new int[width];
        for (int y = 0; y < height; y++)
        {
            int sum = 0;
            for (int x = 0; x < width; x++)
            {
                columns[x] += dots[y * width + x];
                if (y >= side) columns[x] -= dots[(y - side) * width + x];
                sum += columns[x];
                if (x >= side) sum -= columns[x - side];
                if (x >= side - 1 && y >= side - 1 && sum > best) (best, left, top) = (sum, x - side + 1, y - side + 1);
            }
        }
        long sx = 0, sy = 0;
        for (int y = top; y < top + side; y++)
            for (int x = left; x < left + side; x++)
                if (dots[y * width + x] != 0) { sx += x; sy += y; }
        return ((int)(sx / best), (int)(sy / best));
    }
}
