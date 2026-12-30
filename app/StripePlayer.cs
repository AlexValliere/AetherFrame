using System.IO;
using System.Text.Json;

namespace AetherFrame;

internal static class StripePlayer
{
    static string Source(string file, string page)
    {
        if (file.IndexOfAny(['/', '\\', ':', '\0']) >= 0 || !file.EndsWith(".png", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException($"Sequence images must be PNG files alongside {page}.");
        return "./" + Uri.EscapeDataString(file);
    }

    public static string Write(string folder, Dictionary<string, List<(double Degrees, string File)>> sequences, bool lightSteps = false)
    {
        string page = lightSteps ? "light-steps.html" : "stripes.html";

        // The default JSON encoder escapes HTML delimiters, including a literal closing script tag.
        string data = JsonSerializer.Serialize(sequences.Where(s => s.Value.Count > 0).Select(s => new
        {
            name = s.Key,
            frames = s.Value.Select(f => new { degrees = f.Degrees, src = Source(f.File, page) })
        }));
        string path = Path.Combine(folder, page);
        File.WriteAllText(path, Page.Replace("__TITLE__", lightSteps ? "Light steps" : "Stripe sweep")
            .Replace("__FRAMES__", lightSteps ? "light" : "stripe").Replace("__SEQUENCES__", data));
        return path;
    }

    public static string WriteFrames(string folder, Dictionary<string, (string Series, string Version, int Frame, double Seconds)> pictures, int? rate)
    {
        const string page = "frames.html";
        // All the "before" pictures are taken first. Put each side next to its partner.
        var sequences = pictures.GroupBy(p => p.Value.Series).SelectMany(series =>
            series.GroupBy(p => p.Value.Version).Select(side => new
            {
                name = series.Key + side.Key,
                frames = side.Select(p => new { frame = p.Value.Frame, seconds = p.Value.Seconds, src = Source(p.Key, page) })
            }));
        string path = Path.Combine(folder, page);
        string note = rate == null ? "Taken without --rate, so loose clothes can hang differently from the game" : $"Taken with --rate {rate}";
        File.WriteAllText(path, FramePage.Replace("__RATE__", note).Replace("__SEQUENCES__", JsonSerializer.Serialize(sequences)));
        return path;
    }

    const string FramePage = """
        <!doctype html>
        <html lang="en">
        <meta charset="utf-8">
        <meta name="viewport" content="width=device-width, initial-scale=1">
        <title>Frames · AetherFrame</title>
        <style>
          * { box-sizing:border-box }
          body { color-scheme:dark; margin:0; height:100vh; display:grid; grid-template-rows:auto minmax(160px,1fr) auto;
                 background:#11161c; color:#edf5fa; font:15px "Segoe UI",sans-serif; accent-color:#90ddd9 }
          header,footer { background:#1b222c; padding:14px clamp(12px,3vw,48px) }
          header,nav { display:flex; align-items:center; gap:10px; flex-wrap:wrap }
          h1 { font-size:18px; font-weight:600; margin:0 12px 0 0 }
          select,button { font:inherit; border:1px solid #465563; border-radius:7px; background:#283443; padding:7px 12px;
                          cursor:pointer; color:inherit; max-width:100% }
          button:enabled:hover,select:hover { border-color:#90ddd9 }
          :disabled { opacity:.5; cursor:default }
          :focus-visible { outline:2px solid #90ddd9; outline-offset:3px }
          #series { min-width:0; flex:1 1 270px }
          main { overflow:hidden; position:relative }
          img { position:absolute; inset:0; width:100%; height:100%; object-fit:contain }
          #notice:not(:empty) { text-align:center; padding-bottom:12px; overflow-wrap:anywhere; color:#ffccab }
          #play { color:#102a31; background:#90ddd9; font-weight:600; min-width:85px }
          #seek { min-width:120px; flex:1 }
          output { font-variant-numeric:tabular-nums; min-width:72px; text-align:center }
          #stamp { font-weight:600; color:#90ddd9; font-size:18px; min-width:9.7em }
          small { display:block; text-align:center; margin-top:10px; color:#b6c6d6 }
          @media (max-width:820px) { #seek { flex-basis:100%; order:-1 } nav { justify-content:center } }
        </style>
        <header><h1>Frames</h1><select id="series" aria-label="Sequence" autocomplete="off"></select></header>
        <main id="picture"></main>
        <footer>
          <div id="notice" role="status"></div>
          <nav aria-label="Playback">
            <button id="back" aria-label="Previous frame" title="Previous frame">←</button>
            <button id="play">Play</button>
            <button id="next" aria-label="Next frame" title="Next frame">→</button>
            <input id="seek" type="range" min="0" step="1" aria-label="Frame">
            <output id="stamp" aria-live="off"></output>
            <output id="count" aria-live="off"></output>
            <select id="speed" aria-label="Playback speed">
              <option value="1">Real</option><option value="0.5">Half</option><option value="0.25">Quarter</option>
            </select>
            <label><input id="repeat" type="checkbox" checked> Repeat</label>
          </nav>
          <small>__RATE__</small>
          <small>← → Step &nbsp; · &nbsp; Space Play or pause &nbsp; · &nbsp; Home / End First or last frame</small>
        </footer>
        <script>
        const sequences = __SEQUENCES__;
        const byId = id => document.getElementById(id);
        const series = byId('series'), picture = byId('picture'), notice = byId('notice'), seek = byId('seek');
        const play = byId('play'), speed = byId('speed'), repeat = byId('repeat'), back = byId('back'), next = byId('next');
        // Decoding can finish before the first paint. Let the browser draw the page before starting the clock.
        const painted = new Promise(resolve => {
          if (!window.PerformanceObserver?.supportedEntryTypes?.includes('paint')) return resolve();
          const observer = new PerformanceObserver(ready);
          const timeout = setTimeout(ready, 1000); // Some embedded pages never report a paint.
          function ready() {
            clearTimeout(timeout);
            observer.disconnect();
            requestAnimationFrame(() => requestAnimationFrame(resolve));
          }
          observer.observe({type: 'paint', buffered: true});
        });
        let frames, images = [], index = 0, request = null, then;
        function show(i, direction = 1) {
          index = (i + frames.length) % frames.length;
          while (!images[index]) index = (index + direction + frames.length) % frames.length;
          const frame = frames[index], stamp = 'frame ' + frame.frame + ' · ' + frame.seconds.toFixed(3) + ' s';
          seek.value = index;
          seek.setAttribute('aria-valuetext', stamp);
          byId('stamp').textContent = stamp;
          byId('count').textContent = (index + 1) + ' / ' + frames.length;
          images[index].alt = series.title + ' · ' + stamp;
          picture.replaceChildren(images[index]);
        }
        function pause() {
          cancelAnimationFrame(request);
          request = null;
          play.textContent = 'Play';
        }
        function step(i, direction) {
          if (seek.disabled) return;
          pause();
          show(i, direction);
        }
        function start() {
          const first = frames[0].seconds, duration = frames.at(-1).seconds - first + 1/30;
          let elapsed = frames[index].seconds - first;
          then = performance.now();
          function tick() {
            const now = performance.now();
            elapsed += (now - then) * Number(speed.value) / 1000;
            then = now;
            if (elapsed >= duration && !repeat.checked) return step(frames.length - 1);
            elapsed %= duration;
            const i = frames.findLastIndex(f => f.seconds - first <= elapsed);
            if (i !== index) show(i);
            request = requestAnimationFrame(tick);
          }
          play.textContent = 'Pause';
          request = requestAnimationFrame(tick);
        }
        async function choose() {
          cancelAnimationFrame(request);
          play.disabled = back.disabled = next.disabled = seek.disabled = true;
          const old = picture.firstChild; // It stays until the new series is ready.
          if (!old) notice.textContent = '';
          images.forEach(image => image !== old && image?.removeAttribute('src'));
          byId('count').textContent = '';
          const selection = sequences[series.selectedIndex];
          series.title = selection.name;
          document.title = selection.name + ' · Frames';
          frames = selection.frames;
          seek.max = frames.length - 1;
          index = Math.min(index, frames.length - 1);
          seek.value = index;
          const batch = images = frames.map(f => { const image = new Image(); image.src = f.src; return image; });
          let missing = 0, firstMissing;
          for (const [i, image] of batch.entries()) {
            byId('stamp').textContent = 'Loading ' + i + ' of ' + batch.length;
            try { await image.decode(); }
            catch {
              if (images !== batch) return;
              firstMissing ??= decodeURIComponent(frames[i].src.slice(2));
              batch[i] = null;
              missing++;
            }
            if (images !== batch) return;
          }
          notice.textContent = missing ? 'Could not load ' + firstMissing + (missing > 1 ? ' and ' + (missing - 1) + ' more' : '') : '';
          old?.removeAttribute('src');
          if (missing === frames.length) {
            picture.replaceChildren();
            byId('stamp').textContent = '';
            byId('count').textContent = '0 / ' + frames.length;
            return pause();
          }
          show(index);
          await painted;
          if (images !== batch) return;
          back.disabled = next.disabled = seek.disabled = frames.length - missing < 2;
          play.disabled = missing > 0 || frames.length < 2;
          if (request !== null && !play.disabled) start();
          else pause();
        }
        function key(event) {
          if (seek.disabled || event.altKey || event.ctrlKey || event.metaKey || event.target instanceof HTMLSelectElement) return;
          if (event.key === 'ArrowLeft') back.click();
          else if (event.key === 'ArrowRight') next.click();
          else if (event.key === 'Home') step(0);
          else if (event.key === 'End') step(frames.length - 1, -1);
          else if (event.key === ' ' && event.target !== repeat && !(event.target instanceof HTMLButtonElement)) {
            if (!event.repeat) play.click();
          } else return;
          event.preventDefault();
        }
        sequences.forEach(s => series.add(new Option(s.name)));
        series.onchange = choose;
        play.onclick = () => {
          if (request !== null) return pause();
          if (index === frames.length - 1) show(0);
          start();
        };
        back.onclick = () => step(index - 1, -1);
        next.onclick = () => step(index + 1);
        // Dragging shows the nearest picture that is there. A key goes on past missing ones, but not around the end.
        seek.oninput = () => {
          const at = Number(seek.value), there = [...frames.keys()].filter(i => images[i]);
          const ahead = seek.matches(':active') ? [] : there.filter(i => at > index ? i >= at : i <= at);
          step((ahead.length ? ahead : there).reduce((a, b) => Math.abs(b - at) < Math.abs(a - at) ? b : a));
        };
        document.addEventListener('keydown', key);
        // A hidden tab draws nothing. Without this the time away would count as played.
        document.addEventListener('visibilitychange', () => then = performance.now());
        choose();
        </script>
        </html>
        """;

    const string Page = """
        <!doctype html>
        <html lang="en">
        <meta charset="utf-8">
        <meta name="viewport" content="width=device-width, initial-scale=1">
        <title>__TITLE__ · AetherFrame</title>
        <style>
          * { box-sizing:border-box }
          body { color-scheme:dark; margin:0; height:100vh; display:grid; grid-template-rows:auto minmax(160px,1fr) auto;
                 background:#11161c; color:#edf5fa; font:15px "Segoe UI",sans-serif; accent-color:#90ddd9 }
          header,footer { background:#1b222c; padding:14px clamp(12px,3vw,48px) }
          header,nav { display:flex; align-items:center; gap:10px; flex-wrap:wrap }
          h1 { font-size:18px; font-weight:600; margin:0 12px 0 0 }
          h1::before { content:""; display:inline-block; width:24px; height:17px; margin-right:12px; vertical-align:-2px;
                       transform:skew(-20deg); background:repeating-linear-gradient(90deg,#90ddd9 0 5px,transparent 5px 8px) }
          select,button { font:inherit; border:1px solid #465563; border-radius:7px; background:#283443; padding:7px 12px;
                          cursor:pointer; color:inherit; max-width:100% }
          button:hover,select:hover { border-color:#90ddd9 }
          :focus-visible { outline:2px solid #90ddd9; outline-offset:3px }
          #series { min-width:0; flex:1 1 270px }
          main { display:grid; place-items:center; overflow:hidden; position:relative }
          img { position:absolute; width:100%; height:100%; object-fit:contain }
          #notice { text-align:center; padding:16px; overflow-wrap:anywhere; color:#ffccab }
          #play { color:#102a31; background:#90ddd9; font-weight:600; min-width:85px }
          #seek { min-width:120px; flex:1; cursor:pointer }
          output { font-variant-numeric:tabular-nums; min-width:72px; text-align:center }
          #angle { font-weight:600; color:#90ddd9; font-size:18px }
          small { display:block; text-align:center; margin-top:10px; color:#b6c6d6 }
          @media (max-width:740px) { #seek { flex-basis:100%; order:-1 } nav { justify-content:center } }
        </style>
        <header><h1>__TITLE__</h1><select id="series" aria-label="Sequence" autocomplete="off"></select></header>
        <main><img id="image" alt=""><div id="notice" role="alert"></div></main>
        <footer>
          <nav aria-label="Playback">
            <button id="back" aria-label="Previous frame" title="Previous frame">←</button>
            <button id="play">Play</button>
            <button id="next" aria-label="Next frame" title="Next frame">→</button>
            <input id="seek" type="range" min="0" step="1" aria-label="Frame" autocomplete="off">
            <output id="angle" aria-live="off"></output>
            <output id="count" aria-live="off"></output>
            <select id="speed" aria-label="Playback speed">
              <option value="3">3 fps</option><option value="6">6 fps</option>
              <option value="12" selected>12 fps</option><option value="24">24 fps</option>
            </select>
          </nav>
          <small>← → Step &nbsp; · &nbsp; Space Play or pause &nbsp; · &nbsp; Home / End First or last frame</small>
        </footer>
        <script>
        const sequences = __SEQUENCES__;
        const byId = id => document.getElementById(id);
        const series = byId('series'), image = byId('image'), seek = byId('seek'), play = byId('play');
        const notice = byId('notice'), speed = byId('speed'), ahead = new Image();
        const format = new Intl.NumberFormat(undefined, {maximumFractionDigits: 3});
        let frames = [], index = 0, playing = false, timer;
        function schedule() {
          clearTimeout(timer);
          if (playing && !document.hidden && image.complete && image.naturalWidth)
            timer = setTimeout(() => show(index + 1), 1000 / Number(speed.value));
        }
        function run(on) {
          playing = on;
          play.textContent = on ? 'Pause' : 'Play';
          schedule();
        }
        function show(i) {
          clearTimeout(timer);
          index = (i + frames.length) % frames.length;
          const frame = frames[index], angle = format.format(frame.degrees) + '°';
          seek.value = index;
          seek.setAttribute('aria-valuetext', 'Frame ' + (index + 1) + ', ' + angle);
          byId('angle').textContent = angle;
          byId('count').textContent = (index + 1) + ' / ' + frames.length;
          notice.textContent = '';
          play.disabled = frames.length < 2;
          image.hidden = false;
          image.alt = series.selectedOptions[0].text + ' · ' + angle;
          image.src = frame.src;
          ahead.src = frames[(index + 1) % frames.length].src;
        }
        function choose() {
          const turn = frames.length ? index / frames.length : 0;
          const selection = sequences[series.selectedIndex];
          series.title = selection.name;
          document.title = selection.name + ' · __TITLE__';
          frames = selection.frames;
          seek.max = frames.length - 1;
          if (frames.length < 2) run(false);
          show(Math.round(turn * frames.length));
        }
        function step(i) { run(false); show(i); }
        function key(event) {
          if (event.altKey || event.ctrlKey || event.metaKey || event.target instanceof HTMLSelectElement) return;
          if (event.key === 'ArrowLeft') step(index - 1);
          else if (event.key === 'ArrowRight') step(index + 1);
          else if (event.key === 'Home') step(0);
          else if (event.key === 'End') step(frames.length - 1);
          else if (event.key === ' ' && !(event.target instanceof HTMLButtonElement)) {
            if (!event.repeat) play.click();
          } else return;
          event.preventDefault();
        }
        if (sequences.length) {
          sequences.forEach(s => series.add(new Option(s.name)));
          image.onload = schedule;
          image.onerror = () => {
            run(false);
            play.disabled = true;
            image.hidden = true;
            notice.textContent = 'Could not load ' + decodeURIComponent(frames[index].src.slice(2));
          };
          series.onchange = choose;
          play.onclick = () => run(!playing);
          byId('back').onclick = () => step(index - 1);
          byId('next').onclick = () => step(index + 1);
          seek.oninput = () => step(Number(seek.value));
          speed.onchange = schedule;
          document.addEventListener('visibilitychange', schedule);
          document.addEventListener('keydown', key);
          choose();
        } else {
          series.hidden = document.querySelector('footer').hidden = true;
          notice.textContent = 'No __FRAMES__ frames were captured.';
        }
        </script>
        </html>
        """;
}
