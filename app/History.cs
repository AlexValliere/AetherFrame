namespace AetherFrame;

/// <summary>How a part of the studio is at some moment. Two are the same when their keys are.</summary>
/// <param name="what">What it takes to have it like that again.</param>
public sealed class Kept(string key, object? what = null) : IEquatable<Kept>
{
    public string Key { get; } = key;
    public object? What { get; } = what;
    public bool Equals(Kept? other) => other?.Key == Key;
    public override bool Equals(object? other) => Equals(other as Kept);
    public override int GetHashCode() => Key.GetHashCode();
    public override string ToString() => Key;
}

/// <summary>What someone changed last, to take it back and to do it again, one change after the other. It has no time limit, and lasts until the studio closes.</summary>
public sealed class History
{
    /// <summary>More are forgotten, the oldest first.</summary>
    public const int Most = 100;
    static readonly TimeSpan Pull = TimeSpan.FromSeconds(.8);

    /// <param name="Says">What was done, as in "Undone: put on Evening Dress".</param>
    /// <param name="Before">Every part of the studio, before it and after it.</param>
    /// <param name="Slides">The slider that was moved. Nothing for a choice.</param>
    /// <param name="At">When it was done. A slider that is still held is <see cref="Held"/>.</param>
    /// <param name="Away">Whether a check showed something elsewhere then.</param>
    public sealed record Step(string Says, Kept[] Before, Kept[] After, string Slides, DateTime At, bool Away = false)
    {
        public int[] Changed => [.. Enumerable.Range(0, Before.Length).Where(i => !Before[i].Equals(After[i]))];
    }

    /// <summary>However long the hand rests, it is the same pull.</summary>
    public static readonly DateTime Held = DateTime.MaxValue;

    readonly List<Step> done = [], undone = [];
    public Step? Last => done.LastOrDefault();
    public Step? Next => undone.LastOrDefault();
    public int Count => done.Count;

    /// <summary>One pull of a slider is one change, however many places it went through.</summary>
    public void Add(Step step)
    {
        undone.Clear();
        if (step.Slides != "" && Last is { } last && last.Slides == step.Slides && last.Away == step.Away && (last.At == Held || step.At - last.At < Pull))
        {
            done.RemoveAt(done.Count - 1);
            // only what the slider moved. The program may have changed something else by itself meanwhile
            Kept[] before = [.. step.Before];
            foreach (int part in last.Changed) before[part] = last.Before[part];
            step = step with { Before = before };
            if (step.Changed.Length == 0) return;       // back where it was
        }
        done.Add(step);
        if (done.Count > Most) done.RemoveAt(0);
    }

    /// <summary>The mouse button was let go, and with it the slider.</summary>
    public void LetGo(DateTime now)
    {
        if (Last is { } last && last.At == Held) done[^1] = last with { At = letGo = now };
    }

    DateTime letGo;

    /// <summary>Whether that slider is held, or was until just now: the character editor gives its last value a moment later.</summary>
    public bool Holds(string slider, DateTime now) =>
        Last is { } last && last.Slides == slider && (last.At == Held || last.At == letGo && now - letGo < TimeSpan.FromSeconds(.2));

    /// <summary>
    /// What a check changes for a while is as it was before once the check is over. So what someone did to these parts meanwhile
    /// is gone too, and nobody can take it back any more. Returns whether that was all there was to a change.
    /// </summary>
    public bool Forget(int[] parts)
    {
        int before = done.Count + undone.Count;
        foreach (var steps in new[] { done, undone })
            for (int i = steps.Count - 1; i >= 0; i--)
            {
                if (!steps[i].Away) continue;
                Kept[] after = [.. steps[i].After];
                foreach (int part in parts) after[part] = steps[i].Before[part];
                steps[i] = steps[i] with { After = after, Slides = "", Away = false };
                if (steps[i].Changed.Length == 0) steps.RemoveAt(i);
            }
        return done.Count + undone.Count < before;
    }

    /// <summary>The last change is taken back, or the last one that was taken back is done again.</summary>
    public void Move(bool again)
    {
        var (from, to) = again ? (undone, done) : (done, undone);
        if (from.Count == 0) return;
        // what a slider does next is another change
        to.Add(from[^1] with { Slides = "" });
        from.RemoveAt(from.Count - 1);
        if (Last is { Slides: not "" } last) done[^1] = last with { Slides = "" };
    }
}
