using System.IO;

namespace AetherFrame;

/// <summary>Open a ranked comparison directly from disk, including all repeat captures.</summary>
internal static class RegressionPage
{
    public static void Write(string folder, string json) =>
        File.WriteAllText(Path.Combine(folder, "regression.html"), Page.Replace("__REPORT__", json.Replace("<", "\\u003c")));

    const string Page = """
        <!doctype html>
        <html lang="en">
        <meta charset="utf-8">
        <meta name="viewport" content="width=device-width, initial-scale=1">
        <title>Motion comparison · AetherFrame</title>
        <style>
          * { box-sizing:border-box }
          [hidden] { display:none !important }
          body { color-scheme:dark; background:#10151c; color:#edf5fa; margin:auto; max-width:1510px;
                 font:15px/1.45 "Segoe UI",sans-serif; font-variant-numeric:tabular-nums; accent-color:#90ddd9;
                 padding:16px clamp(12px,3vw,48px) 25px; --muted:#b3c2d0; --edge:#334150; --aqua:#90ddd9 }
          header,nav,.bar,.tools,.stats,.title,.readings { display:flex; align-items:center; gap:10px; flex-wrap:wrap }
          header,.bar,.title,.stats { justify-content:space-between }
          h1,h2,h3,p,figure { margin:0 }
          h1 { font-size:19px; font-weight:600 }
          h1::before { content:""; display:inline-block; width:24px; height:17px; margin-right:12px; vertical-align:-2px;
                       transform:skew(-20deg); background:repeating-linear-gradient(90deg,var(--aqua) 0 5px,transparent 5px 8px) }
          h2 { font-size:clamp(18px,2.1vw,25px); font-weight:600; overflow-wrap:anywhere }
          .muted,small,footer,figcaption { color:var(--muted); font-size:13px }
          nav { margin:15px 0; background:#1b222c; padding:10px; border:1px solid var(--edge); border-radius:11px }
          select,button { border:1px solid #495967; border-radius:7px; background:#283443; padding:6px 11px;
                          font:inherit; cursor:pointer; color:inherit; max-width:100%; min-width:0 }
          select { text-overflow:ellipsis }
          button[aria-pressed=true] { color:#102a31; background:var(--aqua); font-weight:600 }
          button:disabled { opacity:.45; cursor:default }
          button:enabled:hover,select:hover { border-color:var(--aqua) }
          :focus-visible { outline:2px solid var(--aqua); outline-offset:3px }
          #checks { flex:1 1 380px }
          #index { text-align:center; min-width:64px; color:var(--muted) }
          #scope { overflow-wrap:anywhere }
          .bar { margin:10px 0 }
          .tools { gap:7px; font-size:14px }
          .tools label { display:flex; align-items:center; gap:5px; cursor:pointer; margin-left:4px }
          .tools input { margin:0; width:16px; height:16px }
          .score { display:flex; flex-wrap:wrap; align-items:center; gap:10px; color:var(--muted) }
          .score strong { font-size:20px; font-weight:600 }
          #status { font-weight:600; border:1px solid currentColor; padding:3px 10px; border-radius:30px }
          [data-status=New],[data-status=Worse] { color:#ffb490 }
          [data-status=Improved],[data-status=Cleared] { color:var(--aqua) }
          [data-status=Variable] { color:#f1d581 }
          #pair { display:grid; grid-template-columns:repeat(2,minmax(0,1fr)); gap:14px }
          figure { background:#1b222c; border:1px solid var(--edge); border-radius:12px; overflow:hidden }
          .title,figcaption { padding:10px 14px }
          h3 { font-weight:600; font-size:15px }
          .filename { display:block; font-size:13px; overflow-wrap:anywhere; color:var(--muted) }
          .title div { flex:1 1 160px; min-width:0 }
          .title strong { font-size:18px; font-weight:600 }
          .image { background:#090e14; display:grid; place-items:center; height:clamp(260px,52vh,750px);
                   position:relative; overflow:hidden; color:#ffccab; text-align:center }
          .image:focus-visible { outline-offset:-3px }
          .image[href] { cursor:zoom-in }
          img { position:absolute; display:block }
          .pin { position:absolute; width:24px; height:24px; border:2px solid #89fff3;
                 box-shadow:0 0 0 2px #092029bb,inset 0 0 0 1px #092029bb; border-radius:50%;
                 pointer-events:none; transform:translate(-50%,-50%) }
          .readings { overflow-wrap:anywhere; gap:7px; color:#f2f7fc }
          .details { overflow-wrap:anywhere }
          footer { margin-top:14px; max-width:105ch }
          footer p + p { margin-top:5px }
          #empty { padding:40px 10px; color:var(--muted) }
          @media (max-width:760px) {
            #pair { grid-template-columns:minmax(0,1fr) }
            #checks { flex-basis:100%; order:-1 }
            #filter { flex:1 }
            .image { height:min(104vw,58vh) }
            nav { gap:6px; padding:7px }
            button,select { padding:6px 8px }
          }
        </style>
        <header><h1>Motion comparison</h1><span id="summary" class="muted"></span></header>
        <p id="empty" hidden>No paired checks were recorded.</p>
        <main hidden>
          <nav aria-label="Ranked comparisons">
            <select id="filter" aria-label="Filter by status" autocomplete="off"></select>
            <select id="checks" aria-label="Choose a check" autocomplete="off"></select>
            <button id="prev" title="Previous check" aria-label="Previous check">←</button>
            <output id="index"></output>
            <button id="next" title="Next check" aria-label="Next check">→</button>
          </nav>
          <section aria-live="polite" class="bar">
            <div><h2 id="subject"></h2><p id="scope" class="muted"></p></div>
            <div class="score"><span id="status"></span><strong id="delta"></strong></div>
          </section>
          <div class="bar">
            <div class="tools">
              <button id="original" aria-pressed="true">Originals</button>
              <button id="heat" aria-pressed="false">Heatmaps</button>
              <label><input id="mark" type="checkbox" checked autocomplete="off"> Mark peak</label>
              <label><input id="zoom" type="checkbox" autocomplete="off"> 4× detail</label>
            </div>
            <select id="take" aria-label="Choose repeat" autocomplete="off"><option value="-1">Most pixels on each side</option></select>
          </div>
          <div id="pair"></div>
          <footer>
            <p>Use ← and → to step through checks. Open either image at full size. The ring marks the deepest hit in
               the selected region. Heatmaps can also show hits elsewhere in the frame.</p>
            <p id="limits"></p>
            <p>Counts depend on the camera and visible skin. A clear view can hide contact. Check the original before changing the fit.</p>
          </footer>
        </main>
        <template id="panel">
          <figure>
            <div class="title"><div><h3></h3><span class="filename"></span></div><strong></strong></div>
            <a class="image" target="_blank" rel="noopener noreferrer"></a>
            <figcaption><div class="stats"><span class="readings"></span><span class="range"></span></div>
              <div class="details"></div></figcaption>
          </figure>
        </template>
        <script id="data" type="application/json">__REPORT__</script>
        <script>
        const report = JSON.parse(document.getElementById('data').textContent);
        const byId = id => document.getElementById(id);
        const filter = byId('filter'), checks = byId('checks'), take = byId('take');
        const mark = byId('mark'), zoom = byId('zoom');
        const count = n => n.toLocaleString();
        const delta = n => (n > 0 ? '+' : '') + count(n) + ' px';
        const label = row => [row.Test, row.Motion + ' ' + row.Frame, row.View, row.Region].filter(Boolean).join(' · ');
        const hasPoint = s => Number.isInteger(s.X) && Number.isInteger(s.Y) && s.X >= 0 && s.Y >= 0;
        let rows = [], heat = false;

        function local(file) {
          if (typeof file !== 'string' || !/\.png$/i.test(file)) return null;
          const parts = file.split(/[\\/]/);
          if (parts.some(s => !s || /[\x00-\x1f:]|[. ]$/.test(s))) return null;
          return './' + parts.map(encodeURIComponent).join('/');
        }

        function panel(side, name) {
          const card = byId('panel').content.firstElementChild.cloneNode(true);
          const find = sel => card.querySelector(sel);
          const box = find('.image');
          byId('pair').append(card);
          find('h3').textContent = side;
          find('.filename').textContent = name;
          let layout = () => {};
          new ResizeObserver(() => layout()).observe(box);
          function show(row, index, other) {
            const s = row[side][index], low = row[side+'Min'], high = row[side+'Max'];
            find('strong').textContent = count(s.Pixels) + ' px';
            find('.range').textContent = report.Repeats > 1 ? 'Range ' + count(low) + '–' + count(high) + ' px' : '';
            find('.readings').textContent = ['Repeat ' + (index + 1),
              s.Pixels && Number.isFinite(s.PeakMm) ? 'Peak ' + s.PeakMm.toFixed(3) + ' mm' : '',
              s.Pixels && Number.isFinite(s.TargetMm) ? 'On garment normal ' + s.TargetMm.toFixed(3) + ' mm' : ''
            ].filter(Boolean).join('  ·  ');
            find('.details').textContent = [s.Part, hasPoint(s) ? 'Pixel ' + s.X + ', ' + s.Y : ''].filter(Boolean).join('  ·  ');
            const src = local(heat ? s.Picture : s.Original);
            box.removeAttribute('href');
            box.textContent = src ? 'Loading…' : 'Missing or invalid local image path';
            layout = () => {};
            if (!src) return;
            const image = new Image(), ring = document.createElement('span');
            image.alt = side + ' ' + (heat ? 'heatmap' : 'original') + ' · ' + label(row) + ' · Open full size';
            ring.className = 'pin';
            box.replaceChildren(image, ring);
            ring.hidden = true;
            image.onerror = () => {
              if (image.parentNode === box) box.textContent = 'Could not load this image. Keep the report with its capture folders.';
            };
            image.onload = () => {
              if (image.parentNode !== box) return;
              box.href = src;
              layout = () => {
                const w = image.naturalWidth, h = image.naturalHeight, x = box.clientWidth, y = box.clientHeight;
                const focus = hasPoint(s) ? s : other;
                const detail = zoom.checked && hasPoint(focus);
                const scale = Math.min(x/w, y/h) * (detail ? 4 : 1);
                const offset = (space, size, pixel) => size <= space || !detail ? (space-size)/2 :
                  Math.min(0, Math.max(space-size, space/2 - (pixel+.5)*scale));
                const left = offset(x, w*scale, focus.X), top = offset(y, h*scale, focus.Y);
                Object.assign(image.style, {left:left+'px', top:top+'px', width:w*scale+'px', height:h*scale+'px'});
                ring.hidden = !mark.checked || !hasPoint(s) || s.X >= w || s.Y >= h;
                ring.style.left = left + (s.X+.5)*scale + 'px';
                ring.style.top = top + (s.Y+.5)*scale + 'px';
              };
              layout();
            };
            image.src = src;
          }
          return {show, resize:() => layout()};
        }

        const before = panel('Before', report.Baseline), after = panel('After', report.Candidate);
        function display() {
          const row = rows[checks.selectedIndex];
          if (!row) return;
          checks.title = label(row);
          byId('subject').textContent = row.Motion + ' ' + row.Frame + ' · ' + row.View;
          byId('scope').textContent = [row.Test, row.Region].filter(Boolean).join(' · ');
          byId('index').textContent = (checks.selectedIndex + 1) + ' / ' + rows.length;
          byId('status').textContent = row.Status;
          byId('status').parentNode.dataset.status = row.Status;
          byId('delta').textContent = delta(row.Delta) + ' at max';
          function select(shots) {
            if (Number(take.value) >= 0) return Number(take.value);
            return shots.reduce((best, s, i) => s.Pixels > shots[best].Pixels ||
              (s.Pixels === shots[best].Pixels && s.PeakMm > shots[best].PeakMm) ? i : best, 0);
          }
          const b = select(row.Before), a = select(row.After);
          before.show(row, b, row.After[a]);
          after.show(row, a, row.Before[b]);
          zoom.disabled = mark.disabled = !hasPoint(row.Before[b]) && !hasPoint(row.After[a]);
        }
        function populate() {
          rows = report.Rows.filter(r => !filter.value || r.Status === filter.value);
          const options = document.createDocumentFragment();
          for (const r of rows) options.append(new Option([r.Status, delta(r.Delta), label(r)].join(' · ')));
          checks.replaceChildren(options);
          checks.selectedIndex = 0;
          byId('prev').disabled = byId('next').disabled = rows.length < 2;
          display();
        }
        function move(step) {
          checks.selectedIndex = (checks.selectedIndex + rows.length + step) % rows.length;
          display();
        }
        function mode(next) {
          heat = next;
          byId('original').setAttribute('aria-pressed', String(!heat));
          byId('heat').setAttribute('aria-pressed', String(heat));
          display();
        }
        if (report.Rows.length) {
          document.querySelector('main').hidden = false;
          byId('summary').textContent = count(report.Rows.length) + ' checks  ·  ' +
            report.Repeats + (report.Repeats === 1 ? ' capture per side' : ' repeats per side');
          filter.add(new Option('All statuses', ''));
          for (const status of new Set(report.Rows.map(r => r.Status))) {
            const n = report.Rows.filter(r => r.Status === status).length;
            filter.add(new Option(status + ' (' + count(n) + ')', status));
          }
          take.hidden = report.Repeats === 1;
          for (let i = 0; i < report.Repeats; i++) take.add(new Option('Repeat ' + (i+1) + ' on both sides', i));
          byId('limits').textContent = report.Repeats > 1
            ? 'Ranges show the lowest and highest pixel counts across repeats. The change compares the two maxima, which may come from different repeats. Motion varies between captures. These ranges cannot establish statistical significance.'
            : 'Each side has one capture. Repeat this comparison to check how much the counts vary with motion.';
          filter.onchange = populate;
          take.onchange = checks.onchange = display;
          byId('prev').onclick = () => move(-1);
          byId('next').onclick = () => move(1);
          byId('original').onclick = () => mode(false);
          byId('heat').onclick = () => mode(true);
          mark.onchange = zoom.onchange = () => { before.resize(); after.resize(); };
          document.addEventListener('keydown', e => {
            if (e.altKey || e.ctrlKey || e.metaKey || e.target instanceof HTMLSelectElement) return;
            if (e.key === 'ArrowLeft' || e.key === 'ArrowRight') {
              e.preventDefault();
              move(e.key === 'ArrowLeft' ? -1 : 1);
            }
          });
          populate();
        } else byId('empty').hidden = false;
        </script>
        </html>
        """;
}
