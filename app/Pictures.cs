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
        A wrong name lists the right ones.

          --design <name>            also wears a design saved in the studio
          --character <name>         a character from the studio's Character list, or a saved file, as in FFXIV_CHARA_07
          --faces <clan>...          head gear on every face in a clan, or "all". Try Raen, Keeper-f, Midlander-m-7.
                                     Midlander, Highlander, Wildwood, Duskwight, Seeker, Keeper, Raen, Xaela, Rava, Veena
          --bodies <clan or race>... full outfit on female samples, e.g. Rava Midlander "Au Ra" or all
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
          --before-options [<group=option>...]  choose the earlier outfit independently. With no choices, use its defaults.
          --regression [suite.json]  compare both packages with a saved suite or the built-in dress checks
          --repeat <count>          repeat both sides of each regression case 1 to 10 times
          --moments <moment>...      an animation and a frame, as in "Sprint 14". Run left, Walk back and so on are there too.
                                     Without a frame it is frame 0. Sheets say which frame each picture shows.
          --frames <first> <last>    inspect consecutive frames, inclusive, of each named animation in --moments
          --views <view>...          front, left, back, right or an angle,
                                     with Face, Shoulders, Chest, Hips or Feet to come closer, as in "back hips", or "@Saved camera".
                                     Left foot or Right foot stays on that shoe in every pose, as in "90 left foot"
          --camera <values>          yaw pitch distance x y z [follow] in degrees and mm. Replaces --views.
                                     With follow left foot, x y z is a point of the resting model: left, up, forward.
          --lens <degrees>           a longer lens from further away, which shows as much. The near end of a shoe is then
                                     drawn about as large as its far end. The usual one is 40, and the foot views have 14
          --landscape                take 16:9 pictures, 1280 × 720
          --render-scale <1|2|3>     render at a multiple of the native width and height, keeping the camera fixed
          --layers <id> <id>         measure two garment islands, including hidden faces, using IDs from --list-meshes
          --before-layers <id> <id>  previous island IDs if they changed between packages
          --bend <id>...             where the pose changes the bend of a strap or ribbon, over 6 mm, using IDs from --list-meshes
          --source peak|<x> <y>      write the source triangles, corner weights and both normal depths for Clipping or Clearance
          --source all-spots         trace the deepest pixel of every separate overlap in Clipping, including single pixels
          --keep-fit                 retain the raw inspection geometry for offline replay (large files)
          --openings <id> [loop]     measure closed edges of the draw containing this island, e.g. top.1.1, against Body and Face
                                     with Clipping or Clearance. Includes hidden arcs. Loop numbers start at zero.
        pictures --openings-from <pose.fit> [<new.json> <draw> [loop]]
                                     list garment draws or measure one saved draw without starting the engine
          --materials <name>...      Real, Parts (a colour for each piece), Grey or Mirror.
                                     Or a check, with its numbers in JSON: Clipping (skin through clothes), Cloth (clothes
                                     through clothes), Clearance (room under the clothes), Backs (inside out, or seen through)
                                     or Sections (skin by body part)
          --skin <name>              Smooth (default), Game, Glowing, Matte, Natural
          --hair <name>              Game (unless told otherwise), or Natural, Glossy, Washed, WashedShiny or WashedMatte to draw every hair
          --place <name>             a place from the studio's Place list (default Studio)
          --light <angle>            turns the light
          --light-steps <angles>...  hold each angle in the chosen place, e.g. -6 -3 0 3 6. Defaults to Real, Idle and front.
                                     Writes light-steps.html. Use instead of --light or --sweep.
          --sweep <steps>            one turn under Stripes. Defaults to Mirror, Idle and front. Writes stripes.html.
          --dyes <first> [<second>]
          --options <group=option>...
          --jobs <file>              several runs in one start of the engine. Each line of the file is a folder inside
                                     <folder> and its own options, as in: hips --views "front hips" --materials Clipping
                                     What stands before --jobs applies to every line, unless the line gives it again.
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

    /// <summary>What the words of the present run say.</summary>
    static Dictionary<string, string[]> Given = [];

    static Dictionary<string, string[]> Unspoken() => new()
    {
        ["bend"] = [], ["openings"] = [], ["full-wait"] = [],
        ["light-steps"] = [], ["render-scale"] = ["1"],
        ["lens"] = [], ["landscape"] = [], ["regression"] = [], ["repeat"] = [], ["layers"] = [], ["before-layers"] = [], ["source"] = [], ["keep-fit"] = [], ["sweep"] = [], ["camera"] = [], ["frames"] = [], ["list-meshes"] = [], ["hide"] = [], ["before-hide"] = [],
        ["faces"] = [], ["bodies"] = [], ["full-body"] = [], ["head-only"] = [], ["hide-tail"] = [], ["before-options"] = [], ["only-set"] = [],
        [""] = [], ["design"] = [], ["character"] = [], ["haircut"] = [], ["pose"] = [], ["wet"] = [], ["before"] = [], ["materials"] = ["Real"], ["skin"] = [Saved.DefaultSkin.ToString()], ["hair"] = ["Game"], ["place"] = [], ["light"] = ["0"], ["dyes"] = [], ["options"] = [],
        ["moments"] = ["Idle", "On a chair", "On the ground", "Run 5", "Sprint 4", "Sprint 14"], ["views"] = [.. Sides.Select(s => s.Name)],
    };

    /// <summary>A run whose words are all checked, and which only needs the engine.</summary>
    sealed record Plan(string Name, Dictionary<string, string[]> Given, int Scale, Start Start, Action<Func<string, string>> Capture);

    /// <summary>What can't change once the engine runs.</summary>
    readonly record struct Start(int Width, int Height);

    /// <summary>The folders this run writes to.</summary>
    static readonly List<IDisposable> Held = [];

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
            for (int i = 0; !reply.Wait(500); i++)
                if (Stopped) break;
                else if (i > 240) throw new IOException("The game engine hasn't answered for two minutes." + LastWords);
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
        // On threads of their own: this one is the window's, never gets to what is sent back to it, and would wait forever.
        var news = Updates.For(root) is { } updates ? Task.Run(() => updates.News()) : null;       // arrives while the engine works
        try
        {
            if (!words.Any(w => w.ToLowerInvariant() is "--help" or "-h" or "/?")) return Work(words, root);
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

    static int Work(string[] words, string root)
    {
        CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;       // 19.93 mm, whatever the language of Windows
        Wardrobe.Library = Directory.CreateTempSubdirectory("AetherFrame-").FullName;
        Directory.CreateDirectory(Path.Combine(Wardrobe.Library, "game"));
        Session? session = null;
        int failed = 0;
        try
        {
            // Every word of every job is checked before the engine starts.
            List<Plan> plans = [];
            foreach (var job in JobList.Read(words))
                try { if (Prepare(job, root) is { } plan) plans.Add(plan); }
                catch (Exception e) when (job.Name != "") { throw new ArgumentException($"{job.Name}: {e.Message}", e); }
            if (plans.Count == 0) return 0;
            Turns.Take();
            foreach (var plan in plans.GroupBy(p => p.Start).SelectMany(g => g))
            {
                (Given, RenderScale) = (plan.Given, plan.Scale);
                var clock = Stopwatch.StartNew();
                try
                {
                    PictureSize.Retry(() =>
                    {
                        if (session == null || session.Stopped || session.Start != plan.Start)
                        {
                            session?.Close();
                            session = null;
                            session = new Session(root, plan.Start, plan.Given[""][0]);
                        }
                        plan.Capture(session.Ask);
                    }, resized =>
                    {
                        Console.WriteLine($"{(plan.Name != "" ? plan.Name + ": " : "")}{resized.Message} Taking these pictures again with a new engine.");
                        session?.Close();
                        session = null;
                    });
                    if (plan.Name != "") Console.WriteLine(FormattableString.Invariant($"{plan.Name}: done in {clock.Elapsed.TotalSeconds:F0} s"));
                }
                catch (Exception e) when (plans.Count > 1)
                {
                    failed++;
                    Console.WriteLine($"{plan.Name}: FAILED. {e.Message}");
                    // The engine may hang or be broken. The next job gets a new one.
                    if (e is IOException) { session?.Close(); session = null; }
                }
            }
            if (failed > 0) Console.WriteLine($"{failed} of {plans.Count} jobs failed.");
        }
        catch (Exception e) { Console.WriteLine(e.Message); return 1; }
        finally { session?.Close(); Held.ForEach(h => h.Dispose()); Directory.Delete(Wardrobe.Library, true); }
        return failed > 0 ? 1 : 0;
    }

    /// <summary>Checks one run's words, and says what to do once the engine runs. Nothing if the words need no engine.</summary>
    static Plan? Prepare(JobList.Job job, string root)
    {
        string[] words = job.Words;
        Given = Unspoken();
        string option = "";
        foreach (string word in words)
        {
            if (word.ToLowerInvariant() is "--head-only" or "--full-body" or "--hide-tail" or "--list-meshes" or "--keep-fit" or "--landscape" or "--full-wait") Given[option = word[2..].ToLowerInvariant()] = ["yes"];
            else if (word.StartsWith("--")) Given[option = Pick(Given.Keys.Where(k => k != ""), word[2..], k => k)] = [];
            else Given[option] = [.. Given[option], word];
        }
        if (Given[""].Length == 0) throw new ArgumentException(Help);
        RenderScale = Given["render-scale"] switch
        {
            ["1"] => 1,
            ["2"] => 2,
            ["3"] => 3,
            _ => throw new ArgumentException("Give --render-scale 1, 2 or 3.")
        };
        var lightSteps = LightSteps.Parse(words, Given["light-steps"]);
        if (Given["landscape"].Length > 1) throw new ArgumentException("--landscape takes no arguments.");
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
            if (!words.Contains("--materials", StringComparer.OrdinalIgnoreCase))
                Given["materials"] = [.. Given["materials"], "Clipping"];
        }
        if (Given["keep-fit"].Length > 1) throw new ArgumentException("--keep-fit takes no arguments.");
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
        if (!separateHide) Given["before-hide"] = Given["hide"];
        if (words.Contains("--frames", StringComparer.OrdinalIgnoreCase))
        {
            MotionSample.Range(Given["frames"]);
            if (!words.Contains("--moments", StringComparer.OrdinalIgnoreCase) || Given["moments"].Length == 0)
                throw new ArgumentException("Give --frames the animation by name, e.g. --moments Sprint.");
        }
        RegressionSuite? suite = null;
        int repeats = 1;
        if (words.Contains("--regression", StringComparer.OrdinalIgnoreCase))
        {
            if (Given["before"].Length == 0 || Given[""].Length < 2)
                throw new ArgumentException("Regression needs a candidate package and --before <package>.");
            foreach (string flag in new[] { "moments", "frames", "views", "camera", "lens", "materials", "pose", "sweep",
                "source", "keep-fit", "layers", "bend", "openings", "faces", "bodies", "haircut", "list-meshes" })
                if (words.Contains("--" + flag, StringComparer.OrdinalIgnoreCase))
                    throw new ArgumentException($"--regression does not take --{flag}. Each case defines its own clipping views.");
            suite = RegressionSuite.Parse(Given["regression"] switch
            {
                [] => RegressionSuite.Example,
                [var file] => File.ReadAllText(file),
                _ => throw new ArgumentException("Give --regression one suite file or omit the filename.")
            });
        }
        if (words.Contains("--repeat", StringComparer.OrdinalIgnoreCase))
        {
            if (suite == null || Given["repeat"] is not [var repeat]) throw new ArgumentException("Use --repeat <count> with --regression.");
            repeats = RegressionSuite.Repeats(repeat);
        }
        var capture = Take(root, separate ? Given["before-options"] : null, suite, repeats, lightSteps);
        return capture == null ? null : new(job.Name, Given, RenderScale, new(Width, Height), capture);
    }

    /// <summary>Refuses a piece that can't be measured before the engine starts.</summary>
    static void Measurable(string id, MeshVisibility worn, bool incomplete, string where)
    {
        var part = worn.Parts.FirstOrDefault(p => p.Id.Equals(id, StringComparison.OrdinalIgnoreCase));
        if (part == null && incomplete) return;         // the run says what is missing
        string? why = part == null ? "isn't there" : part.Region.Length > 0 ? "is skin" : worn.Hidden.Contains(part.Id) ? "is hidden" :
            worn.Sources?.Knows(part) == false ? "has each triangle twice, as a front and a back in the same place" : null;
        if (why != null) throw new ArgumentException($"{id}{where} {why}, so --openings can't measure it. Choose another piece of cloth from --list-meshes, with the same packages and options.");
    }

    static T Pick<T>(IEnumerable<T> all, string name, Func<T, string> nameOf)
    {
        foreach (var one in all) if (nameOf(one).Equals(name, StringComparison.OrdinalIgnoreCase)) return one;
        throw new ArgumentException($"\"{name}\" isn't one of: {string.Join(", ", all.Select(nameOf).Distinct())}");
    }

    static string MomentOf(string text, out int motion, out int frame, out bool exact)
    {
        int cut = text.LastIndexOf(' ');
        frame = 0;
        exact = !Lists.Motions.Any(m => m.Name.Equals(text, StringComparison.OrdinalIgnoreCase)) && cut > 0 && int.TryParse(text[cut..], out frame);
        if (exact) text = text[..cut];
        motion = Pick(Lists.Motions, text, m => m.Name).Id;
        return FormattableString.Invariant($"moment {frame / 30.0} 80");        // hair and skirts need a while to swing
    }

    /// <param name="lens">An angle of view, in place of the shot's own.</param>
    internal static string ViewOf(string text, int wearer, double? lens = null)
    {
        string[] words = ViewWords.Split(text);
        var near = words.Length > 1 ? Pick(Lists.Shots, words[1], s => s.Name) : null;
        string shot = near?.Name ?? "";
        string[] view = near == null ? ["", "0.08", "2.8", "0", "0.9", "0"] : near.View.Split(' ');
        double angle = double.TryParse(words[0], CultureInfo.InvariantCulture, out double given) ? given : Pick(Sides, words[0], s => s.Name).Angle;
        string yaw = (angle * Math.PI / 180).ToString("R", CultureInfo.InvariantCulture);
        if (wearer != 0 && shot is ("" or "Full"))
            return Lens.Through("view " + RacePreview.FullView(yaw, wearer), lens);
        return Lens.Through($"view {yaw} {string.Join(' ', view[1..])} follow {near?.Along}".TrimEnd(), lens ?? near?.Lens);
    }

    /// <summary>The slots of the packages that a run is about, as in sho. A design's own outfits only count without any.</summary>
    /// <param name="gear">Pieces of the game's own that it is about too.</param>
    internal static string[] Pieces(List<Outfit> outfits, int given, int? onlySet, bool headOnly, IEnumerable<Slot>? gear = null) =>
        [.. outfits.TakeLast(given > 0 ? given : outfits.Count).SelectMany(o => GearTables.Replaced(o.Active().Files.Keys))
            .Where(p => onlySet == null || p.Set == onlySet).Select(p => p.Part)
            .Concat(onlySet == null ? (gear ?? []).Where(s => s.Item > 0).Select(s => s.Part) : [])
            .Where(part => !headOnly || part == 0).Distinct().Order().Select(p => GearTables.Parts[p])];

    static List<Outfit> Wear(IEnumerable<string> packages, Saved saved, Design? design, string[] options, bool allowMissing = false)
    {
        List<Outfit> outfits = [.. packages.Select(p => Outfit.Import(p, Wardrobe.Library))];
        int[] dyes = [.. Given["dyes"].Select(d => Pick(Lists.Dyes, d, x => x.Name).Id), 0, 0];
        foreach (var outfit in outfits) (outfit.Dyes[0].First, outfit.Dyes[0].Second) = (dyes[0], dyes[1]);
        SelectOptions(outfits, options, allowMissing);
        List<Outfit> lost = [];
        foreach (var kept in design?.Outfits.Where(o => !outfits.Any(x => x.Name == o.Name)).Reverse() ?? [])
        {
            Outfit? outfit;
            bool there = Path.Exists(kept.Source);
            if (there && Outfit.NameIn(kept.Source) == kept.Name) (outfit = Outfit.Import(kept.Source, Wardrobe.Library)).Follow(kept);
            else
            {
                if (saved.Outfits.Find(o => o.Name == kept.Name) is { } listed) kept.Folder = listed.Folder;       // as in the studio, the current version
                outfit = kept.Restore(Wardrobe.Library);
                if (outfit == null) { lost.Add(kept); continue; }
                Console.WriteLine($"The package of {kept.Name} {(there ? "holds another mod now" : "is gone")}. The studio's copy is used.");
            }
            outfits.Insert(0, outfit);
        }
        if (lost.Count > 0) Console.WriteLine(Outfit.LeftOut($"the design {design!.Name}", lost));
        return outfits;
    }

    internal static void SelectOptions(List<Outfit> outfits, string[] options, bool allowMissing = false)
    {
        foreach (var choice in options.Select(o => o.Split('=', 2)).GroupBy(o => o[0], o => o[^1], StringComparer.OrdinalIgnoreCase))
        {
            Group group;
            try { group = Pick(outfits.SelectMany(o => o.Groups), choice.Key, g => g.Name); }
            catch (ArgumentException) when (allowMissing)
            {
                Console.WriteLine($"Before: no group named {choice.Key}.");
                continue;
            }
            List<Option> on = [];
            foreach (var name in choice)
            {
                try { on.Add(Pick(group.Options, name, o => o.Name)); }
                catch (ArgumentException) when (allowMissing)
                {
                    // A later version can add a checkbox to an existing group. Keep the matching choices.
                    Console.WriteLine($"Before: skipping unavailable option {group.Name}={name}.");
                }
            }
            if (on.Count > 0)
                foreach (var one in group.Options) one.On = on.Contains(one);
        }
    }

    /// <summary>Checks what one run asks for. The answer takes the pictures, or is nothing if there are none to take.</summary>
    static Action<Func<string, string>>? Take(string root, string[]? beforeOptions, RegressionSuite? suite, int repeats, double[] lightSteps)
    {
        var saved = Saved.Read(root);
        if (!GameFiles.UseFolder(saved.Game))
            throw new InvalidOperationException("Open AetherFrame.exe and select your installed FINAL FANTASY XIV folder before taking pictures.");
        // as the studio lists them: the saved characters, the designs' and the one being edited
        var looks = Lists.Looks();
        foreach (var kept in saved.Designs.Select(d => new Appearance(d.Name, Convert.FromHexString(d.Look))))
            if (!looks.Any(l => l.Bytes.SequenceEqual(kept.Bytes))) looks.Add(kept);
        if (saved.Edited.Length == 52) looks.Insert(1, new($"{saved.EditedName}, edited", Convert.FromHexString(saved.Edited), saved.EditedVoice));     // as the studio lists her
        var design = Given["design"].Length == 0 ? null : Pick(saved.Designs, Given["design"][0], d => d.Name);
        byte[] look = Given["character"] is [var character, ..] ? LookOf(character, looks)
            : design != null ? Convert.FromHexString(design.Look) : saved.Shown(looks).Bytes.ToArray();
        if (Given["faces"].Length > 0 && Given["character"].Length > 0)
            throw new ArgumentException("Choose either --faces or --character.");
        int? onlySet = Given["only-set"] switch
        {
            [] => null,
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
        bool hideTail = Given["hide-tail"].Length > 0;
        if (hideTail && (Given["head-only"].Length > 0 || sessions.Any(s => (!bodies && s.Name != "") || GearTables.RaceCode(s.Look) != 801)))
            throw new ArgumentException("--hide-tail requires a full outfit on a female Miqo'te.");
        var poses = Given["pose"].Select(p => (Name: p, Turns: Poses.Parse(p))).DefaultIfEmpty(("", [])).ToList();
        var wet = Given["wet"].Length == 0 ? null : Wetness.Parse(string.Join(' ', Given["wet"]));
        var displays = Given["materials"].Select(m => Enum.Parse<Display>(Pick(Enum.GetNames<Display>(), m, n => n))).ToList();
        bool keepFit = Given["keep-fit"].Length > 0;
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
        if ((source || keepFit && !displays.Any(d => d is Display.Layers or Display.Bend or Display.Backs or Display.Cloth)) && !displays.Any(d => d is Display.Clipping or Display.Clearance))
            throw new ArgumentException("Choose --materials Clipping or Clearance for source inspection.");
        bool scan = Given["frames"].Length != 0;
        var moments = Given["moments"].Select(m =>
        {
            if (scan)
            {
                var clip = Pick(Lists.Motions, m, c => c.Name);
                return (Name: clip.Name, Motion: clip.Id, Line: "", Frame: 0, Exact: true, Once: false);
            }
            string line = MomentOf(m, out int id, out int frame, out bool exact);
            return (Name: m, Motion: id, Line: line, Frame: frame, Exact: exact, Once: Lists.Motions.Any(c => c.Once && c.Name.Equals(m, StringComparison.OrdinalIgnoreCase)));
        }).ToList();
        var (start, end) = scan ? MotionSample.Range(Given["frames"]) : (0, 0);
        IEnumerable<(string Name, string Line, int Motion, int Frame, bool Exact, bool First, bool Once)> Sequence()
        {
            foreach (var m in moments)
                for (int i = start; i <= end; ++i)
                    yield return (scan ? $"{m.Name} {i:D4}" : m.Name, scan ? MotionSample.Seek(i, i == start) : m.Line,
                        m.Motion, scan ? i : m.Frame, m.Exact, i == start, m.Once);
        }
        int steps = lightSteps.Length > 0 ? lightSteps.Length : Given["sweep"].Length == 0 ? 1 : int.Parse(Given["sweep"][0]);
        IEnumerable<(double Degrees, string Label)> Angles()
        {
            if (lightSteps.Length > 0)
            {
                for (int i = 0; i < steps; i++) yield return (lightSteps[i], LightSteps.Label(i, lightSteps[i]));
                yield break;
            }
            double start = double.Parse(Given["light"][0], CultureInfo.InvariantCulture);
            if (!double.IsFinite(start)) throw new ArgumentException("Use a finite light angle.");
            for (int i = 0; i < steps; i++)
            {
                double d = ((start % 360 + 360) % 360 + i * 360.0 / steps) % 360;
                yield return (d, steps > 1 ? FormattableString.Invariant($", stripe {i + 1:D3} ({d:0.##} deg)") : "");
            }
        }
        double? lens = Lens.Parse(Given["lens"]);
        IEnumerable<(string Name, string Line, CameraPose? Camera)> Views(int code)
        {
            if (Given["camera"].Length > 0)
            {
                var pose = CameraPose.Parse(Given["camera"]).Through(lens);
                yield return ("Custom camera", pose.Command(), pose);
                yield break;
            }
            foreach (string view in Given["views"])
            {
                if (!view.StartsWith('@')) { yield return (view, ViewOf(view, full ? code : 0, lens), null); continue; }
                CameraPose.ValidateName(view[1..]);
                var (name, saw) = Pick(saved.Cameras, view[1..], p => p.Key);
                var pose = saw.Through(lens);
                yield return ("Camera " + name, pose.Command(), pose);
            }
        }
        var views = sessions.Select(s => GearTables.RaceCode(s.Look)).Distinct().ToDictionary(code => code, code => Views(code).ToList());
        int skin = (int)Enum.Parse<Skin>(Pick(Enum.GetNames<Skin>(), Given["skin"][0], n => n)), hair = (int)Enum.Parse<Hair>(Pick(Enum.GetNames<Hair>(), Given["hair"][0], n => n));
        string place = (Given["place"].Length == 0 ? Scenes.Default : Pick(Scenes.Places, Given["place"][0], s => s.Name)).Place;
        double light = (lightSteps.Length > 0 ? lightSteps[0] % 360 : double.Parse(Given["light"][0], CultureInfo.InvariantCulture)) * Math.PI / 180;
        List<(string Name, List<Outfit> Outfits)> versions = [("", Wear(Given[""][1..], saved, design, Given["options"]))];
        if (Given["before"].Length > 0) versions = [(", before", Wear(Given["before"], saved, design, beforeOptions ?? Given["options"], allowMissing: beforeOptions == null && suite == null)), (", after", versions[0].Outfits)];

        bool listMeshes = Given["list-meshes"].Length > 0;
        bool HeadOnly(string name, byte[] bytes) => !full && (name != "" || Given["head-only"].Length > 0 || GearTables.RaceCode(bytes) != 801);
        if (Given["faces"].Length + Given["head-only"].Length == 0 && HeadOnly("", look))
            Console.WriteLine($"Only head gear is shown, as on everyone but a female Miqo'te. {(RacePreview.Supports(look) ? "Add --full-body for the whole outfit." : "Whole outfits need a female Hyur, Elezen, Miqo'te, Au Ra or Viera.")}");
        string[] Checked((string Name, List<Outfit> Outfits) version, bool headOnly)
        {
            int given = version.Name == ", before" ? Given["before"].Length : Given[""].Length - 1;
            return Pieces(version.Outfits, given, onlySet, headOnly, given == 0 ? design?.Gear : null);
        }
        // Clothes that nobody puts on have no faults either
        if (!listMeshes && (suite != null || displays.Any(d => d is Display.Clipping or Display.Clearance or Display.Backs or Display.Cloth)) && sessions.Any(s => HeadOnly(s.Name, s.Look)) &&
            versions.All(v => Checked(v, true).Length == 0 && Checked(v, false).Length > 0))
            throw new ArgumentException("Only head gear is worn here, and there is none, so nothing can be measured. " +
                (Given["faces"].Length > 0 ? "Use --bodies for whole outfits." : Given["head-only"].Length > 0 ? "Leave --head-only out." :
                RacePreview.Supports(look) ? "Add --full-body." : "Whole outfits need a female Hyur, Elezen, Miqo'te, Au Ra or Viera."));
        if (opening != null)
            foreach (var version in versions)
                foreach (var session in sessions)
                {
                    var worn = new MeshVisibility(Given[version.Name == ", before" ? "before-hide" : "hide"]) { TraceSources = true };
                    List<Need> needs = [];
                    Wardrobe.Commands(version.Outfits, design?.Gear ?? [], session.Look, Display.Real, HeadOnly(session.Name, session.Look), onlySet, hideTail, worn, needs: needs);
                    Measurable(opening.Part, worn, needs.Count > 0, (version.Name == ", before" ? " in the earlier version" : "") + (session.Name == "" ? "" : " on " + session.Name));
                }
        string folder = Directory.CreateDirectory(Given[""][0]).FullName;
        if (!listMeshes) Held.Add(Turns.Hold(folder));
        var selections = new Dictionary<(string Version, string Wearer), MeshVisibility>();
        foreach (var version in versions)
            foreach (var session in sessions)
            {
                string[] hidden = Given[version.Name == ", before" ? "before-hide" : "hide"];
                if (suite != null || !listMeshes && hidden.Length == 0) continue;
                var selection = new MeshVisibility(hidden);
                Wardrobe.Commands(version.Outfits, design?.Gear ?? [], session.Look, Display.Real,
                    HeadOnly(session.Name, session.Look), onlySet, hideTail, selection);
                selections.Add((version.Name, session.Name), selection);
                string suffix = session.Name.Length == 0 ? "" : ", " + session.Name;
                selection.Write(Path.Combine(folder, $"meshes{suffix}{version.Name}.json"));
            }
        if (listMeshes) return null;

        return Ask =>
        {
            // An earlier job may have left another place, light, weather or pose.
            foreach (string line in new[] { "time 12", $"skin {skin}", $"hair {hair}", "scene " + place, FormattableString.Invariant($"turn {light}"),
                wet?.Command ?? "wet off", Given["full-wait"].Length > 0 ? "wait full" : "wait ready" }) Ask(line);

            if (suite != null)
            {
                var report = RegressionRun.Run(suite, repeats, folder,
                    new(versions[0].Outfits, Given["before-hide"], Given["before"].Length), new(versions[1].Outfits, Given["hide"], Given[""].Length - 1),
                    look, design?.Gear ?? [], HeadOnly("", look), onlySet, hideTail, saved.Cameras,
                    line => Task.FromResult(Ask(line)), Console.WriteLine).GetAwaiter().GetResult();
                Console.WriteLine(report);
                return;
            }

            List<(string Character, string Version, List<Need> Needs)> lacks = [];
            foreach (var version in versions)
                foreach (var session in sessions)
                {
                    lacks.Add((session.Name, version.Name.TrimStart(',', ' '), []));
                    Wardrobe.Commands(version.Outfits, design?.Gear ?? [], session.Look, Display.Real, HeadOnly(session.Name, session.Look), onlySet, hideTail, needs: lacks[^1].Needs);
                }
            // A gap or a bend is only measured on pieces that are there.
            string[] slots = [.. new[] { "layers", "before-layers", "bend" }.SelectMany(option => Given[option]).Select(id => id.Split('.')[0])];
            if (opening != null) slots = [.. slots, opening.Part.Split('.')[0]];
            var gone = lacks.Select(l => l with { Needs = [.. l.Needs.Where(n => n.Pieces.Any(p => slots.Contains(GearTables.Parts[Array.IndexOf(GearTables.Names, p)], StringComparer.OrdinalIgnoreCase)))] }).ToList();
            if (Need.Tell(gone, ", so these pieces can't be measured") is { Count: > 0 } why) throw new ArgumentException(string.Join(" ", why));
            foreach (string warning in Need.Tell(lacks, ", so the pictures and checks are incomplete")) Console.WriteLine("Warning: " + warning);

            // These begin empty each time, because a job may be done again.
            var timeline = new List<object>();
            var layerShots = new List<LayerShot>();
            var bendShots = new List<BendShot>();
            var sweeps = new Dictionary<string, List<(double Degrees, string File)>>();
            List<string> names = [];
            HashSet<string> inspections = [], rendered = [], unmasked = [];     // unmasked: what matters is close to the head
            Dictionary<string, double[]> heads = [];
            Dictionary<string, string> frames = [];         // which frame of the animation each picture shows
            HashSet<string> remarks = [];
            bool hat = versions.SelectMany(v => v.Outfits).Where(o => design?.Outfits.Any(d => d.Name == o.Name) != true).SelectMany(o => o.Dyes).Any(d => d.Piece is "Head" or "Earrings" or "Necklace");
            foreach (var version in versions)
                foreach (var display in displays)
                    foreach (var session in sessions)
                    foreach (var haircut in session.Cuts)
                    {
                        look = session.Look;
                        if (haircut.Value > 0) look[6] = (byte)haircut.Value;
                        bool headOnly = HeadOnly(session.Name, look);
                        var selection = selections.GetValueOrDefault((version.Name, session.Name));
                        bool layers = display == Display.Layers, bend = display == Display.Bend, fit = display is Display.Clipping or Display.Clearance;
                        bool surfaces = display is Display.Backs or Display.Cloth;
                        bool inspect = layers || bend || fit || surfaces || display == Display.Sections;
                        bool trace = layers || bend || fit || surfaces, kept = layers || bend || surfaces && keepFit || fit && (source || keepFit || opening != null);
                        string[] pieces = Checked(version, headOnly);
                        if (inspect) selection ??= new MeshVisibility();
                        if (selection != null) selection.TraceSources = trace;
                        List<Need> needs = [];
                        foreach (string line in Wardrobe.Commands(version.Outfits, design?.Gear ?? [], look, display, headOnly,
                            onlySet, hideTail, selection, needs)) Ask(line);
                        string[] leftOut = [.. needs.SelectMany(n => n.Pieces).Distinct()];
                        Poses.Check(poses.SelectMany(p => p.Turns), string.Join(", ", new[] { session.Name, haircut.Name, version.Name.TrimStart(',', ' ') }.Where(n => n != "")), line => Task.FromResult(Ask(line))).GetAwaiter().GetResult();
                        var pair = layers ? LayerCheck.Select(selection!.Parts,
                            Given[version.Name == ", before" ? "before-layers" : "layers"]) : null;
                        var straps = bend ? BendCheck.Select(selection!.Parts, Given["bend"]) : null;
                        // While clothes load, the lead-in to a moment is cut short. That happens in an idle frame here, so that the
                        // first moment doesn't depend on what she wore and did before.
                        Ask("pose clear");
                        Ask("play 3");
                        Ask(MotionSample.Seek(0, true));
                        Ask("settle");
                        foreach (var pose in poses)
                        {
                            Ask(Pose.Command(pose.Turns));
                            foreach (var moment in Sequence())
                            {
                                if (moment.First) Ask(Lists.Play(moment.Motion));
                                Ask(moment.Line);
                                foreach (var view in views[GearTables.RaceCode(look)])
                                foreach (var angle in Angles())
                                {
                                    if (steps > 1) Ask(FormattableString.Invariant($"turn {angle.Degrees % 360 * Math.PI / 180:R}"));
                                    string series = string.Join(", ", new[] { session.Name, haircut.Name, moment.Name, pose.Name, view.Name, hideTail ? "tail hidden" : "", selections.Count > 0 ? "mesh test" : "", display == Display.Real ? "" : display.ToString() }.Where(n => n != ""));
                                    string name = series + angle.Label;
                                    if (version == versions[0]) names.Add(name);
                                    if (view.Line.Contains(" neck")) unmasked.Add(name);
                                    string command = view.Line;
                                    if (view.Camera == null && (headOnly || full) && view.Name.EndsWith(" Face", StringComparison.OrdinalIgnoreCase))
                                    {
                                        // The engine's generic face camera follows the hips. Calibrate
                                        // the rise to the nose for each build at midpoint height.
                                        double rise = GearTables.RaceCode(look) switch
                                        {
                                            101 => 1.53, 201 => 1.50, 301 => 1.63, 401 => 1.59,
                                            501 => 1.69, 601 => 1.55, 701 => 1.44, 801 => 1.42,
                                            1301 => 1.80, 1401 => 1.39, 1701 => 1.57, 1801 => 1.64,
                                            _ => throw new ArgumentException("Unsupported head camera.")
                                        };
                                        string[] fields = command.Split(' ');
                                        fields[3] = (.78 * (lens == null ? 1 : Lens.Further(lens.Value))).ToString("R", CultureInfo.InvariantCulture);
                                        fields[5] = rise.ToString(CultureInfo.InvariantCulture);
                                        command = string.Join(' ', fields);
                                    }
                                    Ask(command);
                                    if (view.Camera is { } camera)
                                    {
                                        var actual = CameraPose.Read(Ask("camera"));
                                        camera.Verify(actual);
                                        File.WriteAllText(Path.Combine(folder, view.Name + ".json"),
                                            System.Text.Json.JsonSerializer.Serialize(actual, new System.Text.Json.JsonSerializerOptions { WriteIndented = true }));
                                    }
                                    string shot = name + version.Name;
                                    if (steps > 1)
                                    {
                                        string key = series + (lightSteps.Length > 0 && display == Display.Real ? ", Real" : "") + version.Name;
                                        if (!sweeps.TryGetValue(key, out var cycle)) sweeps[key] = cycle = [];
                                        cycle.Add((angle.Degrees, shot + ".png"));
                                    }
                                    string verb = surfaces ? "surfaces" : trace ? "trace" : inspect ? "sections" : "picture";
                                    heads[name] = [.. Ask($"{verb} {Shot(shot)}").Split(' ').Select(n => double.Parse(n, CultureInfo.InvariantCulture))];
                                    string taken = "";
                                    var sample = MotionSample.Parse(Ask("moment"));
                                    frames[shot] = sample.Caption;
                                    if (scan || kept && !surfaces)
                                    {
                                        taken = sample.Verify(moment.Motion, moment.Frame, moment.Exact);
                                        if (end >= sample.Count) throw new ArgumentException($"Last frame for animation {sample.Motion} is {sample.Count - 1}.");
                                    }
                                    if (!scan && sample.Remark(moment.Name, moment.Motion, moment.Frame, moment.Once) is { } remark && remarks.Add(remark))
                                        Console.WriteLine("Note: " + remark);
                                    FitOverlay? overlay = null;
                                    LayerShot? layer = null;
                                    BendShot? bent = null;
                                    SurfaceOverlay? surface = null;
                                    if (inspect)
                                    {
                                        inspections.Add(name);
                                        rendered.Add(shot);
                                        if (trace && keepFit)       // first, so that a measurement that fails can be looked into
                                            File.Copy(Shot(shot) + ".fit", Path.Combine(folder, shot + ".fit"), true);
                                        if (layers)
                                        {
                                            layer = LayerShot.Capture(Shot(shot), selection!, pair!, folder, shot, moment.Name, sample);
                                            layerShots.Add(layer);
                                            Console.WriteLine($"{shot}   {layer.Gap.Summary}");
                                        }
                                        else if (bend)
                                        {
                                            bent = BendShot.Capture(Shot(shot), selection!, straps!, folder, shot, moment.Name, sample);
                                            bendShots.Add(bent);
                                            Console.WriteLine($"{shot}   {bent.Summary}");
                                        }
                                        else if (surfaces)
                                        {
                                            surface = new SurfaceOverlay(Shot(shot), display, selection!, pieces, leftOut);
                                            surface.Save(Path.Combine(folder, shot + ".png"));
                                            Console.WriteLine($"{shot}   {surface.Summary}");
                                            foreach (string line in surface.Where.Take(8)) Console.WriteLine("      " + line);
                                            if (surface.Where.Length > 8) Console.WriteLine($"      and {surface.Where.Length - 8} more, in the JSON file");
                                            foreach (string line in surface.Not) Console.WriteLine("      " + line);
                                        }
                                        else
                                        {
                                            overlay = new FitOverlay(Shot(shot), display == Display.Clearance, display == Display.Sections ? selection!.Sections : null,
                                                fit ? (selection!.Sections, selection.Sources) : null, pieces: pieces, leftOut: leftOut);
                                            overlay.Save(Path.Combine(folder, shot + ".png"));
                                            Console.WriteLine($"{shot}   {overlay.Summary}");
                                            if (overlay.Where != "") Console.WriteLine("      " + overlay.Where);
                                            if (taken != "") Console.WriteLine("      " + taken);
                                            if (fit && allSpots)
                                                overlay.SaveSpots(Path.Combine(folder, shot + ".contact.json"), selection!.Sources);
                                            else if (fit && source)
                                                ContactSource.Save(Path.Combine(folder, shot + ".contact.json"), overlay.Map, selection!.Sources, sourcePixel);
                                            if (fit && opening != null)
                                                opening.Capture(Path.Combine(folder, shot + ".openings.json"), overlay.Map.Pieces, selection!.Sources, leftOut, overlay.Unseen);
                                        }
                                        if (kept && (fit || surfaces) && !scan) Save(Load(shot), Path.Combine(folder, shot + ", original.png"));
                                        File.Delete(Shot(shot) + ".fit");
                                    }
                                    if (scan)
                                    {
                                        timeline.Add(new
                                        {
                                            Picture = shot + ".png", sample.Motion, sample.Frame, sample.Count, sample.Seconds,
                                            View = view.Name, Display = display.ToString(), Version = version.Name.TrimStart(',', ' '), LeftOut = leftOut,
                                            Pixels = surface != null ? surface.Unmeasured ? null : surface.Pixels : overlay?.Unmeasured == true ? null : display == Display.Sections ? overlay!.Map.RegionPixels.Values.Sum() :
                                                overlay?.Map.Clearance?.Pixels ?? overlay?.Map.Spots.Sum(s => s.Pixels),
                                            DistanceMm = layer?.Gap.DistanceMm, ContactPairs = layer?.Gap.ContactPairs,
                                            // Without the clothes in the picture, no pixels and 0 mm aren't a clean frame.
                                            Unseen = surface?.Unseen ?? overlay?.Unseen,
                                            BendDegrees = bent?.Straps.Max(b => b.Worst.ChangeDegrees),
                                            PeakMm = surface != null ? surface.Unmeasured ? null : surface.PeakMm : overlay == null || overlay.Unmeasured || display == Display.Sections ? (float?)null : overlay.Map.Clearance?.MaximumMm ?? overlay.Map.Spots.FirstOrDefault()?.Millimetres ?? 0
                                        });
                                        if (inspect && !layers && !bend) Save(Load(shot), Path.Combine(folder, shot + ", original.png"));
                                    }
                                    if (inspect) continue;
                                    if (versions.Count == 1)
                                    {
                                        Save(Load(name), Path.Combine(folder, name + ".png"));
                                        if (session.Name != "") Console.WriteLine(name);
                                    }
                                }
                            }
                        }
                    }

            if (layerShots.Count > 0) LayerShot.Report(folder, layerShots);
            if (bendShots.Count > 0) BendShot.Report(folder, bendShots);
            if (scan)
            {
                string log = Path.Combine(folder, "timeline.json");
                File.WriteAllText(log, System.Text.Json.JsonSerializer.Serialize(timeline, new System.Text.Json.JsonSerializerOptions { WriteIndented = true }));
                Console.WriteLine(log);
            }

            List<(string Name, Int32Rect Part)> shown = [];
            foreach (string name in names)
            {
                bool whole = steps > 1 || scan || versions.Count == 1 || inspections.Contains(name);
                var part = whole
                    ? new Int32Rect(0, 0, Width, Height)
                    : Difference(name + versions[0].Name, name + versions[1].Name, hat || unmasked.Contains(name) ? [0, 0, 0] : heads[name]);
                if (part.HasArea) shown.AddRange(versions.Select(v => (name + v.Name, part)));
            }
            int compared = names.Count - inspections.Count;
            bool counted = versions.Count > 1 && compared > 0 && steps == 1;
            if (counted) Console.WriteLine($"{names.Count - shown.Count / 2} of {compared} pictures look the same in both versions{(hat || unmasked.Count == compared ? "" : ". The hair moves, so changes close to the head don't count")}.");
            int sheets = 0;
            foreach (var shots in shown.Chunk(12))
            {
                if (versions.Count > 1)
                    foreach (var shot in shots.Where(s => !rendered.Contains(s.Name))) Save(Load(shot.Name), Path.Combine(folder, shot.Name + ".png"));
                string sheet = Path.Combine(folder, $"sheet {++sheets}.png");
                Save(BitmapFrame.Create(Sheet(shots, folder, frames)), sheet);
                Console.WriteLine(sheet);
            }
            if (sweeps.Count != 0) Console.WriteLine(StripePlayer.Write(folder, sweeps, lightSteps.Length > 0));
        };
    }

    /// <summary>A character from the studio's list, or a saved character file, by its path or its name as in FFXIV_CHARA_07.</summary>
    static byte[] LookOf(string name, List<Appearance> looks)
    {
        // by its name, the game's folder first: the editor saves there, and the benchmark keeps its own as FFXIV_CHARA_BENCH01 and the like
        string? path = File.Exists(name) ? name
            : Lists.Saves().Select(s => s.Path).Where(p => Path.GetFileNameWithoutExtension(p).Equals(Path.GetFileNameWithoutExtension(name), StringComparison.OrdinalIgnoreCase))
                .OrderBy(p => Path.GetDirectoryName(p)!.Equals(CharacterFile.GameFolder, StringComparison.OrdinalIgnoreCase) ? 0 : 1).FirstOrDefault();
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

    static Dictionary<int, string> Clans => RacePreview.Clans;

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

    /// <summary>The part that differs. Stray dots don't count, nor the head: she blinks, and hair never hangs twice the same.</summary>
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

    static string Shot(string name) => Path.Combine(Wardrobe.Library, name + ".bmp");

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
                draw.DrawImage(new CroppedBitmap(BitmapFrame.Create(new Uri(Path.Combine(folder, shots[i].Name + ".png")),
                    BitmapCreateOptions.IgnoreImageCache, BitmapCacheOption.OnLoad), shots[i].Part), new Rect(at, new Size(width, height)));
                if (compact) draw.DrawRectangle(background, null, new Rect(at, new Size(width, captions[i].Height + 10)));
                draw.DrawText(captions[i], at + new Vector(8, 5));
            }
        var sheet = new RenderTargetBitmap(Math.Min(shots.Length, 4) * width, (shots.Length + 3) / 4 * height, 96, 96, PixelFormats.Pbgra32);
        sheet.Render(visual);
        return sheet;
    }
}
