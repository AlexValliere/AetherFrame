using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace AetherFrame;

/// <summary>Takes pictures of outfits without opening a window, for whoever builds them.</summary>
static class Pictures
{
    const string Options = """
        pictures <folder> [<package.pmp>...] [options]

        Saves pictures of the character and any supplied outfits, and sheets of twelve: standing,
        sitting, running and sprinting from four sides, unless told otherwise.
        A wrong name lists the right ones. Notes and warnings appear again at the end and in
        <folder>\notes.txt, with job names when using --jobs.
        Each job's run.json lists complete pictures, their other files and checksums. A new run
        moves the old set under "earlier YYYYMMDD-HHMMSS", keeping job paths for --compare-with.
        Check jobs.json in <folder> before using a job. Waiting or skipped folders can still hold
        old pictures. --list-meshes leaves pictures alone.

          --showcase [<place>]       pictures to show a finished outfit with: in the Winter Garden, at the Lake with
                                     --showcase Lake, under the Eclipse with --showcase Eclipse, or in the Golden Gallery, the
                                     Sun Court or Neon Rain with --showcase "Golden Gallery", "Sun Court" or "Neon Rain",
                                     through a camera's lens, at twice the size, standing,
                                     from the front, half from each side, from the back, and closer.
                                     The Eclipse has one more, from further away, with the whole ring. The Lake, the Golden
                                     Gallery, the Sun Court and Neon Rain have that and one from near the ground.
                                     --place, --time, --moments, --views, --lens, --render-scale and --landscape still choose something else.
          --design <name>            also wears a design saved in the studio
          --character <name>         a character from the studio's Character list, or a saved file, as in FFXIV_CHARA_07
          --faces <clan>...          head gear on every face in a clan, or "all". Try Raen, Keeper-f, Midlander-m-7.
                                     Midlander, Highlander, Wildwood, Duskwight, Seeker, Keeper, Raen, Xaela, Rava, Veena
          --bodies <clan or race>... full outfit on female samples, e.g. Roegadyn Hrothgar "Au Ra" or all
                                     Clans above plus "Sea Wolves", Hellsguard, Helions and "The Lost"
          --full-body                full outfit on a supported saved female character
          --head-only                show Head on the game's own body. Automatic for --faces, and for anyone but a female Miqo'te unless --full-body.
          --hide-tail                hide the tail for a clear view of the back on a female Miqo'te wearing a Body item
          --list-meshes              write meshes.json for the selected outfit without running the engine
          --hide <id>...             hide a slot, mesh, component, skin region or material, e.g. top.3.2 glv.
                                     right hides all that is worn on the right, with the skin of that arm and leg,
                             and sho.right hides one shoe
          --before-hide [<id>...]    set earlier visibility separately (empty shows everything)
          --only-set <id>            equip only the given model set from the active options, as in 6243
          --haircut <haircut>...     the haircut: its number or name, as in the character editor, or "all"
          --pose <pose>...           a pose from the character editor, as in "Left knee up", or turns of bones
                                     written as "j_asi_a_l -70 0 0, j_asi_b_l 20 0 0". Bones of the clothes and
                                     hair work too, as in "j_ex_top_a_l 35 0 0" for the left sleeve of some tops
          --wet <wetness>            Drizzle, Rain, Knee-deep, Waist-deep or Soaked, or "<rain 0-1> <depth in metres>"
          --before <package.pmp>...  the previous outfit: shows both, close to what changed
          --compare-with <folder>... compare a new package capture with saved pictures, matching by job and filename.
                                     Give it once on the command line, including for --jobs.
                                     Ranks the photographs by what changed, and compares the checks by their numbers.
        pictures <current> --compare-with <earlier>...
                                     With just folders, compare existing PNGs without starting the engine.
                                     Writes comparison.html, comparison.json and paired crops under <current>.
          --comparison-masks         save masks to ignore hair, tail and background in future comparisons.
                                     Automatic when taking pictures with --compare-with.
          --before-options [<group=option>...]  choose the earlier outfit independently. With no choices, use its defaults.
          --regression [suite.json]  compare both packages with a saved suite or the built-in dress checks
          --repeat <count>          repeat both sides of each regression case 1 to 10 times
          --moments <moment>...      animations that play once need a frame, as in "Stretch 60", or a range with --frames.
                                     Use "Stretch 0" for the starting pose. Loops such as Run default to frame 0.
                                     Try "Pose 1 start 28" through "Pose 6 start 28", "Run start 12", "Turn left" or "Turn right".
                                     Frames are checked for each wearer, including loops. --check lists their ranges.
                                     Sheets say which frame each picture shows.
          --frames <first> <last>    inspect consecutive frames, inclusive, of each named animation in --moments.
                                     Writes frames.html, which plays all but Gaps pictures. No page with --through, --sweep or Gaps alone.
          --through <movement>...    read every frame of each movement, as in --through Run Sprint "Run left", for skin that
                                     comes through the clothes, however far, and photograph the three worst frames of each
                                     in Real and Clipping, from the side that shows most. All numbers are in through.json.
                                     Every frame has a lead-in of its own, at --rate 60 unless you give another rate.
                                     --frames reads a part of a long movement. --views and --materials choose other pictures.
          --rate <60|90|144>         move as at that many pictures a second, with a new pose in every step. Clothes with physics
                                     of their own hang differently at each. Without it a step is 1/30 s, and the physics
                                     take a rate from the time between pictures, which is too high after one is held.
          --views <view>...          front, left, back, right or an angle,
                                     with Face, Shoulders, Chest, Hips or Feet to come closer, as in "back hips",
                                     with Wide to see the place around, as in "front wide", with Low for a camera
                                     near the ground, or "@Saved camera".
                                     End a view with "with chest" or "with hips" to turn with the character, as in "front Shoulders with chest".
                                     Use this in dances, in Run left and Run right, or to check a strap or neckline.
                                     Left foot or Right foot stays on that shoe in every pose, as in "90 left foot"
          --camera <values>          yaw pitch distance x y z [follow] in degrees and mm. Replaces --views.
                                     With follow left foot, x y z is a point of the resting model: left, up, forward.
          --lens <degrees>           a longer lens from further away, which shows as much. The near end of a shoe is then
                                     drawn about as large as its far end. The usual one is 40, and the foot views have 14.
                                     Wide and Low always have 33
          --landscape                take 16:9 pictures, 1280 × 720
          --render-scale <1|2|3>     render at a multiple of the native width and height, keeping the camera fixed
          --layers <id> <id>         measure two garment islands, including hidden faces, using IDs from --list-meshes
          --before-layers <id> <id>  previous island IDs if they changed between packages
          --bend <id>...             where the pose changes the bend of a strap or ribbon, over 6 mm, using IDs from --list-meshes
          --source peak|<x> <y>      write the source triangles, corner weights and both normal depths for Clipping or Clearance
          --source all-spots         trace the deepest pixel of every separate overlap in Clipping, including single pixels
          --what <x> <y> [<x> <y>]... list surfaces front to back in each picture and .what.json, with any material.
                                     Count from 0, 0 at the upper left. Depth along the view in mm, including hidden sides.
                                     Opaque geometry only, before texture holes.
          --keep-fit                 retain inspection geometry for offline replay (large files) and draw names in .parts.json
          --bones                    write a .bones.json beside each picture with its clip, frame and posed skeleton,
                                     including physics. Positions in metres and rotations as XYZW quaternions from the character's root.
          --openings <id> [loop]     measure closed edges of the draw containing this island, e.g. top.1.1, against Body and Face
                                     with Clipping or Clearance. Includes hidden arcs. Loop numbers start at zero.
        pictures --openings-from <pose.fit> [<new.json> <draw> [loop]]
                                     list garment draws or measure one saved draw without starting the engine
          --materials <name>...      Real, Parts (one colour per outfit mesh and character group with a legend), Grey or Mirror.
                                     Or a check, with its numbers in JSON: Clipping (skin, tail and separate hair contacts), Cloth (clothes
                                     through clothes), Clearance (room under the clothes), Backs (inside out, or seen through),
                                     Sections (skin by body part) or Gaps (skin between edges, covered at rest).
                                     Gaps also checks 36 sides per moment. See gaps.json for worst moments and --before changes.
          --one-cloth <group>...     for Cloth, group materials or meshes in the same slot, e.g. cotton+lace top.5+top.6.
                                     Pale marks show crossings within one cloth. By default only pieces of one mesh count together.
                                     Use material names with --before and --every-option. Mesh numbers may change.
                                     A large number within one cloth can still be a fault.
                                     With --before, see cloth.json for each change by material and body location.
          --skin <name>              Smooth (default), Game, Glowing, Matte, Natural
          --hair <name>              Game (unless told otherwise), or Natural, Glossy, Washed, WashedShiny or WashedMatte to draw every hair
          --place <name>             a place from the studio's Place list (default Studio)
          --time <time of day>       for the Lake and the Golden Gallery: Morning, Day, Sunset (unless told otherwise), Evening or Night,
                                     as in --showcase Lake --time Night. Other places have one light.
          --light <angle>            turns the light
          --light-steps <angles>...  hold each angle in the chosen place, e.g. -6 -3 0 3 6. Defaults to Real, Idle and front.
                                     Writes light-steps.html. Use instead of --light or --sweep.
          --sweep <steps>            one turn under Stripes. Defaults to Mirror, Idle and front. Writes stripes.html.
          --dyes <first> [<second>]
          --options <group=option>...  name one choice per single-choice group. To tick several checkboxes, name the
                                     group for each: --options "Extras=Bow" "Extras=Belt". "Extras=" clears them.
          --every-option             one folder per combination, including no boxes ticked. --options holds groups fixed.
                                     Up to 1024 combinations per job. Works on its own or with --jobs.
          --jobs <file>              several runs in one start of the engine. Each line of the file is a folder inside
                                     <folder> and its own options, as in: hips --views "front hips" --materials Clipping
                                     What stands before --jobs applies to every line, unless the line gives it again.
                                     Define a view anywhere in the file: --camera "left cuff" 20 4 560 60 700 0 --lens 14
                                     Use --views "@left cuff" front. A camera's own lens in the file takes precedence.
          --first                    on a job line, take it before the others. Runs share a start by picture size.
                                     The plan shows their order and estimated time. Each job reports the time left.
          --only <job>...            run just these named lines of --jobs, including all their option combinations.
          --go-on [<folder>...]      keep finished jobs whose inputs and files still match. Check here first, then
                                     copy matches from earlier folders. Take a changed job in full. Always run regressions.
                                     Give the package before it. With --jobs, an earlier folder is the common one.
                                     Combine with --check to preview what would be kept without writing anything.
          --check                    check selected lines and count pictures without writing output or taking an engine turn.
          --keep-going               skip bad lines and record them in notes.txt. Returns 1 if any were skipped.
                                     With --check, returns 0 if at least one line can run. Both flags apply to the whole command.
          --full-wait                take 300 frames for every picture, instead of stopping when it no longer changes

        pictures --update            installs the newest version of AetherFrame. Outfits, designs and settings stay.
                                     A run says at its end when there is one. Ask the user before updating.
        pictures --update skip       no more word of that version
        pictures --version           this version, and whether there is a newer one. Installs nothing.
        """;

    static string Help
    {
        get
        {
            string help = Options, guide = Path.Combine(AppContext.BaseDirectory, "AGENTS.md");
            if (File.Exists(guide)) help += $"\n\nFor AI agents, which check answers which question and how to read it: {guide}";
            return help;
        }
    }

    static readonly (string Name, double Angle)[] Sides = [("front", 15), ("left", 90), ("back", 195), ("right", 270)];

    /// <summary>What --showcase stands for.</summary>
    static readonly (string Name, string[] Usual)[] Showcase =
    [
        ("place", ["Winter Garden"]), ("moments", ["Idle"]), ("render-scale", ["2"]),
        ("views", ["front", "50", "320", "back", "front chest", "40 hips", "back hips", "40 feet"]),
    ];

    /// <summary>Its angle of view, for what has none of its own.</summary>
    const double ShowcaseLens = 24;

    /// <summary>What the words of the present run say.</summary>
    static Dictionary<string, string[]> Given = [];

    static Dictionary<string, string[]> Unspoken() => new()
    {
        ["bend"] = [], ["openings"] = [], ["full-wait"] = [], ["rate"] = [], ["through"] = [], ["showcase"] = [], ["every-option"] = [], ["what"] = [],
        ["light-steps"] = [], ["render-scale"] = ["1"], ["bones"] = [], ["comparison-masks"] = [], ["one-cloth"] = [],
        ["lens"] = [], ["landscape"] = [], ["regression"] = [], ["repeat"] = [], ["layers"] = [], ["before-layers"] = [], ["source"] = [], ["keep-fit"] = [], ["sweep"] = [], ["camera"] = [], ["frames"] = [], ["list-meshes"] = [], ["hide"] = [], ["before-hide"] = [],
        ["faces"] = [], ["bodies"] = [], ["full-body"] = [], ["head-only"] = [], ["hide-tail"] = [], ["before-options"] = [], ["only-set"] = [],
        [""] = [], ["design"] = [], ["character"] = [], ["haircut"] = [], ["pose"] = [], ["wet"] = [], ["before"] = [], ["materials"] = ["Real"], ["skin"] = [Saved.DefaultSkin.ToString()], ["hair"] = ["Game"], ["place"] = [], ["time"] = [], ["light"] = ["0"], ["dyes"] = [], ["options"] = [],
        ["moments"] = ["Idle", "On a chair", "On the ground", "Run 5", "Sprint 4", "Sprint 14"], ["views"] = [.. Sides.Select(s => s.Name)],
    };

    /// <summary>A run whose words are all checked, and which only needs the engine.</summary>
    sealed record Plan(JobList.Job Job, string Name, Dictionary<string, string[]> Given, int Scale, Start Start, long Pictures, double Seconds, bool Posed, string Frames,
        PictureRun Run, List<Action> Outputs, Action<Func<string, string>> Capture);

    /// <summary>What can't change once the engine runs.</summary>
    readonly record struct Start(int Width, int Height);

    /// <summary>A hidden engine that is ready to take pictures.</summary>
    sealed class Session
    {
        public readonly Start Start;
        public bool Stopped { get; private set; }
        readonly Engine engine;

        /// <param name="folder">Where its first pictures go, and its log.</param>
        public Session(string root, Start start, string folder)
        {
            Start = start;
            engine = new Engine(root) { Log = Path.GetFullPath(Path.Combine(folder, "engine.log")) };
            engine.Stopped += () => Stopped = true;
            try
            {
                engine.Start(hidden: true, start.Width, start.Height);
                while (!Ask("status").Contains("ready=1")) Thread.Sleep(300);
                if (Updates.For(root) != null) _ = Task.Run(() => Updates.Tidy(root, false));
            }
            catch { Close(); throw; }
        }

        public string Ask(string line)
        {
            var reply = engine.Ask(line);
            // A slow card needs its time for a large picture with a lens.
            bool large = (long)Start.Width * Start.Height > 2_000_000;
            for (int i = 0; !reply.Wait(500); i++)
                if (Stopped) break;
                else if (i > (large ? 600 : 240)) throw new IOException($"The game engine hasn't answered for {(large ? "five" : "two")} minutes." + LastWords);
            if (!reply.IsCompleted || reply.Result == Engine.Closed) throw new IOException("The game engine stopped." + LastWords);
            if (reply.Result.StartsWith("error")) throw new IOException(reply.Result);
            PictureSize.Check(line, Start.Width, Start.Height);
            return reply.Result;
        }

        string LastWords => File.Exists(engine.Log) ? $" What it did last is in {engine.Log}" : "";

        public void Close() => engine.Close();
    }

    public static int Run(string[] words)
    {
        Console.SetOut(new StreamWriter(Console.OpenStandardOutput()) { AutoFlush = true });
        CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;       // also for comparisons of saved folders
        if (words.Length > 0 && words[0].Equals("--openings-from", StringComparison.OrdinalIgnoreCase))
            return OpeningReport.Replay(words[1..]);
        string root = AppContext.BaseDirectory;
        if (words is ["--version"])
        {
            Console.WriteLine($"AetherFrame {Updates.This}");
            if (Updates.For(root) is { } asked) Console.WriteLine(Task.Run(() => asked.News(true)).GetAwaiter().GetResult());
            return 0;
        }
        if (words is ["--update", .. var how]) return Update(root, how);
        string[] command = words;
        bool help = words.Any(w => w.ToLowerInvariant() is "--help" or "-h" or "/?");
        PictureComparison? comparison;
        bool check, keepGoing;
        try
        {
            comparison = help ? null : PictureComparison.Extract(ref words);
            if (comparison != null && words.Length == 1) return comparison.Compare() ? 0 : 1;
            check = !help && JobList.Flag(ref words, "--check");
            keepGoing = !help && JobList.Flag(ref words, "--keep-going");
            if (comparison != null && words.Length == 1)
                throw new ArgumentException("--check and --keep-going require a capture when used with --compare-with.");
        }
        catch (Exception e) { Console.WriteLine(e.Message); return 1; }
        // On threads of their own: this one is the window's, never gets to what is sent back to it, and would wait forever.
        var news = !check && Updates.For(root) is { } updates ? Task.Run(() => updates.News()) : null;       // arrives while the engine works
        try
        {
            if (!help) return Work(words, command, root, comparison, check, keepGoing);
            Console.WriteLine(Help);
            return 0;
        }
        finally { if (news != null && news.Wait(2000) && news.Result != null) Console.WriteLine(news.Result); }
    }

    static int Update(string root, string[] how)
    {
        try
        {
            if (how is not ([] or ["skip"])) throw new ArgumentException("Give --update alone, or with skip.");
            var updates = Updates.For(root) ?? throw new InvalidOperationException("This copy gets no updates. Only a released version does, once Setup.cmd has run.");
            var release = Task.Run(() => updates.Check()).GetAwaiter().GetResult();
            if (release == null) Console.WriteLine($"AetherFrame {updates.Current} is the newest version.");
            else if (how.Length > 0)
            {
                updates.Skip(release);
                Console.WriteLine($"Nothing more will be said of version {release.Version}.");
            }
            else
            {
                Console.WriteLine($"Downloading AetherFrame {release.Version} ({updates.Size(release)})…");
                Task.Run(() => updates.InstallHere(release, new Quarters())).GetAwaiter().GetResult();
                if (updates.Repairs(release)) Console.WriteLine("The missing files are back.");
                else Console.WriteLine($"Updated from {updates.Current} to {release.Version}. Outfits, designs and settings stayed as they were.{(string.Join(" ", release.Since(updates.Current)) is { Length: > 0 } fresh ? $" What's new: {fresh}" : "")}");
            }
            return 0;
        }
        catch (Exception e) { Console.WriteLine($"Nothing was updated. {e.Message}"); return 1; }
    }

    /// <summary>Tells how far a download is. Not a Progress, which would wait for the thread that waits for the download.</summary>
    sealed class Quarters : IProgress<double>
    {
        int said;
        public void Report(double done) { while (said < 3 && done * 4 > said + 1) Console.WriteLine($"  {++said * 25} %"); }
    }

    static string Count(long count, string noun) => $"{count} {noun}{(count == 1 ? "" : "s")}";

    static void ShowPlan(List<List<Plan>> groups, List<string> listings, int good, int skipped, double total, bool check)
    {
        string mistakes = skipped == 0 ? "" : $"{Count(skipped, "mistake")}. ";
        string duration = groups.Count > 0 ? ", " + PictureTiming.About(total) : "";
        long pictures = groups.Sum(g => g.Sum(p => p.Pictures));
        Console.WriteLine($"{mistakes}{Count(good, "line")}, {Count(pictures, "picture")}, {Count(groups.Count, "start")} of the engine{duration}.");
        foreach (var group in groups)
        {
            var start = group[0].Start;
            string[] names = [.. group.Select(p => p.Job.Name).Distinct()];
            string runs = group.Count > names.Length ? $" ({group.Count} runs)" : "";
            if (names[0] != "") Console.WriteLine($"{(group == groups[0] ? "First" : "Then")} {Count(names.Length, "line")}{runs} at {start.Width} x {start.Height}: {string.Join(" ", names)}");
        }
        if (!check) return;
        foreach (string name in listings)
            if (name != "") Console.WriteLine($"{name}: mesh list, 0 pictures");
        foreach (var plan in groups.SelectMany(g => g))
            Console.WriteLine((plan.Name == "" ? "" : plan.Name + ": ") + Count(plan.Pictures, "picture") + ": " + plan.Frames);
        if (groups.Count > 0)
            Console.WriteLine("Not checked: " + (groups.Any(g => g.Any(p => p.Posed)) ? "bones of --pose, " : "") +
                "whether any skin or pieces are missing, what each camera sees and whether the engine finishes.");
    }

    static int Work(string[] words, string[] command, string root, PictureComparison? comparison, bool check, bool keepGoing)
    {
        if (!check) PictureTemp.TidyUp();
        using var temp = new PictureTemp();
        Wardrobe.Library = temp.Folder;
        Directory.CreateDirectory(Path.Combine(Wardrobe.Library, "game"));
        Session? session = null;
        var notes = new PictureNotes(Console.Out);
        PictureArchive? archive = null;
        PictureJobs? jobs = null;
        string? listFile = null;
        bool whole = false;
        List<string> ran = [];
        HashSet<string> replayed = [];
        int failed = 0, skipped = 0, unwritten = 0;
        try
        {
            // Every word of every job is checked before the engine starts.
            string[]? earlier = JobList.Values(ref words, "--go-on");
            PictureReuse.CheckFolders(earlier ?? []);
            whole = !words.Contains("--only", StringComparer.OrdinalIgnoreCase);
            List<Plan> plans = [];
            List<string> listings = [];
            List<(string Line, Action Write)> outputs = [];
            var list = JobList.Read(words);
            listFile = Path.GetFileName(list.Input?.File);
            if (list.Input != null && Path.GetFullPath(list.Input.File).Equals(Path.GetFullPath(Path.Combine(words[0], PictureJobs.Name)), StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException($"AetherFrame writes a {PictureJobs.Name} of its own into {words[0]}. Give your list another name.");
            var batch = new Batch(list, Saved.Read(root), check && earlier == null ? null : new PictureMachine(root));
            int good = 0;
            foreach (var job in list.Jobs)
            {
                // A late failure in --every-option must drop the whole line, including deferred files.
                List<Action> writes = [];
                try
                {
                    var runs = Prepare(job, batch, notes, comparison, writes).ToList();
                    if (runs.Count == 0) listings.Add(job.Name);
                    plans.AddRange(runs);
                    outputs.AddRange(writes.Select(w => (job.Name, w)));
                    good++;
                }
                // A full drive is no mistake in the list.
                catch (Exception e) when (e.GetBaseException() is not IOException { HResult: unchecked((int)0x80070070) or unchecked((int)0x80070027) }) { list.Wrong.Add(new(job.Line, job.Name, e.Message)); }
            }
            skipped = list.Wrong.Count;
            bool refused = good == 0 || skipped > 0 && !keepGoing;
            int requested = plans.Count;
            if (!refused) PictureReuse.CheckCommon(earlier ?? [], plans.Select(p => p.Name));
            var outdated = (refused ? [] : batch.Lines.SelectMany(l => PictureOptions.Outdated(words[0], l, list.Input != null))).GroupBy(l => (l.Line, l.Why))
                .Select(g => (g.Key.Line, Why: g.Key.Why + Choices([.. g]), Sets: g.ToList())).ToList();
            static string Choices(List<PictureOptions.Left> sets)
            {
                string[] names = [.. sets.Where(l => l.Stays || l.Why is PictureOptions.NoChoice or PictureOptions.Unreadable).Select(l => Path.GetFileName(l.Name).Split(' ', 2)[^1])];
                return names.Length == 0 ? "" : $": {string.Join(", ", names.Take(6))}{(names.Length > 6 ? $" and {names.Length - 6} more" : "")}";
            }
            if (!check && !refused)
            {
                // Reserve the destinations before looking at a previous run there.
                archive = new PictureArchive(words[0]);
                foreach (var plan in plans) archive.Hold(plan.Given[""][0]);
                // A plain command has one job there, so that its folder says "waiting" too. A list can also clear up what an earlier one left.
                if (requested > 0 || list.Input != null && (skipped > 0 || File.Exists(Path.Combine(words[0], PictureJobs.Name))))
                    jobs = new PictureJobs(command, words[0], list, plans.Select(p => p.Name), listings, batch.Lines.Where(l => l.Folders != null).Select(l => l.Name), whole, text =>
                    {
                        ran.Add(PictureJobs.Name);
                        notes.Report(PictureJobs.Name, text);
                    });
            }
            List<(Plan Plan, PictureReuse Previous)> kept = [];
            if (!refused && earlier != null)
            {
                var ours = plans.Select(p => Path.TrimEndingDirectorySeparator(Path.GetFullPath(p.Given[""][0]))).ToHashSet(StringComparer.OrdinalIgnoreCase);
                foreach (var plan in plans)
                    if (PictureReuse.Find(plan.Run, plan.Given[""][0], earlier, check, ours) is { } previous)
                        kept.Add((plan, previous));
                var saved = kept.Select(k => k.Plan).ToHashSet();
                plans.RemoveAll(saved.Contains);
                good = listings.Count + plans.Select(p => p.Job).Distinct().Count();
            }
            var groups = JobList.Order(plans, p => p.Start, p => p.Job.First);
            double total = plans.Sum(p => p.Seconds) + PictureTiming.Start * groups.Count;
            if (check || refused) foreach (string message in list.Messages()) Console.WriteLine(message);
            if (!refused || list.Input != null) ShowPlan(groups, listings, good, skipped, total, check);
            if (refused && list.Input != null)
                Console.WriteLine(good == 0 ? "Nothing was taken. Correct the list." :
                    $"Nothing was taken. Correct the list, or add --keep-going to run the {Count(good, "good line")}.");
            if (check)
                foreach (var (line, why, sets) in outdated)
                    Console.WriteLine($"{(line == "" ? "" : line + ": ")}{why}.{(sets[0].Stays ? "" : " The earlier pictures would move aside.")}");
            if (check || refused) return refused ? 1 : 0;
            foreach (var (line, write) in outputs)
                try { Patience.Try(write); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    unwritten++;
                    ran.Add(line);
                    notes.Report(line, $"FAILED. {e.Message}");
                }
            foreach (var mistake in list.Wrong.OrderBy(m => m.Line))
            {
                ran.Add(PictureNotes.Of(listFile!, mistake));
                notes.Skip(listFile!, mistake);
            }
            if (skipped > 0) Console.WriteLine(skipped == 1 ? "1 line was left out." : $"{skipped} lines were left out.");
            void Failed(Plan plan, Exception e)
            {
                failed++;
                // The message of anything else says too little to find the cause.
                if (e is not (ArgumentException or IOException or UnauthorizedAccessException or InvalidOperationException)) plan.Run.Trace = e.ToString();
                plan.Run.Report($"FAILED. {e.Message}");
                plan.Run.Finish(e.Message);
                jobs?.Set(plan.Name, "failed", e.Message);
            }
            foreach (var (plan, previous) in kept)
            {
                ran.AddRange([plan.Name, plan.Job.Name]);
                string destination = plan.Given[""][0];
                try
                {
                    if (!previous.InPlace)
                    {
                        archive!.Begin(destination, plan.Name, previous.Names);
                        plan.Run.Begin([]);
                        jobs?.Set(plan.Name, "working");
                    }
                    previous.Keep(plan.Run, destination, notes, comparison, plan.Outputs);
                    replayed.Add(plan.Name);
                    jobs?.Set(plan.Name, "kept");
                }
                catch (Exception e) { Failed(plan, e); }
            }
            // Another line can have copied from one of these just now.
            foreach (var (line, why, sets) in outdated)
            {
                ran.Add(line);
                string? place = null;
                foreach (var left in sets.Where(l => !l.Stays))
                {
                    // Whoever works in that folder says what becomes of it.
                    try { archive!.Hold(left.Folder); }
                    catch (InvalidOperationException e)
                    {
                        notes.Report(line, $"Warning: {left.Why}, but the pictures in {left.Folder} couldn't be moved aside. {e.Message}");
                        continue;
                    }
                    // A command stopped in between leaves an entry that sends nobody to old pictures.
                    jobs?.Set(left.Name, "skipped", left.Why + ".");
                    try
                    {
                        if (archive.Retire(left.Folder, left.Name) is { } to) place = sets.Count > 1 ? Path.GetDirectoryName(to) : to;
                    }
                    catch (InvalidOperationException e) { notes.Report(line, $"Warning: {left.Why}, but the pictures in {left.Folder} couldn't be moved aside. Don't use them. {e.Message}"); }
                }
                if (place != null) notes.Report(line, $"Note: {why}. The earlier pictures moved to {place}");
                else if (sets[0].Stays) notes.Report(line, $"Note: {why}.");
            }
            if (plans.Count > 0) Turns.Take();
            double elapsed = 0, predicted = 0;
            int done = 0;
            foreach (var group in groups)
            foreach (var plan in group)
            {
                predicted += plan.Seconds + (ReferenceEquals(plan, group[0]) ? PictureTiming.Start : 0);
                done++;
                (Given, RenderScale) = (plan.Given, plan.Scale);
                ran.AddRange([plan.Name, plan.Job.Name]);
                var clock = Stopwatch.StartNew();
                string result = "done";
                try
                {
                    archive!.Begin(plan.Given[""][0], plan.Name, plan.Given["every-option"].Length > 0 ? ["options.json"] : null);
                    plan.Run.Spare = files => archive.Spare(plan.Given[""][0], files);
                    plan.Run.Begin(plan.Outputs);
                    jobs?.Set(plan.Name, "working");
                    PictureSize.Retry(() =>
                    {
                        if (session == null || session.Stopped || session.Start != plan.Start)
                        {
                            session?.Close();
                            session = null;
                            if (batch.Machine?.Replaced() is { } program)
                                throw new InvalidOperationException($"{program} changed after this command began, and the records would name the one before. Start the command again.");
                            session = new Session(root, plan.Start, plan.Given[""][0]);
                        }
                        plan.Run.Listen(() => plan.Capture(session.Ask));
                    }, resized =>
                    {
                        session?.Close();
                        session = null;
                        plan.Run.Report($"Warning: {resized.Message} Taking these pictures again with a new engine.");
                        plan.Run.Retry();
                    });
                    plan.Run.Finish();
                    jobs?.Set(plan.Name, "finished");
                }
                catch (Exception e)
                {
                    result = "failed";
                    Failed(plan, e);
                    // The engine may hang or be broken. The next job gets a new one.
                    if (e is IOException) { session?.Close(); session = null; }
                }
                double seconds = clock.Elapsed.TotalSeconds;
                elapsed += seconds;
                // A new group already has a start in the estimate. Only a restart inside this group is extra.
                double restart = !ReferenceEquals(plan, group[^1]) && (session == null || session.Stopped) ? PictureTiming.Start : 0;
                double left = PictureTiming.Remaining(total, predicted, elapsed) + restart;
                if (plan.Name != "") Console.WriteLine(FormattableString.Invariant($"{plan.Name}: {result} in {seconds:F0} s   ({done} of {plans.Count}, {PictureTiming.About(left)} left)"));
                total += restart;
                predicted += restart;
            }
            if (failed > 0) Console.WriteLine($"{failed} of {requested} jobs failed.");
            if (comparison != null && failed < requested)
            {
                session?.Close();
                session = null;
                if (!comparison.CompareCaptured()) failed++;
            }
        }
        catch (Exception e) { Console.WriteLine(e.Message); failed++; }
        finally
        {
            try
            {
                jobs?.Close();
                if (ran.Count > 0)
                {
                    notes.Repeat(replayed);
                    notes.Save(words[0], ran, whole ? listFile : null);
                }
            }
            catch (Exception e) { Console.WriteLine($"Warning: Couldn't save notes.txt. {e.Message}"); }
            session?.Close();
            archive?.Dispose();
        }
        return failed + unwritten + skipped > 0 ? 1 : 0;
    }

    /// <summary>Checks one line and prepares its runs. Mesh lists only need the deferred output step.</summary>
    static IEnumerable<Plan> Prepare(JobList.Job job, Batch batch, PictureNotes notes, PictureComparison? comparison, List<Action> outputs)
    {
        string[] words = JobList.Placed(job.Words);
        Given = Unspoken();
        string option = "";
        HashSet<string> said = [];
        foreach (string word in words)
        {
            if (word.ToLowerInvariant() is "--head-only" or "--full-body" or "--hide-tail" or "--list-meshes" or "--keep-fit" or "--bones" or "--comparison-masks" or "--landscape" or "--full-wait" or "--showcase" or "--every-option") Given[option = word[2..].ToLowerInvariant()] = ["yes"];
            else if (word.StartsWith("--")) Given[option = Pick(Given.Keys.Where(k => k != ""), word[2..], k => k)] = [];
            else
            {
                Given[option] = [.. Given[option], word];
                continue;
            }
            if (!said.Add(option))
                throw new ArgumentException($"Give --{option} once, with everything for it behind it.{(option is "options" or "before-options" ? $" Several checkboxes go together, as in --{option} \"Extras=Bow\" \"Extras=Belt\"." : "")}");
        }
        if (Given[""].Length == 0) throw new ArgumentException(Help);
        bool through = said.Contains("through");
        if (through)
        {
            if (Given["through"].Length == 0) throw new ArgumentException("Give --through one or more movements, as in --through Run Sprint \"Run left\".");
            if (said.FirstOrDefault(new[] { "moments", "before", "regression", "sweep", "light-steps", "list-meshes", "pose", "faces", "bodies", "head-only", "comparison-masks", "layers", "bend" }.Contains) is { } other)
                throw new ArgumentException($"--through does not take --{other}. It chooses the frames by itself, for one outfit on one character. Use a run or a job line of its own for that.");
            if (comparison != null) throw new ArgumentException("--through chooses its frames anew for every outfit, so its pictures have no partners for --compare-with. To compare two builds, take the same --moments of both with --before.");
            Given["moments"] = Given["through"];
            if (!said.Contains("materials")) Given["materials"] = ["Real", "Clipping"];
            if (!said.Contains("rate")) Given["rate"] = [$"{PictureRate.All[0]}"];
        }
        foreach (string key in new[] { "moments", "views", "materials" })
            if (Given[key].Length == 0) throw new ArgumentException($"Give --{key} at least one name.");
        foreach (string key in new[] { "skin", "hair" })
            if (Given[key].Length != 1) throw new ArgumentException($"Give --{key} one name.");
        if (said.Contains("time") && Given["time"].Length != 1)
            throw new ArgumentException("Give --time one time of day, as in --showcase Lake --time Night. For several, use --jobs with a line for each.");
        if (comparison != null && Given[""].Length < 2 && Given["design"].Length == 0)
            throw new ArgumentException("Give a package or --design for each capture with --compare-with, or just the folders to compare existing pictures.");
        if (Given["comparison-masks"].Length > 1) throw new ArgumentException("--comparison-masks takes no arguments.");
        if ((comparison != null || said.Contains("comparison-masks")) && said.Overlaps(["before", "regression", "list-meshes"]))
            throw new ArgumentException("Take one set of pictures with --compare-with or --comparison-masks. Run --before, --regression or --list-meshes separately.");
        if (Given["every-option"].Length > 1) throw new ArgumentException("--every-option takes no arguments.");
        if (Given["showcase"].Length > 0)
        {
            foreach (var (name, usual) in Showcase)
                if (!said.Contains(name) && !(name == "place" && said.Contains("sweep")) && !(name == "moments" && through)) Given[name] = usual;       // a sweep has a place of its own
            var shown = Scenes.Places.FirstOrDefault(s => Given["place"].Contains(s.Name, StringComparer.OrdinalIgnoreCase));
            if (!said.Contains("views") && shown?.Set is { } set) Given["views"] = [.. set.Wide ? ["front wide"] : Array.Empty<string>(), .. set.Low ? ["front low"] : Array.Empty<string>(), .. Given["views"]];
        }
        RenderScale = Given["render-scale"] switch
        {
            ["1"] => 1,
            ["2"] => 2,
            ["3"] => 3,
            _ => throw new ArgumentException("Give --render-scale 1, 2 or 3.")
        };
        var lightSteps = LightSteps.Parse(words, Given["light-steps"]);
        if (Given["landscape"].Length > 1) throw new ArgumentException("--landscape takes no arguments.");
        if (said.Contains("what") && Given["list-meshes"].Length > 0)
            throw new ArgumentException("--what needs a picture. Run --list-meshes separately.");
        var pixels = said.Contains("what") ? PixelReport.Parse(Given["what"], Width, Height) : [];
        if (words.Contains("--layers", StringComparer.OrdinalIgnoreCase))
        {
            if (Given["layers"].Length != 2) throw new ArgumentException("Give --layers two island IDs.");
            if (!words.Contains("--materials", StringComparer.OrdinalIgnoreCase)) Given["materials"] = ["Layers"];
            else if (!Given["materials"].Contains("Layers", StringComparer.OrdinalIgnoreCase))
                Given["materials"] = [.. Given["materials"], "Layers"];
        }
        if (words.Contains("--bend", StringComparer.OrdinalIgnoreCase))
        {
            if (Given["bend"].Length == 0) throw new ArgumentException("Give --bend one or more strap IDs from --list-meshes.");
            if (!words.Contains("--materials", StringComparer.OrdinalIgnoreCase) && Given["layers"].Length == 0) Given["materials"] = ["Bend"];
            else if (!Given["materials"].Contains("Bend", StringComparer.OrdinalIgnoreCase))
                Given["materials"] = [.. Given["materials"], "Bend"];
        }
        if (words.Contains("--before-layers", StringComparer.OrdinalIgnoreCase))
        {
            if (Given["before"].Length == 0 || Given["layers"].Length != 2 || Given["before-layers"].Length != 2)
                throw new ArgumentException("Give --before-layers two earlier IDs alongside --before and --layers.");
        }
        else Given["before-layers"] = Given["layers"];
        if (words.Contains("--source", StringComparer.OrdinalIgnoreCase) && !ContactSource.AllSpots(Given["source"]))
            ContactSource.Pixel(Given["source"], Width, Height);
        if (words.Contains("--openings", StringComparer.OrdinalIgnoreCase))
        {
            if (words.Count(w => w.Equals("--openings", StringComparison.OrdinalIgnoreCase)) > 1) OpeningReport.Parse(["", "."]);
            OpeningReport.Parse(Given["openings"]);
            if (Given["list-meshes"].Length > 0) throw new ArgumentException("Run --list-meshes separately before --openings.");
            if (!words.Contains("--materials", StringComparer.OrdinalIgnoreCase) && !Given["materials"].Contains("Clipping", StringComparer.OrdinalIgnoreCase))
                Given["materials"] = [.. Given["materials"], "Clipping"];
        }
        if (Given["keep-fit"].Length > 1) throw new ArgumentException("--keep-fit takes no arguments.");
        if (Given["bones"].Length > 1) throw new ArgumentException("--bones takes no arguments.");
        if (Given["bones"].Length > 0 && Given["list-meshes"].Length > 0)
            throw new ArgumentException("--bones needs a picture. Run --list-meshes separately.");
        if (words.Contains("--sweep", StringComparer.OrdinalIgnoreCase))
        {
            if (Given["sweep"] is not [var count] || !int.TryParse(count, out int steps) || steps < 2)
                throw new ArgumentException("Give --sweep a frame count of at least two.");
            if (Given["place"].Length > 0 && !Given["place"][0].Equals("Stripes", StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException("--sweep uses the Stripes place.");
            Given["place"] = ["Stripes"];
            if (Given["layers"].Length == 0 && Given["bend"].Length == 0 && Given["openings"].Length == 0 && !words.Contains("--materials", StringComparer.OrdinalIgnoreCase)) Given["materials"] = ["Mirror"];
        }
        if (lightSteps.Length > 0 || Given["sweep"].Length > 0)
        {
            if (!words.Contains("--moments", StringComparer.OrdinalIgnoreCase)) Given["moments"] = ["Idle"];
            if (!words.Contains("--views", StringComparer.OrdinalIgnoreCase)) Given["views"] = ["front"];
        }
        if (words.Contains("--camera", StringComparer.OrdinalIgnoreCase))
        {
            if (words.Contains("--views", StringComparer.OrdinalIgnoreCase)) throw new ArgumentException("Choose --camera or --views.");
            CameraPose.Parse(Given["camera"]);
        }
        if (words.Contains("--lens", StringComparer.OrdinalIgnoreCase) && Lens.Parse(Given["lens"]) == null) throw new ArgumentException("Give --lens an angle of view.");
        if (words.Contains("--bodies", StringComparer.OrdinalIgnoreCase) && Given["bodies"].Length == 0)
            throw new ArgumentException("Give --bodies a clan, race or all.");
        bool separate = words.Contains("--before-options", StringComparer.OrdinalIgnoreCase);
        if (separate && Given["before"].Length == 0) throw new ArgumentException("--before-options needs --before and an earlier package.");
        bool separateHide = words.Contains("--before-hide", StringComparer.OrdinalIgnoreCase);
        if (separateHide && Given["before"].Length == 0) throw new ArgumentException("--before-hide needs --before.");
        if (words.Contains("--hide", StringComparer.OrdinalIgnoreCase) && Given["hide"].Length == 0)
            throw new ArgumentException("Give --hide one or more mesh IDs from --list-meshes.");
        if (said.Contains("one-cloth") && Given["one-cloth"].Length == 0 && Given["materials"].Contains("Cloth", StringComparer.OrdinalIgnoreCase))
            throw new ArgumentException("Give --one-cloth one or more groups of materials or meshes, such as top.2+top.3.");
        if (!separateHide) Given["before-hide"] = Given["hide"];
        if (words.Contains("--frames", StringComparer.OrdinalIgnoreCase))
        {
            MotionSample.Range(Given["frames"]);
            if (!through && !words.Contains("--moments", StringComparer.OrdinalIgnoreCase) || Given["moments"].Length == 0)
                throw new ArgumentException("Give --frames the animation by name, e.g. --moments Sprint.");
        }
        if (said.Contains("rate"))
        {
            PictureRate.Parse(Given["rate"]);
            if (Given["list-meshes"].Length > 0) throw new ArgumentException("--rate needs a picture. Run --list-meshes separately.");
        }
        RegressionSuite? suite = null;
        int repeats = 1;
        if (words.Contains("--regression", StringComparer.OrdinalIgnoreCase))
        {
            if (Given["before"].Length == 0 || Given[""].Length < 2)
                throw new ArgumentException("Regression needs a candidate package and --before <package>.");
            foreach (string flag in new[] { "moments", "frames", "views", "camera", "lens", "materials", "pose", "sweep",
                "source", "what", "keep-fit", "layers", "bend", "openings", "faces", "bodies", "haircut", "list-meshes", "one-cloth", "showcase", "through" })
                if (words.Contains("--" + flag, StringComparer.OrdinalIgnoreCase))
                    throw new ArgumentException($"--regression does not take --{flag}. Each case defines its own clipping views.");
            suite = RegressionSuite.Parse(Given["regression"] switch
            {
                [] => RegressionSuite.Example,
                [var file] => File.ReadAllText(file),
                _ => throw new ArgumentException("Give --regression one suite file or omit the filename.")
            });
        }
        batch.List.CheckCameras(suite?.Cases.SelectMany(c => c.Views) ?? Given["views"], suite?.Cameras);
        if (words.Contains("--repeat", StringComparer.OrdinalIgnoreCase))
        {
            if (suite == null || Given["repeat"] is not [var repeat]) throw new ArgumentException("Use --repeat <count> with --regression.");
            repeats = RegressionSuite.Repeats(repeat);
        }
        var start = new Start(Width, Height);
        var common = Given;
        List<string> warnings = [];
        bool every = Given["every-option"].Length > 0, taken = false;
        List<Outfit> choosing = every ? [.. Given[""][1..].Select(batch.Open)] : [];
        HashSet<string>? combinations = every ? new(StringComparer.OrdinalIgnoreCase) : null;
        IEnumerable<(string Folder, string[] Options)> runs = every ? PictureOptions.Every(choosing, Given["options"], warnings.Add) : [("", Given["options"])];
        foreach (var (folder, options) in runs)
        {
            string name = job.Name;
            if (folder != "")
            {
                combinations!.Add(folder);
                name = Path.Combine(name, folder);
                Given = new(common) { [""] = [Path.Combine(common[""][0], folder), .. common[""][1..]], ["options"] = options };
            }
            var run = new PictureRun(Path.GetFullPath(Given[""][0]), name, notes);
            // Said once, under the job's own name, and recorded with every combination.
            foreach (string warning in warnings)
            {
                notes.Report(job.Name, warning);
                run.Notes.Add(new(null, warning, BeforeStart: true));
            }
            List<Action> writes = [];
            Plan? plan;
            try { plan = Take(job, name, start, batch, separate ? Given["before-options"] : null, suite, repeats, lightSteps, pixels, run, comparison, writes); }
            catch (Exception e) when (batch.Explain(e) is { } why) { throw new ArgumentException((folder == "" ? "" : folder + ": ") + why, e); }
            catch (Exception e) when (folder != "") { throw new ArgumentException($"{folder}: {e.Message}", e); }
            taken |= plan != null;
            if (plan != null) yield return plan;
            else outputs.AddRange(writes);
        }
        if (taken) batch.Lines.Add(new(job.Name, combinations, choosing));
    }

    /// <summary>Refuses a piece that can't be measured before the engine starts.</summary>
    static void Measurable(string id, MeshVisibility worn, string where)
    {
        var part = worn.Parts.FirstOrDefault(p => p.Id.Equals(id, StringComparison.OrdinalIgnoreCase));
        string? why = part == null ? "isn't there" : part.Region.Length > 0 ? "is skin" : worn.Hidden.Contains(part.Id) ? "is hidden" :
            worn.Sources?.Knows(part) == false ? "has each triangle twice, as a front and a back in the same place" : null;
        if (why != null) throw new ArgumentException($"{id}{where} {why}, so --openings can't measure it. Choose another piece of cloth from --list-meshes, with the same packages and options.");
    }

    internal static T Pick<T>(IEnumerable<T> all, string name, Func<T, string> nameOf)
    {
        foreach (var one in all) if (nameOf(one).Equals(name, StringComparison.OrdinalIgnoreCase)) return one;
        throw new ArgumentException($"\"{name}\" isn't one of: {string.Join(", ", all.Select(nameOf).Distinct())}");
    }

    sealed record PictureView(string Name, string Line, CameraPose? Camera = null, string? Heading = null);

    // The engine's generic face camera follows the hips. Calibrate the rise to the nose
    // at midpoint height before hashing the view or turning it with a measured heading.
    internal static string FaceView(string command, int race, double? lens)
    {
        double rise = race switch
        {
            101 => 1.53, 201 => 1.50, 301 => 1.63, 401 => 1.59,
            501 => 1.69, 601 => 1.55, 701 => 1.44, 801 => 1.42,
            1001 => 1.74, 1301 => 1.80, 1401 => 1.39, 1601 => 1.56, 1701 => 1.57, 1801 => 1.64,
            _ => throw new ArgumentException("Unsupported head camera.")
        };
        string[] fields = command.Split(' ');
        fields[3] = (.78 * (lens is { } through ? Lens.Further(through) : 1)).ToString("R", CultureInfo.InvariantCulture);
        fields[5] = rise.ToString(CultureInfo.InvariantCulture);
        if (race == 1601) fields[6] = "0.10";  // the head sits further forward
        return string.Join(' ', fields);
    }

    static Dictionary<string, double> MeasureHeadings(Func<string, string> ask, string[] headings, string moment)
    {
        Dictionary<string, double> turns = [];
        foreach (string part in headings)
        {
            string reply = ask("heading " + part);
            if (!double.TryParse(reply, NumberStyles.Float, CultureInfo.InvariantCulture, out double degrees) ||
                !(Math.Abs(degrees) <= 180))
                throw new InvalidDataException($"The engine gave no usable angle for the character's {part}. It returned '{reply}'.");
            turns[part] = degrees;
            string verb = part == "hips" ? "are" : "is";
            Console.WriteLine(FormattableString.Invariant($"{moment}: the character's {part} {verb} turned {degrees:F1} degrees"));
        }
        return turns;
    }

    /// <param name="lens">An angle of view, in place of the shot's own. Wide and Low keep theirs.</param>
    /// <param name="usual">One for shots without their own.</param>
    internal static string ViewOf(string text, int wearer, double? lens = null, double? usual = null)
    {
        string[] words = ViewWords.Split(text);
        if (words.Length > 2 || text.Any(char.IsControl)) throw new ArgumentException($"Invalid view {text}.");
        var near = words.Length > 1 ? Pick(Lists.Shots, words[1], s => s.Name) : null;
        string shot = near?.Name ?? "";
        string[] view = near == null ? ["", "0.08", "2.8", "0", "0.9", "0"] : near.View.Split(' ');
        double angle = double.TryParse(words[0], CultureInfo.InvariantCulture, out double given) ? given : Pick(Sides, words[0], s => s.Name).Angle;
        if (!double.IsFinite(angle * Math.PI)) throw new ArgumentException("Use a finite camera angle.");
        string yaw = (angle * Math.PI / 180).ToString("R", CultureInfo.InvariantCulture);
        if (wearer != 0 && shot is ("" or "Full"))
            return Lens.Through("view " + RacePreview.FullView(yaw, wearer), lens ?? usual);
        if (near is { Stays: true }) return Lens.Through($"view {yaw} {string.Join(' ', view[1..])}", near.Lens);       // further away, Low is under the floor and Wide behind the wall of the Sun Court
        return Lens.Through($"view {yaw} {string.Join(' ', view[1..])} follow {near?.Along}".TrimEnd(), lens ?? near?.Lens ?? usual);
    }

    /// <summary>The slots of the packages that a run is about, as in sho. A design's own outfits only count without any.</summary>
    /// <param name="gear">Pieces of the game's own that it is about too.</param>
    internal static string[] Pieces(List<Outfit> outfits, int given, int? onlySet, bool headOnly, IEnumerable<Slot>? gear = null) =>
        [.. outfits.TakeLast(given > 0 ? given : outfits.Count).SelectMany(o => GearTables.Replaced(o.Active().Files.Keys))
            .Where(p => onlySet == null || p.Set == onlySet).Select(p => p.Part)
            .Concat(onlySet == null ? (gear ?? []).Where(s => s.Item > 0).Select(s => s.Part) : [])
            .Where(part => !headOnly || part == 0).Distinct().Order().Select(p => GearTables.Parts[p])];

    /// <summary>Read the studio settings, characters, clip lengths and packages once for the whole command.</summary>
    sealed class Batch(JobList list, Saved saved, PictureMachine? machine)
    {
        public readonly PictureMachine? Machine = machine;
        public readonly Lazy<string[]> StartFiles = new(Engine.StartFiles);
        public readonly Saved Saved = saved;
        public readonly JobList List = list;
        public readonly Dictionary<string, CameraPose> Cameras = list.WithSaved(saved.Cameras);
        public readonly ClipLengths Clips = new(MeshVisibility.Benchmark);
        readonly Dictionary<string, Outfit> imported = new(StringComparer.OrdinalIgnoreCase);
        List<Appearance>? looks;
        /// <summary>The lines that take pictures.</summary>
        public readonly List<PictureOptions.Line> Lines = [];
        readonly HashSet<string> said = [];
        readonly Dictionary<string, HashSet<string>> held = new(StringComparer.OrdinalIgnoreCase);
        readonly Dictionary<string, string> lacking = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>Game files that a package names without holding them. The pictures are taken all the same.</summary>
        public List<string> Lacks(Outfit outfit)
        {
            if (!held.TryGetValue(outfit.Folder, out var files))
                held[outfit.Folder] = files = [.. Directory.EnumerateFiles(outfit.Folder).Select(f => Path.GetFileName(f)!.ToLowerInvariant())];
            List<string> gone = [];
            foreach (var (game, disk) in outfit.Active().Files)
                if (!files.Contains(Path.GetFileName(disk).ToLowerInvariant()) && !File.Exists(disk))
                {
                    gone.Add(game);
                    lacking[disk] = $"{Named(outfit)} names {game}, but doesn't hold that file. It can't be shown without it. Add the file to the package, or take out the entry.";
                }
            gone.Sort(StringComparer.Ordinal);
            return gone;
        }

        static string Named(Outfit outfit) => $"{outfit.Name} {outfit.Version}".TrimEnd();

        /// <summary>The console has each missing file once, and the notes of every job have all of its own.</summary>
        public void Warn(PictureRun run, List<(Outfit Outfit, List<string> Gone)> lacks)
        {
            foreach (var (outfit, gone) in lacks)
            {
                bool fresh = false;
                foreach (string game in gone) fresh |= said.Add(outfit.Folder + "|" + game);
                run.Report(gone.Count == 1 ? $"Warning: {Named(outfit)} names {gone[0]}, but doesn't hold that file." :
                    $"Warning: {Named(outfit)} names {gone.Count} files that it doesn't hold: {string.Join(", ", gone.Take(6))}{(gone.Count > 6 ? $" and {gone.Count - 6} more" : "")}.", quiet: !fresh);
            }
        }

        /// <summary>Extra skeletons the packages ask for but the engine can't change.</summary>
        public void WarnSkeletons(PictureRun run, List<(string Name, List<Outfit> Outfits)> versions,
            IEnumerable<Slot> pieces, (string Name, int Wearer, bool HeadOnly)[] characters, int? onlySet)
        {
            static string Number(int id) => id == 0 ? "none" : id.ToString();
            List<(string Character, string Version, string Text)> notes = [];
            foreach (var (version, outfits) in versions)
            {
                var active = outfits.Select(o => o.Active()).ToArray();
                var edits = active.Select(a => a.Edits).ToArray();
                if (edits.All(list => list.Count == 0)) continue;

                // As in Wardrobe.Commands, filter the claims before the last one wins.
                int[] sets = new int[2];
                foreach (var (set, part) in pieces.Where(p => p.Item > 0).Select(p => (p.Gear.Set, p.Part))
                    .Concat(active.SelectMany(a => GearTables.Replaced(a.Files.Keys))))
                    if (part is 0 or 1 && (onlySet == null || set == onlySet)) sets[part] = set;

                foreach (var (name, wearer, headOnly) in characters)
                    for (int part = 0; part < (headOnly ? 1 : 2); part++)
                    {
                        int set = sets[part];
                        if (set == 0 || GearTables.SkeletonEdit(edits, part, wearer, set) is not { } edit) continue;
                        notes.Add((name, version.TrimStart(',', ' '),
                            $"{Named(outfits[edit.Outfit])} sets the extra skeleton of the {GearTables.Names[part]} (set {set}) to {Number(edit.Entry)}. " +
                            $"AetherFrame can't use that edit and keeps the game's: {Number(edit.Game)}. Bones and physics can differ from the game."));
                    }
            }

            // Combine versions only when the same characters share the note, keeping the order of first mention.
            var groups = notes.GroupBy(n => (n.Text, n.Version), n => n.Character)
                .Select(g => (g.Key.Text, g.Key.Version, Who: g.Count() == characters.Length ? "" : string.Join(", ", g)));
            foreach (var same in groups.GroupBy(g => (g.Text, g.Who)))
            {
                string side = same.Count() == versions.Count ? "" : same.First().Version;
                string who = string.Join(", ", new[] { same.Key.Who, side }.Where(s => s != ""));
                string text = "Note: " + (who == "" ? "" : who + ": ") + same.Key.Text;
                run.Report(text, quiet: !said.Add(text));
            }
        }

        /// <summary>A model or a material must be read, and the path in the temporary folder says nothing to the user.</summary>
        public string? Explain(Exception e) => e is FileNotFoundException { FileName: { } file } && lacking.TryGetValue(file, out string? why) ? why : null;

        public List<Appearance> Looks()
        {
            if (looks != null) return looks;
            if (!GameFiles.UseFolder(Saved.Game))
                throw new InvalidOperationException("Open AetherFrame.exe and select your installed FINAL FANTASY XIV folder before taking pictures.");
            // As in the studio: the saved characters, the designs' and the one being edited.
            var all = Lists.Looks();
            foreach (var kept in Saved.Designs.Select(d => new Appearance(d.Name, Convert.FromHexString(d.Look))))
                if (!all.Any(l => l.Bytes.SequenceEqual(kept.Bytes))) all.Add(kept);
            if (Saved.Edited.Length == 52) all.Insert(1, new($"{Saved.EditedName}, edited", Convert.FromHexString(Saved.Edited), Saved.EditedVoice));
            return looks = all;
        }

        public Outfit Open(string package)
        {
            if (!imported.TryGetValue(package, out var first))
                return imported[package] = Outfit.Import(package, Wardrobe.Library, measure: true);
            var outfit = new Outfit();
            outfit.Take(first);
            outfit.Load();
            return outfit;
        }

        public List<Outfit> Wear(IEnumerable<string> packages, Design? design, string[] options, Action<string> report, bool allowMissing = false)
        {
            List<Outfit> outfits = [.. packages.Select(Open)];
            int[] dyes = [.. Given["dyes"].Select(d => Pick(Lists.Dyes, d, x => x.Name).Id), 0, 0];
            foreach (var outfit in outfits) (outfit.Dyes[0].First, outfit.Dyes[0].Second) = (dyes[0], dyes[1]);
            PictureOptions.Select(outfits, options, allowMissing, report);
            List<Outfit> lost = [];
            foreach (var kept in design?.Outfits.Where(o => !outfits.Any(x => x.Name == o.Name)).Reverse() ?? [])
            {
                Outfit? outfit;
                bool there = Path.Exists(kept.Source);
                if (there && Outfit.NameIn(kept.Source) == kept.Name) (outfit = Open(kept.Source)).Follow(kept);
                else
                {
                    if (Saved.Outfits.Find(o => o.Name == kept.Name) is { } listed) kept.Folder = listed.Folder;       // as in the studio, the current version
                    outfit = kept.Restore(Wardrobe.Library);
                    if (outfit == null) { lost.Add(kept); continue; }
                    report($"Warning: The package of {kept.Name} {(there ? "holds another mod now" : "is gone")}. The studio's copy is used.");
                }
                outfits.Insert(0, outfit);
            }
            if (lost.Count > 0) report("Warning: " + Outfit.LeftOut($"the design {design!.Name}", lost));
            return outfits;
        }
    }

    /// <summary>Checks what one run asks for. The answer takes the pictures, or is nothing if there are none to take.</summary>
    static Plan? Take(JobList.Job job, string jobName, Start engine, Batch batch, string[]? beforeOptions, RegressionSuite? suite, int repeats,
        double[] lightSteps, (int X, int Y)[] pixels, PictureRun run, PictureComparison? comparison, List<Action> outputs)
    {
        Action<string> report = run.Report;
        // Every frame of a movement, or a part of it. These frames aren't pictures.
        bool through = Given["through"].Length != 0;
        (int First, int Last)? part = through && Given["frames"].Length != 0 ? MotionSample.Range(Given["frames"]) : null;
        bool scan = !through && Given["frames"].Length != 0;
        List<(string Name, int Motion, int Frame, bool Exact)> moments = [];
        List<string> errors = [];
        foreach (string text in Given["moments"])
            try { moments.Add(Motion.MomentOf(text, scan || through)); }
            catch (ArgumentException e) { errors.Add(e.Message); }
        if (moments.Count == 0) throw new ArgumentException(string.Join(" ", errors.Distinct()));
        var saved = batch.Saved;
        var looks = batch.Looks();
        var design = Given["design"].Length == 0 ? null : Pick(saved.Designs, Given["design"][0], d => d.Name);
        var shown = saved.Shown(looks);
        string from = design != null ? "design" : "studio";
        byte[] look = Given["character"] is [var character, ..] ? LookOf(character, looks, out from)
            : design != null ? Convert.FromHexString(design.Look) : shown.Bytes.ToArray();
        if (Given["faces"].Length > 0 && Given["character"].Length > 0)
            throw new ArgumentException("Choose either --faces or --character.");
        int? onlySet = Given["only-set"] switch
        {
            [] when !job.Words.Contains("--only-set", StringComparer.OrdinalIgnoreCase) => null,
            [var value] when int.TryParse(value, out int id) && id > 0 => id,
            _ => throw new ArgumentException("Give --only-set one positive model set number.")
        };
        bool bodies = Given["bodies"].Length > 0;
        bool full = bodies || Given["full-body"].Length > 0;
        if (full && (Given["faces"].Length > 0 || Given["head-only"].Length > 0) || bodies && Given["character"].Length > 0)
            throw new ArgumentException("Choose --bodies, --character with --full-body, or a head-only inspection.");
        List<Appearance> wearers = bodies ? RacePreview.Samples(Given["bodies"]) :
            Given["faces"].Length > 0 ? FaceSamples(Given["faces"]) : [new("", look)];
        if (full && wearers.Any(w => !RacePreview.Supports(w.Bytes)))
            throw new ArgumentException("Full outfit previews support female Hyur, Elezen, Miqo'te, Au Ra and Viera.");
        var sessions = wearers.Select(w => (w.Name, Look: w.Bytes, Cuts: HaircutsOf(Given["haircut"], w.Bytes[4], w.Bytes[1]))).ToList();
        bool HeadOnly(string name, byte[] bytes) => !full && (name != "" || Given["head-only"].Length > 0 || GearTables.RaceCode(bytes) != 801);
        var tests = suite == null ? null : RegressionRun.Prepare(suite, batch.Cameras, HeadOnly("", look) ? 0 : GearTables.RaceCode(look));
        if (through)
        {
            if (sessions.Count * sessions[0].Cuts.Count > 1) throw new ArgumentException("--through needs one character with one --haircut.");
            if (HeadOnly("", look)) throw new ArgumentException("--through needs a whole outfit. " + (RacePreview.Supports(look) ? "Add --full-body." : "Those need a female Hyur, Elezen, Miqo'te, Au Ra or Viera."));
            moments = [.. moments.DistinctBy(m => m.Motion)];
        }
        // As far as anyone knows without the engine
        int? Length(int motion) => batch.Clips.Frames(motion, GearTables.RaceCode(look));
        (int First, int Last) Part(int motion) => part ?? (0, (Length(motion) ?? 1) - 1);
        long Read(int motion) => (long)Part(motion).Last - Part(motion).First + 1;
        var (start, end) = scan ? MotionSample.Range(Given["frames"]) : (0, 0);
        var ranges = tests != null
            ? tests.Select(t => (t.Id, $"{t.Case.Motion} {t.Case.First}-{t.Case.Last}", t.Case.First, t.Case.Last))
            : through ? moments.Select(m => (m.Motion, part is var (a, b) ? $"{m.Name} {a}-{b}" : m.Name, Part(m.Motion).First, Part(m.Motion).Last))
            : moments.Select(m => scan ? (m.Motion, $"{m.Name} {start}-{end}", start, end) : (m.Motion, m.Name, m.Frame, m.Frame));
        string frameList = Given["list-meshes"].Length > 0 ? "" : batch.Clips.Check(ranges,
            [.. sessions.Select(s => (s.Name, GearTables.RaceCode(s.Look)))], errors, report);
        if (errors.Count != 0) throw new ArgumentException(string.Join(" ", errors.Distinct()));
        if (through) frameList = $"at most, of the worst of {Count(moments.Sum(m => Read(m.Motion)), "frame")} in {frameList}";
        bool hideTail = Given["hide-tail"].Length > 0;
        if (hideTail && (Given["head-only"].Length > 0 || sessions.Any(s => (!bodies && s.Name != "") || GearTables.RaceCode(s.Look) != 801)))
            throw new ArgumentException("--hide-tail requires a full outfit on a female Miqo'te.");
        var poses = Given["pose"].Select(p => (Name: p, Turns: Poses.Parse(p))).DefaultIfEmpty(("", [])).ToList();
        int? rate = Given["rate"].Length == 0 ? null : PictureRate.Parse(Given["rate"]);
        var wet = Given["wet"].Length == 0 ? null : Wetness.Parse(string.Join(' ', Given["wet"]));
        var displays = Given["materials"].Select(m => Enum.Parse<Display>(Pick(Enum.GetNames<Display>(), m, n => n))).ToList();
        bool keepFit = Given["keep-fit"].Length > 0;
        bool withBones = Given["bones"].Length > 0;
        bool withMasks = comparison != null || Given["comparison-masks"].Length > 0;
        var opening = Given["openings"].Length == 0 ? null : OpeningReport.Parse(Given["openings"]);
        if (opening != null && !displays.Any(d => d is Display.Clipping or Display.Clearance))
            throw new ArgumentException("Choose --materials Clipping or Clearance for --openings.");
        bool source = Given["source"].Length > 0;
        bool allSpots = ContactSource.AllSpots(Given["source"]);
        if (allSpots && (!displays.Contains(Display.Clipping) || displays.Contains(Display.Clearance)))
            throw new ArgumentException("Use --source all-spots with --materials Clipping. Run Clearance separately with --source peak or X Y.");
        int sourcePixel = source && !allSpots ? ContactSource.Pixel(Given["source"], Width, Height) : -1;
        if (displays.Contains(Display.Layers) && Given["layers"].Length != 2)
            throw new ArgumentException("Use --layers with two island IDs from --list-meshes.");
        if (displays.Contains(Display.Bend) && Given["bend"].Length == 0)
            throw new ArgumentException("Use --bend with strap IDs from --list-meshes.");
        if ((source || keepFit && !displays.Any(d => d is Display.Layers or Display.Bend or Display.Backs or Display.Cloth or Display.Gaps)) && !displays.Any(d => d is Display.Clipping or Display.Clearance))
            throw new ArgumentException("Choose --materials Clipping or Clearance for source inspection.");
        // The frames that --through photographs. The engine has to read the movements first.
        List<(string Name, int Motion, ThroughScan.Frame Frame)> worst = [];
        IEnumerable<(string Name, int Motion, int Frame, bool Exact, bool First, string Clip)> Sequence()
        {
            if (through)
            {
                foreach (var m in worst) yield return (m.Name, m.Motion, m.Frame.Number, true, true, m.Name);
                yield break;
            }
            foreach (var m in moments)
                for (int i = start; i <= end; ++i)
                    yield return (scan ? $"{m.Name} {i:D4}" : m.Name, m.Motion, scan ? i : m.Frame, m.Exact, i == start, m.Name);
        }
        int steps = lightSteps.Length > 0 ? lightSteps.Length : Given["sweep"].Length == 0 ? 1 : int.Parse(Given["sweep"][0]);
        if (Given["light"] is not [var angle] || !double.TryParse(angle, NumberStyles.Float, CultureInfo.InvariantCulture, out double degrees) || !double.IsFinite(degrees))
            throw new ArgumentException("Give --light one finite angle in degrees.");
        IEnumerable<(double Degrees, string Label)> Angles()
        {
            if (lightSteps.Length > 0)
            {
                for (int i = 0; i < steps; i++) yield return (lightSteps[i], LightSteps.Label(i, lightSteps[i]));
                yield break;
            }
            for (int i = 0; i < steps; i++)
            {
                double d = ((degrees % 360 + 360) % 360 + i * 360.0 / steps) % 360;
                yield return (d, steps > 1 ? FormattableString.Invariant($", stripe {i + 1:D3} ({d:0.##} deg)") : "");
            }
        }
        bool worstSide = through && Given["camera"].Length == 0 && !job.Words.Contains("--views", StringComparer.OrdinalIgnoreCase);
        double? lens = Lens.Parse(Given["lens"]), usualLens = Given["showcase"].Length > 0 ? ShowcaseLens : null;
        IEnumerable<PictureView> Views(int code, bool headOnly)
        {
            if (Given["camera"].Length > 0)
            {
                var pose = CameraPose.Parse(Given["camera"]).Through(lens);
                yield return new("Custom camera", pose.Command(), pose);
                yield break;
            }
            if (worstSide)
            {
                yield return new("worst side", ViewOf("front", full ? code : 0, lens, usualLens));      // until the movements are read
                yield break;
            }
            foreach (string view in Given["views"])
            {
                if (!view.StartsWith('@'))
                {
                    var (shot, heading) = ViewWords.SeparateHeading(view);
                    string line = ViewOf(shot, full ? code : 0, lens, usualLens);
                    if ((headOnly || full) && shot.EndsWith(" Face", StringComparison.OrdinalIgnoreCase))
                        line = FaceView(line, code, lens ?? usualLens);
                    yield return new(view, line, Heading: heading);
                    continue;
                }
                var (name, saw) = ViewWords.SavedCamera(view, batch.Cameras);
                var pose = batch.List.Through(name, saw, lens, usualLens);
                yield return new("Camera " + name, pose.Command(), pose);
            }
        }
        var views = sessions.DistinctBy(s => GearTables.RaceCode(s.Look)).ToDictionary(s => GearTables.RaceCode(s.Look),
            s => Views(GearTables.RaceCode(s.Look), HeadOnly(s.Name, s.Look)).ToList());
        string[] headings = [.. views.Values.SelectMany(list => list).Select(v => v.Heading).OfType<string>().Distinct()];
        if (headings.Length > 0 && sessions.Any(s => HeadOnly(s.Name, s.Look)))
            throw new ArgumentException("\"with chest\" and \"with hips\" need a full body. Leave out --head-only or --faces, or use --full-body for a supported character.");
        int skin = (int)Enum.Parse<Skin>(Pick(Enum.GetNames<Skin>(), Given["skin"][0], n => n)), hair = (int)Enum.Parse<Hair>(Pick(Enum.GetNames<Hair>(), Given["hair"][0], n => n));
        IEnumerable<Scene> places = Scenes.Places;
        static string Quoted(string name) => name.Contains(' ') ? $"\"{name}\"" : name;
        if (Given["place"] is [var named, ..] && places.SelectMany(p => p.Times, (p, t) => (p.Name, Time: t.Name)).Where(p => named.EndsWith(p.Time, StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(p => named.Contains(p.Name.Split(' ')[^1], StringComparison.OrdinalIgnoreCase)).FirstOrDefault() is { Time: { } wanted } at)
            throw new ArgumentException($"{wanted} is a time of day. Use {(Given["showcase"].Length > 0 ? "--showcase" : "--place")} {Quoted(at.Name)} --time {wanted}.");
        if (Given["place"].Length > 1)
            throw new ArgumentException("Give --place one place. Put a name of several words in quotes, as in --place \"Winter Garden\". A time of day goes behind --time, as in --place Lake --time Night.");
        var place = Given["place"].Length == 0 ? Scenes.Default : Pick(places, Given["place"][0], s => s.Name);
        // Up to 1.10 these were the moon and the tree. Who showcases the Lake or names a time knows the new one.
        if (place.Name == "Lake" && Given["time"].Length + Given["showcase"].Length == 0 && degrees is 180 or 270)
            report(degrees == 180 ? "Note: The Lake changed in 1.11. --light 180 has the woods behind the character now. For the moon, use --time Night --views \"front low\" without --light."
                : "Note: The Lake changed in 1.11. The tree is behind the character with --light 37 now.");
        if (Given["time"] is [var time])
        {
            if (place.Times.Length > 0) place = place.At(Pick(place.Times, time, t => t.Name).Name);
            else if (!job.Elsewhere)
            {
                if (Given["sweep"].Length > 0) throw new ArgumentException("--sweep uses the Stripes place, which has no times of day. Leave out --time.");
                string[] with = [.. places.Where(p => p.Times.Length > 0).Select(p => p.Name)];
                throw new ArgumentException($"{place.Name} has no times of day for --time. " + (with.Length == 0 ? "No place in this copy has." : $"Choose a place that has, as in --place {Quoted(with[0])} --time {time}. These have: {string.Join(", ", with)}."));
            }
        }
        // The same picture has the same inputs, whether its time was named or is the usual one
        Given["time"] = place.Time == "" ? [] : [place.Time];
        double light = (lightSteps.Length > 0 ? lightSteps[0] % 360 : degrees) * Math.PI / 180;
        // A place made for pictures has one best side and one light. The character turns and the camera stays.
        string? Turn(PictureView view, double angleDegrees)
        {
            if (steps == 1 && place.Set == null) return null;
            double facing = place.Set?.Facing(double.Parse(view.Line.Split(' ')[1], CultureInfo.InvariantCulture) * 180 / Math.PI) ?? 0;
            return FormattableString.Invariant($"turn {(angleDegrees + facing) % 360 * Math.PI / 180:R}");
        }
        List<(string Name, List<Outfit> Outfits)> versions = [("", batch.Wear(Given[""][1..], design, Given["options"], report))];
        if (Given["before"].Length > 0) versions = [(", before", batch.Wear(Given["before"], design, beforeOptions ?? Given["options"], report, allowMissing: beforeOptions == null && suite == null)), (", after", versions[0].Outfits)];

        bool listMeshes = Given["list-meshes"].Length > 0;
        bool everyOption = Given["every-option"].Length > 0;
        // Said only when all models and materials are read. Without one of those there are no pictures, and the mistake names it.
        List<(Outfit Outfit, List<string> Gone)> missingFiles = [.. versions.SelectMany(v => v.Outfits).Distinct().Select(o => (o, batch.Lacks(o))).Where(l => l.Item2.Count > 0)];
        if (hideTail && versions.Any(v => !Wardrobe.HasBody(v.Outfits, design?.Gear ?? [], onlySet)))
        {
            if (!everyOption) throw new ArgumentException("--hide-tail needs an active Body item.");
            hideTail = false;
            report("Note: This combination has no active Body item on at least one side. The tail stays visible.");
        }
        if (onlySet is { } setId)
        {
            bool head = sessions.Any(s => HeadOnly(s.Name, s.Look));
            if (versions.Any(v => !v.Outfits.SelectMany(o => GearTables.Replaced(o.Active().Files.Keys)).Any(p => p.Set == setId && (!head || p.Part == 0)) &&
                design?.Gear.Any(p => p.Item > 0 && p.Gear.Set == setId && (!head || p.Part == 0)) != true))
                throw new ArgumentException($"No active item uses set {setId} for --only-set.");
        }
        if (place.Set is { } photo && !listMeshes && (long)Width * Height > photo.MostDots)
            report(FormattableString.Invariant($"Note: Pictures of {Width} × {Height} in the {place.Name} need about {photo.Needs((long)Width * Height) / 1024:0.#} GB of graphics memory, which may be more than this card has free. If the engine stops, {(RenderScale > 1 ? "use a lower --render-scale" : "take them in the Studio")}."));
        if (Given["faces"].Length + Given["head-only"].Length == 0 && HeadOnly("", look))
            report($"Note: Only head gear is shown, as on everyone but a female Miqo'te. {(RacePreview.Supports(look) ? "Add --full-body for the whole outfit." : "Whole outfits need a female Hyur, Elezen, Miqo'te, Au Ra or Viera.")}");
        string[] Checked((string Name, List<Outfit> Outfits) version, bool headOnly)
        {
            int given = version.Name == ", before" ? Given["before"].Length : Given[""].Length - 1;
            return Pieces(version.Outfits, given, onlySet, headOnly, given == 0 ? design?.Gear : null);
        }
        // Clothes that nobody puts on have no faults either
        if (!listMeshes && (suite != null || displays.Any(d => d is Display.Clipping or Display.Clearance or Display.Backs or Display.Cloth or Display.Gaps)) && sessions.Any(s => HeadOnly(s.Name, s.Look)) &&
            versions.All(v => Checked(v, true).Length == 0 && Checked(v, false).Length > 0))
            throw new ArgumentException("Only head gear is worn here, and there is none, so nothing can be measured. " +
                (Given["faces"].Length > 0 ? "Use --bodies for whole outfits." : Given["head-only"].Length > 0 ? "Leave --head-only out." :
                RacePreview.Supports(look) ? "Add --full-body." : "Whole outfits need a female Hyur, Elezen, Miqo'te, Au Ra or Viera."));
        string folder = Path.GetFullPath(Given[""][0]);
        List<(string Character, string Version, List<Need> Needs)> lacks = [];
        List<(string Character, string Version, List<Need> Needs)> unmeasurable = [];
        var selections = new Dictionary<(string Version, string Wearer), MeshVisibility>();
        var groups = displays.Contains(Display.Cloth) && Given["one-cloth"].Length > 0 ? new ClothGroups(Given["one-cloth"]) : null;
        List<MeshParts.Part[]> available = [];
        bool needModels = listMeshes || suite != null || opening != null || groups != null ||
            Given["hide"].Length + Given["before-hide"].Length + Given["layers"].Length + Given["bend"].Length > 0;
        if (needModels) foreach (var version in versions)
            foreach (var session in sessions)
            {
                bool before = version.Name == ", before";
                string[] hidden = Given[before ? "before-hide" : "hide"];
                string[] islands = Given[before ? "before-layers" : "layers"];
                // Only decode meshes when a check needs the actual pieces.
                bool select = listMeshes || hidden.Length > 0;
                bool traceSources = opening != null || islands.Length > 0 || Given["bend"].Length > 0;
                var selection = select || traceSources || groups != null
                    ? new MeshVisibility(hidden) { TraceSources = traceSources || !select } : null;
                List<Need> needs = [];
                Wardrobe.Commands(version.Outfits, design?.Gear ?? [], session.Look, Display.Real,
                    HeadOnly(session.Name, session.Look), onlySet, hideTail, selection, needs: needs);
                string side = version.Name.TrimStart(',', ' ');
                lacks.Add((session.Name, side, needs));
                if (selection == null) continue;
                if (groups != null) available.Add([.. selection.Parts]);
                // Only a missing piece used by this measurement prevents checking its island IDs.
                var slots = islands.Concat(Given["bend"]).Select(id => id.Split('.')[0]).ToHashSet(StringComparer.OrdinalIgnoreCase);
                if (opening != null) slots.Add(opening.Part.Split('.')[0]);
                bool Needed(string piece) => slots.Contains(GearTables.Parts[Array.IndexOf(GearTables.Names, piece)]);
                var missingPieces = needs.Where(n => n.Pieces.Any(Needed)).ToList();
                unmeasurable.Add((session.Name, side, missingPieces));
                if (missingPieces.Count != 0) continue;
                if (islands.Length != 0) LayerCheck.Select(selection.Parts, islands);
                if (Given["bend"].Length != 0) BendCheck.Select(selection.Parts, Given["bend"]);
                if (opening != null)
                    Measurable(opening.Part, selection, (before ? " in the earlier version" : "") + (session.Name == "" ? "" : " on " + session.Name));
                if (suite == null && select) selections.Add((version.Name, session.Name), selection);
            }
        if (suite != null && Need.Tell(lacks, ", so the two versions can't be compared") is { Count: > 0 } missing)
            throw new ArgumentException(string.Join(" ", missing));
        if (Need.Tell(unmeasurable, ", so these pieces can't be measured") is { Count: > 0 } why) throw new ArgumentException(string.Join(" ", why));
        // A check reads no models, but it mustn't approve what the pictures then refuse.
        if (missingFiles.Any(l => l.Gone.Any(g => !g.EndsWith(".tex"))) && !needModels && batch.Machine == null)
            foreach (var version in versions)
                foreach (var session in sessions)
                    Wardrobe.Commands(version.Outfits, design?.Gear ?? [], session.Look, Display.Real, HeadOnly(session.Name, session.Look), onlySet, hideTail, needs: []);
        groups?.Validate(available, report, allowMissing: everyOption);
        if (listMeshes || everyOption || selections.Count > 0) outputs.Add(() =>
        {
            if (listMeshes) Directory.CreateDirectory(folder);
            // A mesh list leaves pictures alone, and their record knows this file.
            if (everyOption && suite == null && !(listMeshes && File.Exists(Path.Combine(folder, "run.json")))) PictureOptions.Save(folder, versions);
            foreach (var ((version, wearer), selection) in selections)
            {
                string suffix = wearer.Length == 0 ? "" : ", " + wearer;
                selection.Write(Path.Combine(folder, $"meshes{suffix}{version}.json"));
            }
        });
        var characters = sessions.Select(s => (s.Name, GearTables.RaceCode(s.Look), HeadOnly(s.Name, s.Look))).ToArray();
        if (listMeshes)
        {
            batch.Warn(run, missingFiles);
            batch.WarnSkeletons(run, versions, design?.Gear ?? [], characters, onlySet);
            return null;
        }
        if (hideTail && displays.Contains(Display.Clipping)) report("Note: The tail is hidden, so nothing was checked against it.");

        long changes = tests != null ? (long)tests.Length * repeats * 2 :
            checked(sessions.Sum(s => (long)s.Cuts.Count) * versions.Count * poses.Count * (through ? moments.Sum(m => Math.Min(ThroughScan.Worst, Read(m.Motion))) : moments.Count));
        int frameCount = end - start + 1;
        long perMaterial = tests != null ? RegressionRun.PictureCount(tests, repeats) :
            checked(changes * views.First().Value.Count * frameCount * steps);
        long pictures = checked(perMaterial * displays.Count);
        double seconds = PictureTiming.Estimate(place == Scenes.Default, changes, perMaterial, frameCount,
            tests == null ? displays : [Display.Clipping], withBones, rate);
        if (through) seconds += PictureTiming.Through(moments.Sum(m => Read(m.Motion)), rate!.Value);
        bool posed = Given["pose"].Length > 0 || tests?.Any(t => t.Case.Pose != null) == true;
        bool hat = versions.SelectMany(v => v.Outfits).Where(o => design?.Outfits.Any(d => d.Name == o.Name) != true).SelectMany(o => o.Dyes).Any(d => d.Piece is "Head" or "Earrings" or "Necklace");
        string[] floor = place.Set is { } set ? [set.Ground] : [];
        string[] setup = ["eyes still", "rays 0", place.Set?.Plain ?? "photo off", .. floor, $"time {Scene.Noon}", $"skin {skin}", $"hair {hair}", "scene " + place.Place,
            FormattableString.Invariant($"turn {light}"), wet?.Command ?? "wet off", PictureRate.Command(rate), Given["full-wait"].Length > 0 ? "wait full" : "wait ready"];

        static byte[] WithHair(byte[] person, int haircut)
        {
            byte[] copy = person.ToArray();
            if (haircut > 0) copy[6] = (byte)haircut;
            return copy;
        }

        List<string> Dress((string Name, List<Outfit> Outfits) version, Display display, byte[] person,
            bool headOnly, MeshVisibility? selection, List<Need> needs)
        {
            // Parts uses the original light and dark. Skip the studio's repeating submesh palette.
            var lines = Wardrobe.Commands(version.Outfits, design?.Gear ?? [], person, display == Display.Parts ? Display.Real : display,
                headOnly, onlySet, hideTail, selection,
                needs);
            var finish = display == Display.Real ? place.Set : null;
            lines.Add(finish == null ? "rays 0" : "rays 3");
            lines.Add(finish?.Photo ?? place.Set?.Plain ?? "photo off");
            return lines;
        }

        if (batch.Machine is { } machine)
        {
            string who = Given["character"].FirstOrDefault() ?? design?.Name ?? shown.Name;
            run.Describe(machine, job.Words, versions[^1].Outfits, versions.Count > 1 ? versions[0].Outfits : [],
                [.. sessions.Select(s => new PictureRun.Person(s.Name == "" ? who : s.Name, s.Name == "" ? from : "sample", Convert.ToHexString(s.Look)))],
                place.Name, Width, Height, RenderScale);
            run.Rate = rate;
            run.Time = place.Time == "" ? null : place.Time;
            if (suite == null)
            {
                var inputs = new PictureInputs(machine, Width, Height, Given, withMasks);
                inputs.Start(batch.StartFiles.Value);
                foreach (string line in setup) inputs.Add(line);
                if (versions.Count > 1) inputs.Add($"compare head {hat}");
                foreach (var version in versions)
                    foreach (var display in displays)
                    foreach (var session in sessions)
                    foreach (var haircut in session.Cuts)
                    {
                        byte[] person = WithHair(session.Look, haircut.Value);
                        bool head = HeadOnly(session.Name, person);
                        // Only hidden parts change the file mappings. Inspection-only catalogues
                        // can wait for capture, especially when every line will be kept.
                        var selection = selections.GetValueOrDefault((version.Name, session.Name));
                        inputs.Add($"side{version.Name} {display} {string.Join(' ', Checked(version, head))}");
                        inputs.Wear(person, Dress(version, display, person, head, selection, []));
                    }
                foreach (var pose in poses) inputs.Add(Pose.Command(pose.Turns));
                if (through)
                    foreach (var m in moments) inputs.Add($"through {Lists.Play(m.Motion)}");
                foreach (var moment in Sequence())
                {
                    if (moment.First) inputs.Add(Lists.Play(moment.Motion));
                    inputs.Add(MotionSample.Seek(moment.Frame, moment.First));
                }
                foreach (var view in views.Values.SelectMany(v => v))
                {
                    // Its pictures are called after it.
                    inputs.Add($"view name {view.Name}");
                    inputs.Add(view.Heading == null ? view.Line : $"{view.Line} with {view.Heading}");
                    foreach (var step in Angles())
                        if (Turn(view, step.Degrees) is { } turn) inputs.Add(turn);
                }
                run.Identify(inputs);
            }
        }
        batch.Warn(run, missingFiles);
        batch.WarnSkeletons(run, versions, design?.Gear ?? [], characters, onlySet);
        return new Plan(job, jobName, Given, RenderScale, engine, pictures, seconds, posed, frameList, run, outputs, Ask =>
        {
            // An earlier job may have left another place, light, weather or pose.
            foreach (string line in setup) Ask(line);

            if (suite != null)
            {
                var reportPath = RegressionRun.Run(suite, repeats, folder,
                    new(versions[0].Outfits, Given["before-hide"], Given["before"].Length), new(versions[1].Outfits, Given["hide"], Given[""].Length - 1),
                    look, design?.Gear ?? [], HeadOnly("", look), onlySet, hideTail, batch.Cameras,
                    line => Task.FromResult(Ask(line)), Console.WriteLine, withBones: withBones, prepared: tests).GetAwaiter().GetResult();
                run.Regression(reportPath);
                Console.WriteLine(reportPath);
                return;
            }

            // Ordinary pictures only warn about missing pieces. Don't load their models during a check.
            if (!needModels)
            {
                lacks.Clear();
                foreach (var version in versions)
                    foreach (var session in sessions)
                    {
                        lacks.Add((session.Name, version.Name.TrimStart(',', ' '), []));
                        Wardrobe.Commands(version.Outfits, design?.Gear ?? [], session.Look, Display.Real,
                            HeadOnly(session.Name, session.Look), onlySet, hideTail, needs: lacks[^1].Needs);
                    }
            }
            foreach (string warning in Need.Tell(lacks, ", so the pictures and checks are incomplete")) report("Warning: " + warning);

            // These begin empty each time, because a job may be done again.
            var timeline = new List<object>();
            var layerShots = new List<LayerShot>();
            var bendShots = new List<BendShot>();
            var gapShots = new List<GapReport.Shot>();
            var clothShots = new List<ClothReport.Shot>();
            var sweeps = new Dictionary<string, List<(double Degrees, string File)>>();
            var clips = new Dictionary<string, (string Series, string Version, int Frame, double Seconds)>(StringComparer.OrdinalIgnoreCase);
            PartColours.Begin(versions.SelectMany(v => v.Outfits).Select(o => o.Source == "" ? o.Folder : o.Source));
            List<string> names = [];
            HashSet<string> inspections = [], rendered = [], unmasked = [];     // unmasked: what matters is close to the head
            Dictionary<string, double[]> heads = [];
            Dictionary<string, string> frames = [];         // which frame of the animation each picture shows
            // Keep the first package's angles for the same frame in all materials and both halves of --before.
            var measured = new Dictionary<(string Character, int Haircut, string Pose, int Motion, int Frame), Dictionary<string, double>>();

            void Wear((string Name, List<Outfit> Outfits) version, Display display, string character, string haircut, bool headOnly, MeshVisibility? selection, List<Need> needs)
            {
                foreach (string line in Dress(version, display, look, headOnly, selection, needs)) Ask(line);
                Poses.Check(poses.SelectMany(p => p.Turns), string.Join(", ", new[] { character, haircut, version.Name.TrimStart(',', ' ') }.Where(n => n != "")), line => Task.FromResult(Ask(line))).GetAwaiter().GetResult();
                // While clothes load, the lead-in to a moment is cut short. That happens in an idle frame here, so that the
                // first moment doesn't depend on what she wore and did before.
                Ask("pose clear");
                Ask("play 3");
                Ask(MotionSample.Seek(0, true));
                Ask("settle");
            }

            ThroughScan? movements = null;
            ThroughMap Skin(FitMap.Piece[] pieces, MeshVisibility worn) =>
                new(pieces, new DrawnParts(pieces, worn.Sources), worn.Sections, worn.Equipped, worn.Races, movements!.Resting);
            if (through)
            {
                var (character, _, cuts) = sessions[0];
                look = WithHair(sessions[0].Look, cuts[0].Value);
                var worn = selections.GetValueOrDefault((versions[0].Name, character)) ?? new MeshVisibility();
                (worn.TraceSources, worn.TraceNames) = (true, false);
                List<Need> needs = [];
                Wear(versions[0], Display.Clipping, character, cuts[0].Name, false, worn, needs);
                worst.Clear();
                Ask("wait none");       // only the pose counts, not the picture
                Ask("view " + RacePreview.FullView("0", GearTables.RaceCode(look)));      // goes along with her, in a dance too
                string[] leftOut = [.. needs.SelectMany(n => n.Pieces).Distinct()], gone = [.. leftOut.Select(p => GearTables.Parts[Array.IndexOf(GearTables.Names, p)])];
                movements = new(Checked(versions[0], false), leftOut, CameraPose.Read(Ask("camera")),
                    [.. gone.Select(DrawnParts.Cloth.LeftOut), .. worn.Clothes]);
                string recording = Shot("through");
                run.Claim(ThroughScan.FileName);
                foreach (var m in moments)
                {
                    var movement = movements.Read(m.Name, m.Motion, part?.First ?? 0, part?.Last, frame =>
                    {
                        Ask(Lists.Play(m.Motion));
                        Ask(MotionSample.Seek(frame, true));
                        bool gone = false;
                        Task<string> Record(string line)
                        {
                            try { return Task.FromResult(Ask(line)); }
                            catch (IOException e) when (e.Message == NobodyThere)
                            {
                                gone = true;
                                return Task.FromResult(Ask($"picture {recording}"));
                            }
                        }
                        var (_, time, _) = Capture(Record, $"surfaces {recording}", false).GetAwaiter().GetResult();
                        var pieces = gone ? [] : FitMap.Read(recording + ".fit");
                        File.Delete(recording + ".fit");
                        return (time, CameraPose.Read(Ask("camera now")), pieces);
                    }, pieces => Skin(pieces, worn));
                    foreach (string line in ThroughScan.Say(movement)) Console.WriteLine(line);
                    if (ThroughScan.Unknown(movement) is { } unknown) report(unknown);
                    if (ThroughScan.Unsure(movement) is { } unsure) report(unsure);
                    worst.AddRange(movement.Pick.Select(f => ($"{m.Name} {f.Number}", m.Motion, f)));
                    movements.Save(folder, rate!.Value);    // a later movement or picture can fail. If someone reads it just now, it waits for the next one
                }
                Ask(setup[^1]);
            }
            foreach (var version in through && worst.Count == 0 ? [] : versions)
                foreach (var display in displays)
                    foreach (var session in sessions)
                    foreach (var haircut in session.Cuts)
                    {
                        look = WithHair(session.Look, haircut.Value);
                        bool headOnly = HeadOnly(session.Name, look);
                        var selection = selections.GetValueOrDefault((version.Name, session.Name));
                        bool layers = display == Display.Layers, bend = display == Display.Bend, fit = display is Display.Clipping or Display.Clearance;
                        bool surfaces = display is Display.Backs or Display.Cloth or Display.Gaps;
                        bool parts = display == Display.Parts;
                        bool inspect = layers || bend || fit || surfaces || display == Display.Sections || parts;
                        bool trace = layers || bend || fit || surfaces, kept = layers || bend || surfaces && keepFit || fit && (source || keepFit || opening != null);
                        bool every = display == Display.Clipping || parts || pixels.Length > 0 || trace && keepFit;
                        string[] pieces = Checked(version, headOnly);
                        if (inspect || every) selection ??= new MeshVisibility();
                        if (selection != null)
                        {
                            selection.TraceSources = trace;
                            selection.TraceNames = every;
                        }
                        List<Need> needs = [];
                        Wear(version, display, session.Name, haircut.Name, headOnly, selection, needs);
                        string[] leftOut = [.. needs.SelectMany(n => n.Pieces).Distinct()];
                        string[] hidden = [], choices = [];
                        if (pixels.Length > 0)
                        {
                            hidden = [.. selection!.Hidden.Order(), .. leftOut, .. hideTail ? new[] { "tail" } : [],
                                .. headOnly ? new[] { "outfit below the head" } : [],
                                .. onlySet.HasValue ? new[] { $"sets other than {onlySet}" } : []];
                            choices = [.. version.Outfits.SelectMany(o => o.Groups).Select(g =>
                                g.Name + "=" + string.Join(" + ", g.Options.Where(o => o.On).Select(o => o.Name).DefaultIfEmpty("off")))];
                        }
                        var pair = layers ? LayerCheck.Select(selection!.Parts,
                            Given[version.Name == ", before" ? "before-layers" : "layers"]) : null;
                        var straps = bend ? BendCheck.Select(selection!.Parts, Given["bend"]) : null;
                        foreach (var pose in poses)
                        {
                            Ask(Pose.Command(pose.Turns));
                            foreach (var moment in Sequence())
                            {
                                if (moment.First) Ask(Lists.Play(moment.Motion));
                                Ask(MotionSample.Seek(moment.Frame, moment.First));
                                IEnumerable<PictureView> shots = views[GearTables.RaceCode(look)];
                                var fault = through ? worst.First(w => w.Motion == moment.Motion && w.Frame.Number == moment.Frame).Frame : null;
                                if (worstSide && fault?.From is { } side)
                                    shots = [new($"from {side.Yaw}{(side.Pitch > 0 ? " above" : "")}", side.Through(lens ?? usualLens).Command())];
                                if (headings.Length > 0)
                                {
                                    Ask("settle");    // Seek pauses playback before the skeleton catches up.
                                    var key = (session.Name, haircut.Value, pose.Name, moment.Motion, moment.Frame);
                                    if (!measured.TryGetValue(key, out var turns))
                                    {
                                        string label = string.Join(", ", new[] { session.Name, session.Cuts.Count > 1 ? haircut.Name : "", pose.Name, moment.Name }.Where(n => n != ""));
                                        measured[key] = turns = MeasureHeadings(Ask, headings, label);
                                    }
                                    shots = shots.Select(v => v.Heading is { } part ? v with { Line = ViewWords.Turn(v.Line, turns[part]) } : v);
                                }
                                var gaps = display == Display.Gaps ? new GapOverlay(
                                    string.Join(", ", new[] { session.Name, haircut.Name }.Where(n => n != "")),
                                    pose.Name == "" ? moment.Name : $"{moment.Name}, {pose.Name}", version.Name.TrimStart(',', ' '), pieces, leftOut) : null;
                                foreach (var view in shots)
                                foreach (var angle in Angles())
                                {
                                    if (Turn(view, angle.Degrees) is { } turn) Ask(turn);
                                    string Series(string motion) => string.Join(", ", new[] { session.Name, haircut.Name, motion, pose.Name, view.Name,
                                        hideTail ? "tail hidden" : "", selections.Count > 0 ? "mesh test" : "", display == Display.Real ? "" : display.ToString() }.Where(n => n != ""));
                                    string series = Series(moment.Name);
                                    string name = series + angle.Label;
                                    if (version == versions[0]) names.Add(name);
                                    if (view.Line.Contains(" neck")) unmasked.Add(name);
                                    string command = view.Line;
                                    Ask(command);
                                    CameraPose? actual = null;
                                    if (view.Camera is { } camera)
                                    {
                                        actual = CameraPose.Read(Ask("camera"));
                                        camera.Verify(actual);
                                        run.Claim(view.Name + ".json");
                                        File.WriteAllText(Path.Combine(folder, view.Name + ".json"),
                                            System.Text.Json.JsonSerializer.Serialize(actual, new System.Text.Json.JsonSerializerOptions { WriteIndented = true }));
                                    }
                                    string shot = name + version.Name;
                                    run.Select(shot);
                                    if (steps > 1)
                                    {
                                        string key = series + (lightSteps.Length > 0 && display == Display.Real ? ", Real" : "") + version.Name;
                                        if (!sweeps.TryGetValue(key, out var cycle)) sweeps[key] = cycle = [];
                                        cycle.Add((angle.Degrees, shot + ".png"));
                                    }
                                    string verb = every ? "every" : surfaces ? "surfaces" : trace ? "trace" : inspect ? "sections" : withMasks ? "inspect" : "picture";
                                    bool empty = false;
                                    Task<string> TakePicture(string line)
                                    {
                                        try { return Task.FromResult(Ask(line)); }
                                        catch (IOException e) when (!layers && !bend && (inspect || withMasks || pixels.Length > 0) && e.Message == NobodyThere)
                                        {
                                            // With the whole character out of frame the engine saves neither file.
                                            // Retake the picture alone. An empty set of draws makes an all-background mask.
                                            empty = true;
                                            if (keepFit) report($"Note: {shot} has no character surfaces, so no .fit file was recorded.");
                                            if (withMasks) report($"Note: {shot} has no character surfaces. Its mask is all background.");
                                            if (parts || pixels.Length > 0) report($"Note: {shot} has no character surfaces. It shows only the background.");
                                            return Task.FromResult(Ask((withBones ? "with-bones " : "") + $"picture {Shot(shot)}"));
                                        }
                                    }
                                    var (head, sample, bones) = Capture(TakePicture, $"{verb} {Shot(shot)}", withBones).GetAwaiter().GetResult();
                                    run.Captured(shot, version.Name, session.Name, haircut.Name, pose.Name, moment.Name, sample,
                                        view.Name, command, angle.Degrees, display, actual);
                                    heads[name] = [.. head.Split(' ').Select(n => double.Parse(n, CultureInfo.InvariantCulture))];
                                    string taken = "";
                                    frames[shot] = sample.Caption;
                                    if (scan || kept && !surfaces)
                                    {
                                        taken = sample.Verify(moment.Motion, moment.Frame, moment.Exact);
                                        if (end >= sample.Count) throw new ArgumentException($"Last frame for animation {sample.Motion} is {sample.Count - 1}.");
                                    }
                                    if (!scan && sample.Remark(moment.Name, moment.Motion, moment.Frame) is { } remark)
                                        report("Note: " + remark);
                                    FitOverlay? overlay = null;
                                    LayerShot? layer = null;
                                    BendShot? bent = null;
                                    SurfaceOverlay? surface = null;
                                    string recording = Shot(shot) + ".fit", destination = Path.Combine(folder, shot);
                                    // Plain --before pairs aren't published until we know they changed.
                                    if (inspect || versions.Count == 1) ClearSidecars(destination);
                                    bool original = inspect && !parts && (scan || kept);
                                    if (inspect && !parts)
                                    {
                                        ClearSidecars(destination + ", original");
                                        if (!original) Clear(destination + ", original.png");
                                    }
                                    bool saveTrace = trace && keepFit && !empty;
                                    if (saveTrace) FitMap.KeepTrace(recording, destination + ".fit", sides: surfaces);
                                    // An empty view has a picture but no recording. Its queries and mask see only background.
                                    FitMap.Piece[]? captured = empty ? [] : every || gaps != null ? FitMap.Read(recording) : null;
                                    DrawNames? draws = null;
                                    if (every && captured != null)
                                    {
                                        draws = selection!.Names!.Identify(captured);
                                        foreach (var note in draws.Notes) report("Note: " + note);
                                        if (saveTrace) PixelReport.SaveDraws(destination + ".parts.json", captured, draws);
                                        if (pixels.Length > 0)
                                            PixelReport.Save(destination + ".what.json", shot, Width, Height, captured, draws, pixels, hidden, choices, Console.Out);
                                    }
                                    if (inspect)
                                    {
                                        void Measurement(string summary, bool incomplete)
                                        {
                                            if (incomplete) report($"Warning: {shot}   {summary}");
                                            else Console.WriteLine($"{shot}   {summary}");
                                        }
                                        if (!parts) inspections.Add(name);
                                        rendered.Add(shot);
                                        if (parts)
                                        {
                                            Save(PartsOverlay.Paint(Load(shot), captured!, draws!, destination + ".json", versions.Count > 1 ? pixels => Recolour(shot, pixels) : null), destination + ".png");
                                            Console.WriteLine(shot);
                                        }
                                        else if (layers)
                                        {
                                            layer = LayerShot.Capture(Shot(shot), selection!, pair!, folder, shot, moment.Name, sample, captured);
                                            layerShots.Add(layer);
                                            Measurement(layer.Gap.Summary, !layer.Gap.Complete);
                                        }
                                        else if (bend)
                                        {
                                            bent = BendShot.Capture(Shot(shot), selection!, straps!, folder, shot, moment.Name, sample, captured);
                                            bendShots.Add(bent);
                                            Measurement(bent.Summary, bent.Straps.Any(s => !s.Complete));
                                        }
                                        else if (gaps != null)
                                            gaps.Capture(Shot(shot), shot, view.Name, CameraPose.Read(Ask("camera now")), sample, selection!, captured!);
                                        else if (surfaces)
                                        {
                                            surface = new SurfaceOverlay(Shot(shot), display, selection!, pieces, leftOut, captured, groups);
                                            surface.Save(Path.Combine(folder, shot + ".png"));
                                            if (versions.Count > 1 && surface.Cloth != null)
                                                clothShots.Add(surface.ForComparison(name, version.Name == ", before"));
                                            Measurement(surface.Summary, surface.Unmeasured || leftOut.Length > 0);
                                            foreach (string line in surface.ConsoleLines()) Console.WriteLine("      " + line);
                                            foreach (string line in surface.Not) Console.WriteLine("      " + line);
                                        }
                                        else
                                        {
                                            overlay = new FitOverlay(Shot(shot), display == Display.Clearance, display == Display.Sections ? selection!.Sections : null,
                                                fit ? (selection!.Sections, selection.Sources) : null, pieces: pieces, leftOut: leftOut, captured: captured, draws: draws,
                                                through: display == Display.Clipping && !empty && movements != null ? Skin(captured!, selection!) : null);
                                            overlay.Save(Path.Combine(folder, shot + ".png"));
                                            Measurement(overlay.Summary, overlay.Unmeasured || leftOut.Length > 0);
                                            if (overlay.Where != "") Console.WriteLine("      " + overlay.Where);
                                            if (overlay.BeyondRay != "") Console.WriteLine("      " + overlay.BeyondRay);
                                            if (overlay.Map.Contacts is { } contacts)
                                                foreach (var (_, text) in contacts.Lines) Console.WriteLine("      " + text);
                                            if (taken != "") Console.WriteLine("      " + taken);
                                            if (fit && allSpots)
                                                overlay.SaveSpots(Path.Combine(folder, shot + ".contact.json"), selection!.Sources);
                                            else if (fit && source)
                                                ContactSource.Save(Path.Combine(folder, shot + ".contact.json"), overlay.Map, selection!.Sources, sourcePixel);
                                            if (fit && opening != null && empty)
                                                report($"Warning: {shot}   Opening not measured: no character in this picture");
                                            else if (fit && opening != null)
                                                opening.Capture(destination + ".openings.json", overlay.Map.Pieces, selection!.Sources, leftOut, overlay.Unseen,
                                                    message => report($"Warning: {shot}   {message}"));
                                        }
                                        if (original && !layers && !bend) Save(Load(shot), destination + ", original.png");
                                    }
                                    if (scan && gaps == null)
                                    {
                                        // Repeating a movement replaces the same files on disk.
                                        if (steps == 1) clips[shot + ".png"] = (Series(moment.Clip), version.Name, sample.Frame, sample.Seconds);
                                        timeline.Add(new
                                        {
                                            Picture = shot + ".png", sample.Motion, sample.Frame, sample.Count, sample.Seconds,
                                            View = view.Name, Display = display.ToString(), Version = version.Name.TrimStart(',', ' '), LeftOut = leftOut,
                                            Pixels = surface != null ? surface.Unmeasured ? null : surface.Pixels : overlay?.Unmeasured == true ? null : display == Display.Sections ? overlay!.Map.RegionPixels.Values.Sum() :
                                                overlay?.Map.Clearance?.Pixels ?? overlay?.Map.Spots.Sum(s => s.Pixels),
                                            OtherClothPixels = surface?.OtherCloth?.Pixels, OneClothPixels = surface?.OneCloth?.Pixels,
                                            DistanceMm = layer?.Gap.DistanceMm, ContactPairs = layer?.Gap.ContactPairs,
                                            // Without the clothes in the picture, no pixels and 0 mm aren't a clean frame.
                                            Unseen = surface?.Unseen ?? overlay?.Unseen,
                                            BendDegrees = bent?.Straps.Max(b => b.Worst.ChangeDegrees),
                                            Tail = overlay?.Map.Contacts?.Tail.Pixels, Hair = overlay?.Map.Contacts?.Hair.Pixels,
                                            PeakMm = surface != null ? surface.Unmeasured ? null : surface.PeakMm : overlay == null || overlay.Unmeasured || display == Display.Sections ? (float?)null : overlay.Map.Clearance?.MaximumMm ?? overlay.Map.Spots.FirstOrDefault()?.Millimetres ?? 0
                                        });
                                    }
                                    if (!inspect && versions.Count == 1)
                                    {
                                        Save(Load(name), Path.Combine(folder, name + ".png"));
                                        if (session.Name != "") Console.WriteLine(name);
                                    }
                                    if (withMasks)
                                    {
                                        string picture = Path.Combine(folder, shot + ".png");
                                        ComparisonMask.Save(picture, recording, Width, Height, captured, surfaces);
                                        comparison?.Taken(picture);
                                        if (original) comparison?.Taken(destination + ", original.png");
                                    }
                                    if (inspect || every || withMasks) File.Delete(recording);
                                    if (bones != null)
                                    {
                                        // A plain --before pair stays with the temporary bitmaps until we know it changed.
                                        string boneFolder = !inspect && versions.Count > 1 ? Wardrobe.Library : folder;
                                        File.WriteAllBytes(Path.Combine(boneFolder, shot + ".bones.json"), bones);
                                        if (original) File.WriteAllBytes(destination + ", original.bones.json", bones);
                                    }
                                    fault?.Pictures.Add(shot + ".png");
                                    if (gaps == null && (inspect || versions.Count == 1)) run.Complete(shot);
                                    else run.Select(null);
                                }
                                gaps?.Save(folder, gapShots, scan ? timeline : null, report, run.Select, run.Complete);
                            }
                        }
                    }

            run.Claim([.. new[] { ("layers.json", layerShots.Count > 0), ("bend.json", bendShots.Count > 0), ("gaps.json", gapShots.Count > 0), ("cloth.json", clothShots.Count > 0),
                (ThroughScan.FileName, through), ("timeline.json", scan), ("frames.html", clips.Count > 0),
                (lightSteps.Length > 0 ? "light-steps.html" : "stripes.html", sweeps.Count > 0) }.Where(f => f.Item2).Select(f => f.Item1)]);
            if (layerShots.Count > 0) LayerShot.Report(folder, layerShots);
            if (bendShots.Count > 0) BendShot.Report(folder, bendShots);
            if (gapShots.Count > 0) GapReport.Write(folder, gapShots, report);
            if (clothShots.Count > 0) ClothReport.Write(folder, clothShots, scan, Console.WriteLine);
            if (movements != null)
            {
                if (!movements.Save(folder, rate!.Value)) throw new IOException($"Couldn't write {ThroughScan.FileName}. Another program may have it open.");
                Console.WriteLine(Path.Combine(folder, ThroughScan.FileName));
            }
            if (scan)
            {
                string log = Path.Combine(folder, "timeline.json");
                File.WriteAllText(log, System.Text.Json.JsonSerializer.Serialize(timeline, new System.Text.Json.JsonSerializerOptions { WriteIndented = true }));
                Console.WriteLine(log);
            }

            List<(string Name, Int32Rect Part)> shown = [];
            foreach (string name in names)
            {
                bool whole = steps > 1 || scan || pixels.Length > 0 || versions.Count == 1 || inspections.Contains(name);
                var part = whole
                    ? new Int32Rect(0, 0, Width, Height)
                    : Difference(name + versions[0].Name, name + versions[1].Name, hat || unmasked.Contains(name) ? [0, 0, 0] : heads[name]);
                if (part.HasArea) shown.AddRange(versions.Select(v => (name + v.Name, part)));
                // Parts is painted while the recording is there. Equal pairs don't stay, like plain ones.
                else foreach (string shot in versions.Select(v => name + v.Name).Where(rendered.Contains))
                {
                    string stem = Path.Combine(folder, shot);
                    run.Select(shot);           // no longer in run.json
                    ClearSidecars(stem);
                    Clear(stem + ".json");
                    Clear(stem + ".png");
                    run.Select(null);
                }
            }
            int compared = names.Count - inspections.Count;
            bool counted = versions.Count > 1 && compared > 0 && steps == 1 && !scan && pixels.Length == 0;
            if (counted) Console.WriteLine($"{names.Count - shown.Count / 2} of {compared} pictures look the same in both versions{(hat || unmasked.Count == compared ? "" : ". The hair moves, so changes close to the head don't count")}.");
            int sheets = 0;
            foreach (var shots in shown.Chunk(12))
            {
                if (versions.Count > 1)
                    foreach (var shot in shots.Where(s => !rendered.Contains(s.Name)))
                    {
                        run.Select(shot.Name);
                        ClearSidecars(Path.Combine(folder, shot.Name), reports: pixels.Length == 0);     // --what has just written its own
                        Save(Load(shot.Name), Path.Combine(folder, shot.Name + ".png"));
                        if (withBones) File.Copy(Path.Combine(Wardrobe.Library, shot.Name + ".bones.json"), Path.Combine(folder, shot.Name + ".bones.json"), true);
                        run.Complete(shot.Name);
                    }
                string sheet = Path.Combine(folder, $"sheet {++sheets}.png");
                run.Claim(Path.GetFileName(sheet));
                Save(BitmapFrame.Create(Sheet(shots, folder, frames)), sheet);
                Console.WriteLine(sheet);
            }
            if (sweeps.Count != 0) Console.WriteLine(StripePlayer.Write(folder, sweeps, lightSteps.Length > 0));
            if (clips.Count != 0) Console.WriteLine(StripePlayer.WriteFrames(folder, clips, rate));
        });
    }

    /// <summary>A character from the studio's list, or a saved character file, by its path or its name as in FFXIV_CHARA_07.</summary>
    static byte[] LookOf(string name, List<Appearance> looks, out string from)
    {
        // by its name, the game's folder first: the editor saves there, and the benchmark keeps its own as FFXIV_CHARA_BENCH01 and the like
        string? path = File.Exists(name) ? name
            : Lists.Saves().Select(s => s.Path).Where(p => Path.GetFileNameWithoutExtension(p).Equals(Path.GetFileNameWithoutExtension(name), StringComparison.OrdinalIgnoreCase))
                .OrderBy(p => Path.GetDirectoryName(p)!.Equals(CharacterFile.GameFolder, StringComparison.OrdinalIgnoreCase) ? 0 : 1).FirstOrDefault();
        from = path == null ? "list" : "file";
        if (path != null)
            return CharacterFile.Read(path) is { } file && Clans.ContainsKey(file.Bytes[4]) && file.Bytes[1] < 2 && file.Bytes[0] == (file.Bytes[4] + 1) / 2
                ? file.Bytes : throw new ArgumentException($"{name} isn't a supported saved character. See --faces for the clans.");
        return Pick(looks, name, l => l.Name).Bytes.ToArray();
    }

    /// <summary>The haircuts asked for, by number or name. None asked for keeps hers, with no name in the pictures.</summary>
    static List<(string Name, int Value)> HaircutsOf(string[] asked, int tribe, int sex)
    {
        if (asked.Length == 0) return [("", 0)];
        var all = CharaMake.Choices(tribe, 6, sex);
        if (asked is ["all"]) return [.. all.Select(c => (c.Label, c.Value))];
        return [.. asked.Select(a => int.TryParse(a, out int value) ? all.Find(c => c.Value == value) ?? throw new ArgumentException($"There is no haircut {value}.") : Pick(all, a, c => c.Name)).Select(c => (c.Label, c.Value))];
    }

    static Dictionary<int, string> Clans => RacePreview.FaceClans;

    static List<Appearance> FaceSamples(string[] asked)
    {
        Dictionary<string, Appearance> samples = [];
        foreach (string wanted in asked)
        {
            string[] parts = wanted.Split('-');
            bool found = false;
            foreach (var (clan, name) in Clans)
            {
                if (!name.Equals(parts[0], StringComparison.OrdinalIgnoreCase) && !wanted.Equals("all", StringComparison.OrdinalIgnoreCase)) continue;
                for (byte sex = 0; sex < 2; ++sex)
                {
                    string label = name + (sex == 0 ? "-m" : "-f");
                    if (parts.Length >= 2 && !label.Equals(string.Join('-', parts.Take(2)), StringComparison.OrdinalIgnoreCase)) continue;
                    int count = CharaMake.Menus(clan, sex).Single(m => m.Field == 5).Count;
                    byte hair = checked((byte)CharaMake.Choices(clan, 6, sex).First(c => c.Creation).Value);
                    for (int face = 1; face <= count; ++face)
                    {
                        string key = $"{label}-{face}";
                        if (parts.Length >= 3 && !key.Equals(wanted, StringComparison.OrdinalIgnoreCase)) continue;
                        var bytes = Appearance.Default.Bytes.ToArray();
                        bytes[0] = (byte)((clan + 1) / 2);
                        bytes[1] = sex;
                        bytes[4] = (byte)clan;
                        bytes[5] = (byte)face;
                        bytes[6] = hair;
                        samples[key] = new(key, bytes);
                        found = true;
                    }
                }
            }
            if (!found) throw new ArgumentException($"No playable face matches {wanted}.");
        }
        return [.. samples.Values];
    }

    static bool Landscape => Given["landscape"].Length > 0;
    static int RenderScale = 1;
    static int Width => (Landscape ? 1280 : 1024) * RenderScale;
    static int Height => (Landscape ? 720 : 1280) * RenderScale;
    const int Cell = 16;

    /// <summary>Ignore stray dots. Hair moves, so the head counts only when the outfit includes head gear.</summary>
    static Int32Rect Difference(string before, string after, double[] head)
    {
        byte[] a = File.ReadAllBytes(Shot(before)), b = File.ReadAllBytes(Shot(after));
        var dots = new int[Width / Cell * (Height / Cell)];
        for (int i = 54; i < a.Length; i++)
            if (Math.Abs(a[i] - b[i]) > 12) dots[(i - 54) / 4 / Width / Cell * (Width / Cell) + (i - 54) / 4 % Width / Cell]++;
        var area = Rect.Empty;
        for (int i = 0; i < dots.Length; i++)
        {
            var cell = new Rect(i % (Width / Cell) * Cell, i / (Width / Cell) * Cell, Cell, Cell);
            if (dots[i] > 90 && (cell.Location - new Point(head[0], head[1])).Length > head[2]) area.Union(cell);
        }
        if (area.IsEmpty) return default;
        // some room around it, in the shape of a picture
        int width = (int)Math.Clamp(Math.Max(area.Width, area.Height * Width / Height) * 1.3, 256, Width), height = width * Height / Width;
        return new((int)Math.Clamp(area.X + area.Width / 2 - width / 2, 0, Width - width), (int)Math.Clamp(area.Y + area.Height / 2 - height / 2, 0, Height - height), width, height);
    }

    /// <summary>With --bones the engine returns the clock and skeleton in the same reply as the picture.</summary>
    internal static async Task<(string Head, MotionSample Time, byte[]? Bones)> Capture(Func<string, Task<string>> ask, string command, bool withBones)
    {
        if (!withBones) return (await ask(command), MotionSample.Parse(await ask("moment")), null);
        string reply = await ask("with-bones " + command);
        int cut = reply.IndexOf('|');
        if (cut < 0) throw new InvalidDataException("The engine returned no bones for this picture.");
        var snapshot = BoneSnapshot.Parse(reply[(cut + 1)..]);
        string? clip = Lists.Motions.FirstOrDefault(m => m.Id == snapshot.Time.Motion)?.Name;
        return (reply[..cut], snapshot.Time, snapshot.Json(clip));
    }

    /// <summary>What the engine says when the whole character is out of the picture.</summary>
    const string NobodyThere = "error No character surfaces in this frame.";
    static string Shot(string name) => Path.Combine(Wardrobe.Library, name + ".bmp");

    // Black cloth that moves over black cloth hardly changes the photograph. A pair of Parts is told apart by its colours.
    static void Recolour(string shot, uint[] pixels)
    {
        byte[] file = File.ReadAllBytes(Shot(shot));
        Buffer.BlockCopy(pixels, 0, file, 54, 4 * pixels.Length);
        File.WriteAllBytes(Shot(shot), file);
    }

    // Both .mask.png and .fit can be used as evidence in a later comparison.
    // Invalidate them before publishing a replacement, even if a later export fails.
    // The others would answer for a picture that is gone.
    static void ClearSidecars(string stem, bool reports = true)
    {
        foreach (string end in new[] { ".mask.png", ".fit", ".bones.json" }) Clear(stem + end);
        if (!reports) return;
        foreach (string end in new[] { ".what.json", ".parts.json", ".contact.json", ".openings.json", ".plain.png" }) Clear(stem + end);
    }

    static void Clear(string file) => Patience.Try(() => File.Delete(file));

    static BitmapFrame Load(string shot)
    {
        var image = BitmapFrame.Create(new Uri(Shot(shot)), BitmapCreateOptions.IgnoreImageCache, BitmapCacheOption.OnLoad);
        if (image.PixelWidth != Width || image.PixelHeight != Height)
            throw new InvalidOperationException($"Requested {Width} × {Height}, but the engine returned {image.PixelWidth} × {image.PixelHeight}.");
        return image;
    }

    static void Save(BitmapFrame picture, string path)
    {
        var png = new PngBitmapEncoder { Frames = [picture] };
        using var file = File.Create(path);
        png.Save(file);
    }

    static RenderTargetBitmap Sheet((string Name, Int32Rect Part)[] shots, string folder, Dictionary<string, string> frames)
    {
        var (width, height) = Landscape ? (512, 288) : (390, 488);
        // Keep the angle and version in their own tile even for long camera names.
        var face = new Typeface("Segoe UI");
        var captions = shots.Select(shot => new FormattedText($"{shot.Name}   ·   {frames[shot.Name]}", CultureInfo.InvariantCulture,
            FlowDirection.LeftToRight, face, 17, Brushes.White, 1)).ToArray();
        bool compact = captions.Any(c => c.Width > width - 16);
        if (compact)
            foreach (var caption in captions)
            {
                caption.SetFontSize(14);
                caption.MaxTextWidth = width - 16;
                caption.MaxTextHeight = height / 3;
            }
        var background = new SolidColorBrush(Color.FromArgb(155, 0, 0, 0));
        var visual = new DrawingVisual();
        RenderOptions.SetBitmapScalingMode(visual, BitmapScalingMode.HighQuality);
        using (var draw = visual.RenderOpen())
            for (int i = 0; i < shots.Length; i++)
            {
                var at = new Point(i % 4 * width, i / 4 * height);
                // Open the literal path. An option called "%20" isn't a URL-encoded space.
                using var picture = File.OpenRead(Path.Combine(folder, shots[i].Name + ".png"));
                draw.DrawImage(new CroppedBitmap(BitmapFrame.Create(picture,
                    BitmapCreateOptions.IgnoreImageCache, BitmapCacheOption.OnLoad), shots[i].Part), new Rect(at, new Size(width, height)));
                if (compact) draw.DrawRectangle(background, null, new Rect(at, new Size(width, captions[i].Height + 10)));
                draw.DrawText(captions[i], at + new Vector(8, 5));
            }
        var sheet = new RenderTargetBitmap(Math.Min(shots.Length, 4) * width, (shots.Length + 3) / 4 * height, 96, 96, PixelFormats.Pbgra32);
        sheet.Render(visual);
        return sheet;
    }
}
