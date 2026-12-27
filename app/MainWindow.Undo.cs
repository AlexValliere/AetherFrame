using System.Text.Json;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;

namespace AetherFrame;

/// <summary>
/// Ctrl+Z and Ctrl+Y. After everything that someone does, the studio compares how its parts are with how they were. So no button
/// has to say that it changed something, and what the program changes by itself, such as for a check, is no change of theirs.
/// </summary>
public partial class MainWindow
{
    /// <summary>Something that can be changed.</summary>
    /// <param name="Put">Makes it as it was: from how it is, to how it was.</param>
    /// <param name="Says">What was done. Nothing where another part says it better.</param>
    /// <param name="Slides">Whether a slider may have done it.</param>
    /// <param name="Dresses">The engine then has to dress the character anew.</param>
    /// <param name="Lent">A check changes it too, for as long as it shows something.</param>
    sealed record Part(Func<Kept> Take, Action<Kept, Kept> Put, Func<Kept, Kept, string> Says, Func<Kept, Kept, bool>? Slides = null, bool Dresses = false, bool Lent = false);

    sealed record WornOutfit(string Name, Outfit Outfit, string Folder, bool Worn, DateTime Since, bool Earlier, string Choices);
    sealed record Person(Appearance Look, Appearance? Edited, string Name, int Voice);

    /// <summary>What says most about a change comes first. They are put back the other way around.</summary>
    Part[] parts = [];
    int placePart, personPart, turnPart;
    int[] lent = [];
    readonly History history = new();
    Kept[]? last;               // how all of them were after the last change
    Kept[]? own;                // how they were when a check began that shows something elsewhere
    int sky;                    // the weather that is chosen, by its number. 0 is the first one of the place
    readonly List<(Outfit Old, Outfit New)> rebuilt = [];       // outfits whose package was rebuilt since the start

    void StartHistory()
    {
        Part Simple<T>(Func<T> get, Action<T> set, Func<T, string> says, Func<T, bool>? slides = null, bool dresses = false, bool lent = false) where T : notnull =>
            new(() => { var now = get(); return new(FormattableString.Invariant($"{now}"), now); }, (_, to) => set((T)to.What!), (_, to) => says((T)to.What!), slides == null ? null : (_, to) => slides((T)to.What!), dresses, lent);

        var place = new Part(() => new($"{home}|{sky}", (home, sky)), (from, to) => PutPlace(Where(from), Where(to)),
            (from, to) => Where(from).Place.Name != Where(to).Place.Name ? $"went to {Where(to).Place.Name}" : Where(from).Place != Where(to).Place ? $"time of day {Where(to).Place.Time}" : Where(to).Sky == 0 ? "changed the weather" : $"weather {Lists.WeatherOf(Where(to).Sky).Name}");
        var person = new Part(TakePerson, (_, to) => PutPerson((Person)to.What!), SaysPerson, (from, to) => (Person)to.What! is { Edited: { } edited } now && now.Look == edited && SameShape((Person)from.What!, now), true);
        var turn = Simple(() => Turn.Value, value => Turn.Value = value, _ => "turned the light", _ => true, lent: true);
        parts =
        [
            new(TakeDesigns, (_, to) => PutDesigns((Design[])to.What!), SaysDesigns),
            new(() => new($"{saved.DesignName}|{worn}", (saved.DesignName, worn)), (_, to) => PutDesignName(((string, string))to.What!), (from, to) => Named(to) == Named(from) || Named(to) == "" ? "" : $"put on the look {Named(to)}"),
            // Those whose files are gone, with the options that they had. A list that has one again forgets it here, so it comes after them
            new(() => saved.Outfits.Where(o => o.Missing).ToArray() is var missing ? new(string.Join('|', missing.Select(o => o.Name)), missing) : null!, (_, to) => saved.Outfits.AddRange(((Outfit[])to.What!).Except(saved.Outfits)), (_, _) => ""),
            new(TakeOutfits, (from, to) => PutOutfits((WornOutfit[])from.What!, (WornOutfit[])to.What!), (from, to) => SaysOutfits((WornOutfit[])from.What!, (WornOutfit[])to.What!), Dresses: true),
            new(TakeGear, (_, to) => PutGear(((bool, string))to.What!), SaysGear, Dresses: true),
            person,
            new(() => new(preview?.Name ?? "", preview), (_, to) => PutBody((Appearance?)to.What), (_, to) => to.What is Appearance body ? $"tried the body {body.Name}" : "went back to the character's own body", Dresses: true),
            new(() => new(string.Join('|', meshView?.Hidden.Order() ?? Enumerable.Empty<string>()), meshView?.Copy()), (_, to) => meshView = to.Key == "" ? null : ((MeshVisibility)to.What!).Copy(), (_, to) => to.Key == "" ? "showed all parts" : "changed the hidden parts", Dresses: true),
            Simple(() => (int)saved.Skin, value => { saved.Skin = (Skin)value; Skins.Value = value; SendSkin(); }, value => $"skin {Skins.LabelOf(value)}"),
            Simple(() => (int)saved.Hair, value => { saved.Hair = (Hair)value; Hairs.Value = value; SendExtras(); }, value => $"hair {Hairs.LabelOf(value)}"),
            place,
            Simple(() => pose, line => { SetPose(line); editor?.ShowPose(line); }, line => Array.Find(Poses.All, p => Pose.Command(p.Turns) == line) is { } known ? $"pose {PoseName(known)}" : "turned a joint", line => !Poses.All.Any(p => Pose.Command(p.Turns) == line), lent: true),
            Simple(() => wet, line => { SetWet(line); editor?.ShowWet(line); }, line => Array.Find(Wetness.All, w => w.Command == line) is { } known ? $"wet {known.Name}" : "changed how wet", line => !Wetness.All.Any(w => w.Command == line)),
            Simple(() => Hour.Value, value => Hour.Value = value, _ => $"time of day {HourLabel.Text}", _ => true),
            turn,
            Simple(() => saved.Light, on => { saved.Light = on; Light.Value = on ? 1 : 0; SendExtras(); }, on => on ? "ray-traced light" : "light as in the game"),
            Simple(() => (saved.Rays, saved.PlaceShadows, saved.GroundShadows, saved.SharpShadows), PutExtras, _ => "changed shadows and reflections"),
            Simple(() => saved.Lens, on => { ThroughLens.IsChecked = saved.Lens = on; SendExtras(); }, on => on ? "seen through a camera's lens" : "seen without a lens"),
            Simple(() => (int)display, value => display = (Display)value, value => $"showed the character in {DisplayName((Display)value)}", dresses: true, lent: true),
            Simple(() => (Motions.SelectedItem as Motion)?.Id ?? 0, Play, id => $"played {Lists.Motions.FirstOrDefault(m => m.Id == id)?.Name}", lent: true),
            Simple(() => speed, value => Speed.SelectedItem = Speeds.MinBy(s => Math.Abs(s.Rate - value)), value => $"speed {Speeds.MinBy(s => Math.Abs(s.Rate - value))}"),
            new(() => new(string.Join('|', saved.Cameras.OrderBy(c => c.Key).Select(c => $"{c.Key}={c.Value.Command()}")), new Dictionary<string, CameraPose>(saved.Cameras)), (_, to) => saved.Cameras = new((Dictionary<string, CameraPose>)to.What!), (_, _) => "changed My views"),
        ];
        (placePart, personPart, turnPart) = (Array.IndexOf(parts, place), Array.IndexOf(parts, person), Array.IndexOf(parts, turn));
        lent = [.. Enumerable.Range(0, parts.Length).Where(i => parts[i].Lent)];
        last = Now();
    }

    // ---- hearing of changes ---------------------------------------------------------------

    int quiet;                  // the program is at it itself, or something isn't finished yet
    bool tracking;

    /// <summary>Something may have changed. Whatever belongs to it is done before anyone looks.</summary>
    void Track()
    {
        if (tracking || last == null) return;
        tracking = true;
        Dispatcher.BeginInvoke(DispatcherPriority.Background, Note);
    }

    Kept[] Now() => [.. parts.Select((part, i) => part.Take() is var now && last?[i] is { } before && before.Equals(now) ? before : now)];

    /// <summary>Keeps what someone changed since the last time.</summary>
    void Note()
    {
        tracking = false;
        if (last == null || working || quiet > 0) return;
        var before = last;
        last = Now();
        var step = new History.Step("", before, last, "", Mouse.LeftButton == MouseButtonState.Pressed ? History.Held : DateTime.UtcNow, away != null);
        if (step.Changed is not { Length: > 0 } changed) return;
        string says = changed.Select(i => parts[i].Says(before[i], last[i])).FirstOrDefault(s => s != "") ?? "the last change";
        history.Add(step with { Says = says, Slides = changed is [var one] && Slid(one) ? $"{one}" : "" });
        if (over.Offers) over.Notice(null);     // it was about the change before

        // a pull goes on when it comes by a value that has a name of its own
        bool Slid(int part) => parts[part].Slides is { } may && (may(before[part], last[part]) || history.Holds($"{part}", DateTime.UtcNow));
    }

    /// <summary>For what the program does by itself: nobody has to take that back.</summary>
    /// <param name="only">The one part that it can change, where it happens often.</param>
    void Quietly(Action act, int only = -1)
    {
        if (tracking) Note();
        quiet++;
        try { act(); }
        finally
        {
            // inside something larger, it belongs to that
            if (--quiet == 0 && last != null && !working)
            {
                if (only < 0) last = Now();
                else (last = [.. last])[only] = parts[only].Take();     // the last change keeps the one it has
            }
        }
    }

    /// <summary>What someone changed about the parts that the check had borrowed is gone with it, or belongs to what ended it.</summary>
    /// <param name="asBefore">These parts are as they were before it.</param>
    void CheckIsOver(bool asBefore)
    {
        if (own == null) return;
        if (history.Forget(lent) && over.Offers) over.Notice(null);
        if (!asBefore && last != null)
        {
            last = [.. last];
            foreach (int i in lent) last[i] = own[i];
            Track();
        }
        own = null;
    }

    // ---- taking back and doing again ---------------------------------------------------------

    bool undoing;
    int waiting;                // how often the keys were pressed meanwhile. Below 0 is again

    async void Undo(bool again = false)
    {
        if (undoing) { waiting += again ? -1 : 1; return; }
        if (last == null || working || Mouse.LeftButton == MouseButtonState.Pressed) { waiting = 0; return; }
        undoing = true;
        try { await UndoOne(again); }
        finally { undoing = false; }
        if (waiting == 0) return;
        again = waiting < 0;
        waiting += again ? 1 : -1;
        Undo(again);
    }

    async Task UndoOne(bool again)
    {
        editor?.Finish();
        Note();
        while (saving) await Task.Delay(50);        // the picture is still of how it was
        Note();
        while (!working && (again ? history.Next : history.Last) is { } step)
        {
            var (from, to) = again ? (step.Before, step.After) : (step.After, step.Before);
            int[] changed = step.Changed;
            // The check has borrowed that part, and would bring it back as it was. So the way back from the check comes first
            if (away != null && !step.Away && changed.Any(i => parts[i].Lent || i == placePart && Where(from[i]).Place.Name == Where(to[i]).Place.Name))
            {
                await ComeBack();
                if (working || away != null || (again ? history.Next : history.Last) != step) return;       // someone went on meanwhile
            }
            // Another place ends the check, and what it borrowed is given back
            var back = away != null && !step.Away && changed.Contains(placePart) ? own : null;
            history.Move(again);
            if (changed.All(i => parts[i].Take().Key == Newest(to[i].Key))) continue;       // it is so already
            Put(changed, from, to, back);
            over.Notice($"{(again ? "Done again" : "Undone")}: {step.Says}", again ? "Undo" : "Redo", () => Undo(!again), 5);
            return;
        }
        if (!working) over.Notice(again ? "There is nothing to do again" : "There is nothing left to undo", seconds: 3);
    }

    /// <param name="back">How the parts were that a check has borrowed, if it is over with this.</param>
    void Put(int[] changed, Kept[] from, Kept[] to, Kept[]? back) => Quietly(() =>
    {
        var shows = display;
        bool recolour = changed.Contains(personPart) && preview == null && SameShape((Person)from[personPart].What!, (Person)to[personPart].What!);
        Chooser.IsOpen = false;     // it is about a piece that may not be there any more
        dressing = true;
        try
        {
            if (back != null) foreach (int i in lent) parts[i].Put(parts[i].Take(), back[i]);
            foreach (int i in changed.Reverse()) parts[i].Put(from[i], to[i]);
        }
        finally { dressing = false; }
        over.Ring("");
        if (display != shows || changed.Any(i => parts[i].Dresses && !(i == personPart && recolour))) { Dress(); return; }
        if (recolour) Send("look " + Convert.ToHexString(((Appearance)Looks.SelectedItem).Bytes));
        dressed = Outfitted();
        ShowWardrobe();
        ShowState();
        Save();
    });

    /// <summary>The same clan, face, haircut and tail: the engine has all it needs then.</summary>
    static bool SameShape(Person one, Person other) => new[] { 4, 5, 6, 22 }.All(i => one.Look.Bytes[i] == other.Look.Bytes[i]);

    // ---- the parts ---------------------------------------------------------------------------

    // The saved looks are never changed, only replaced
    Kept TakeDesigns() => new(string.Join('|', saved.Designs.Select(d => $"{d.Name}/{System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(d)}")), saved.Designs.ToArray());

    void PutDesigns(Design[] all)
    {
        saved.Designs.Clear();
        foreach (var design in all) { saved.Designs.Add(design); LookOf(design); }
    }

    static string SaysDesigns(Kept from, Kept to)
    {
        Design[] before = (Design[])from.What!, after = (Design[])to.What!;
        if (before.FirstOrDefault(d => !after.Any(x => x.Name == d.Name)) is { } gone)
            return after.FirstOrDefault(d => !before.Any(x => x.Name == d.Name)) is { } other ? $"renamed the look {gone.Name} to {other.Name}" : $"deleted the look {gone.Name}";
        return $"saved the look {after.FirstOrDefault(d => !before.Contains(d))?.Name}";
    }

    static string Named(Kept look) => (((string Name, string Worn))look.What!).Name;

    void PutDesignName((string Name, string Worn) look)
    {
        saved.DesignName = look.Name;
        worn = look.Worn == Outfitted() ? look.Worn : Newest(look.Worn);        // the previous version of an outfit may be on
    }

    /// <summary>With the folders that the outfits have by now.</summary>
    string Newest(string text) => rebuilt.Aggregate(text, (all, r) => all.Replace(r.Old.FolderName, r.New.FolderName));

    Kept TakeOutfits()
    {
        WornOutfit[] all = [.. outfits.Select(o => new WornOutfit(o.Name, o, o.FolderName, o.Worn, o.Worn ? o.Since : default, o.Earlier, o.Chosen))];
        return new(string.Join('\n', all.Select(o => $"{o.Name}|{o.Folder}|{o.Worn}|{o.Since.Ticks}|{o.Earlier}|{o.Choices}")), all);
    }

    /// <summary>Only those that differ. One whose package was rebuilt meanwhile stays the newest.</summary>
    void PutOutfits(WornOutfit[] from, WornOutfit[] to)
    {
        foreach (var gone in from.Where(o => !to.Any(x => x.Name == o.Name)))
            if (outfits.FirstOrDefault(o => o.Name == gone.Name) is { } listed) TakeOut(listed);
        for (int i = 0; i < to.Length; i++)
        {
            var next = to[i];
            var before = Array.Find(from, o => o.Name == next.Name);
            if (next == before) continue;
            var outfit = outfits.FirstOrDefault(o => o.Name == next.Name);
            var newest = rebuilt.Aggregate(next.Outfit, (now, r) => r.Old == now ? r.New : now);
            if (outfit == null) outfits.Insert(Math.Min(i, outfits.Count), outfit = newest);
            else if (before != null && before.Folder != next.Folder && outfit != newest)
            {
                saved.Replace(outfit, newest);
                outfits[outfits.IndexOf(outfit)] = newest;
                outfit = newest;
            }
            saved.Discarded.RemoveAll(name => name == outfit.FolderName);       // its files are only deleted at the next start
            if (outfit.Chosen != next.Choices) outfit.Choose(next.Choices);
            outfit.Worn = next.Worn;
            if (next.Worn) outfit.Since = next.Since;
            if (outfit.Earlier != next.Earlier) outfit.Earlier = next.Earlier;
        }
    }

    static string SaysOutfits(WornOutfit[] from, WornOutfit[] to)
    {
        static string Say(string what, WornOutfit[] some) => some.Length == 1 ? $"{what} {some[0].Name}" : $"{what} {some.Length} outfits";
        WornOutfit? Was(WornOutfit o) => Array.Find(from, x => x.Name == o.Name);
        WornOutfit[] added = [.. to.Where(o => Was(o) == null)], gone = [.. from.Where(o => !to.Any(x => x.Name == o.Name))], both = [.. to.Where(o => Was(o) != null)],
            on = [.. both.Where(o => o.Worn && !Was(o)!.Worn)], off = [.. both.Where(o => !o.Worn && Was(o)!.Worn)];
        if (added.Length > 0) return Say("added", added);
        if (gone.Length > 0) return Say("removed", gone);
        if (both.FirstOrDefault(o => o.Folder != Was(o)!.Folder) is { } other) return $"added another version of {other.Name}";
        if (on.Length > 0) return Say("put on", on);
        if (off.Length > 0) return Say("took off", off);
        if (both.FirstOrDefault(o => o.Choices != Was(o)!.Choices) is { } chosen)
            return Outfit.SameDyes(chosen.Choices, Was(chosen)!.Choices) ? $"changed the options of {chosen.Name}" : $"dyed {chosen.Name}";
        return both.FirstOrDefault(o => o.Earlier != Was(o)!.Earlier) is { } looked ? $"changed the version of {looked.Name}" : "changed the clothes";
    }

    Kept TakeGear()
    {
        string pieces = JsonSerializer.Serialize(saved.Gear);
        return new($"{GearWorn.IsChecked}|{pieces}", (GearWorn.IsChecked == true, pieces));
    }

    void PutGear((bool On, string Pieces) gear)
    {
        Slots.ItemsSource = saved.Gear = JsonSerializer.Deserialize<List<Slot>>(gear.Pieces)!;
        GearWorn.IsChecked = gear.On;
    }

    static string SaysGear(Kept from, Kept to)
    {
        var ((was, before), (on, after)) = (((bool, string))from.What!, ((bool, string))to.What!);
        if (before != after)
            foreach (var (old, now) in JsonSerializer.Deserialize<List<Slot>>(before)!.Zip(JsonSerializer.Deserialize<List<Slot>>(after)!))
            {
                if (old.Item != now.Item) return now.Item > 0 ? $"put on {now.Gear.Name}" : $"took off {old.Gear.Name}";
                if (old.First != now.First || old.Second != now.Second) return $"dyed {now.Gear.Name}";
            }
        return on ? "put on the game gear" : "took off the game gear";
    }

    void PutBody(Appearance? body)
    {
        SetPreview(body);
        if (near == 0 && marked != null) ShowSide(side, 0);
    }

    Kept TakePerson()
    {
        static string Tell(Appearance? look) => look == null ? "" : $"{look.Name}/{Convert.ToHexString(look.Bytes)}/{look.Voice}";
        var now = new Person(Looks.SelectedItem as Appearance ?? Appearance.Default, edited, saved.EditedName, saved.EditedVoice);
        return new($"{Tell(now.Look)}|{Tell(now.Edited)}", now);
    }

    void PutPerson(Person person)
    {
        var body = preview;
        Choose(person.Look, person.Edited, person.Name, person.Voice);
        if (preview != body) SetPreview(body);      // another character takes that away
        editor?.ShowLook(person.Look.Bytes, person.Look == person.Edited ? person.Name : person.Look.Name, person.Look.Voice);
    }

    static string SaysPerson(Kept from, Kept to)
    {
        var now = (Person)to.What!;
        return now.Look == now.Edited || ((Person)from.What!).Look.Name == now.Look.Name ? "changed the character" : $"chose {now.Look.Name}";
    }

    static (Scene Place, int Sky) Where(Kept place) => ((Scene, int))place.What!;

    void PutPlace((Scene Place, int Sky) from, (Scene Place, int Sky) to)
    {
        if (from.Place.Name != to.Place.Name) { ChoosePlace(to.Place, to.Sky); return; }
        if (from.Place != to.Place) { ChooseTime(to.Place, to.Sky); return; }
        sky = to.Sky;
        if (!ready || arrived != going) return;     // it isn't there yet, and takes the weather then
        Weathers.SelectedIndex = Math.Max(0, Weathers.Items.Cast<Weather>().ToList().FindIndex(w => w.Id == sky));
        if (Weathers.SelectedItem is Weather weather) sky = weather.Id;
    }

    void PutExtras((bool Rays, bool Place, bool Ground, bool Sharp) on)
    {
        (saved.Rays, saved.PlaceShadows, saved.GroundShadows, saved.SharpShadows) = on;
        (Rays.IsChecked, PlaceShadows.IsChecked, GroundShadows.IsChecked, SharpShadows.IsChecked) = on;
        SendExtras();
    }
}
