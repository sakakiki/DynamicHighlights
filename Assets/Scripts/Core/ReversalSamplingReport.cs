// =====================================================================
// ReversalSamplingReport.cs
// ---------------------------------------------------------------------
// 【このファイルの役割】
//   ReversalSampling.cs の計算を、全部の「条件 × 領域 × 向き × 動き」で行い、結果を3つのファイルに書き出します。
//     summary.csv … 1回の計算が1行。反転したフレームの数など
//     frames.csv  … 全フレームの t, r, ω, s, v, Δr, Δv, Δr·Δv
//     report.html … グラフと一覧表。ダブルクリックでブラウザが開き、Unity も外部のライブラリも要りません
//
// 【Unity に依存しない理由】
//   UnityEditor を使わずに System.IO だけで書いているので、Unity の外（小さな実行プログラム）からも
//   同じ結果を出せます。Unity では Editor/ReversalSamplingMenu.cs のメニューから呼びます。
//
// 【HTML の作り方】
//   下の HtmlTemplate に、グラフを描く JavaScript が入っています。
//   C# は計算結果を JSON（JavaScript で読める形の文字列）にして、テンプレートの /*DATA*/ の位置に埋め込むだけです。
//   ※ C# の @"..." の中では " を書けないので、HTML と JavaScript は ' だけを使っています。
// =====================================================================

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace DynamicHighlights.Core
{
    /// <summary>1回の計算の結果です。</summary>
    public class SamplingRun
    {
        public int ConditionIndex;          // 条件の番号（DefaultConditions の順）
        public int RegionIndex;             // 領域の番号（0 手前、1 見どころ、2 奥）
        public int MotionIndex;             // 動きの番号（DefaultMotions の順）
        public SamplingCondition Condition;
        public SamplingMotion Motion;
        public List<SamplingFrame> Frames;
        public ReversalStats Stats;
    }

    /// <summary>
    /// 機械的サンプリングを全部の条件で行い、CSV と HTML に書き出します。
    /// </summary>
    public static class ReversalSamplingReport
    {
        private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

        /// <summary>
        /// 全部の「条件 × 領域 × 向き × 動き」を計算します。
        /// </summary>
        /// <param name="settings">定数（φ, w, L, s₀, ω₀, N, Δt, 助走）</param>
        /// <param name="influences">動的制御で試す影響度 k の一覧</param>
        public static List<SamplingRun> RunAll(SamplingSettings settings, IList<float> influences)
        {
            var runs = new List<SamplingRun>();
            List<SamplingCondition> conditions = ReversalSampling.DefaultConditions(influences);
            SamplingRegion[] regions = ReversalSampling.DefaultRegions(settings.Phi);

            for (int g = 0; g < regions.Length; g++)
            {
                foreach (TurnDirection direction in new[] { TurnDirection.Right, TurnDirection.Left })
                {
                    List<SamplingMotion> motions = ReversalSampling.DefaultMotions(regions[g], direction);
                    for (int m = 0; m < motions.Count; m++)
                    {
                        for (int c = 0; c < conditions.Count; c++)
                        {
                            List<SamplingFrame> frames = ReversalSampling.Simulate(settings, conditions[c], motions[m]);
                            runs.Add(new SamplingRun
                            {
                                ConditionIndex = c,
                                RegionIndex = g,
                                MotionIndex = m,
                                Condition = conditions[c],
                                Motion = motions[m],
                                Frames = frames,
                                Stats = ReversalSampling.CountReversals(frames),
                            });
                        }
                    }
                }
            }
            return runs;
        }

        /// <summary>
        /// 計算して、folder に summary.csv・frames.csv・report.html を書き出します。
        /// </summary>
        /// <returns>計算の結果（テストや確認用）</returns>
        public static List<SamplingRun> Write(string folder, SamplingSettings settings, IList<float> influences)
        {
            Directory.CreateDirectory(folder);
            List<SamplingRun> runs = RunAll(settings, influences);
            var utf8Bom = new UTF8Encoding(true); // Excel で文字化けしないように BOM を付ける
            File.WriteAllText(Path.Combine(folder, "summary.csv"), BuildSummaryCsv(runs), utf8Bom);
            File.WriteAllText(Path.Combine(folder, "frames.csv"), BuildFramesCsv(runs, settings), utf8Bom);
            File.WriteAllText(Path.Combine(folder, "report.html"), BuildHtml(runs, settings, influences), new UTF8Encoding(false));
            return runs;
        }

        // =================================================================
        // 理論での予想
        // =================================================================

        /// <summary>
        /// 導出した式から予想される「反転が起こりうるか」を返します（領域は DefaultRegions の順）。
        /// <para>
        /// 視界の角速度は ω_v = (区間の傾き)·ω_r + (s の変化による項) で、s の変化による項は k·α に比例します。
        /// 右向き（ω_r &gt; 0）では s の変化による項が負のときに反転しうるので、
        /// 手前は減速、奥は加速、見どころは奥側（r &gt; φ）で加速・手前側（r &lt; φ）で減速のときです。
        /// 左向きは符号が逆になり、手前は加速、奥は減速、見どころはどちらも起こりうる、になります。
        /// 定速（α = 0）では起こりません。
        /// </para>
        /// </summary>
        public static bool PredictsReversal(int regionIndex, MotionKind kind, TurnDirection direction)
        {
            if (kind == MotionKind.Constant) return false;
            if (regionIndex == 1) return true; // 見どころ：φ の手前側と奥側で符号が変わるので、加速でも減速でも起こりうる
            bool accelerate = kind == MotionKind.Accelerate;
            bool near = regionIndex == 0;
            if (direction == TurnDirection.Right) return near ? !accelerate : accelerate;
            return near ? accelerate : !accelerate;
        }

        // =================================================================
        // CSV
        // =================================================================

        private static string KindName(MotionKind kind)
        {
            switch (kind)
            {
                case MotionKind.Constant: return "定速";
                case MotionKind.Accelerate: return "加速";
                default: return "減速";
            }
        }

        private static string DirectionName(TurnDirection direction) => direction == TurnDirection.Right ? "右向き" : "左向き";

        private static string WidthName(SamplingCondition condition) =>
            !condition.Dynamic ? "-" : condition.Width == WidthReference.Real ? "r" : "v";

        private static string F(double value, string format) => value.ToString(format, Inv);

        /// <summary>summary.csv の中身を作ります（1回の計算が1行）。</summary>
        public static string BuildSummaryCsv(List<SamplingRun> runs)
        {
            var b = new StringBuilder();
            b.AppendLine("condition,width_reference,influence_k,region,region_start_deg,region_end_deg,direction,motion,speed_deg_per_s,alpha_deg_per_s2,duration_s,prediction,evaluated_frames,reversed_frames,backward_dv_sum_deg,backward_dv_max_deg,longest_run_frames");
            foreach (SamplingRun run in runs)
            {
                SamplingMotion m = run.Motion;
                b.Append(run.Condition.Name).Append(',')
                 .Append(WidthName(run.Condition)).Append(',')
                 .Append(run.Condition.Dynamic ? F(run.Condition.Influence, "0.####") : "-").Append(',')
                 .Append(m.Region.Name).Append(',')
                 .Append(F(m.Region.Start, "0.##")).Append(',')
                 .Append(F(m.Region.End, "0.##")).Append(',')
                 .Append(DirectionName(m.Direction)).Append(',')
                 .Append(KindName(m.Kind)).Append(',')
                 .Append(F(m.Speed, "0.##")).Append(',')
                 .Append(F(m.Alpha, "0.##")).Append(',')
                 .Append(F(m.Duration, "0.####")).Append(',')
                 .Append(PredictsReversal(run.RegionIndex, m.Kind, m.Direction) ? "起こりうる" : "起きない").Append(',')
                 .Append(run.Stats.Frames).Append(',')
                 .Append(run.Stats.Reversed).Append(',')
                 .Append(F(run.Stats.BackwardSum, "0.######")).Append(',')
                 .Append(F(run.Stats.BackwardMax, "0.######")).Append(',')
                 .Append(run.Stats.LongestRun).AppendLine();
            }
            return b.ToString();
        }

        /// <summary>frames.csv の中身を作ります（全フレーム）。</summary>
        public static string BuildFramesCsv(List<SamplingRun> runs, SamplingSettings settings)
        {
            var b = new StringBuilder();
            b.AppendLine("condition,width_reference,influence_k,region,direction,motion,speed_deg_per_s,frame,t_s,r_deg,omega_deg_per_s,s,v_deg,dr_deg,dv_deg,dr_dv,evaluated,reversed");
            foreach (SamplingRun run in runs)
            {
                SamplingMotion m = run.Motion;
                string head = string.Join(",", run.Condition.Name, WidthName(run.Condition),
                    run.Condition.Dynamic ? F(run.Condition.Influence, "0.####") : "-",
                    m.Region.Name, DirectionName(m.Direction), KindName(m.Kind), F(m.Speed, "0.##"));
                for (int i = 0; i < run.Frames.Count; i++)
                {
                    SamplingFrame f = run.Frames[i];
                    bool reversed = f.Evaluated && f.DeltaR != 0f && f.Product < 0f;
                    b.Append(head).Append(',').Append(i).Append(',')
                     .Append(F(f.Time, "0.######")).Append(',')
                     .Append(F(f.R, "0.#####")).Append(',')
                     .Append(F(f.Omega, "0.####")).Append(',')
                     .Append(F(f.S, "0.######")).Append(',')
                     .Append(F(f.V, "0.#####")).Append(',')
                     .Append(f.DeltaR.ToString("G7", Inv)).Append(',')
                     .Append(f.DeltaV.ToString("G7", Inv)).Append(',')
                     .Append(f.Product.ToString("G7", Inv)).Append(',')
                     .Append(f.Evaluated ? 1 : 0).Append(',')
                     .Append(reversed ? 1 : 0).AppendLine();
                }
            }
            return b.ToString();
        }

        // =================================================================
        // HTML
        // =================================================================

        private static string Js(string text) => "'" + text.Replace("\\", "\\\\").Replace("'", "\\'") + "'";

        private static void AppendArray(StringBuilder b, List<SamplingFrame> frames, Func<SamplingFrame, float> pick, string format)
        {
            b.Append('[');
            for (int i = 0; i < frames.Count; i++)
            {
                if (i > 0) b.Append(',');
                b.Append(pick(frames[i]).ToString(format, Inv));
            }
            b.Append(']');
        }

        /// <summary>report.html の中身を作ります。</summary>
        public static string BuildHtml(List<SamplingRun> runs, SamplingSettings settings, IList<float> influences)
        {
            List<SamplingCondition> conditions = ReversalSampling.DefaultConditions(influences);
            SamplingRegion[] regions = ReversalSampling.DefaultRegions(settings.Phi);
            // 動きの種類と速さは、どの領域でも同じ並び順です。
            // ただし角加速度 α = ω_max²/(2D) は領域の長さ D で変わる（見どころだけ 16°）ので、領域ごとに作っておきます。
            var motionsByRegion = new List<SamplingMotion>[regions.Length];
            for (int g = 0; g < regions.Length; g++) motionsByRegion[g] = ReversalSampling.DefaultMotions(regions[g], TurnDirection.Right);
            List<SamplingMotion> motions = motionsByRegion[0];

            var b = new StringBuilder();
            b.Append("{settings:{");
            b.Append("phi:").Append(F(settings.Phi, "0.###"))
             .Append(",width:").Append(F(settings.Width, "0.###"))
             .Append(",L:").Append(F(settings.BezierLength, "0.###"))
             .Append(",s0:").Append(F(settings.ReferenceSlope, "0.###"))
             .Append(",omega0:").Append(F(settings.StandardOmega, "0.###"))
             .Append(",N:").Append(settings.FrameCount)
             .Append(",dt:").Append(F(settings.TimeStep, "0.##########"))
             .Append(",leadIn:").Append(F(settings.LeadIn, "0.##########"))
             .Append(",leadInFrames:").Append(settings.LeadInFrames)
             .Append("},conditions:[");
            for (int c = 0; c < conditions.Count; c++)
            {
                SamplingCondition cond = conditions[c];
                if (c > 0) b.Append(',');
                b.Append("{name:").Append(Js(cond.Name))
                 .Append(",dynamic:").Append(cond.Dynamic ? "true" : "false")
                 .Append(",k:").Append(F(cond.Influence, "0.#####"))
                 .Append(",width:").Append(Js(WidthName(cond)))
                 .Append(",omegaL:").Append(F(cond.Dynamic ? HighlightMapping.LeftNodeOmega(settings.StandardOmega, settings.ReferenceSlope, cond.Influence) : 0f, "0.###"))
                 .Append('}');
            }
            b.Append("],regions:[");
            for (int g = 0; g < regions.Length; g++)
            {
                if (g > 0) b.Append(',');
                b.Append("{name:").Append(Js(regions[g].Name))
                 .Append(",start:").Append(F(regions[g].Start, "0.###"))
                 .Append(",end:").Append(F(regions[g].End, "0.###")).Append('}');
            }
            b.Append("],motions:[");
            for (int m = 0; m < motions.Count; m++)
            {
                if (m > 0) b.Append(',');
                b.Append("{kind:").Append(Js(KindName(motions[m].Kind)))
                 .Append(",speed:").Append(F(motions[m].Speed, "0.###"))
                 .Append(",alpha:[");   // alpha[g]：領域 g での角加速度（領域の順は regions と同じ）
                for (int g = 0; g < regions.Length; g++)
                {
                    if (g > 0) b.Append(',');
                    b.Append(F(motionsByRegion[g][m].Alpha, "0.##"));
                }
                b.Append("]}");
            }
            b.Append("],directions:['右向き','左向き'],runs:[");
            for (int i = 0; i < runs.Count; i++)
            {
                SamplingRun run = runs[i];
                int firstEvaluated = run.Frames.FindIndex(f => f.Evaluated);
                if (i > 0) b.Append(",\n");
                b.Append("{c:").Append(run.ConditionIndex)
                 .Append(",g:").Append(run.RegionIndex)
                 .Append(",m:").Append(run.MotionIndex)
                 .Append(",d:").Append(run.Motion.Direction == TurnDirection.Right ? 0 : 1)
                 .Append(",pred:").Append(PredictsReversal(run.RegionIndex, run.Motion.Kind, run.Motion.Direction) ? 1 : 0)
                 .Append(",e:").Append(firstEvaluated < 0 ? run.Frames.Count : firstEvaluated)
                 .Append(",n:").Append(run.Stats.Frames)
                 .Append(",rev:").Append(run.Stats.Reversed)
                 .Append(",bsum:").Append(run.Stats.BackwardSum.ToString("G5", Inv))
                 .Append(",bmax:").Append(run.Stats.BackwardMax.ToString("G5", Inv))
                 .Append(",run:").Append(run.Stats.LongestRun);
                b.Append(",r:"); AppendArray(b, run.Frames, f => f.R, "0.#####");
                b.Append(",v:"); AppendArray(b, run.Frames, f => f.V, "0.#####");
                b.Append(",w:"); AppendArray(b, run.Frames, f => f.Omega, "0.###");
                b.Append(",s:"); AppendArray(b, run.Frames, f => f.S, "0.#####");
                b.Append(",dr:"); AppendArray(b, run.Frames, f => f.DeltaR, "G6");
                b.Append(",dv:"); AppendArray(b, run.Frames, f => f.DeltaV, "G6");
                b.Append('}');
            }
            b.Append("]}");

            return HtmlTemplate.Replace("/*DATA*/", b.ToString());
        }

        // -----------------------------------------------------------------
        // HTML のテンプレート（グラフを描く JavaScript を含む）
        // -----------------------------------------------------------------
        private const string HtmlTemplate = @"<!DOCTYPE html>
<html lang='ja'>
<head>
<meta charset='utf-8'>
<meta name='viewport' content='width=device-width, initial-scale=1'>
<title>反転の機械的サンプリング</title>
<style>
.viz-root {
  color-scheme: light;
  --page: #f9f9f9; --surface-1: #ffffff; --text-primary: #191919; --text-secondary: #666666;
  --grid: #e7e7e7; --axis: #c2c2c2; --border: rgba(11,11,11,0.10);
  --series-1: #257de0; --series-2: #f47230; --neutral: #a6a6a6; --critical: #dc3c3d;
  --lead: rgba(11,11,11,0.05); --heat: 220,60,61;
}
@media (prefers-color-scheme: dark) {
  .viz-root {
    color-scheme: dark;
    --page: #0b0b0b; --surface-1: #191919; --text-primary: #efefef; --text-secondary: #9c9c9c;
    --grid: #303030; --axis: #474747; --border: rgba(255,255,255,0.10);
    --series-1: #338ced; --series-2: #e76624; --neutral: #6b6b6b; --critical: #dc3c3d;
    --lead: rgba(255,255,255,0.06);
  }
}
body { margin: 0; background: var(--page); color: var(--text-primary);
  font-family: 'Yu Gothic UI', 'Hiragino Sans', 'Noto Sans JP', sans-serif; font-size: 14px; line-height: 1.6; }
main { max-width: 1100px; margin: 0 auto; padding: 20px 24px 60px; }
h1 { font-size: 22px; margin: 8px 0 4px; }
h2 { font-size: 18px; margin: 32px 0 8px; border-bottom: 1px solid var(--border); padding-bottom: 4px; }
h3 { font-size: 14px; margin: 18px 0 4px; }
.sub, .note { color: var(--text-secondary); }
.card { background: var(--surface-1); border: 1px solid var(--border); border-radius: 8px; padding: 12px 16px; }
ul { margin: 4px 0; padding-left: 20px; }
table.heat { border-collapse: separate; border-spacing: 2px; font-size: 12px; width: 100%; }
table.heat th { font-weight: normal; color: var(--text-secondary); text-align: left; padding: 2px 4px; vertical-align: bottom; }
table.heat th.cond { text-align: center; width: 9%; }
table.heat td { padding: 2px 4px; white-space: nowrap; }
table.heat td.cell { text-align: center; border-radius: 4px; cursor: pointer; font-variant-numeric: tabular-nums; color: var(--text-secondary); }
table.heat td.cell.sel { outline: 2px solid var(--text-primary); }
table.heat tr.group td { padding-top: 10px; font-weight: bold; color: var(--text-primary); }
table.heat tr.foot td { padding-top: 8px; color: var(--text-primary); text-align: center; }
.pred { color: var(--text-secondary); }
.controls { display: flex; flex-wrap: wrap; gap: 8px 16px; align-items: center; margin: 8px 0; }
.controls label { color: var(--text-secondary); }
.controls select, .controls button { font: inherit; padding: 3px 8px; border-radius: 6px; border: 1px solid var(--axis);
  background: var(--surface-1); color: var(--text-primary); cursor: pointer; }
.controls button.on { background: var(--text-primary); color: var(--surface-1); border-color: var(--text-primary); }
.seg { display: inline-flex; gap: 4px; }
.legend { display: flex; flex-wrap: wrap; gap: 4px 16px; color: var(--text-secondary); font-size: 12px; margin: 2px 0 0 64px; }
.legend span::before { content: ''; display: inline-block; width: 14px; height: 3px; border-radius: 2px; margin-right: 6px; vertical-align: middle; background: var(--c); }
.legend span.dot::before { width: 8px; height: 8px; border-radius: 50%; }
.legend span.box::before { width: 12px; height: 10px; border-radius: 2px; }
.legend span.dash::before { height: 0; border-top: 2px dashed var(--c); background: none; }
.two { display: grid; grid-template-columns: 1fr 1fr; gap: 16px; }
svg.chart { display: block; background: var(--surface-1); border-radius: 6px; }
svg text { font-size: 11px; fill: var(--text-secondary); }
svg .gridline { stroke: var(--grid); stroke-width: 1; }
svg .axis { stroke: var(--axis); stroke-width: 1; }
svg .zero { stroke: var(--text-secondary); stroke-width: 1; }
svg .lead { fill: var(--lead); }
svg .ln { fill: none; stroke-width: 2; stroke-linejoin: round; }
svg .ln.s1 { stroke: var(--series-1); } svg .ln.s2 { stroke: var(--series-2); }
svg .ref { stroke: var(--text-secondary); stroke-width: 1; stroke-dasharray: 4 3; }
svg .border { stroke: var(--text-secondary); stroke-width: 1; }
svg .rev { fill: var(--critical); stroke: var(--surface-1); stroke-width: 2; }
svg .bar-pos { fill: var(--neutral); } svg .bar-neg { fill: var(--critical); }
svg .pt { fill: var(--series-1); stroke: var(--surface-1); stroke-width: 1; }
svg .pt.neg { fill: var(--critical); }
svg .cross { stroke: var(--text-primary); stroke-width: 1; opacity: 0.5; }
svg .faded { opacity: 0.35; }
/* s の式の塗り分け（グラフの背景。線や点より薄くする） */
.viz-root { --rg0: rgba(0,184,148,0.16); --rg1: rgba(242,166,0,0.24); --rg2: rgba(106,76,226,0.14); }
svg .rg0 { fill: var(--rg0); } svg .rg1 { fill: var(--rg1); } svg .rg2 { fill: var(--rg2); }
#regimeLegend { margin: 0 0 8px 0; }
#regimeLegend.off { visibility: hidden; }
.tip { position: fixed; pointer-events: none; background: var(--surface-1); color: var(--text-primary);
  border: 1px solid var(--border); border-radius: 6px; padding: 6px 10px; font-size: 12px;
  box-shadow: 0 2px 8px rgba(0,0,0,0.15); z-index: 10; font-variant-numeric: tabular-nums; }
.tip b { font-weight: 600; }
.tip .row { display: flex; justify-content: space-between; gap: 16px; }
.tip .row span:first-child { color: var(--text-secondary); }
.stat { font-variant-numeric: tabular-nums; }
.stat strong { font-size: 16px; }
</style>
</head>
<body class='viz-root'>
<main>
<h1>頭と視界が逆向きに動くフレーム（Δr·Δv &lt; 0）の機械的サンプリング</h1>
<p class='sub' id='settings'></p>

<h2>1. 調べ方と理論での予想</h2>
<div class='card'>
<ul>
<li>仮想の時刻 t = 0, Δt, 2Δt, … で仮想の頭の向き r を作り、本番と同じ計算（5フレーム平均の ω → 傾き s → 幅 → ベジェ込みの写像 v）に通しました。実機は使っていません。</li>
<li>各フレームで Δr = rₙ − rₙ₋₁、Δv = vₙ − vₙ₋₁ を求め、<b>Δr·Δv &lt; 0</b>（頭と視界が逆向きに動いた）のフレームを数えました。頭が止まっているフレーム（Δr = 0）は数えません。</li>
<li>動きはどれも、その領域の端から端まで動きます。定速は同じ速さのまま、加速は止まった状態から ω_max まで、減速は ω_max から止まるまで、一定の角加速度 α で動きます。</li>
<li>ω は直近5フレームの速さの平均なので、計算の最初のフレームは過去のデータが無く ω = 0 になります。そこで、領域に入る前から同じ動きを <span id='leadin'></span> 計算し、領域に入る時点で平均がそろうようにしています（助走。グラフの灰色の部分で、数えません）。グラフでは、ω がまだ計算できない最初の1フレームを省いています。</li>
<li><b>理論での予想</b>：s の変化による項は k·α に比例するので、定速（α = 0）では反転しません。
右向きでは、手前で減速、奥で加速、見どころの奥側で加速・手前側で減速のときに反転が起こりえます。左向きでは加速と減速が入れ替わります。
ただし「起こりうる」は、α が十分大きいときに限ります。</li>
</ul>
</div>

<h2>2. 反転したフレームの数（一覧）</h2>
<p class='note'>数字は、反転したフレームの数です（数えたフレームのうち Δr·Δv &lt; 0 だったもの）。色の濃さは、下のボタンで「反転したフレームの割合」と「逆向きの |Δv| の最大（1フレームで視界が逆に動いた角度）」を切り替えられます。セルにカーソルを当てると詳細を、押すと下のグラフを表示します。</p>
<div class='controls'><label>色の濃さの基準</label><span class='seg' id='segH'></span></div>
<div class='card'><div id='heat'></div></div>

<h2>3. 1回の計算のグラフ</h2>
<div class='controls'>
  <label>条件 <select id='selC'></select></label>
  <span class='seg' id='segG'></span>
  <span class='seg' id='segD'></span>
  <label>動き <select id='selM'></select></label>
  <label><input type='checkbox' id='chkRegime' checked> s の式で塗り分ける</label>
</div>
<div class='legend' id='regimeLegend'><span class='box' style='--c: var(--rg0)'>s = s₀（|ω| ≥ ω₀。先行研究は常にこれ）</span><span class='box' style='--c: var(--rg1)'>s = s₀ − k(|ω| − ω₀)（ω_L &lt; |ω| &lt; ω₀。s が変わる）</span><span class='box' style='--c: var(--rg2)'>s = 1（|ω| ≤ ω_L）</span></div>
<div class='card'>
  <p class='stat' id='runinfo'></p>
  <h3>頭の向き r と視界の向き v</h3>
  <div id='chartRV'></div>
  <div class='legend'><span style='--c: var(--series-1)'>r（頭の向き）</span><span style='--c: var(--series-2)'>v（視界の向き）</span><span class='dot' style='--c: var(--critical)'>反転したフレーム</span><span class='box' style='--c: var(--lead)'>助走（数えない）</span></div>
  <h3>Δr·Δv（フレームごと）</h3>
  <div id='chartP'></div>
  <div class='legend'><span class='box' style='--c: var(--neutral)'>Δr·Δv ≥ 0（同じ向き）</span><span class='box' style='--c: var(--critical)'>Δr·Δv &lt; 0（逆向き。値が小さくても下端の印で示す）</span></div>
  <div class='two'>
    <div><h3>角速度の大きさ |ω|（5フレーム平均）</h3><div id='chartW'></div>
      <div class='legend'><span style='--c: var(--series-1)'>|ω|</span><span class='dash' style='--c: var(--text-secondary)'>s が変わる範囲の両端</span></div></div>
    <div><h3>傾き s</h3><div id='chartS'></div>
      <div class='legend'><span style='--c: var(--series-1)'>s</span></div></div>
  </div>
  <h3>フレームごとの見かけの傾き Δv/Δr と頭の向き r</h3>
  <p class='note'>負の点（赤）が、頭と逆向きに視界が動いたフレームです。実線は領域の端、破線は見どころの方向 φ と、見どころの区間の境目（この計算の中の s の最小・最大のとき）です。</p>
  <div id='chartR'></div>
  <div class='legend'><span class='dot' style='--c: var(--series-1)'>Δv/Δr ≥ 0</span><span class='dot' style='--c: var(--critical)'>Δv/Δr &lt; 0（反転）</span><span>▲▼ 縦軸の範囲（±3）の外の値（カーソルを当てると実際の値）</span></div>
</div>
</main>
<div id='tip' class='tip' hidden></div>
<script>
const DATA = /*DATA*/;
</script>
<script>
(function () {
  const NS = 'http://www.w3.org/2000/svg';
  const S = DATA.settings;
  const byKey = new Map();
  DATA.runs.forEach(run => byKey.set(key(run.c, run.g, run.m, run.d), run));
  function key(c, g, m, d) { return c + '-' + g + '-' + m + '-' + d; }
  const state = { c: 0, g: 0, m: 0, d: 0 };
  let heatBy = 0; // 0：反転したフレームの割合、1：逆向きの |Δv| の最大
  const maxBack = Math.max(1e-9, ...DATA.runs.map(r => r.bmax));

  function el(tag, attrs, parent) {
    const e = document.createElementNS(NS, tag);
    for (const k in attrs) e.setAttribute(k, attrs[k]);
    if (parent) parent.appendChild(e);
    return e;
  }
  function text(tag, attrs, s, parent) { const e = el(tag, attrs, parent); e.textContent = s; return e; }
  function html(tag, cls, s, parent) {
    const e = document.createElement(tag);
    if (cls) e.className = cls;
    if (s !== undefined && s !== null) e.textContent = s;
    if (parent) parent.appendChild(e);
    return e;
  }
  function fmt(x, d) { if (Math.abs(x) < 0.5 * Math.pow(10, -d)) x = 0; return x.toFixed(d); }
  function sig(x) { if (x === 0) return '0'; const a = Math.abs(x); return a >= 0.01 && a < 1e4 ? x.toFixed(4) : x.toExponential(3); }
  function ticks(min, max, n) {
    const span = max - min || 1, raw = span / n, mag = Math.pow(10, Math.floor(Math.log10(raw))), e = raw / mag;
    const step = (e >= 7.5 ? 10 : e >= 3.5 ? 5 : e >= 1.5 ? 2 : 1) * mag, out = [];
    for (let v = Math.ceil(min / step - 1e-9) * step; v <= max + step * 1e-9; v += step) out.push(+v.toFixed(10));
    return out;
  }
  function extent(arrs, pad, includeZero) {
    let lo = Infinity, hi = -Infinity;
    arrs.forEach(a => a.forEach(v => { if (v < lo) lo = v; if (v > hi) hi = v; }));
    if (includeZero) { lo = Math.min(lo, 0); hi = Math.max(hi, 0); }
    if (!isFinite(lo)) { lo = 0; hi = 1; }
    if (hi - lo < 1e-9) { lo -= 1; hi += 1; }
    const p = (hi - lo) * pad;
    return [lo - p, hi + p];
  }
  function condLabel(c) { return DATA.conditions[c].name; }
  // α は領域の長さで変わるので、領域 g を受け取って、その領域での値を表示する
  function motionLabel(mi, g) {
    const m = DATA.motions[mi], a = m.alpha[g];
    if (m.kind === '定速') return '定速 ' + m.speed + '°/秒';
    if (m.kind === '加速') return '加速 0→' + m.speed + '°/秒（α ' + a + '°/秒²）';
    return '減速 ' + m.speed + '→0°/秒（α ' + a + '°/秒²）';
  }

  // ---------- ツールチップ ----------
  const tip = document.getElementById('tip');
  function showTip(ev, title, rows) {
    tip.textContent = '';
    html('b', null, title, tip);
    rows.forEach(r => { const row = html('div', 'row', null, tip); html('span', null, r[0], row); html('span', null, r[1], row); });
    tip.hidden = false;
    const w = tip.offsetWidth, h = tip.offsetHeight;
    let x = ev.clientX + 14, y = ev.clientY + 14;
    if (x + w > window.innerWidth - 4) x = ev.clientX - w - 14;
    if (y + h > window.innerHeight - 4) y = ev.clientY - h - 14;
    tip.style.left = x + 'px'; tip.style.top = y + 'px';
  }
  function hideTip() { tip.hidden = true; }

  // ---------- 設定の説明 ----------
  document.getElementById('settings').textContent =
    'φ = ' + S.phi + '°、w = ' + S.width + '°、L = ' + S.L + '、s₀ = ' + S.s0 + '、ω₀ = ' + S.omega0 + '°/秒、ω の平均 N = ' + S.N +
    ' フレーム、Δt = 1/' + Math.round(1 / S.dt) + ' 秒（' + (S.dt * 1000).toFixed(1) + ' ms）。条件 ' + DATA.conditions.length +
    ' × 領域 ' + DATA.regions.length + ' × 向き 2 × 動き ' + DATA.motions.length + ' = ' + DATA.runs.length + ' 回の計算。';
  document.getElementById('leadin').textContent = S.leadInFrames + ' フレーム（約 ' + S.leadIn.toFixed(3) + ' 秒）';

  // ---------- 一覧（ヒートマップの表） ----------
  function buildHeat() {
    const box = document.getElementById('heat');
    box.textContent = '';
    const table = html('table', 'heat', null, box);
    const hr = html('tr', null, null, table);
    html('th', null, '動き', hr); html('th', null, '予想', hr);
    DATA.conditions.forEach(c => html('th', 'cond', c.name, hr));
    const totals = DATA.conditions.map(() => 0);
    DATA.regions.forEach((rg, g) => {
      [0, 1].forEach(d => {
        const gr = html('tr', 'group', null, table);
        const td = html('td', null, rg.name + '（' + rg.start + '〜' + rg.end + '°）・' + DATA.directions[d], gr);
        td.colSpan = 2 + DATA.conditions.length;
        DATA.motions.forEach((m, mi) => {
          const tr = html('tr', null, null, table);
          html('td', null, motionLabel(mi, g), tr);
          const any = byKey.get(key(0, g, mi, d));
          html('td', 'pred', any && any.pred ? '起こりうる' : '起きない', tr);
          DATA.conditions.forEach((c, ci) => {
            const run = byKey.get(key(ci, g, mi, d));
            const cell = html('td', 'cell', String(run.rev), tr);
            if (run.rev > 0) {
              totals[ci]++;
              const frac = heatBy === 0 ? Math.min(1, 2 * run.rev / Math.max(1, run.n)) : run.bmax / maxBack;
              const a = 0.2 + 0.8 * frac;
              cell.style.background = 'rgba(220,60,61,' + a.toFixed(3) + ')';
              cell.style.color = a > 0.55 ? '#ffffff' : 'var(--text-primary)';
              cell.style.fontWeight = '600';
            }
            cell.dataset.k = key(ci, g, mi, d);
            cell.addEventListener('pointermove', ev => showTip(ev, condLabel(ci), [
              ['領域・向き', rg.name + '・' + DATA.directions[d]], ['動き', motionLabel(mi, g)],
              ['反転したフレーム', run.rev + ' / ' + run.n], ['逆向きの |Δv| の合計', fmt(run.bsum, 4) + '°'],
              ['逆向きの |Δv| の最大', fmt(run.bmax, 4) + '°'], ['連続の最長', run.run + ' フレーム']]));
            cell.addEventListener('pointerleave', hideTip);
            cell.addEventListener('click', () => { Object.assign(state, { c: ci, g: g, m: mi, d: d }); syncControls(); render();
              document.getElementById('runinfo').scrollIntoView({ behavior: 'smooth', block: 'start' }); });
          });
        });
      });
    });
    const fr = html('tr', 'foot', null, table);
    const ft = html('td', null, '反転が1フレームでもあった計算の数', fr); ft.colSpan = 2; ft.style.textAlign = 'left';
    totals.forEach(t => html('td', null, t + ' / ' + (DATA.regions.length * 2 * DATA.motions.length), fr));
  }
  function buildHeatToggle() {
    const seg = document.getElementById('segH');
    ['反転したフレームの割合', '逆向きの |Δv| の最大'].forEach((label, i) => {
      const bt = html('button', i === heatBy ? 'on' : null, label, seg);
      bt.addEventListener('click', () => { heatBy = i; seg.querySelectorAll('button').forEach((b, j) => b.classList.toggle('on', j === i)); buildHeat(); markSelected(); });
    });
  }
  function markSelected() {
    document.querySelectorAll('td.cell').forEach(td => td.classList.toggle('sel', td.dataset.k === key(state.c, state.g, state.m, state.d)));
  }

  // ---------- 操作 ----------
  function buildControls() {
    const selC = document.getElementById('selC');
    DATA.conditions.forEach((c, i) => { const o = html('option', null, c.name, selC); o.value = i; });
    selC.addEventListener('change', () => { state.c = +selC.value; render(); });
    const selM = document.getElementById('selM');
    DATA.motions.forEach((m, i) => { const o = html('option', null, motionLabel(i, state.g), selM); o.value = i; });
    selM.addEventListener('change', () => { state.m = +selM.value; render(); });
    const segG = document.getElementById('segG');
    DATA.regions.forEach((rg, g) => { const bt = html('button', null, rg.name, segG); bt.addEventListener('click', () => { state.g = g; syncControls(); render(); }); });
    const segD = document.getElementById('segD');
    DATA.directions.forEach((dn, d) => { const bt = html('button', null, dn, segD); bt.addEventListener('click', () => { state.d = d; syncControls(); render(); }); });
    // s の式で塗り分けるかどうか（チェックを外すと塗りと凡例を消す）
    const chk = document.getElementById('chkRegime');
    chk.addEventListener('change', () => {
      showRegime = chk.checked;
      document.getElementById('regimeLegend').classList.toggle('off', !showRegime);
      render();
    });
  }
  function syncControls() {
    document.getElementById('selC').value = state.c;
    // 動きの選択肢の α を、いま選んでいる領域の値に書き換える
    document.querySelectorAll('#selM option').forEach((o, i) => { o.textContent = motionLabel(i, state.g); });
    document.getElementById('selM').value = state.m;
    document.querySelectorAll('#segG button').forEach((b, i) => b.classList.toggle('on', i === state.g));
    document.querySelectorAll('#segD button').forEach((b, i) => b.classList.toggle('on', i === state.d));
  }

  // ---------- グラフの枠 ----------
  function frame(id, height, xr, yr, xLabel, yLabel) {
    const box = document.getElementById(id);
    box.textContent = '';
    const W = Math.max(320, box.clientWidth), H = height, m = { l: 64, r: 16, t: 10, b: 38 };
    const svg = el('svg', { width: W, height: H, viewBox: '0 0 ' + W + ' ' + H, class: 'chart' }, box);
    const x = v => m.l + (v - xr[0]) / (xr[1] - xr[0]) * (W - m.l - m.r);
    const y = v => H - m.b - (v - yr[0]) / (yr[1] - yr[0]) * (H - m.t - m.b);
    ticks(yr[0], yr[1], 4).forEach(v => {
      el('line', { x1: m.l, x2: W - m.r, y1: y(v), y2: y(v), class: 'gridline' }, svg);
      text('text', { x: m.l - 6, y: y(v) + 4, 'text-anchor': 'end' }, String(v), svg);
    });
    ticks(xr[0], xr[1], Math.max(3, Math.floor(W / 110))).forEach(v => {
      text('text', { x: x(v), y: H - m.b + 15, 'text-anchor': 'middle' }, String(v), svg);
    });
    el('line', { x1: m.l, x2: W - m.r, y1: H - m.b, y2: H - m.b, class: 'axis' }, svg);
    text('text', { x: (m.l + W - m.r) / 2, y: H - 4, 'text-anchor': 'middle' }, xLabel, svg);
    text('text', { x: 12, y: (m.t + H - m.b) / 2, 'text-anchor': 'middle', transform: 'rotate(-90 12 ' + (m.t + H - m.b) / 2 + ')' }, yLabel, svg);
    const plot = el('g', {}, svg);
    return { svg, plot, x, y, W, H, m, xr, yr };
  }
  function path(f, xs, ys, from, cls) {
    let d = '';
    for (let i = from; i < xs.length; i++) d += (d ? 'L' : 'M') + f.x(xs[i]).toFixed(1) + ' ' + f.y(ys[i]).toFixed(1);
    return el('path', { d: d, class: cls }, f.plot);
  }

  // ---------- 1回の計算を描く ----------
  let timeCharts = [];
  let showRegime = true; // s の式で塗り分けるか
  const regimeNames = ['s = s₀（|ω| ≥ ω₀）', 's = s₀ − k(|ω| − ω₀)（ω_L < |ω| < ω₀）', 's = 1（|ω| ≤ ω_L）'];
  function render() {
    markSelected();
    const run = byKey.get(key(state.c, state.g, state.m, state.d));
    const cond = DATA.conditions[state.c], rg = DATA.regions[state.g];
    const n = run.r.length, t = run.r.map((_, i) => i * S.dt), tEnd = t[n - 1];
    const rev = run.r.map((_, i) => i >= run.e && run.dr[i] !== 0 && run.dr[i] * run.dv[i] < 0);

    const info = document.getElementById('runinfo');
    info.textContent = '';
    html('span', null, cond.name + '／' + rg.name + '（' + rg.start + '〜' + rg.end + '°）・' + DATA.directions[state.d] + '／' + motionLabel(state.m, state.g) + '　', info);
    html('span', null, '反転したフレーム ', info);
    html('strong', null, String(run.rev), info);
    html('span', null, ' / ' + run.n + '　逆向きの |Δv| の合計 ' + fmt(run.bsum, 4) + '°・最大 ' + fmt(run.bmax, 4) + '°・連続の最長 ' + run.run + ' フレーム', info);

    timeCharts = [];
    // 最初のフレームは、過去のデータが無いので ω = 0 になり、s と v も本来の値ではない。
    // そのため、グラフは 2 フレーム目（番号 1）から描く。
    const xr = [t[1], tEnd];
    // ---- s の式の種類（フレームごと）----
    //   0：s = s₀ で一定（|ω| ≥ ω₀。先行研究は常にこれ）
    //   1：s = s₀ − k(|ω| − ω₀)（ω_L < |ω| < ω₀。s が ω とともに変わる）
    //   2：s = 1 で一定（|ω| ≤ ω_L）
    // ω は5フレーム平均の値（実際に s の計算に使った値）で判定する。
    const regime = run.w.map(w => {
      if (!cond.dynamic) return 0;
      const a = Math.abs(w);
      return a >= S.omega0 ? 0 : a <= cond.omegaL ? 2 : 1;
    });
    // 同じ種類が続くフレームをまとめて、背景の帯を描く。span(i, j) は、フレーム i〜j が占める横軸の範囲 [左, 右]
    function bands(f, from, span) {
      if (!showRegime) return;
      for (let i = from; i < n;) {
        let j = i;
        while (j + 1 < n && regime[j + 1] === regime[i]) j++;
        const s = span(i, j), a = Math.max(f.xr[0], s[0]), b = Math.min(f.xr[1], s[1]);
        if (b > a) el('rect', { x: f.x(a), y: f.m.t, width: f.x(b) - f.x(a), height: f.H - f.m.t - f.m.b, class: 'rg' + regime[i] }, f.plot);
        i = j + 1;
      }
    }
    const timeSpan = (i, j) => [t[i] - S.dt / 2, t[j] + S.dt / 2];
    // 助走の灰色の帯は、塗り分けの上に重ねる（塗り分けを先に描く）
    function lead(f) {
      bands(f, 1, timeSpan);
      el('rect', { x: f.x(t[1]), y: f.m.t, width: Math.max(0, f.x(S.leadIn) - f.x(t[1])), height: f.H - f.m.t - f.m.b, class: 'lead' }, f.plot);
    }

    // r と v
    const f1 = frame('chartRV', 240, xr, extent([run.r.slice(1), run.v.slice(1)], 0.06), '時刻 t [秒]', '角度 [度]');
    lead(f1);
    path(f1, t, run.r, 1, 'ln s1');
    path(f1, t, run.v, 1, 'ln s2');
    run.v.forEach((v, i) => { if (rev[i]) el('circle', { cx: f1.x(t[i]), cy: f1.y(v), r: 4, class: 'rev' }, f1.plot); });
    timeCharts.push(f1);

    // Δr·Δv
    const prod = run.dr.map((d, i) => d * run.dv[i]);
    const f2 = frame('chartP', 170, xr, extent([prod], 0.08, true), '時刻 t [秒]', 'Δr·Δv [度²]');
    lead(f2);
    const bw = Math.max(1, (f2.x(S.dt) - f2.x(0)) * 0.7);
    prod.forEach((p, i) => {
      if (i === 0) return;
      const y0 = f2.y(0), y1 = f2.y(p);
      const r = el('rect', { x: f2.x(t[i]) - bw / 2, y: Math.min(y0, y1), width: bw, height: Math.max(0.5, Math.abs(y1 - y0)), class: p < 0 ? 'bar-neg' : 'bar-pos' }, f2.plot);
      if (i < run.e) r.classList.add('faded');
    });
    el('line', { x1: f2.m.l, x2: f2.W - f2.m.r, y1: f2.y(0), y2: f2.y(0), class: 'zero' }, f2.plot);
    rev.forEach((on, i) => { if (on) el('rect', { x: f2.x(t[i]) - 2, y: f2.H - f2.m.b - 6, width: 4, height: 6, rx: 1, class: 'bar-neg' }, f2.plot); });
    timeCharts.push(f2);

    // |ω|
    const absW = run.w.map(Math.abs);
    const wr = extent([absW.slice(1), [0, S.omega0 * 1.1]], 0.05);
    const f3 = frame('chartW', 170, xr, wr, '時刻 t [秒]', '|ω| [度/秒]');
    lead(f3);
    if (cond.dynamic) {
      [cond.omegaL, S.omega0].forEach(v => {
        el('line', { x1: f3.m.l, x2: f3.W - f3.m.r, y1: f3.y(v), y2: f3.y(v), class: 'ref' }, f3.plot);
        // ω₀ のラベルは右上、ω_L のラベルは左下に置く（線が近くても重ならないように）
        const top = v === S.omega0;
        text('text', { x: top ? f3.W - f3.m.r - 4 : f3.m.l + 4, y: f3.y(v) + (top ? -4 : 12), 'text-anchor': top ? 'end' : 'start' }, (top ? 'ω₀ ' : 'ω_L ') + v, f3.plot);
      });
    }
    path(f3, t, absW, 1, 'ln s1');
    timeCharts.push(f3);

    // s
    const f4 = frame('chartS', 170, xr, [Math.min(S.s0, ...run.s.slice(1)) - 0.05, 1.05], '時刻 t [秒]', '傾き s');
    lead(f4);
    path(f4, t, run.s, 1, 'ln s1');
    timeCharts.push(f4);

    // 時間のグラフの十字線とツールチップ
    timeCharts.forEach(f => {
      f.cross = el('line', { y1: f.m.t, y2: f.H - f.m.b, class: 'cross', visibility: 'hidden' }, f.svg);
      f.svg.addEventListener('pointermove', ev => {
        const rect = f.svg.getBoundingClientRect();
        const px = ev.clientX - rect.left;
        const tv = f.xr[0] + (px - f.m.l) / (f.W - f.m.l - f.m.r) * (f.xr[1] - f.xr[0]);
        const i = Math.max(1, Math.min(n - 1, Math.round(tv / S.dt)));
        timeCharts.forEach(g => { g.cross.setAttribute('x1', g.x(t[i])); g.cross.setAttribute('x2', g.x(t[i])); g.cross.setAttribute('visibility', 'visible'); });
        showTip(ev, 'フレーム ' + i + (i < run.e ? '（助走）' : '') + (rev[i] ? '　反転' : ''), [
          ['t', fmt(t[i], 4) + ' 秒'], ['r', fmt(run.r[i], 3) + '°'], ['v', fmt(run.v[i], 3) + '°'],
          ['|ω|', fmt(absW[i], 2) + '°/秒'], ['s', fmt(run.s[i], 4)], ['s の式', regimeNames[regime[i]]],
          ['Δr', sig(run.dr[i]) + '°'], ['Δv', sig(run.dv[i]) + '°'], ['Δr·Δv', sig(prod[i])]]);
      });
      f.svg.addEventListener('pointerleave', () => { hideTip(); timeCharts.forEach(g => g.cross.setAttribute('visibility', 'hidden')); });
    });

    // Δv/Δr と r
    const pts = [];
    for (let i = Math.max(1, run.e); i < n; i++) if (run.dr[i] !== 0) pts.push({ i: i, r: (run.r[i] + run.r[i - 1]) / 2, q: run.dv[i] / run.dr[i] });
    const sEval = run.s.slice(run.e);
    const sMin = sEval.length ? Math.min(...sEval) : S.s0, sMax = sEval.length ? Math.max(...sEval) : S.s0;
    const half = s => (!cond.dynamic ? S.width / (2 * S.s0) : cond.width === 'r' ? S.width / (2 * S.s0) : S.width / (2 * s));
    const edges = [S.phi - half(sMin), S.phi + half(sMin), S.phi - half(sMax), S.phi + half(sMax)];
    // 止まる直前は Δr がとても小さく Δv/Δr が大きく振れるので、縦軸は ±Q で切る（切った点は三角で示す）
    const Q = 3, clip = q => Math.max(-Q, Math.min(Q, q));
    const f5 = frame('chartR', 240, [rg.start - 4, rg.end + 4], extent([pts.map(p => clip(p.q))], 0.1, true), '頭の向き r [度]', 'Δv/Δr');
    // 塗り分け：フレーム i〜j の間に頭が動いた範囲（r[i−1]〜r[j]）。数えるフレーム（領域に入った後）だけ
    bands(f5, run.e + 1, (i, j) => [Math.min(run.r[i - 1], run.r[j]), Math.max(run.r[i - 1], run.r[j])]);
    [rg.start, rg.end].forEach(v => el('line', { x1: f5.x(v), x2: f5.x(v), y1: f5.m.t, y2: f5.H - f5.m.b, class: 'border' }, f5.plot));
    [S.phi].concat(edges).forEach(v => { if (v > f5.xr[0] && v < f5.xr[1]) el('line', { x1: f5.x(v), x2: f5.x(v), y1: f5.m.t, y2: f5.H - f5.m.b, class: 'ref' }, f5.plot); });
    if (S.phi > f5.xr[0] && S.phi < f5.xr[1]) text('text', { x: f5.x(S.phi) + 4, y: f5.m.t + 12 }, 'φ', f5.plot);
    el('line', { x1: f5.m.l, x2: f5.W - f5.m.r, y1: f5.y(0), y2: f5.y(0), class: 'zero' }, f5.plot);
    pts.forEach(p => {
      const cls = p.q < 0 ? 'pt neg' : 'pt', cx = f5.x(p.r), cy = f5.y(clip(p.q));
      if (Math.abs(p.q) <= Q) { el('circle', { cx: cx, cy: cy, r: 4, class: cls }, f5.plot); return; }
      const s = p.q > 0 ? -1 : 1; // 上に切ったら上向き、下に切ったら下向きの三角
      el('path', { d: 'M' + (cx - 5) + ' ' + (cy + s * 4) + 'L' + (cx + 5) + ' ' + (cy + s * 4) + 'L' + cx + ' ' + (cy - s * 5) + 'Z', class: cls }, f5.plot);
    });
    f5.svg.addEventListener('pointermove', ev => {
      if (!pts.length) return;
      const rect = f5.svg.getBoundingClientRect(), px = ev.clientX - rect.left;
      let best = pts[0], bd = Infinity;
      pts.forEach(p => { const dd = Math.abs(f5.x(p.r) - px); if (dd < bd) { bd = dd; best = p; } });
      const i = best.i;
      showTip(ev, 'フレーム ' + i + (best.q < 0 ? '　反転' : ''), [
        ['r', fmt(run.r[i], 3) + '°'], ['Δv/Δr', sig(best.q)], ['Δr', sig(run.dr[i]) + '°'], ['Δv', sig(run.dv[i]) + '°'],
        ['|ω|', fmt(absW[i], 2) + '°/秒'], ['s', fmt(run.s[i], 4)], ['s の式', regimeNames[regime[i]]]]);
    });
    f5.svg.addEventListener('pointerleave', hideTip);
  }

  buildHeatToggle();
  buildHeat();
  buildControls();
  // 最初は、動的制御で反転があった最初の計算を表示する（無ければ一番上）
  const first = DATA.runs.find(r => DATA.conditions[r.c].dynamic && r.rev > 0) || DATA.runs[0];
  Object.assign(state, { c: first.c, g: first.g, m: first.m, d: first.d });
  syncControls();
  render();
  let timer = 0;
  window.addEventListener('resize', () => { clearTimeout(timer); timer = setTimeout(render, 150); });
})();
</script>
</body>
</html>
";
    }
}
