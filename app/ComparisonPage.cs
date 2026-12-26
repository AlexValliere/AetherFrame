using System.Globalization;
using System.IO;
using System.Net;
using System.Text;

namespace AetherFrame;

/// <summary>A ranked list with native-size crop pairs, readable directly from disk.</summary>
internal static class ComparisonPage
{
    /// <param name="notes">What was paired by options, and what was left out.</param>
    public static void Write(string folder, string current, string[] earlier, IReadOnlyList<PictureComparison.Pair> pairs,
        IReadOnlyList<PictureFindings.Finding> findings, string[] notes)
    {
        int changed = pairs.Count(p => p.Status == "Changed"), equal = pairs.Count(p => p.Status == "Equal"), slight = pairs.Count(p => p.Status == PictureComparison.Slight);
        int skipped = pairs.Count - changed - slight - equal;
        int differ = findings.Count(f => f.Status == PictureFindings.Changed), partly = findings.Count(f => f.Status == PictureFindings.Partly);
        int unknown = findings.Count(f => f.Status is not (PictureFindings.Changed or PictureFindings.Partly or PictureFindings.Near or PictureFindings.Equal));
        var page = new StringBuilder(Header);
        page.Append($"<p><b>Current</b> {Html(current)}</p>");
        for (int i = 0; i < earlier.Length; i++)
            page.Append($"<p><b>Earlier {i + 1}</b> {Html(earlier[i])}</p>");
        page.Append($"""
            <nav aria-label="Results">
              <a href="#changed">{changed} changed</a>{(slight > 0 ? $"<a href=\"#slight\">{slight} slightly different</a>" : "")}<a href="#equal">{equal} equal</a>
              <a href="#problems">{skipped} skipped</a>{(findings.Count > 0 ? $"<a href=\"#findings\">{differ} of {findings.Count} findings differ{(partly > 0 ? $", {partly} partly compared" : "")}{(unknown > 0 ? $", {unknown} not compared" : "")}</a>" : "")}
            </nav>
            {string.Concat(notes.Select(n => $"<p>{Html(n.Trim())}</p>"))}
            <p>A pixel counts when any red, green or blue value changes by more than {PictureComparison.Threshold} out of 255.
               The ranking shows changed pixels per thousand pixels in the full picture. Equal means no counted change.
               For subtler shifts, we also show the percentage of compared pixels that differ by more than {PictureComparison.ToneThreshold} levels.
               Over {PictureComparison.SlightPercent.ToString(CultureInfo.InvariantCulture)}% without a counted change reads slightly different.</p>
            <details class="guide"><summary>How masks affect the results</summary>
              <p>With both masks, hair and tail on either side and shared background such as leaves are ignored.
                 Geometry masks follow the surfaces before texture transparency. Check the originals for cutouts.</p>
              <p>With one mask, hair and tail on that side are ignored. Changes on the character rank first, and those in the background are counted apart,
                 because a lamp that swings there looks like a piece that is gone.
                 With no masks, the whole picture counts. Motion on an unmasked side can look like a change.</p>
            </details>
            """);
        if (pairs.Any(p => p.Heatmap is { Failed: true }))
            page.Append("<p><b>Some pictures of checks could not be read.</b> See the affected originals below.</p>");
        if (pairs.Any(p => p.ComparedPixels > 0 && p.Mask != "Both"))
            page.Append("<p><b>Check for motion.</b> Some pictures lack a mask. Moving hair, tails or leaves can affect their counts.</p>");
        page.Append($"<h2 id=\"changed\">Changed · {changed}</h2>");
        if (changed > 0) page.Append("<p>Expand a row to compare details. Coordinates start at (0, 0) in the top left of each original.</p>");
        int rank = 0;
        foreach (var pair in pairs.Where(p => p.Status == "Changed"))
        {
            rank++;
            page.Append($"<details{(rank == 1 ? " open" : "")}><summary><strong>{rank}. {Html(pair.Picture)}</strong> · Earlier {pair.Baseline + 1}");
            if (pair.ChangedOnCharacter is { } on) page.Append(CultureInfo.InvariantCulture, $" <em>{on:N0} px on the character · {pair.ChangedInBackground:N0} px in the background</em>");
            else page.Append(CultureInfo.InvariantCulture, $" <em>{pair.ChangedPixels:N0} px · {Share(pair)}‰</em>");
            if (pair.Crops.FirstOrDefault() is { } first) page.Append($" near ({first.X}, {first.Y})");
            if (pair.UncroppedPixels > 0) page.Append(CultureInfo.InvariantCulture, $" · <em>{pair.UncroppedPixels:N0} changed px outside crops</em>");
            page.Append($" · {Html(pair.Tone)} over {PictureComparison.ToneThreshold}");
            if (pair.Heatmap is { Failed: true } heat) page.Append($" · <em>Picture of the check · {Html(heat.Status)}</em>");
            page.Append("</summary>");
            Originals(pair);
            page.Append("<div class=\"crops\">");
            foreach (var crop in pair.Crops)
            {
                string url = Link(folder, crop.File);
                page.Append($"""
                    <figure>
                      <div><b>Earlier {pair.Baseline + 1}</b><b>Current</b></div>
                      <a href="{url}" target="_blank" rel="noopener">
                        <img loading="lazy" width="{2 * crop.Width}" height="{crop.Height}" src="{url}"
                             alt="Earlier and current views of {Html(pair.Picture)} near ({crop.X}, {crop.Y})">
                      </a>
                      <figcaption>Change near ({crop.X}, {crop.Y}) · {crop.Width} × {crop.Height} from ({crop.Left}, {crop.Top})</figcaption>
                    </figure>
                    """);
            }
            page.Append("</div></details>");
        }
        if (slight > 0)
        {
            page.Append($"<h2 id=\"slight\">{PictureComparison.Slight} · {slight}</h2><p>No pixel changed enough to count, but many moved a little. Look for a new tone or light.</p>");
            Quiet(PictureComparison.Slight);
        }
        page.Append($"<h2 id=\"equal\">Equal · {equal}</h2>");
        Quiet("Equal");
        page.Append($"<h2 id=\"problems\">Could not compare · {skipped}</h2>");
        foreach (var pair in pairs.Where(p => p.Status is not ("Changed" or PictureComparison.Slight or "Equal")))
        {
            page.Append($"<article><strong>{Html(pair.Picture)}</strong> · <em>{Html(pair.Status)}</em> · Earlier {pair.Baseline + 1}");
            Originals(pair);
            page.Append("</article>");
        }
        if (findings.Count > 0)
        {
            page.Append($"<h2 id=\"findings\">Findings of the checks · {findings.Count}</h2><p>These come from the numbers that each check saved beside its picture.</p>{string.Concat(PictureFindings.Usual(findings.Select(f => f.Check)).Select(l => $"<p>{Html(l)}</p>"))}");
            foreach (var finding in findings)
            {
                page.Append($"<article><strong>{Html(finding.Picture)}</strong> · {(finding.Status == PictureFindings.Changed ? "<em>Changed</em>" : Html(finding.Status))} · Earlier {finding.Baseline + 1}");
                if (finding.Text != "") page.Append($"<p>{Html(finding.Text.Replace("->", "→"))}</p>");
                if (!string.IsNullOrEmpty(finding.Detail)) page.Append($"<p>{Html(finding.Detail)}</p>");
                if (finding.Faults.Where(f => f.Counts || f.Note != null).ToArray() is { Length: > 0 } faults) page.Append($"<ul>{string.Concat(faults.Take(12).Select(f => $"<li>{Html(f.ToString())}</li>"))}{(faults.Length > 12 ? $"<li>and {faults.Length - 12} more in the JSON report</li>" : "")}</ul>");
                page.Append("<p class=\"sources\">");
                Links(finding.Baseline, finding.Status == "Only current" ? null : finding.EarlierPicture ?? finding.Picture, finding.Status == "Only earlier" ? null : finding.Picture);
                page.Append("</p></article>");
            }
        }
        File.WriteAllText(Path.Combine(folder, "comparison.html"), page.Append("</main></html>").ToString());

        static string Share(PictureComparison.Pair pair) => pair.PerMille is > 0 and < .001 ? "&lt;0.001" : pair.PerMille.ToString("0.###", CultureInfo.InvariantCulture);

        void Quiet(string status)
        {
            foreach (var pair in pairs.Where(p => p.Status == status))
            {
                page.Append($"<article><strong>{Html(pair.Picture)}</strong> · {Html(pair.Tone)} over {PictureComparison.ToneThreshold}");
                Originals(pair);
                page.Append("</article>");
            }
        }

        void Links(int baseline, string? then, string? now)
        {
            // Folders paired by their options have another name.
            string other = then == null || now == null || then.Equals(now, StringComparison.OrdinalIgnoreCase) ? "" : $" · {Html(Path.GetDirectoryName(then)!)}";
            if (then != null) page.Append($"<a href=\"{Link(earlier[baseline], then)}\" target=\"_blank\" rel=\"noopener\">Earlier {baseline + 1}{other}</a>");
            if (now != null) page.Append($"<a href=\"{Link(current, now)}\" target=\"_blank\" rel=\"noopener\">Current</a>");
        }

        void Originals(PictureComparison.Pair pair, bool check = false)
        {
            page.Append("<p class=\"sources\">");
            if (check) page.Append($"<b>Picture of the check</b><em>{Html(pair.Status)}</em>");
            Links(pair.Baseline, pair.Status == "Only current" ? null : pair.Earlier, pair.Status == "Only earlier" ? null : pair.Picture);
            if (pair.Status is "Changed" or PictureComparison.Slight or "Equal" or "No comparable pixels")
            {
                string mask = pair.Mask switch { "Both" => "Both masks", "None" => "No masks", _ => Html(pair.Mask) + " mask only" };
                page.Append(CultureInfo.InvariantCulture, $"<span>{mask} · {pair.ComparedPixels:N0} of {(long)pair.Width * pair.Height:N0} px compared");
                if (pair.RawChangedPixels > pair.ChangedPixels) page.Append(CultureInfo.InvariantCulture, $" · {pair.RawChangedPixels - pair.ChangedPixels:N0} changed px ignored");
                page.Append("</span>");
            }
            page.Append("</p>");
            if (!string.IsNullOrEmpty(pair.Detail)) page.Append($"<p>{Html(pair.Detail)}</p>");
            if (pair.Heatmap is { Failed: true }) Originals(pair.Heatmap, true);
        }

        string Link(string root, string file)
        {
            string path = Path.GetRelativePath(folder, Path.Combine(root, file));
            return Path.IsPathRooted(path) ? Html(new Uri(path).AbsoluteUri)
                : string.Join("/", path.Split(Path.DirectorySeparatorChar).Select(Uri.EscapeDataString));
        }
    }

    static string Html(string value) => WebUtility.HtmlEncode(value);

    const string Header = """
        <!doctype html>
        <html lang="en">
        <meta charset="utf-8">
        <meta name="viewport" content="width=device-width, initial-scale=1">
        <title>Picture comparison · AetherFrame</title>
        <style>
          * { box-sizing:border-box }
          body { color-scheme:dark; background:#10151c; color:#edf5fa; margin:auto; max-width:1420px;
                 font:15px/1.45 "Segoe UI",sans-serif; font-variant-numeric:tabular-nums; overflow-wrap:anywhere;
                 padding:16px clamp(12px,3vw,48px) 36px; --muted:#b3c2d0; --edge:#334150; --aqua:#90ddd9 }
          header,nav,.sources { display:flex; flex-wrap:wrap; align-items:center; gap:4px 16px }
          header { justify-content:space-between; margin-bottom:14px }
          h1,h2 { margin:0; font-size:19px; font-weight:600 }
          h1::before { content:""; display:inline-block; width:24px; height:17px; margin-right:12px; vertical-align:-2px;
                       transform:skew(-20deg); background:repeating-linear-gradient(90deg,var(--aqua) 0 5px,transparent 5px 8px) }
          h2 { margin:24px 0 8px; scroll-margin-top:12px }
          p,figcaption,li { margin:4px 0; color:var(--muted); font-size:14px }
          ul { margin:4px 0; padding-left:20px }
          b,strong { font-weight:600; color:#edf5fa }
          p b { display:inline-block; min-width:76px }
          a { color:var(--aqua); text-underline-offset:3px }
          nav { margin:16px 0 10px; font-weight:600 }
          :focus-visible { outline:2px solid var(--aqua); outline-offset:3px }
          details,article { margin:8px 0; padding:10px 14px; border:1px solid var(--edge); border-radius:10px; background:#1b222c }
          .guide { border:0; background:none; padding:0; font-size:14px }
          summary { color:var(--muted); cursor:pointer }
          summary:hover,a:hover { color:white }
          em { font-style:normal; font-weight:600; color:#ffb490; margin-left:6px }
          .crops { display:grid; grid-template-columns:repeat(auto-fit,minmax(min(100%,390px),1fr)); gap:12px }
          figure { margin:8px 0 0; background:#10151c; text-align:center; border-radius:7px; padding:6px 0 }
          figure div { display:grid; grid-template-columns:1fr 1fr; margin-bottom:6px }
          figure a { display:block; cursor:zoom-in; position:relative }
          figure a::after { content:""; position:absolute; inset:0 50% 0 auto; border-right:1px solid var(--edge) }
          img { display:block; width:100%; height:auto }
          figcaption { font-size:13px }
        </style>
        <header><h1>Picture comparison</h1><a href="comparison.json">JSON report</a></header>
        <main>
        """;
}
