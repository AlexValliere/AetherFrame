using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows.Media.Imaging;
using static AetherFrame.RegressionScores;

namespace AetherFrame;

/// <summary>Paired native captures, with a new simulation lead-in for every case and repeat.</summary>
internal static class RegressionRun
{
    /// <param name="Given">How many of the outfits, the last ones, were given as packages. The others are a design's own. 0 for all.</param>
    internal sealed record Version(List<Outfit> Outfits, string[] Hide, int Given = 0)
    {
        public string Label => string.Join(" + ", Outfits.Select(o => Path.GetFileName(o.Source)));
        public object[] Manifest() => Outfits.Select(o => new
        {
            o.Name, o.Version, File = Path.GetFileName(o.Source),
            Sha256 = Hash(o.Source),
            Options = o.Groups.Select(g => new { g.Name, Enabled = g.Options.Where(p => p.On).Select(p => p.Name).ToArray() }).ToArray(),
            o.Dyes
        }).ToArray();

        static string? Hash(string path)
        {
            if (!File.Exists(path)) return null;
            using var input = File.OpenRead(path);
            return Convert.ToHexString(SHA256.HashData(input));
        }
    }

    internal sealed record View(string Name, string Command, CameraPose? Preset);
    internal sealed record Test(RegressionSuite.Case Case, int Id, BoneTurn[] Turns, View[] Views);
    sealed record Capture(string Picture, string Original, int Motion, MotionSample Time, CameraPose Camera,
        int Take, string Version, Dictionary<string, Sample> Regions, bool Unseen)
    {
        public Sample Region(string name) => Regions.GetValueOrDefault(name) ??
            new(Picture, Original, 0, 0, null, null, null, Unseen: Unseen);
    }

    /// <summary>Resolve the cases before starting the engine. A portable suite carries its own cameras.</summary>
    internal static Test[] Prepare(RegressionSuite suite, Dictionary<string, CameraPose> cameras, int wearer)
    {
        var presets = new Dictionary<string, CameraPose>(cameras, StringComparer.OrdinalIgnoreCase);
        foreach (var (key, camera) in suite.Cameras ?? []) presets[key] = camera;

        View Resolve(string name)
        {
            if (!name.StartsWith('@')) return new(name, Pictures.ViewOf(name, wearer), null);
            var (_, camera) = ViewWords.SavedCamera(name, presets);
            return new(name, camera.Command(), camera);
        }

        return suite.Cases.Select(c =>
        {
            var motion = Motion.Find(c.Motion)
                ?? throw new ArgumentException($"Unknown animation {c.Motion}.");
            var turns = c.Pose == null ? [] : Poses.Parse(c.Pose);
            return new Test(c, motion.Id, turns, c.Views.Select(Resolve).ToArray());
        }).ToArray();
    }

    /// <summary>One capture per frame and view, for both packages and each repeat.</summary>
    internal static long PictureCount(Test[] tests, int repeats) =>
        tests.Sum(t => (long)(t.Case.Last - t.Case.First + 1) * t.Views.Length) * repeats * 2;

    // Count each pixel exactly once. A shoulder improvement cannot mask a new leg contact.
    static Dictionary<string, Sample> Measure(FitMap map, MeshVisibility mesh, string picture, string original)
    {
        var groups = new Dictionary<string, (int Pixels, int Peak)>();
        for (int i = 0; i < map.Target.Length; i++)
        {
            if (map.Target[i] < 0) continue;
            string region = map.RegionAt(i, mesh.Sections);
            var (count, peak) = groups.GetValueOrDefault(region);
            groups[region] = (count + 1, count == 0 || map.Depth[i] > map.Depth[peak] ? i : peak);
        }
        return groups.ToDictionary(g => g.Key, g =>
        {
            var hit = ContactSource.At(map, mesh.Sources, g.Value.Peak)!;
            return new Sample(picture, original, g.Value.Pixels, hit.Visible.NormalDistanceMm,
                hit.X, hit.Y, hit.Target.Source?.PartId, hit.Target.NormalDistanceMm);
        });
    }

    public static async Task<string> Run(RegressionSuite suite, int repeats, string destination,
        Version before, Version after, byte[] look, IEnumerable<Slot> gear, bool headOnly, int? onlySet, bool hideTail,
        Dictionary<string, CameraPose> cameras, Func<string, Task<string>> send, Action<string> progress,
        CancellationToken cancel = default, bool withBones = false, Test[]? prepared = null)
    {
        if (prepared == null) // The studio doesn't go through picture job validation.
        {
            List<(string Character, string Version, List<Need> Needs)> lacks = [("", "before", []), ("", "after", [])];
            foreach (var (version, needs) in new[] { (before, lacks[0].Needs), (after, lacks[1].Needs) })
                Wardrobe.Commands(version.Outfits, gear, look, Display.Real, headOnly, onlySet, hideTail, needs: needs);
            if (Need.Tell(lacks, ", so the two versions can't be compared") is { Count: > 0 } why) throw new InvalidOperationException(string.Join(" ", why));
        }
        var tests = prepared ?? Prepare(suite, cameras, headOnly ? 0 : GearTables.RaceCode(look));
        var used = tests.SelectMany(t => t.Views).Where(v => v.Preset != null)
            .DistinctBy(v => v.Name, StringComparer.OrdinalIgnoreCase).ToDictionary(v => v.Name[1..], v => v.Preset!);
        suite = suite with { Cameras = used.Count == 0 ? null : used };
        string folder = Path.GetFullPath(destination);
        if (Directory.Exists(folder) && Directory.EnumerateFileSystemEntries(folder).Any())
            folder = Path.Combine(folder, $"comparison-{DateTime.Now:yyyyMMdd-HHmmss-fff}");
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "suite.json"), JsonSerializer.Serialize(suite, RegressionSuite.Options));
        var inputs = new { Before = before.Manifest(), After = after.Manifest(), BeforeHidden = before.Hide,
            AfterHidden = after.Hide, Race = GearTables.RaceCode(look), LookHash = Convert.ToHexString(SHA256.HashData(look)),
            headOnly, onlySet, hideTail };
        var captures = new Dictionary<(int Test, int Frame, int View), List<Capture>>();
        var lens = new Dictionary<(int Test, int View), CameraPose>();
        long total = PictureCount(tests, repeats);
        long done = 0;

        async Task<string> Ask(string command)
        {
            cancel.ThrowIfCancellationRequested();
            string reply = await send(command).WaitAsync(TimeSpan.FromSeconds(120));
            if (reply.StartsWith("error", StringComparison.OrdinalIgnoreCase)) throw new IOException(reply);
            return reply;
        }

        var temp = Directory.CreateTempSubdirectory("AetherFrame-Pair-");
        string path = Path.Combine(temp.FullName, "frame.bmp");
        try
        {
            foreach (var (version, label) in new[] { (before, "before"), (after, "after") })
            {
                var mesh = new MeshVisibility(version.Hide) { TraceSources = true };
                foreach (string line in Wardrobe.Commands(version.Outfits, gear, look, Display.Real, headOnly, onlySet, hideTail, mesh))
                    await Ask(line);
                string[] pieces = Pictures.Pieces(version.Outfits, version.Given, onlySet, headOnly);
                // A redraw can truncate the first motion lead-in while equipment loads.
                // Finish that redraw in an unscored idle frame on both packages.
                await Ask("pose clear");
                await Ask("play 3");
                await Ask(MotionSample.Seek(0, true));
                await Ask("picture " + path);
                await Poses.Check(tests.SelectMany(t => t.Turns), label, Ask);
                for (int r = 1; r <= repeats; ++r)
                for (int t = 0; t < tests.Length; ++t)
                {
                    var test = tests[t];
                    var c = test.Case;
                    await Ask(Pose.Command(test.Turns));
                    await Ask(Lists.Play(test.Id));
                    for (int f = c.First; f <= c.Last; ++f)
                    {
                        await Ask(MotionSample.Seek(f, f == c.First));
                        for (int v = 0; v < test.Views.Length; ++v)
                        {
                            var view = test.Views[v];
                            progress($"{++done}/{total}   {label}   ·   {c.Name}   ·   {c.Motion} {f}   ·   {view.Name}   ·   repeat {r}");
                            await Ask(view.Command);
                            var camera = CameraPose.Read(await Ask("camera"));
                            view.Preset?.Verify(camera);
                            if (lens.TryGetValue((t, v), out var prior)) prior.Verify(camera);
                            else lens[(t, v)] = camera;
                            var (_, actual, bones) = await Pictures.Capture(Ask, "trace " + path, withBones);
                            actual.Verify(test.Id, f);
                            if (c.Last >= actual.Count) throw new ArgumentException($"{c.Motion} ends at {actual.Count - 1}.");
                            string stem = $"case-{t+1:D2}-f{f:D4}-v{v+1:D2}-r{r:D2}-{label}";
                            string picture = stem + ".png", original = stem + "-original.png";
                            var overlay = new FitOverlay(path, names: (mesh.Sections, mesh.Sources), pieces: pieces);
                            overlay.Save(Path.Combine(folder, picture));
                            using (var file = File.Create(Path.Combine(folder, original)))
                                new PngBitmapEncoder { Frames = { BitmapFrame.Create(overlay.Original) } }.Save(file);
                            if (bones != null)
                            {
                                File.WriteAllBytes(Path.Combine(folder, stem + ".bones.json"), bones);
                                File.WriteAllBytes(Path.Combine(folder, stem + "-original.bones.json"), bones);
                            }
                            var groups = Measure(overlay.Map, mesh, picture, original);
                            if (!captures.TryGetValue((t, f, v), out var list)) captures[(t, f, v)] = list = [];
                            list.Add(new(picture, original, test.Id, actual, camera, r, label, groups, overlay.Unseen));
                        }
                    }
                }
            }
        }
        finally
        {
            File.Delete(path);
            File.Delete(path + ".fit");
            temp.Delete();
        }

        var rows = new List<Row>();
        foreach (var ((t, frame, v), samples) in captures)
        {
            var c = tests[t].Case;
            foreach (var region in samples.SelectMany(s => s.Regions.Keys).Distinct().DefaultIfEmpty("All visible skin"))
            {
                Sample[] For(string label) => samples.Where(s => s.Version == label).Select(s => s.Region(region)).ToArray();
                rows.Add(Score(c.Name, c.Motion, frame, c.Views[v], region, For("before"), For("after")));
            }
        }
        var result = new { Baseline = before.Label, Candidate = after.Label, Repeats = repeats, Rows = Rank(rows),
            Inputs = inputs, Captures = captures.Values.SelectMany(c => c).ToArray() };
        string json = JsonSerializer.Serialize(result, new JsonSerializerOptions { WriteIndented = true });
        File.WriteAllText(Path.Combine(folder, "regression.json"), json);
        RegressionPage.Write(folder, json);
        return Path.Combine(folder, "regression.html");
    }
}
