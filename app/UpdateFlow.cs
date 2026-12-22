using System.IO;

namespace AetherFrame;

/// <summary>
/// An update as its user meets it, from the first look to the restart. The line at the bottom left and its panel show what this says.
/// The studio never closes by itself while someone works in it: only when they wait for it, or ask for it.
/// </summary>
public sealed class UpdateFlow(Updates updates)
{
    public enum Step { Looking, Newest, Unknown, Found, Loading, Trying, Ready, Restarting, Failed }

    public Step Now { get; private set; }
    public Release? Release { get; private set; }
    public Trouble? Trouble { get; private set; }
    /// <summary>What the download has in bytes, and how much of it is here, from 0 to 1.</summary>
    public long Bytes { get; private set; }
    public double Done { get; private set; }
    /// <summary>How many files are gone. An update of the version in use brings them back.</summary>
    public int Missing { get; private set; }
    public bool LeftOut { get; private set; }
    /// <summary>A picture run uses AetherFrame, so nothing can be replaced now.</summary>
    public bool Busy { get; private set; }
    /// <summary>It was cancelled, and what it does at the moment has to end first.</summary>
    public bool Stopping => loading?.IsCancellationRequested == true;
    /// <summary>It restarts into the version before this one.</summary>
    public bool GoingBack { get; private set; }

    public Version Current => updates.Current;
    public bool Repairs => Release != null && updates.Repairs(Release);
    public string[] News => Release == null || Repairs ? [] : Release.Since(Current);

    public event Action? Changed;
    /// <summary>Whether the user waits for the update, with its panel open.</summary>
    public Func<bool> Awaited { get; set; } = () => false;
    /// <summary>Saves what she looks like, for the version that opens next.</summary>
    public Func<Task> Leaving { get; set; } = () => Task.CompletedTask;
    /// <summary>Closes the studio. The next version waits for that.</summary>
    public Action Leave { get; set; } = () => { };
    /// <summary>How often to look whether a picture run is still going on.</summary>
    public TimeSpan Pause { get; init; } = TimeSpan.FromSeconds(2);

    string? stage;                  // where the version is that is ready
    bool asked;                     // for the restart, which waits for a picture run
    int waits;                      // the last one counts. An earlier one gives up
    CancellationTokenSource? loading;

    void Show(Step step) { Now = step; Changed?.Invoke(); }

    /// <summary>When the studio opens.</summary>
    public async Task Begin()
    {
        if (await Task.Run(updates.Kept) is not { } kept) { await Look(); return; }
        stage = kept.Stage;
        await Found(kept.Release);
        if (Now == Step.Looking) Wait();
    }

    public async Task Look()
    {
        if (Now is not (Step.Looking or Step.Newest or Step.Unknown)) return;
        Show(Step.Looking);
        try
        {
            var release = await updates.Check();
            if (Now != Step.Looking) return;        // they went back to the earlier version meanwhile
            if (release == null) { Show(Step.Newest); return; }
            await Found(release);
            if (Now == Step.Looking) Show(Step.Found);
        }
        catch (Exception) { if (Now == Step.Looking) Show(Step.Unknown); }       // offline, or nothing usable there: the studio works without
    }

    async Task Found(Release release)
    {
        (Bytes, Missing, LeftOut) = await Task.Run(() => (updates.Bytes(release), updates.Missing(release), updates.LeftOut(release)));
        Release = release;
    }

    /// <summary>Downloads the version and tries it out. Also what Try again does.</summary>
    public async Task Update()
    {
        if (Now is not (Step.Found or Step.Failed)) return;
        if (stage != null && Directory.Exists(stage)) { await Restart(); return; }
        using var stop = loading = new();
        (Done, Trouble, stage) = (0, null, null);
        Show(Step.Loading);
        try
        {
            if (await updates.Check(stop.Token) is { } latest) await Found(latest);       // a later one may have replaced it since the studio opened
            stage = await updates.Prepare(Release!, new Progress<double>(done =>
            {
                if (loading != stop || stop.IsCancellationRequested) return;
                Done = done;
                Show(done < 1 ? Step.Loading : Step.Trying);
            }), stop.Token);
        }
        catch (Exception e)
        {
            loading = null;
            if (stop.IsCancellationRequested) { if (Now != Step.Restarting) Show(Step.Found); return; }
            Trouble = Trouble.Of(e);
            Show(Step.Failed);
            return;
        }
        loading = null;
        asked = Awaited();
        Wait();
    }

    public void Cancel()
    {
        if (Now is not (Step.Loading or Step.Trying) || loading == null || Stopping) return;
        loading.Cancel();
        Changed?.Invoke();
    }

    /// <summary>The version is ready. Goes on when the user waits for it, and sees whether pictures are being taken meanwhile.</summary>
    async void Wait()
    {
        int mine = ++waits;
        Show(Step.Ready);
        for (string? ready = stage; mine == waits && Now == Step.Ready && stage == ready; await Task.Delay(Pause))
        {
            bool busy = await InUse();
            if (mine != waits || Now != Step.Ready || stage != ready) return;
            if (busy != Busy)
            {
                Busy = busy;
                if (busy && Awaited()) asked = true;        // the open panel says that it goes on
                Show(Step.Ready);
            }
            if (busy || !asked) continue;
            if (Awaited()) await Restart();     // and looks again if pictures have begun in the meantime
            else asked = false;                 // they went on working. The line says that it is ready
        }
    }

    /// <summary>Goes on when the pictures are done, for as long as the user waits.</summary>
    public void Await() => asked = true;

    public async Task Restart()
    {
        if (stage == null || Now is not (Step.Ready or Step.Failed)) return;
        if (await InUse())
        {
            (Busy, asked) = (true, true);
            if (Now == Step.Ready) Changed?.Invoke(); else Wait();
            return;
        }
        if (Now is not (Step.Ready or Step.Failed)) return;
        Trouble = await Go(() => updates.Checked(stage, Release!));
        if (Trouble != null) Show(Step.Failed);
    }

    async Task<bool> InUse()
    {
        try { return await Task.Run(() => updates.InUse()); }
        catch (Exception) { return false; }     // the next version waits by itself, if it has to
    }

    /// <summary>The version before this one takes its place again. Says what went wrong, if it can't.</summary>
    public async Task<Trouble?> GoBack()
    {
        if (Now is Step.Restarting) return null;
        loading?.Cancel();
        var (before, earlier) = (Now switch { Step.Loading or Step.Trying => Step.Found, Step.Looking => Step.Unknown, var now => now }, Trouble);
        GoingBack = true;
        var trouble = await Go(updates.Return);
        if (trouble == null) return null;
        (GoingBack, Trouble) = (false, earlier);
        if (before == Step.Ready) Wait(); else Show(before);
        return trouble;
    }

    async Task<Trouble?> Go(Func<string> next)
    {
        Trouble = null;
        Show(Step.Restarting);
        try
        {
            await Leaving();
            await updates.HandOver(await Task.Run(next));
        }
        catch (Exception e) { return Trouble.Of(e); }
        Leave();
        return null;
    }

    /// <summary>Throws away what was downloaded.</summary>
    public async Task Discard()
    {
        if (stage == null || Now is not (Step.Ready or Step.Failed)) return;
        string gone = stage;
        (stage, asked, Busy) = (null, false, false);
        Show(Step.Found);
        await Task.Run(() => updates.Drop(gone));
    }

    /// <summary>Nothing more of this version, here or from picture runs, until the one after it.</summary>
    public void Skip()
    {
        if (Release == null || Repairs) return;
        updates.Skip(Release);
        LeftOut = true;
        Changed?.Invoke();
    }
}
