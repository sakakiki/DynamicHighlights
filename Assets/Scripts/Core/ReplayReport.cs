// =====================================================================
// ReplayReport.cs
// ---------------------------------------------------------------------
// 【このファイルの役割】
//   report.html のいちばん下の章「5. 実際の頭の動きを使った鑑賞の模擬」を作ります。
//   上の章（機械的なサンプリング）とは独立していて、データも操作のボタンも別です。
//
// 【データを別のファイルにする理由】
//   実測の頭の動き（ExperimentData/）は Git に入れない決まりです。report.html に埋め込むと Git に入ってしまうので、
//   計算結果は replay_data.js（.gitignore に入れてある）に書き出し、report.html から読み込みます。
//   report.html だけを人に渡すと、この章は「データがありません」になります。一緒に渡してください。
//
// 【他のファイルとの関係】
//   ReplaySampling.cs … 計算
//   ReversalSamplingReport.cs … report.html 全体を作る（SectionHtml と SectionScript を差し込む）
// =====================================================================

using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace DynamicHighlights.Core
{
    public static class ReplayReport
    {
        /// <summary>データのファイル名（report.html と同じフォルダに置く）</summary>
        public const string DataFileName = "replay_data.js";

        private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

        private static string Js(string text) => "'" + text.Replace("\\", "\\\\").Replace("'", "\\'") + "'";

        private static void Append(StringBuilder b, int count, System.Func<int, string> item)
        {
            b.Append('[');
            for (int i = 0; i < count; i++)
            {
                if (i > 0) b.Append(',');
                b.Append(item(i));
            }
            b.Append(']');
        }

        /// <summary>
        /// 全部の記録を全部の条件に通して、replay_data.js の中身を作ります。記録が無ければ window.REPLAY = null です。
        /// </summary>
        /// <param name="placeholder">仮の入力（頭の動きの計測のログ）を使ったときは true</param>
        public static string BuildDataScript(IList<HeadRecording> recordings, SamplingSettings settings,
            IList<SamplingCondition> conditions, bool placeholder)
        {
            if (recordings == null || recordings.Count == 0) return "window.REPLAY = null;\n";

            var b = new StringBuilder();
            b.Append("window.REPLAY = {placeholder:").Append(placeholder ? "true" : "false").Append(",recordings:[");
            for (int i = 0; i < recordings.Count; i++)
            {
                if (i > 0) b.Append(',');
                b.Append('\n');
                AppendRecording(b, settings, conditions, recordings[i]);
            }
            // ω の細かいゆらぎ（6章のモデルと比べる。実測の値なので、こちらのファイルに入れる）
            ModelSampling.Ripple(settings, recordings, out double omegaSd, out double alphaSd);
            b.Append("\n],ripple:{omega:").Append(omegaSd.ToString("0.###", Inv))
             .Append(",alpha:").Append(alphaSd.ToString("0.#", Inv)).Append("}};\n");
            return b.ToString();
        }

        /// <summary>
        /// 1つの記録を全部の条件に通して、JavaScript のオブジェクトとして書きます（6章の例のグラフでも使います）。
        /// </summary>
        internal static void AppendRecording(StringBuilder b, SamplingSettings settings,
            IList<SamplingCondition> conditions, HeadRecording rec)
        {
            List<SamplingFrame>[] replays = new List<SamplingFrame>[conditions.Count];
            for (int c = 0; c < conditions.Count; c++) replays[c] = ReplaySampling.Replay(settings, conditions[c], rec);

            b.Append("{name:").Append(Js(rec.Name))
             .Append(",pattern:").Append(Js(rec.Pattern))
             .Append(",side:").Append(Js(rec.Side))
             .Append(",phi:").Append(rec.Phi.ToString("0.##", Inv));
            // 時刻・r・ω は条件によらず同じなので、1回だけ書く
            b.Append(",t:"); Append(b, rec.Time.Count, n => rec.Time[n].ToString("0.#####", Inv));
            b.Append(",r:"); Append(b, rec.R.Count, n => rec.R[n].ToString("0.####", Inv));
            b.Append(",w:"); Append(b, rec.R.Count, n => replays[0][n].Omega.ToString("0.###", Inv));
            b.Append(",late:"); Append(b, rec.R.Count, n => rec.Late[n] ? "1" : "0");
            b.Append(",runs:[");
            for (int c = 0; c < conditions.Count; c++)
            {
                List<SamplingFrame> frames = replays[c];
                ReversalStats stats = ReversalSampling.CountReversals(frames);
                var reversed = new List<int>();
                for (int n = 1; n < frames.Count; n++)
                {
                    if (frames[n].Evaluated && frames[n].DeltaR * frames[n].DeltaV < 0f) reversed.Add(n);
                }
                if (c > 0) b.Append(',');
                // n：数えたフレーム（Δr ≠ 0）、rev：反転したフレーム [番号, Δr, Δv]
                b.Append("{n:").Append(stats.Frames);
                b.Append(",v:"); Append(b, frames.Count, k => frames[k].V.ToString("0.####", Inv));
                b.Append(",rev:"); Append(b, reversed.Count, k =>
                    "[" + reversed[k].ToString(Inv) + "," + frames[reversed[k]].DeltaR.ToString("G5", Inv) + "," +
                    frames[reversed[k]].DeltaV.ToString("G5", Inv) + "]");
                b.Append('}');
            }
            b.Append("]}");
        }

        // =================================================================
        // report.html に差し込む部分
        // =================================================================

        public const string SectionHtml = @"<h2>5. 実際の頭の動きを使った鑑賞の模擬</h2>
<p class='note'>ここから下は、上の章（人工的な定速・加速・減速）とは<b>独立した内容</b>です。実際に記録した頭の動き r(t) をそのまま入力にして、本番と同じ計算に通し、
同じ動きに各条件の制御をかけていたら視界がどう動いたかを調べます。記録のあとから当てはめる計算なので、制御によって頭の動かし方が変わる影響は入りません。
φ は記録のパターン（見どころ・手前・奥）と左右に合わせます。最初の N + 1 フレームと、描画が遅れたフレームとその後ろ N + 1 フレーム（ω の平均に飛びが残る間）は数えません。
実測には細かい揺れがあるので、反転したフレームは 1フレームの逆向きの |Δv| の大きさでも分けて数えます。</p>
<div id='rpStatus'></div>
<div id='rpBody'>
<h3>条件ごとのまとめ（全部の記録の合計）</h3>
<div class='card'><div id='rpSum'></div></div>
<h3>記録ごと（反転したフレームの数 / 1フレームの逆向きの |Δv| の最大 [°]）</h3>
<div class='card'><div id='rpList'></div></div>
<h3>反転したフレームの (Δr, Δv)（全部の記録）</h3>
<p class='note'>縦と横は同じ倍率です。横は頭が動いた角度 |Δr|、縦は視界が動いた角度 Δv（頭が回る向きを正）です。色と形は影響度 k です。点を押すと、その記録のグラフを下に表示します。</p>
<div class='card'><div id='rpScatter' class='eqrow'></div><div class='legend' id='rpLegend'></div></div>
<h3 id='rpDetailTitle'>1つの記録のグラフ</h3>
<div class='controls'><label>記録 <select id='rpRec'></select></label><label>条件 <select id='rpCond'></select></label></div>
<div class='card'>
  <p class='stat' id='rpInfo'></p>
  <h3>頭の向き r と視界の向き v</h3>
  <div id='rpRV'></div>
  <div class='legend'><span style='--c: var(--series-1)'>r（頭の向き）</span><span style='--c: var(--series-2)'>v（視界の向き）</span><span class='dot' style='--c: var(--critical)'>反転したフレーム</span><span class='box' style='--c: var(--lead)'>数えないフレーム</span></div>
  <h3>頭の角速度 ω（5フレーム平均）</h3>
  <div id='rpW'></div>
  <div class='legend'><span style='--c: var(--series-1)'>ω</span><span class='dash' style='--c: var(--text-secondary)'>±ω₀（これより遅いと s が変わる）</span></div>
  <h3>1フレームで視界が動いた角度 Δv</h3>
  <div id='rpDV'></div>
  <div class='legend'><span style='--c: var(--series-2)'>Δv</span><span class='dot' style='--c: var(--critical)'>反転したフレーム</span></div>
</div>
</div>
";

        public const string SectionScript = @"
  // ========== 5. 実際の頭の動きを使った鑑賞の模擬（上の章とは別のデータ replay_data.js を使う） ==========
  const RP = window.REPLAY || null;
  const rp = { rec: 0, cond: 1 }; // いま表示している記録と条件
  const rpLevels = [0, 0.01, 0.1, 0.5]; // 逆向きの |Δv| がこの値 [°] 以上のフレームを数える

  function rpRecLabel(i) {
    const rec = RP.recordings[i];
    return (i + 1) + '. ' + (rec.pattern === '—' ? '頭の動きの計測' : rec.pattern + '・' + rec.side) + '（' + rec.t[rec.t.length - 1].toFixed(1) + ' 秒）';
  }
  // 反転したフレームのまとめ。list は [番号, Δr, Δv] の並び
  function rpStats(list) {
    const back = list.map(x => Math.abs(x[2]));
    const sum = back.reduce((s, x) => s + x, 0);
    return { count: back.length, sum: sum, max: back.length ? Math.max(...back) : 0, mean: back.length ? sum / back.length : 0,
      levels: rpLevels.map(l => back.filter(x => x >= l).length) };
  }
  function rpNum(x) { return fmt(x, x !== 0 && Math.abs(x) < 0.1 ? 4 : 2); }
  function rpShow(rec, cond) {
    rp.rec = rec; rp.cond = cond;
    document.getElementById('rpRec').value = String(rec);
    document.getElementById('rpCond').value = String(cond);
    renderReplay();
    document.getElementById('rpDetailTitle').scrollIntoView({ behavior: 'smooth', block: 'start' });
  }

  function buildReplaySummary() {
    const box = document.getElementById('rpSum');
    box.textContent = '';
    const table = html('table', 'cmp', null, box);
    const head = html('tr', null, null, html('thead', null, null, table));
    ['条件', '反転したフレーム', '|Δv| ≥ 0.01°', '≥ 0.1°', '≥ 0.5°', '反転の割合 [%]', '反転していた時間 [秒]', '逆向きの合計 [°]', '平均 [°/フレーム]', '最大 [°]']
      .forEach((s, i) => html('th', i ? 'num' : null, s, head));
    const body = html('tbody', null, null, table);
    DATA.conditions.forEach((c, ci) => {
      let all = [], n = 0, time = 0;
      RP.recordings.forEach(rec => {
        const run = rec.runs[ci];
        all = all.concat(run.rev); n += run.n;
        run.rev.forEach(x => time += rec.t[x[0]] - rec.t[x[0] - 1]);
      });
      const s = rpStats(all);
      const tr = html('tr', null, null, body);
      html('td', null, c.name, tr);
      s.levels.forEach(v => html('td', 'num', String(v), tr));
      html('td', 'num', fmt(n ? 100 * s.count / n : 0, 1), tr);
      html('td', 'num', fmt(time, 2), tr);
      [s.sum, s.mean, s.max].forEach(v => html('td', 'num', rpNum(v), tr));
      tr.addEventListener('click', () => rpShow(rp.rec, ci));
    });
  }

  function buildReplayList() {
    const box = document.getElementById('rpList');
    box.textContent = '';
    const table = html('table', 'cmp', null, box);
    const head = html('tr', null, null, html('thead', null, null, table));
    html('th', null, '記録', head);
    DATA.conditions.forEach(c => html('th', 'num', c.name, head));
    const body = html('tbody', null, null, table);
    RP.recordings.forEach((rec, i) => {
      const tr = html('tr', null, null, body);
      const th = html('td', null, rpRecLabel(i), tr);
      th.title = rec.name;
      rec.runs.forEach((run, ci) => {
        const s = rpStats(run.rev);
        const td = html('td', 'num', s.count ? s.count + ' / ' + rpNum(s.max) : '0', tr);
        td.addEventListener('click', () => rpShow(i, ci));
      });
    });
  }

  function buildReplayScatter() {
    const box = document.getElementById('rpScatter');
    box.textContent = '';
    const all = [];
    RP.recordings.forEach((rec, i) => rec.runs.forEach((run, ci) => {
      const c = DATA.conditions[ci];
      if (!c.dynamic) return;
      run.rev.forEach(x => {
        const sg = x[1] >= 0 ? 1 : -1; // 頭が回る向きを正にそろえる
        all.push({ rec: i, cond: ci, frame: x[0], w: c.width, ki: kList.indexOf(c.k), x: sg * x[1], y: sg * x[2] });
      });
    }));
    if (!all.length) { box.textContent = '反転したフレームはありません。'; return; }
    const xr = [0, extent([[0], all.map(p => p.x)], 0.08)[1]];
    const yr0 = extent([[0], all.map(p => p.y)], 0.04);
    const yr = [yr0[0], Math.max(yr0[1], (yr0[1] - yr0[0]) * 0.03)];
    const avail = (box.clientWidth - 16) / 2 - 88;
    const scale = Math.min(520 / (yr[1] - yr[0]), avail / (xr[1] - xr[0]));
    [['v', 'v で固定'], ['r', 'r で固定']].forEach(([w, title]) => {
      const pts = all.filter(p => p.w === w);
      const f = frameEq(html('div', 'eqpanel', null, box), xr, yr, scale, ['|Δr|：頭が動いた角度', '[度/フレーム]'], 'Δv：視界が動いた角度 [度/フレーム]', title + '（' + pts.length + ' フレーム）');
      revZone(f); zero(f);
      const t = Math.min(xr[1], -yr[0]);
      el('line', { x1: f.x(0), y1: f.y(0), x2: f.x(t), y2: f.y(-t), class: 'diag' }, f.plot);
      pts.forEach(p => marker(p.ki % 3, f.x(p.x), f.y(p.y), kColor[p.ki % 3], f.plot));
      f.svg.addEventListener('pointermove', ev => {
        const p = nearest(f, ev, pts);
        if (!p) { hideTip(); f.svg.style.cursor = ''; return; }
        f.svg.style.cursor = 'pointer';
        showTip(ev, condLabel(p.cond), [['記録', rpRecLabel(p.rec)], ['フレーム', String(p.frame)], ['|Δr|（頭）', sig(p.x) + '°'], ['Δv（視界）', sig(p.y) + '°']]);
      });
      f.svg.addEventListener('pointerleave', hideTip);
      f.svg.addEventListener('click', ev => { const p = nearest(f, ev, pts); if (p) rpShow(p.rec, p.cond); });
    });
  }

  function renderReplay() {
    const rec = RP.recordings[rp.rec], run = rec.runs[rp.cond], t = rec.t, n = t.length;
    const s = rpStats(run.rev);
    document.getElementById('rpInfo').textContent = DATA.conditions[rp.cond].name + '／' + rpRecLabel(rp.rec) + '／φ = ' + rec.phi + '°　反転したフレーム ' +
      s.count + ' / ' + run.n + '　逆向きの |Δv| の合計 ' + rpNum(s.sum) + '°・最大 ' + rpNum(s.max) + '°（' + rec.name + '）';
    // 数えないフレーム（最初の N + 1 と、描画が遅れたフレームとその後ろ N + 1）を帯で示す
    rpCharts('rp', rec, run, i => i < S.leadInFrames || rec.late.slice(Math.max(0, i - S.leadInFrames), i + 1).indexOf(1) >= 0);
  }

  // r と v、ω、Δv の3つのグラフを prefix + 'RV' / 'W' / 'DV' に描く。skipped(i) のフレームは帯で示す
  function rpCharts(prefix, rec, run, skipped) {
    const t = rec.t, n = t.length;
    const xr = [t[0], t[n - 1]];
    const dv = run.v.map((v, i) => i ? v - run.v[i - 1] : 0);
    const isRev = new Set(run.rev.map(x => x[0]));
    function shade(f) {
      for (let i = 1; i < n; i++) if (skipped(i)) el('rect', { x: f.x(t[i - 1]), y: f.m.t, width: Math.max(0.5, f.x(t[i]) - f.x(t[i - 1])), height: f.H - f.m.t - f.m.b, class: 'lead' }, f.plot);
    }
    function dots(f, ys) { run.rev.forEach(x => el('circle', { cx: f.x(t[x[0]]), cy: f.y(ys[x[0]]), r: 3.5, class: 'rev' }, f.plot)); }
    // カーソルを当てたら、いちばん近い時刻のフレームの値を出す
    function hover(f) {
      f.svg.addEventListener('pointermove', ev => {
        const px = ev.clientX - f.svg.getBoundingClientRect().left;
        let i = 0;
        while (i < n - 1 && f.x(t[i + 1]) <= px) i++;
        if (i < n - 1 && f.x(t[i + 1]) - px < px - f.x(t[i])) i++;
        showTip(ev, 'フレーム ' + i + (isRev.has(i) ? '（反転）' : ''), [['時刻', fmt(t[i], 3) + ' 秒'], ['r', fmt(rec.r[i], 3) + '°'], ['v', fmt(run.v[i], 3) + '°'],
          ['ω', fmt(rec.w[i], 1) + '°/秒'], ['Δr', sig(i ? rec.r[i] - rec.r[i - 1] : 0) + '°'], ['Δv', sig(dv[i]) + '°']]);
      });
      f.svg.addEventListener('pointerleave', hideTip);
    }
    const f1 = frame(prefix + 'RV', 260, xr, extent([rec.r, run.v], 0.06), '時刻 [秒]', '角度 [度]');
    shade(f1); path(f1, t, rec.r, 0, 'ln s1'); path(f1, t, run.v, 0, 'ln s2'); dots(f1, run.v); hover(f1);
    const f2 = frame(prefix + 'W', 160, xr, extent([rec.w, [S.omega0, -S.omega0]], 0.06), '時刻 [秒]', 'ω [度/秒]');
    shade(f2); zero(f2);
    [S.omega0, -S.omega0].forEach(v => el('line', { x1: f2.m.l, x2: f2.W - f2.m.r, y1: f2.y(v), y2: f2.y(v), class: 'ref' }, f2.plot));
    path(f2, t, rec.w, 0, 'ln s1'); hover(f2);
    const f3 = frame(prefix + 'DV', 160, xr, extent([dv.slice(1)], 0.08, true), '時刻 [秒]', 'Δv [度]');
    shade(f3); zero(f3); path(f3, t, dv, 1, 'ln s2'); dots(f3, dv); hover(f3);
  }

  function buildReplay() {
    const status = document.getElementById('rpStatus'), body = document.getElementById('rpBody');
    status.textContent = '';
    body.hidden = !RP;
    if (!RP) {
      html('p', null, 'データがありません。制御なしの鑑賞のログを ExperimentData/ に記録してから、Unity のメニュー「反転の機械的サンプリング」を実行してください（report.html と同じフォルダの replay_data.js を読み込みます）。', status);
      return;
    }
    if (RP.placeholder) {
      const p = html('p', null, null, status);
      html('strong', null, '仮の入力です。', p);
      html('span', null, '鑑賞のログがまだ無いので、角加速度を測るために頭を振った動き（ExperimentData/HeadMotion/）を使っています。実際の鑑賞を表すものではないので、数値は結論に使わないでください。', p);
    }
    const seconds = RP.recordings.reduce((s, r) => s + r.t[r.t.length - 1], 0);
    const late = RP.recordings.reduce((s, r) => s + r.late.reduce((a, b) => a + b, 0), 0);
    html('p', 'note', '記録 ' + RP.recordings.length + ' 個、合計 ' + seconds.toFixed(1) + ' 秒。描画が遅れたフレーム ' + late + ' 個。', status);
    const selRec = document.getElementById('rpRec'), selCond = document.getElementById('rpCond');
    if (!selRec.options.length) {
      RP.recordings.forEach((r, i) => { const o = html('option', null, rpRecLabel(i), selRec); o.value = String(i); });
      DATA.conditions.forEach((c, i) => { const o = html('option', null, c.name, selCond); o.value = String(i); });
      selRec.addEventListener('change', () => { rp.rec = +selRec.value; renderReplay(); });
      selCond.addEventListener('change', () => { rp.cond = +selCond.value; renderReplay(); });
    }
    const legend = document.getElementById('rpLegend');
    legend.textContent = '';
    kList.forEach((k, ki) => {
      const item = html('span', null, null, legend);
      marker(ki % 3, 6, 6.5, kColor[ki % 3], el('svg', { width: 12, height: 12 }, item));
      item.appendChild(document.createTextNode('k = ' + k));
    });
    html('span', null, '点線：Δv = −|Δr|', legend);
    selRec.value = String(rp.rec); selCond.value = String(rp.cond);
    buildReplaySummary();
    buildReplayList();
    buildReplayScatter();
    renderReplay();
  }

";
    }
}
