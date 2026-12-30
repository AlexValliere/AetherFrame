using System.IO;

namespace AetherFrame;

/// <summary>
/// Looks for skin that shows through what she wears: in five poses, each from four sides, or through a whole animation. It only asks
/// the engine and measures. The studio shows what it found.
/// </summary>
internal static class FitCheck
{
    public sealed record Moment(string Name, int Motion, int Frame);
    public static readonly Moment[] Moments = [new("Standing", 3, 0), new("On a chair", 643, 0), new("On the ground", 654, 0), new("Running", 22, 5), new("Sprinting", 30, 4)];
    public static readonly (string Name, double Yaw)[] Sides = [("Front", 15), ("Left", 90), ("Back", 195), ("Right", 270)];

    /// <summary>What is smaller than this isn't seen in the picture, or is the edge of a hem.</summary>
    public const float Least = .3f;
    public const int LeastPixels = 12;
    /// <summary>So many dots in a picture of this height. In a smaller one the same fault has fewer, and the window's size shouldn't decide what is found.</summary>
    const double PictureHeight = 1200;
    /// <summary>And seen from so far away, in mm. A taller character is seen from further, where the same fault has fewer dots.</summary>
    const double Usual = 2800;
    /// <summary>At most this many moments of an animation are measured. A long dance is looked at in steps.</summary>
    public const int MostFrames = 120;

    /// <summary>The worst fault of one picture.</summary>
    /// <param name="Moment">The pose, of Moments, or -1 in an animation.</param>
    /// <param name="Near">From where it is seen best: close, and in the middle.</param>
    public sealed record Fault(int Moment, int Side, int Motion, int Frame, string Region, float Millimetres, int Pixels, CameraPose Near)
    {
        public string Title => FormattableString.Invariant($"{Name(Region)}, {Millimetres:0.0} mm");
        public string Where => Moment < 0 ? $"Frame {Frame}" : $"{Moments[Moment].Name}, {Sides[Side].Name.ToLowerInvariant()}";
        static string Name(string region) => region is "unknown" or "" ? "Skin" : region == "face" ? "Face or neck" : char.ToUpperInvariant(region[0]) + region[1..].Replace('-', ' ');
    }

    /// <param name="Looked">How many pictures were measured.</param>
    /// <param name="Hands">In some, only a hand goes into the clothes, as when it rests on a skirt. Those don't count.</param>
    /// <param name="Unseen">In some, the clothes aren't in the picture, or hardly. Nothing is known about those.</param>
    public sealed record Result(int Looked, Fault[] Faults, int Hands, int Unseen = 0)
    {
        /// <summary>The animation that was looked at, how many frames it has, and how many frames lie between two that were measured.</summary>
        public int Motion { get; init; }
        public int Count { get; init; }
        public int Step { get; init; } = 1;
        public Fault? At(int moment, int side) => Faults.FirstOrDefault(f => f.Moment == moment && f.Side == side);
        /// <summary>The worst of each part of the body, the worst first.</summary>
        public Fault[] Worst => [.. Faults.GroupBy(f => f.Region).Select(g => g.MaxBy(f => f.Millimetres)!).OrderByDescending(f => f.Millimetres)];
    }

    /// <param name="ask">Sends a line to the engine, and gives up when the check is stopped.</param>
    /// <param name="progress">How many pictures are measured, and of how many.</param>
    public static async Task<Result> Poses(Func<string, Task<string>> ask, MeshVisibility mesh, Action<int, int> progress)
    {
        using var measure = new Measuring(ask, mesh, Moments.Length * Sides.Length, progress);
        await ask("pose clear");
        // Clothes that were changed just before have to be there first
        await ask(Lists.Play(Moments[0].Motion));
        await ask(MotionSample.Seek(0, true));
        for (int m = 0; m < Moments.Length; m++)
        {
            var moment = Moments[m];
            await ask(Lists.Play(moment.Motion));
            await ask(MotionSample.Seek(moment.Frame, true));
            for (int s = 0; s < Sides.Length; s++)
            {
                double yaw = Sides[s].Yaw;
                CameraPose view = mesh.Wearer is 1001 or 1601
                    ? new(yaw, 4.6, 1000 * RacePreview.FullDistance(mesh.Wearer, yaw * Math.PI / 180), 0, 780, 0, true)
                    : new(yaw, 4.6, Usual, 0, 900, 0, true);
                await ask(view.Command());
                await measure.Take(m, s, moment.Motion, moment.Frame, view);
            }
        }
        return await measure.Done();
    }

    /// <summary>The animation that plays, as it is seen now.</summary>
    /// <param name="pieces">The slots of the clothes that are checked, as in sho. The camera may look elsewhere.</param>
    public static async Task<Result> Motion(Func<string, Task<string>> ask, MeshVisibility mesh, string[] pieces, MotionSample now, Action<int, int> progress)
    {
        int step = Math.Max(1, (int)Math.Ceiling(now.Count / (double)MostFrames)), count = (now.Count + step - 1) / step;
        using var measure = new Measuring(ask, mesh, count, progress, pieces);
        for (int i = 0; i < count; i++)
        {
            // hair and cloth play through what lies between, so that they hang as in motion
            await ask(FormattableString.Invariant($"moment {i * step / 30.0:R} {(i == 0 ? 80 : step)}"));
            await measure.Take(-1, 0, now.Motion, i * step);
        }
        return await measure.Done() with { Motion = now.Motion, Count = now.Count, Step = step };
    }

    const string Folder = "AetherFrame-Check-";

    /// <summary>Deletes the pictures of a check that the studio was closed in. Another studio may be checking right now, and writes a picture every moment.</summary>
    public static void TidyUp()
    {
        foreach (string left in Directory.GetDirectories(Path.GetTempPath(), Folder + "*"))
            try { if (Directory.GetLastWriteTimeUtc(left) < DateTime.UtcNow.AddHours(-1)) Directory.Delete(left, true); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>Measures the pictures while the engine already makes the next ones: it is much faster than the measuring.</summary>
    sealed class Measuring(Func<string, Task<string>> ask, MeshVisibility mesh, int count, Action<int, int> progress, string[]? pieces = null) : IDisposable
    {
        readonly DirectoryInfo folder = Directory.CreateTempSubdirectory(Folder);
        readonly List<Fault> faults = [];
        readonly Queue<Task<(Fault? Fault, bool Hand, bool Unseen)>> looking = [];
        int taken, done, hands, unseen;
        bool quick;

        async Task Collect(int left)
        {
            while (looking.Count > left)
            {
                var (fault, hand, away) = await looking.Dequeue();
                if (fault != null) faults.Add(fault);
                if (hand) hands++;
                if (away) unseen++;
                progress(++done, count);
            }
        }

        /// <param name="view">From where it is seen, if that is known. A camera that goes along with a foot is somewhere else in each frame.</param>
        public async Task Take(int moment, int side, int motion, int frame, CameraPose? view = null)
        {
            string path = Path.Combine(folder.FullName, $"{taken}.bmp");
            await ask("trace " + path);
            var shown = MotionSample.Parse(await ask("moment"));
            shown.Verify(motion, frame);
            view ??= CameraPose.Read(await ask("camera now"));
            // The first picture waited until everything was loaded and settled. The others only need her shape.
            if (!quick) { quick = true; await ask("wait none"); }
            taken++;
            // Each keeps four threads busy, and a picture as large as a 4K screen takes half a gigabyte
            var (width, height) = PictureSize.Of(path);
            await Collect(Math.Clamp(Math.Min(Environment.ProcessorCount / 4, 12_000_000 / (width * height)), 1, 3) - 1);
            looking.Enqueue(Task.Run(() => Look(path, moment, side, motion, frame, view)));
        }

        (Fault?, bool, bool) Look(string path, int moment, int side, int motion, int frame, CameraPose view)
        {
            var (width, height) = PictureSize.Of(path);
            var map = new FitMap(width, height, FitMap.Read(path + ".fit"));
            map.Name(mesh.Sections, mesh.Sources);
            bool away = false;
            if (pieces != null && mesh.Sources is { } sources)
            {
                map.Find(sources);
                away = new Sight(map, pieces) is { Nothing: true } or { Hardly: true };
            }
            File.Delete(path);
            File.Delete(path + ".fit");
            double nearness = moment < 0 ? 1 : Usual / view.Distance;       // an animation is seen from where the user stands
            double least = Math.Max(4, LeastPixels * Math.Pow(height / PictureHeight * nearness, 2));
            var seen = map.Shares.Where(s => s.Millimetres >= Least && s.Pixels >= least).ToList();
            if (seen.Find(s => !s.Hand) is not { } worst) return (null, seen.Count > 0, away);
            return (new(moment, side, motion, frame, worst.Region, worst.Millimetres, worst.Pixels, view.Closer(map, worst.X, worst.Y)), false, false);
        }

        public async Task<Result> Done()
        {
            await Collect(0);
            return new(taken, [.. faults], hands, unseen);
        }

        public void Dispose()
        {
            // a picture that is still being measured has its files open
            Task.WhenAll(looking).ContinueWith(_ => { try { folder.Delete(true); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } });
        }
    }
}
