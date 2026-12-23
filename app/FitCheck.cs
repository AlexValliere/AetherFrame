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
    public sealed record Result(int Looked, Fault[] Faults, int Hands)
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
        await ask($"play {Moments[0].Motion}");
        await ask(MotionSample.Seek(0, true));
        for (int m = 0; m < Moments.Length; m++)
        {
            var moment = Moments[m];
            await ask($"play {moment.Motion}");
            await ask(MotionSample.Seek(moment.Frame, true));
            for (int s = 0; s < Sides.Length; s++)
            {
                CameraPose view = new(Sides[s].Yaw, 4.6, 2800, 0, 900, 0, true);
                await ask(view.Command());
                await measure.Take(m, s, moment.Motion, moment.Frame, view);
            }
        }
        return await measure.Done();
    }

    /// <summary>The animation that plays, as it is seen now.</summary>
    public static async Task<Result> Motion(Func<string, Task<string>> ask, MeshVisibility mesh, MotionSample now, Action<int, int> progress)
    {
        int step = Math.Max(1, (int)Math.Ceiling(now.Count / (double)MostFrames)), count = (now.Count + step - 1) / step;
        using var measure = new Measuring(ask, mesh, count, progress);
        var view = CameraPose.Read(await ask("camera"));
        for (int i = 0; i < count; i++)
        {
            // hair and cloth play through what lies between, so that they hang as in motion
            await ask(FormattableString.Invariant($"moment {i * step / 30.0:R} {(i == 0 ? 80 : step)}"));
            await measure.Take(-1, 0, now.Motion, i * step, view);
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
    sealed class Measuring(Func<string, Task<string>> ask, MeshVisibility mesh, int count, Action<int, int> progress) : IDisposable
    {
        readonly DirectoryInfo folder = Directory.CreateTempSubdirectory(Folder);
        readonly List<Fault> faults = [];
        readonly Queue<Task<(Fault? Fault, bool Hand)>> looking = [];
        int taken, done, hands;
        bool quick;

        async Task Collect(int left)
        {
            while (looking.Count > left)
            {
                var (fault, hand) = await looking.Dequeue();
                if (fault != null) faults.Add(fault);
                if (hand) hands++;
                progress(++done, count);
            }
        }

        public async Task Take(int moment, int side, int motion, int frame, CameraPose view)
        {
            string path = Path.Combine(folder.FullName, $"{taken}.bmp");
            await ask("trace " + path);
            var shown = MotionSample.Parse(await ask("moment"));
            shown.Verify(motion, frame);
            // The first picture waited until everything was loaded and settled. The others only need her shape.
            if (!quick) { quick = true; await ask("wait none"); }
            taken++;
            // Each keeps four threads busy, and a picture as large as a 4K screen takes half a gigabyte
            var (width, height) = PictureSize.Of(path);
            await Collect(Math.Clamp(Math.Min(Environment.ProcessorCount / 4, 12_000_000 / (width * height)), 1, 3) - 1);
            looking.Enqueue(Task.Run(() => Look(path, moment, side, motion, frame, view)));
        }

        (Fault?, bool) Look(string path, int moment, int side, int motion, int frame, CameraPose view)
        {
            var (width, height) = PictureSize.Of(path);
            var map = new FitMap(width, height, FitMap.Read(path + ".fit"));
            map.Name(mesh.Sections, mesh.Sources);
            File.Delete(path);
            File.Delete(path + ".fit");
            double least = Math.Max(4, LeastPixels * Math.Pow(height / PictureHeight, 2));
            var seen = map.Shares.Where(s => s.Millimetres >= Least && s.Pixels >= least).ToList();
            if (seen.Find(s => !s.Hand) is not { } worst) return (null, seen.Count > 0);
            return (new(moment, side, motion, frame, worst.Region, worst.Millimetres, worst.Pixels, Closer(view, map, worst.X, worst.Y)), false);
        }

        public async Task<Result> Done()
        {
            await Collect(0);
            return new(taken, [.. faults], hands);
        }

        public void Dispose()
        {
            // a picture that is still being measured has its files open
            Task.WhenAll(looking).ContinueWith(_ => { try { folder.Delete(true); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } });
        }
    }

    /// <summary>The engine's angle of view from top to bottom, in radians.</summary>
    const double Fov = .7;

    /// <summary>The same view, moved so that one dot of the picture is in its middle, and near.</summary>
    public static CameraPose Closer(CameraPose view, FitMap map, int x, int y, double distance = 650)
    {
        double depth = 1000 / map.Visible[y * map.Width + x].InverseW;       // straight ahead, in millimetres
        double half = Math.Tan(Fov / 2) * depth, right = (2 * (x + .5) / map.Width - 1) * half * map.Width / map.Height, up = (1 - 2 * (y + .5) / map.Height) * half;
        double yaw = view.Yaw * Math.PI / 180, pitch = view.Pitch * Math.PI / 180, back = view.Distance - depth;
        double sy = Math.Sin(yaw), cy = Math.Cos(yaw), sp = Math.Sin(pitch), cp = Math.Cos(pitch);
        return view with
        {
            Distance = Math.Min(distance, view.Distance),
            X = view.X + back * sy * cp + right * cy - up * sy * sp,
            Y = view.Y + back * sp + up * cp,
            Z = view.Z + back * cy * cp - right * sy - up * cy * sp,
        };
    }
}
