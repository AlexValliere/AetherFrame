using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using Path = System.IO.Path;

namespace AetherFrame;

/// <summary>The section Check fit: whether skin shows through what she wears, and the tools that look closer.</summary>
public partial class MainWindow
{
    /// <summary>Where a check took her from, and how she was there.</summary>
    /// <param name="Why">What brought her here, for the one who wants to go back.</param>
    /// <param name="Spot">Where she stood and faced.</param>
    /// <param name="View">Which side and part of her the bar named.</param>
    sealed record Stay(string Why, Scene Place, string Spot, Resume How, (int Side, int Near)? View);
    Stay? away, returning;              // the second only while she is on her way back

    bool working;                       // something is being measured. Nobody may turn the camera meanwhile
    CancellationTokenSource? checking;
    FitCheck.Result? result;
    bool through;                       // the result is of a whole animation, not of the five poses
    CameraPose? from;                   // from where that was measured
    string checkedOutfit = "";          // what she wore then
    string trouble = "";                // why the last check gave nothing
    FitCheck.Fault? shown;

    // ---- going away and coming back --------------------------------------------------------

    /// <summary>Takes her to a place where faults are easy to see, and remembers where and how she was.</summary>
    async Task<bool> GoAway(string why, string to, CancellationToken stop = default)
    {
        string spot = await Ask("where", stop);
        var camera = CameraPose.Read(await Ask("camera", stop));
        if (away == null) { Note(); own = last; }
        // a second check doesn't change where she came from
        away = (away ?? returning ?? new(why, place, spot, AsShe(camera), marked)) with { Why = why };
        returning = null;
        if (place.Name != to && !await Go(Scenes.Places.First(s => s.Name == to), camera: camera).WaitAsync(stop)) return false;
        ShowState();
        return true;
    }

    /// <summary>Puts the place, the view, the pose and the animation back as they were before the check.</summary>
    async Task ComeBack()
    {
        if (away is not { } back || working || !ready) return;
        Note();
        (away, returning) = (null, back);
        PauseSweep();
        shown = null;
        var how = back.How;
        Quietly(() =>
        {
            SetPose(how.Pose);
            if (display != (Display)how.Materials) { display = (Display)how.Materials; Dress(); }
            Turn.Value = how.Turn;
            Play(how.Motion);
            ShowState();
        });
        CheckIsOver(true);
        bool arrived = true;
        if (place != back.Place) arrived = await Go(back.Place, how, spot: back.Spot);
        else
        {
            if (how.Camera is { } camera) Send(camera.Command());
            if (how.Moment is { } moment) { ShowPaused(true); Send(FormattableString.Invariant($"moment {moment} 80")); }
        }
        if (returning != back) return;      // something else took her elsewhere
        returning = null;
        if (arrived) Mark(back.View);
        ShowMarks();
        ShowCheck();
    }

    void OnComeBack(object sender, RoutedEventArgs e) => _ = ComeBack();

    // ---- the check ---------------------------------------------------------------------

    /// <summary>Nothing but the check may move her while it runs.</summary>
    void Lock(bool on)
    {
        if (on) { Note(); if (over.Offers) over.Notice(null); }
        working = on;
        if (!on) last = Now();              // what it changed by itself, nobody has to take back
        TabRow.IsEnabled = CheckRest.IsEnabled = !on;
        TopBar.IsEnabled = BottomBar.IsEnabled = there && !on;
        View.Listens = !on;
        if (editor != null) editor.IsEnabled = !on;
        over.IsEnabled = !on;               // a notice can offer to change what she wears
        if (on) Send(place.Set?.Plain ?? "photo off"); else SendExtras();        // what is measured is for looking at closely, not for the lens
        if (on) { timer.Stop(); clock.Stop(); }
        else if (ready) { timer.Start(); clock.Start(); }
    }

    void OnCheck(object sender, RoutedEventArgs e)
    {
        if (checking != null) checking.Cancel();
        else _ = Run(false);
    }

    bool Naked => Worn.Count == 0 && !WornGear.Any(s => s.Item > 0);

    /// <summary>The slots of the clothes that are checked, as in sho.</summary>
    string[] Checked => Pictures.Pieces(Worn, 0, null, false, WornGear);

    void OnMotionCheck(object sender, RoutedEventArgs e) => _ = Run(true);

    /// <param name="motion">The animation that plays, instead of the five poses.</param>
    async Task Run(bool motion)
    {
        if (!ready || !there || working || saving || motion && returning != null || needs.Count > 0) return;
        var close = through ? shown : null;
        (trouble, shown) = ("", null);
        if (Naked)
        {
            trouble = "There are no clothes to check. Put an outfit on first.";
            ShowCheck();
            return;
        }
        PauseSweep();
        over.Ring("");
        Lock(true);
        using var stop = checking = new();
        FitCheck.Result? found = null;
        double? moment = paused ? Frame.Value / 30 : null;
        string wears = Outfitted();
        try
        {
            (result, through) = (null, motion);
            ShowCheck();
            ShowProgress(0, 1);
            var mesh = InspectionMeshes(true);
            Task<string> Tell(string line) => Ask(line, stop.Token);
            if (motion)
            {
                await Tell("pause 1");
                var camera = CameraPose.Read(await Tell("camera"));
                if (close != null && from != null && Same(camera, close.Near)) await Tell(from.Command());      // a fault brought her close. The next check is from the same side as the last
                else from = camera;
                found = await FitCheck.Motion(Tell, mesh, Checked, MotionSample.Parse(await Tell("moment")), ShowProgress);
            }
            else
            {
                if (!await GoAway("Fit check", "Studio", stop.Token)) throw new OperationCanceledException();
                SetPose(Pose.Command([]));
                found = await FitCheck.Poses(Tell, mesh, ShowProgress);
            }
        }
        catch (OperationCanceledException) { trouble = ready ? "Stopped." : ""; }
        catch (Exception ex) when (ex is IOException or TimeoutException or InvalidDataException or InvalidOperationException or ArgumentException) { trouble = $"The check didn't work.\n{ex.Message}"; }
        finally
        {
            checking = null;
            Send("wait ready");
            Lock(false);
        }
        result = found;
        checkedOutfit = found == null ? "" : wears;
        ShowPaused(!motion || moment != null);
        if (found?.Worst.FirstOrDefault() is { } worst) await ShowFault(worst);
        else if (motion) Send(moment == null ? "pause 0" : FormattableString.Invariant($"moment {moment} 80"));
        else await ComeBack();        // nothing to look at here
        ShowState();
        ShowMarks();
    }

    void ShowProgress(int done, int of)
    {
        CheckBar.IsIndeterminate = done == 0;
        (CheckBar.Maximum, CheckBar.Value) = (of, done);
        CheckSays.Text = done == 0 ? "Getting ready…" : $"{done} of {of} {(through ? "frames" : "views")}";
    }

    int asked;                  // the fault that was asked for last counts, when an earlier one still waits for the Studio

    /// <summary>Brings the fault to the middle of the picture, close enough to see it.</summary>
    async Task ShowFault(FitCheck.Fault fault)
    {
        if (!ready || working) return;
        int mine = ++asked;
        try
        {
            if (fault.Moment >= 0)
            {
                if (place.Name != "Studio" || away == null) if (!await GoAway("Fit check", "Studio") || working || mine != asked) return;
                if (pose != Pose.Command([])) Quietly(() => SetPose(Pose.Command([])));
            }
            shown = fault;
            Send(Lists.Play(fault.Motion));
            ShowPaused(true);
            Send(MotionSample.Seek(fault.Frame, true));
            ShowCamera(fault.Near);
            over.Ring(fault.Title);
            ShowCheck();
        }
        catch (Exception ex) when (ex is IOException or TimeoutException or InvalidDataException) { MessageBox.Show(this, ex.Message, "Check fit"); }
    }

    /// <summary>The section as things are now.</summary>
    void ShowCheck()
    {
        bool runs = checking != null;
        Check.Content = runs ? "Stop" : result == null ? "Check fit" : "Check again";
        Check.IsEnabled = ready && there && (runs || !working && needs.Count == 0);
        PictureOnly.IsEnabled = WholeMotion.IsEnabled = RoomUnder.IsEnabled = GapBetween.IsEnabled = AroundOpening.IsEnabled = EachFrame.IsEnabled = ClothThrough.IsEnabled = GapsBetween.IsEnabled = needs.Count == 0;
        Tools.IsEnabled = ready && there && returning == null;
        CheckBar.Visibility = runs || measuring ? Visibility.Visible : Visibility.Collapsed;
        if (!runs)
            CheckSays.Text = measuring ? "Measuring…"
                : needs.Count > 0 ? Need.Tell(needs, so: ", so the fit can't be checked")     // clothes that aren't there have no faults
                : trouble != "" ? trouble
                : result != null && checkedOutfit != Outfitted() ? "The clothes have changed since. Check again to see how they fit now."
                : "Looks for skin that shows through the clothes, in five poses from four sides.";
        Away.Visibility = away == null || runs ? Visibility.Collapsed : Visibility.Visible;
        AwayText.Text = away == null ? "" : $"Shown in {(place.Name == "Studio" ? "the Studio" : place.Name)}";
        bool stripes = away != null && place.Name == "Stripes";
        StripesCard.Visibility = stripes ? Visibility.Visible : Visibility.Collapsed;
        Sweep.Content = rotation.IsRunning ? "Hold" : "Go on";
        if (result != null && checkedOutfit != Outfitted()) over.Ring("");        // it may be gone in what she wears now
        ShowResult();
    }

    Button Fault(FitCheck.Fault fault, string text)
    {
        var button = new Button { Content = text, Style = (Style)FindResource("Fault"), MinWidth = 0, ToolTip = $"{fault.Title}. {fault.Where}" };
        System.Windows.Automation.AutomationProperties.SetName(button, $"{fault.Where}: {fault.Title}");
        button.Click += (_, _) => _ = ShowFault(fault);
        return button;
    }

    TextBlock Say(string text, string style, double above = 0) => new() { Text = text, Style = (Style)FindResource(style), Margin = new(0, above, 0, 0), TextWrapping = TextWrapping.Wrap };

    FitCheck.Result? listed;            // what the lines below the button are about
    readonly List<(FitCheck.Fault Fault, Button Row)> lines = [];

    void ShowResult()
    {
        Found.Visibility = result == null || needs.Count > 0 ? Visibility.Collapsed : Visibility.Visible;
        foreach (var (fault, row) in lines) row.Tag = fault == shown ? "chosen" : null;
        if (ReferenceEquals(result, listed)) return;        // new lines would take the keyboard's place away
        listed = result;
        lines.Clear();
        FoundInside.Children.Clear();
        if (result is not { } found) return;
        int bad = found.Faults.Length;
        string what = through ? "frame" : "view";
        FoundInside.Children.Add(new TextBlock
        {
            Text = found.Unseen == found.Looked ? "The clothes aren't in the picture" : bad == 0 ? found.Unseen > 0 ? "No skin shows through where the clothes are seen" : "No skin shows through" : $"Skin shows through in {bad} of {found.Looked} {what}s",
            FontSize = 14, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap, LineHeight = 20,
        });
        if (through)
        {
            string name = Lists.Motions.FirstOrDefault(m => m.Id == found.Motion)?.Name ?? "This animation";
            FoundInside.Children.Add(Say($"{name}, from the side you chose." + (found.Step > 1 ? $" Every {(found.Step == 2 ? "2nd" : found.Step == 3 ? "3rd" : $"{found.Step}th")} frame." : "") + (bad > 0 ? " They are marked on the timeline." : ""), "Small", 2));
        }
        else FoundInside.Children.Add(Table(found));

        foreach (var fault in found.Worst.Take(4))
        {
            var row = new Button { Content = fault.Title, Style = (Style)FindResource("Opens"), Tag = fault == shown ? "chosen" : null, Margin = new(-8, FoundInside.Children.Count == 2 ? 8 : 0, -8, 0) };
            System.Windows.Automation.AutomationProperties.SetHelpText(row, fault.Where);
            row.Click += (_, _) => _ = ShowFault(fault);
            FoundInside.Children.Add(row);
            lines.Add((fault, row));
        }
        if (found.Unseen > 0)
            FoundInside.Children.Add(Say(found.Unseen == found.Looked ? "So nothing was checked. Choose a view that shows them, and check again."
                : $"In {found.Unseen} {what}{(found.Unseen == 1 ? "" : "s")} the clothes aren't in the picture, or hardly, so nothing is known about {(found.Unseen == 1 ? "it" : "those")}.", "Small", 8));
        if (found.Hands > 0) FoundInside.Children.Add(Say($"In {found.Hands} {what}{(found.Hands == 1 ? "" : "s")} only a hand goes into the clothes, as when it rests on them. That isn't counted.", "Small", 8));
        if (through)
        {
            var all = new Button { Content = "Every frame…", Style = (Style)FindResource("Framed"), FontSize = 13, Margin = new(0, 10, 0, 0) };
            all.Click += OnMotionScan;
            FoundInside.Children.Add(all);
        }
    }

    /// <summary>Each pose and each side: a tick, or how far skin comes through.</summary>
    Grid Table(FitCheck.Result found)
    {
        var table = new Grid { Margin = new(0, 10, 0, 0) };
        table.ColumnDefinitions.Add(new() { Width = new(1, GridUnitType.Star) });
        foreach (var _ in FitCheck.Sides) table.ColumnDefinitions.Add(new() { Width = new(49) });
        void Put(FrameworkElement part, int row, int column)
        {
            Grid.SetRow(part, row);
            Grid.SetColumn(part, column);
            table.Children.Add(part);
        }
        table.RowDefinitions.Add(new() { Height = new(24) });
        for (int s = 0; s < FitCheck.Sides.Length; s++) Put(new TextBlock { Text = FitCheck.Sides[s].Name, Style = (Style)FindResource("Small"), HorizontalAlignment = HorizontalAlignment.Center }, 0, s + 1);
        for (int m = 0; m < FitCheck.Moments.Length; m++)
        {
            table.RowDefinitions.Add(new() { Height = new(30) });
            Put(new TextBlock { Text = FitCheck.Moments[m].Name, FontSize = 13, VerticalAlignment = VerticalAlignment.Center, Foreground = (Brush)FindResource("Soft") }, m + 1, 0);
            for (int s = 0; s < FitCheck.Sides.Length; s++)
            {
                if (found.At(m, s) is { } fault)
                {
                    var button = Fault(fault, FormattableString.Invariant($"{fault.Millimetres:0.0}"));
                    button.Margin = new(3, 0, 3, 0);
                    Put(button, m + 1, s + 1);
                    continue;
                }
                // a sign of a font, because a screen reader passes over a drawn one
                var tick = new TextBlock { Text = "\uE73E", FontFamily = new("Segoe Fluent Icons, Segoe MDL2 Assets"), FontSize = 13, Foreground = (Brush)FindResource("Teal"), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
                System.Windows.Automation.AutomationProperties.SetName(tick, $"{FitCheck.Moments[m].Name}, {FitCheck.Sides[s].Name}: no skin");
                Put(tick, m + 1, s + 1);
            }
        }
        return table;
    }

    void OnMarks(object sender, SizeChangedEventArgs e) => ShowMarks();

    /// <summary>The bad frames of the animation, on its timeline.</summary>
    void ShowMarks()
    {
        Marks.Children.Clear();
        if (!through || result is not { } found || found.Count < 2 || (Motions.SelectedItem as Motion)?.Id != found.Motion) return;
        const double Edge = 11;     // half of the slider's handle, which never goes past the ends
        double wide = Marks.ActualWidth - 2 * Edge;
        if (wide <= 0) return;
        double last = double.NegativeInfinity;
        foreach (var fault in found.Faults.OrderBy(f => f.Frame))
        {
            double at = Edge + wide * fault.Frame / (found.Count - 1);
            if (at - last < 5) continue;        // they would lie on each other
            last = at;
            var mark = Fault(fault, "");
            (mark.Width, mark.Height) = (6, 9);
            Canvas.SetLeft(mark, at - 3);
            Marks.Children.Add(mark);
        }
    }

    // ---- looking closer ------------------------------------------------------------------

    bool measuring;             // one picture, for a window of its own

    /// <summary>Holds her still for a tool, and lets her go on after it.</summary>
    async Task Still(string title, Func<Task> work)
    {
        if (!ready || !there || working || saving || returning != null) return;
        PauseSweep();
        Lock(true);
        measuring = CheckBar.IsIndeterminate = true;
        ShowPaused(true);
        ShowCheck();
        try
        {
            await Ask("pause 1");
            await work();
        }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, title); }
        finally
        {
            measuring = false;
            Lock(false);
            ShowCheck();
        }
    }

    /// <param name="names">Also what else is drawn: tail, hair and the game's own underwear.</param>
    MeshVisibility InspectionMeshes(bool trace, bool names = false)
    {
        if (Looks.SelectedItem is not Appearance look) throw new InvalidOperationException("Choose a character first.");
        var choice = meshView ?? new MeshVisibility();
        (choice.TraceSources, choice.TraceNames) = (trace, names);
        try
        {
            Wardrobe.Commands(Worn, WornGear, (preview ?? look).Bytes, Display.Real, visibility: choice);
            return choice;
        }
        finally { choice.TraceSources = choice.TraceNames = false; }
    }

    void OnInspect(object sender, RoutedEventArgs e) => _ = Still("Check fit", async () =>
    {
        string? what = (sender as FrameworkElement)?.Tag as string;
        string path = Path.Combine(Path.GetTempPath(), $"AetherFrame-{Guid.NewGuid():N}.bmp"), kept = path + ".kept.fit";
        try
        {
            bool regions = what == "Sections", clipping = what == null;
            var choice = InspectionMeshes(!regions, clipping);
            string[] leftOut = [.. needs.SelectMany(n => n.Pieces).Distinct()];
            if (Enum.TryParse(what, out Display check) && check is Display.Backs or Display.Cloth or Display.Gaps)
            {
                // The others show both sides of all cloth, so what is good would be marked.
                if (display != Display.Real) throw new InvalidOperationException("This check needs the real materials. Choose Real under \"Show the character in\" first.");
                await Ask("surfaces " + path);
                if (check == Display.Gaps)
                {
                    await LookForGaps(path, choice, leftOut);
                    return;
                }
                new SurfaceViewer(new SurfaceOverlay(path, check, choice, Checked, leftOut)) { Owner = this }.ShowDialog();
                return;
            }
            await Ask((regions ? "sections " : clipping ? "every " : "trace ") + path);
            var drawn = clipping ? FitMap.Read(path + ".fit") : null;
            var overlay = new FitOverlay(path, what == "Clearance", regions ? choice.Sections : null, regions ? null : (choice.Sections, choice.Sources),
                pieces: Checked, leftOut: leftOut, captured: drawn, draws: drawn == null ? null : choice.Names!.Identify(drawn));
            // What can be saved from there is the skin and the clothes, as before.
            if (clipping) FitMap.KeepTrace(path + ".fit", kept);
            new FitViewer(overlay, choice.Sources, clipping ? kept : path + ".fit") { Owner = this, Title = regions ? "Skin by body part" : what == "Clearance" ? "Room under the cloth" : "This picture" }.ShowDialog();
        }
        finally
        {
            File.Delete(path);
            File.Delete(path + ".fit");
            File.Delete(kept);
        }
    });

    /// <summary>The picture and 36 sides around it take some seconds, so the window goes on meanwhile.</summary>
    async Task LookForGaps(string path, MeshVisibility mesh, string[] leftOut)
    {
        var (camera, now) = (CameraPose.Read(await Ask("camera now")), MotionSample.Parse(await Ask("moment")));
        string title = $"{Lists.Motions.FirstOrDefault(m => m.Id == now.Motion)?.Name ?? $"Animation {now.Motion}"} {now.Frame}";
        var overlay = new GapOverlay("", title, "", Checked, leftOut);
        await Task.Run(() =>
        {
            FitMap.Piece[] pieces;
            // A camera that misses the character leaves no recording.
            try { pieces = FitMap.Read(path + ".fit"); }
            catch (FileNotFoundException) { pieces = []; }
            overlay.Capture(path, "Gaps", "", camera, now, mesh, pieces);
        });
        var temp = Directory.CreateTempSubdirectory("AetherFrame-Gaps-");
        try { new SurfaceViewer(overlay.Look(temp.FullName)) { Owner = this }.ShowDialog(); }
        finally { try { temp.Delete(true); } catch (IOException ex) { System.Diagnostics.Trace.WriteLine(ex.Message); } }
    }

    void OnMotionScan(object sender, RoutedEventArgs e) => _ = Still("Frame by frame", async () =>
    {
        var now = MotionSample.Parse(await Ask("moment"));
        string title = Lists.Motions.FirstOrDefault(m => m.Id == now.Motion)?.Name ?? $"Animation {now.Motion}";
        new MotionViewer(engine.Ask, now, title, () => InspectionMeshes(true), Checked) { Owner = this }.ShowDialog();
    });

    void OnLayers(object sender, RoutedEventArgs e) => _ = Still("Gap between two pieces", async () =>
    {
        var temp = Directory.CreateTempSubdirectory("AetherFrame-Layers-");
        try
        {
            var now = MotionSample.Parse(await Ask("moment"));
            string title = Lists.Motions.FirstOrDefault(m => m.Id == now.Motion)?.Name ?? $"Animation {now.Motion}";
            var mesh = InspectionMeshes(true);
            var islands = mesh.Parts.Where(p => p.Region.Length == 0 && !mesh.Hidden.Contains(p.Id)).ToList();
            var frames = new List<LayerShot>();
            async Task Measure(string a, string b, int first, int last, Action<LayerDialog.Row> show, CancellationToken stop)
            {
                frames.Clear();
                var parts = LayerCheck.Select(islands, [a, b]);
                string path = Path.Combine(temp.FullName, "pose.bmp");
                for (int i = first; i <= last; ++i)
                {
                    stop.ThrowIfCancellationRequested();
                    await Ask(MotionSample.Seek(i, i == first));
                    await Ask("trace " + path);
                    var sample = MotionSample.Parse(await Ask("moment"));
                    sample.Verify(now.Motion, i);
                    var shot = LayerShot.Capture(path, mesh, parts, temp.FullName, $"layers-{i:D4}", title, sample);
                    frames.Add(shot);
                    show(new(i, shot.Gap.DistanceMm, shot.Gap.ContactPairs, Path.Combine(temp.FullName, shot.Picture), shot.Gap.Complete));
                }
            }

            void SaveFrames(string parent)
            {
                string folder = Path.Combine(parent, $"layers-{DateTime.Now:yyyyMMdd-HHmmss-fff}");
                Directory.CreateDirectory(folder);
                foreach (var entry in frames)
                    foreach (string file in new[] { entry.Picture, entry.Original })
                        File.Copy(Path.Combine(temp.FullName, file), Path.Combine(folder, file));
                LayerShot.Report(folder, frames);
            }

            try { new LayerDialog(islands, now, title, Measure, SaveFrames) { Owner = this }.ShowDialog(); }
            finally { Send(MotionSample.Seek(now.Frame, true)); }
        }
        finally { try { temp.Delete(true); } catch (IOException ex) { System.Diagnostics.Trace.WriteLine(ex.Message); } }
    });

    void OnOpenings(object sender, RoutedEventArgs e) => _ = Still("Around an opening", async () =>
    {
        if (Naked) throw new InvalidOperationException("There are no clothes to measure. Put an outfit on first.");
        string path = Path.Combine(Path.GetTempPath(), $"AetherFrame-{Guid.NewGuid():N}.bmp");
        try
        {
            var choice = InspectionMeshes(true);
            await Ask("trace " + path);
            new OpeningDialog(path, choice.Sources) { Owner = this }.ShowDialog();
        }
        finally
        {
            File.Delete(path);
            File.Delete(path + ".fit");
        }
    });

    void OnRegression(object sender, RoutedEventArgs e) => Compare(outfits.Where(o => o.Worn).MaxBy(o => o.Since));

    /// <summary>Measures two packages in the same poses and from the same sides, and shows where one is worse.</summary>
    /// <param name="outfit">The one that is asked about, if any.</param>
    async void Compare(Outfit? outfit)
    {
        if (!ready || !there || working || saving || returning != null || Looks.SelectedItem is not Appearance look) return;
        PauseSweep();
        Lock(true);
        try
        {
            async Task<string> Run(RegressionDialog.Request request, Action<string> progress, CancellationToken stop)
            {
                var suite = RegressionSuite.Parse(request.Plan);
                var character = (preview ?? look).Bytes.ToArray();
                var temp = Directory.CreateTempSubdirectory("AetherFrame-Compare-");
                try
                {
                    RegressionRun.Version Load(string side, string package, string[] options)
                    {
                        var outfit = Outfit.Import(package, Path.Combine(temp.FullName, side));
                        PictureOptions.Select([outfit], options);
                        return new([outfit], []);
                    }
                    var before = Load("before", request.Baseline, request.BeforeOptions);
                    var after = Load("after", request.Candidate, request.AfterOptions);
                    var restore = Clothes(Worn, look);
                    var camera = CameraPose.Read(await Ask("camera"));
                    await Ask("pause 1");
                    try
                    {
                        var now = MotionSample.Parse(await Ask("moment"));
                        try
                        {
                            return await RegressionRun.Run(suite, request.Repeat, request.Folder, before, after, character,
                                [], false, null, false, saved.Cameras, engine.Ask, progress, stop);
                        }
                        finally
                        {
                            foreach (string command in restore) Send(command);
                            Send(pose);
                            Send(Lists.Play(now.Motion));
                            Send(MotionSample.Seek(now.Frame, true));
                            await engine.Ask(camera.Command()).WaitAsync(TimeSpan.FromSeconds(30));
                        }
                    }
                    finally { Send(paused ? "pause 1" : "pause 0"); }
                }
                finally { temp.Delete(true); }
            }
            new RegressionDialog(RegressionSuite.Example, Run, outfit?.Source ?? "") { Owner = this }.ShowDialog();
        }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, "Before and after"); }
        finally { Lock(false); ShowCheck(); }
    }

    // ---- a smooth surface --------------------------------------------------------------------

    readonly System.Diagnostics.Stopwatch rotation = new();
    int degreesPerSecond = 30;
    bool advancing;

    void PauseSweep()
    {
        rotation.Reset();
        if (Sweep != null) Sweep.Content = "Go on";
    }

    /// <summary>Stripes all around her, and all she wears as a mirror: they bend where the surface does.</summary>
    async void OnStripes(object sender, RoutedEventArgs e)
    {
        if (!ready || !there || working || saving) return;
        if (SweepSpeed.Value == null)
        {
            SweepSpeed.Fill([new(10, "Slow"), new(30, "Medium"), new(60, "Fast")]);
            SweepSpeed.Value = degreesPerSecond;
            SweepSpeed.Picked += value => { degreesPerSecond = value; if (!rotation.IsRunning) Turning(); };
        }
        try
        {
            over.Ring("");
            shown = null;
            if (!await GoAway("Smooth surface", "Stripes")) return;
            Quietly(() => { display = Display.Mirror; Dress(); });
            ShowPaused(true);
            Send("pause 1");
            Turning();
        }
        catch (Exception ex) when (ex is IOException or TimeoutException or InvalidDataException) { MessageBox.Show(this, ex.Message, "Smooth surface"); }
    }

    void Turning() { rotation.Restart(); ShowCheck(); }

    void OnSweep(object sender, RoutedEventArgs e)
    {
        if (rotation.IsRunning) { PauseSweep(); ShowCheck(); } else Turning();
    }

    // Only one turn may be outstanding. Slow scenes should never build up a queue of rotations.
    async Task AdvanceSweep()
    {
        if (advancing || !rotation.IsRunning) return;
        double delta = rotation.Elapsed.TotalSeconds;
        rotation.Restart();
        advancing = true;
        try
        {
            Quietly(() => Turn.Value = (Turn.Value + degreesPerSecond * Math.Min(delta, .15)) % 360, turnPart);
            await engine.Ask(FormattableString.Invariant($"turn {Turn.Value * Math.PI / 180:R}")).WaitAsync(TimeSpan.FromSeconds(10));
        }
        catch (TimeoutException) { PauseSweep(); }
        finally { advancing = false; }
    }

}
