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
                    List<SamplingMotion> motions = ReversalSampling.DefaultMotions(regions[g], direction, settings);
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
        public static List<SamplingRun> Write(string folder, SamplingSettings settings, IList<float> influences,
            IList<HeadRecording> recordings = null, bool placeholder = false)
        {
            Directory.CreateDirectory(folder);
            List<SamplingRun> runs = RunAll(settings, influences);
            var utf8Bom = new UTF8Encoding(true); // Excel で文字化けしないように BOM を付ける
            File.WriteAllText(Path.Combine(folder, "summary.csv"), BuildSummaryCsv(runs, settings.Phi), utf8Bom);
            File.WriteAllText(Path.Combine(folder, "frames.csv"), BuildFramesCsv(runs, settings), utf8Bom);
            // 6章（実測の傾向をもとにしたモデル）。実測のデータは使わないので、report.html に埋め込む
            ModelResult modelResult = ModelReport.Run(settings, new ModelSettings(), ReversalSampling.DefaultConditions(influences));
            File.WriteAllText(Path.Combine(folder, "model_summary.csv"), ModelReport.BuildCsv(modelResult), utf8Bom);
            File.WriteAllText(Path.Combine(folder, "model_sets.csv"), ModelReport.BuildSetCsv(modelResult), utf8Bom);
            File.WriteAllText(Path.Combine(folder, "report.html"), BuildHtml(runs, settings, influences, modelResult), new UTF8Encoding(false));
            // 5章（実測の頭の動きを使った模擬）のデータは別のファイル。記録が無ければ「データなし」を書く
            File.WriteAllText(Path.Combine(folder, ReplayReport.DataFileName),
                ReplayReport.BuildDataScript(recordings, settings, ReversalSampling.DefaultConditions(influences), placeholder),
                new UTF8Encoding(false));
            return runs;
        }

        // =================================================================
        // 理論での予想
        // =================================================================

        /// <summary>
        /// 導出した式から予想される「反転が起こりうるか」を返します（領域が φ の手前・奥・またぐ、のどれかで決まります）。
        /// <para>
        /// 視界の角速度は ω_v = (区間の傾き)·ω_r + (s の変化による項) で、s の変化による項は k·α に比例します。
        /// 右向き（ω_r &gt; 0）では s の変化による項が負のときに反転しうるので、
        /// 手前は減速、奥は加速、見どころは奥側（r &gt; φ）で加速・手前側（r &lt; φ）で減速のときです。
        /// 左向きは符号が逆になり、手前は加速、奥は減速、見どころはどちらも起こりうる、になります。
        /// 定速（α = 0）では起こりません。
        /// </para>
        /// </summary>
        public static bool PredictsReversal(SamplingRegion region, float phi, MotionKind kind, TurnDirection direction)
        {
            if (kind == MotionKind.Constant) return false;
            if (region.Start < phi && region.End > phi) return true; // φ をまたぐ領域：手前側と奥側で符号が変わるので、加速でも減速でも起こりうる
            bool accelerate = kind == MotionKind.Accelerate;
            bool near = region.End <= phi; // 領域全体が φ より手前にある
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
        public static string BuildSummaryCsv(List<SamplingRun> runs, float phi)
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
                 .Append(PredictsReversal(m.Region, phi, m.Kind, m.Direction) ? "起こりうる" : "起きない").Append(',')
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
            b.AppendLine("condition,width_reference,influence_k,region,direction,motion,speed_deg_per_s,frame,t_s,r_deg,omega_deg_per_s,s,v_deg,dr_deg,dv_deg,dr_dv,omega_r_deg_per_s,omega_v_deg_per_s,evaluated,reversed");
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
                     .Append((f.DeltaR / settings.TimeStep).ToString("G7", Inv)).Append(',')
                     .Append((f.DeltaV / settings.TimeStep).ToString("G7", Inv)).Append(',')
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

        /// <summary>α の実測の結果を JSON にします（実測していなければ null）。</summary>
        private static void AppendMeasurement(StringBuilder b, MeasuredHeadMotion m)
        {
            if (m == null) { b.Append("null"); return; }
            void Floats(string name, float[] values)
            {
                b.Append(',').Append(name).Append(":[");
                for (int i = 0; i < values.Length; i++) { if (i > 0) b.Append(','); b.Append(F(values[i], "0.#")); }
                b.Append(']');
            }
            b.Append("{files:").Append(m.Files)
             .Append(",minOmega:").Append(F(m.MinOmega, "0.##"))
             .Append(",accN:").Append(m.AccelerationPeaks)
             .Append(",decN:").Append(m.DecelerationPeaks)
             .Append(",labels:[").Append(string.Join(",", Array.ConvertAll(m.Labels, Js))).Append(']');
            Floats("acc", m.AccelerationAlphas);
            Floats("dec", m.DecelerationAlphas);
            b.Append('}');
        }

        /// <summary>report.html の中身を作ります。</summary>
        public static string BuildHtml(List<SamplingRun> runs, SamplingSettings settings, IList<float> influences,
            ModelResult modelResult = null)
        {
            List<SamplingCondition> conditions = ReversalSampling.DefaultConditions(influences);
            SamplingRegion[] regions = ReversalSampling.DefaultRegions(settings.Phi);
            // 動きの種類と α は、どの領域でも同じ並び順・同じ値です。
            // ただし加速・減速のいちばん速いときの速さ ω_max = √(2αD) は領域の長さ D で変わる（見どころだけ 16°）ので、領域ごとに作っておきます。
            var motionsByRegion = new List<SamplingMotion>[regions.Length];
            for (int g = 0; g < regions.Length; g++) motionsByRegion[g] = ReversalSampling.DefaultMotions(regions[g], TurnDirection.Right, settings);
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
             .Append(",slightMax:").Append(F(ReversalSampling.SlightAlphas[ReversalSampling.SlightAlphas.Length - 1], "0.##"))
             .Append(",alphaSource:").Append(Js(settings.AlphaSource))
             .Append(",measured:");
            AppendMeasurement(b, settings.Measurement);
            b.Append("},conditions:[");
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
                 .Append(",end:").Append(F(regions[g].End, "0.###"))
                 // 見どころ（φ ± w/2）の中に収まる領域か。v 固定と r 固定の比べの表では扱いを分ける
                 .Append(",inside:").Append(regions[g].Start >= settings.Phi - settings.Width / 2f && regions[g].End <= settings.Phi + settings.Width / 2f ? 1 : 0).Append('}');
            }
            b.Append("],motions:[");
            for (int m = 0; m < motions.Count; m++)
            {
                if (m > 0) b.Append(',');
                b.Append("{kind:").Append(Js(KindName(motions[m].Kind)))
                 .Append(",alpha:").Append(F(motions[m].Alpha, "0.##"))
                 .Append(",speed:[");   // speed[g]：領域 g での速さ（定速は ω、加速・減速は ω_max。領域の順は regions と同じ）
                for (int g = 0; g < regions.Length; g++)
                {
                    if (g > 0) b.Append(',');
                    b.Append(F(motionsByRegion[g][m].Speed, "0.#"));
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
                 .Append(",pred:").Append(PredictsReversal(run.Motion.Region, settings.Phi, run.Motion.Kind, run.Motion.Direction) ? 1 : 0)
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

            return HtmlTemplate
                .Replace("/*REPLAY_HTML*/", ReplayReport.SectionHtml)
                .Replace("/*REPLAY_JS*/", ReplayReport.SectionScript)
                .Replace("/*MODEL_HTML*/", ModelReport.SectionHtml)
                .Replace("/*MODEL_JS*/", ModelReport.BuildScript(modelResult ??
                    ModelReport.Run(settings, new ModelSettings(), conditions)))
                .Replace("/*DATA*/", b.ToString());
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
  --series-1: #257de0; --series-2: #f47230; --series-3: #00b894; --neutral: #a6a6a6; --critical: #dc3c3d;
  --lead: rgba(11,11,11,0.05); --heat: 220,60,61;
}
@media (prefers-color-scheme: dark) {
  .viz-root {
    color-scheme: dark;
    --page: #0b0b0b; --surface-1: #191919; --text-primary: #efefef; --text-secondary: #9c9c9c;
    --grid: #303030; --axis: #474747; --border: rgba(255,255,255,0.10);
    --series-1: #338ced; --series-2: #e76624; --series-3: #00a888; --neutral: #6b6b6b; --critical: #dc3c3d;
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
svg .ln.s1 { stroke: var(--series-1); } svg .ln.s2 { stroke: var(--series-2); } svg .ln.s3 { stroke: var(--series-3); } svg .ln.n { stroke: var(--neutral); }
svg .revzone { fill: rgba(220,60,61,0.08); }
.eqrow { display: flex; flex-wrap: wrap; gap: 16px; align-items: flex-start; }
table.cmp { border-collapse: collapse; font-size: 12px; width: 100%; }
table.cmp th { font-weight: normal; color: var(--text-secondary); text-align: left; padding: 2px 6px; vertical-align: bottom; }
table.cmp th.grp { text-align: center; white-space: nowrap; border-bottom: 1px solid var(--border); }
table.cmp th.num, table.cmp td.num { text-align: right; font-variant-numeric: tabular-nums; }
table.cmp td { padding: 2px 6px; white-space: nowrap; border-top: 1px solid var(--border); }
table.cmp tbody tr { cursor: pointer; }
table.cmp tbody tr:hover td { background: var(--page); }
table.cmp td.worse { color: rgb(200,40,40); font-weight: bold; background: rgba(220,60,61,0.10); }
table.cmp tfoot td { font-weight: bold; color: var(--text-primary); border-top: 2px solid var(--border); padding-top: 4px; }
table.cmp tfoot tr.avg td { border-top: 1px solid var(--border); padding-top: 2px; padding-bottom: 8px; }
svg .diag { stroke: var(--text-secondary); stroke-width: 1; stroke-dasharray: 4 3; }
svg .paneltitle { font-size: 12px; font-weight: 600; fill: var(--text-primary, currentColor); }
svg .trail { fill: none; stroke: var(--text-secondary); stroke-width: 1; opacity: 0.4; }
svg .mk { stroke: var(--surface-1); stroke-width: 1.5; }
.legend svg { vertical-align: middle; margin-right: 6px; }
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
<li>動きはどれも、その領域の端から端まで動きます。定速は同じ速さのまま動きます。加速は止まった状態から一定の角加速度 α で速くなり、減速は α で遅くなって反対の端でちょうど止まります（いちばん速いときの速さは ω_max = √(2αD)、D は領域の長さ）。</li>
<li><b>角加速度 α の決め方</b>：<span id='alphaSource'></span></li>
<li>ω は直近5フレームの速さの平均なので、計算の最初のフレームは過去のデータが無く ω = 0 になります。そこで、領域に入る前から同じ動きを <span id='leadin'></span> 計算し、領域に入る時点で平均がそろうようにしています（助走。グラフの灰色の部分で、数えません）。グラフでは、ω がまだ計算できない最初の1フレームを省いています。</li>
<li><b>理論での予想</b>：s の変化による項は k·α に比例するので、定速（α = 0）では反転しません。
右向きでは、中心 φ より手前で減速、φ より奥で加速のときに反転が起こりえます（φ をまたぐ「見どころ」の領域は、奥側で加速・手前側で減速）。左向きでは加速と減速が入れ替わります。
「見どころ内・中心の手前／奥」は、見どころの中で中心から 5〜10° の所だけを動く領域です。ここで回し始め・回し終わると、中心をまたがないので反転が起こりえます。
ただし「起こりうる」は、α が十分大きいときに限ります。</li>
</ul>
</div>

<h2>2. 反転したフレームの数（一覧）</h2>
<p class='note'>数字は、反転したフレームの数です（数えたフレームのうち Δr·Δv &lt; 0 だったもの）。色の濃さは、下のボタンで「反転したフレームの割合」と「逆向きの |Δv| の最大（1フレームで視界が逆に動いた角度）」を切り替えられます。セルにカーソルを当てると詳細を、押すと下のグラフを表示します。</p>
<div class='controls'><label>色の濃さの基準</label><span class='seg' id='segH'></span></div>
<div class='card'><div id='heat'></div></div>

<h2>3. 反転したフレームの (Δr, Δv)（全部の計算）</h2>
<p class='note'>反転したフレームを、全部の計算から集めて1つの点にしました。横は頭が動いた角度 |Δr|、縦は視界が動いた角度 Δv（頭が回る向きを正）で、<b>下にあるほど視界が大きく逆に動き、右にあるほど頭が大きく動いています</b>。
たとえば (Δr, Δv) = (10, −1) と (1, −10) は、Δr·Δv ではどちらも −10 で区別できませんが、この図では右下の浅い所と左下の深い所に分かれます。
<b>縦と横は同じ倍率</b>（1° が同じ長さ）にして、左に幅を v で固定、右に r で固定を並べました（軸の範囲も同じ）。そのため、原点から点へ引いた線の傾きがそのまま −Δv/|Δr|（頭の動きに対して視界がどれだけ逆に動いたか）になり、原点からの距離が動きの大きさになります。点線は Δv = −|Δr|（視界が頭と同じ大きさだけ逆に動く）で、これより下は、視界が頭より大きく逆に動いたフレームです。色と形は影響度 k です。点を押すと、その計算のグラフ（下の4.）を表示します。</p>
<div class='card'><div id='chartAll' class='eqrow'></div><div class='legend' id='legendAll'></div></div>

<h3>v で固定と r で固定の比べ（組ごと）</h3>
<p class='note'>上の散布図では、v で固定と r で固定のどの点どうしが同じ動きなのか分からないので、同じ k・領域・向き・動きの組で、幅の固定だけが違う2つの計算を1行に並べました。どちらかで反転があった組だけを載せています。
見どころの中だけを動く領域（見どころ内・中心の手前／奥）は載せていません。見どころの中では v 固定と r 固定の写像が同じ式になり、結果も同じになるためです（反転したフレームの数は一致し、大きさの差は 0.003° 以下）。
逆向きの |Δv| の<b>平均</b>（「平均」の列）は、反転したフレーム1つあたりの値（合計 ÷ 反転したフレームの数）です。合計は反転したフレームが多いほど大きくなるので、1回の戻りの大きさは平均で比べてください。いちばん下の集計は、僅かな加減速（α = 5・10）と速い加減速（α = 500・750・1000）に分けています（値の大きさが何百倍も違い、混ぜると平均の意味がなくなるため）。「合計」の行の平均は、合計 ÷ 反転したフレームの数です。「組の平均」の行は、各列の値を組どうしで平均したものです（「平均」の列だけは、その側で反転があった組で平均）。
<b>値が大きい（悪い）方を赤く</b>しています（差が 0.005° 以下で、大きい方の 1% 以下なら同じとみなす）。右向きと左向きは見どころをはさんで鏡写しなので、「見どころの奥・右向き」と「見どころの手前・左向き」は同じ値になります。行を押すと、v で固定の計算を下の4.に表示します。</p>
<div class='card'><div id='cmpTable'></div></div>

<h2>4. 1回の計算のグラフ</h2>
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
  <p class='note'>次の3つは、1フレームごとの角速度 ω_r = Δr/Δt（頭）と ω_v = Δv/Δt（視界）です。ω_r と ω_v は、比べやすいように縦軸の範囲をそろえています。</p>
  <h3>頭の角速度 ω_r</h3>
  <div id='chartWR'></div>
  <div class='legend'><span style='--c: var(--series-1)'>ω_r（頭）</span></div>
  <h3>視界の角速度 ω_v</h3>
  <div id='chartWV'></div>
  <div class='legend'><span style='--c: var(--series-2)'>ω_v（視界）</span><span class='dot' style='--c: var(--critical)'>反転したフレーム</span></div>
  <h3>ω_r·ω_v（負なら、頭と視界が逆向きに動いている）</h3>
  <div id='chartWP'></div>
  <div class='legend'><span style='--c: var(--neutral)'>ω_r·ω_v</span><span class='dot' style='--c: var(--critical)'>反転したフレーム（ω_r·ω_v &lt; 0）</span></div>
  <div class='two'>
    <div><h3>s の計算に使う角速度 |ω̄_r|（5フレーム平均）</h3><div id='chartW'></div>
      <div class='legend'><span style='--c: var(--series-1)'>|ω̄_r|</span><span class='dash' style='--c: var(--text-secondary)'>s が変わる範囲の両端</span></div></div>
    <div><h3>傾き s</h3><div id='chartS'></div>
      <div class='legend'><span style='--c: var(--series-1)'>s</span></div></div>
  </div>
  <h3>フレームごとの (Δr, Δv)</h3>
  <p class='note'>1つの点が1フレームです。横は頭が動いた角度、縦は視界が動いた角度で、どちらも頭が回る向きを正にしています（左向きでも右向きと同じ見方になります）。横軸の下（赤い背景）に入った点が反転したフレームで、下にあるほど視界が大きく逆に動いています。縦と横は目盛りの大きさが違うので、目盛りの数字で読んでください。細い線は、フレームの順につないだものです。</p>
  <div id='chartDR'></div>
  <div class='legend'><span class='dot' style='--c: var(--series-1)'>反転していないフレーム</span><span class='dot' style='--c: var(--critical)'>反転したフレーム</span><span class='dash' style='--c: var(--text-secondary)'>Δv = Δr（視界が頭と同じだけ動く）</span></div>
</div>

/*REPLAY_HTML*//*MODEL_HTML*/</main>
<div id='tip' class='tip' hidden></div>
<script>
const DATA = /*DATA*/;
</script>
<script src='replay_data.js'></script>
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
  // 加速・減速のいちばん速いときの速さ ω_max = √(2αD) は領域の長さ D で変わるので、領域 g を受け取って、その領域での値を表示する
  function motionLabel(mi, g) {
    const m = DATA.motions[mi], sp = m.speed[g];
    if (m.kind === '定速') return '定速 ' + sp + '°/秒';
    if (m.kind === '加速') return '加速 α ' + m.alpha + '°/秒²（0→' + sp + '°/秒）';
    return '減速 α ' + m.alpha + '°/秒²（' + sp + '→0°/秒）';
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
  (function () {
    const box = document.getElementById('alphaSource');
    const acc = DATA.motions.filter(m => m.kind === '加速').map(m => m.alpha), dec = DATA.motions.filter(m => m.kind === '減速').map(m => m.alpha);
    html('span', null, '加速 ' + acc.join('・') + '°/秒²、減速 ' + dec.join('・') + '°/秒²。' + S.alphaSource + '。' +
      'α は制御が受ける値（5フレーム平均の角速度 ω̄ の1フレームごとの差）です。', box);
    const M = S.measured;
    if (M) {
      html('span', null, '参考：いま ExperimentData/HeadMotion/ にあるログ（' + M.files + ' 回）のピークの ' + M.labels.join('・') + 'は、加速 ' +
        M.acc.join('・') + '°/秒²、減速 ' + M.dec.join('・') + '°/秒²（|ω̄| < ' + M.minOmega + '°/秒は数えない）。', box);
    }
    html('span', null, '注意：実際の頭では、大きい α は振り始めや止まり際の数フレームだけです。この計算では領域の 20° ずっと同じ α で動くので、' +
      '速さは最大 √(2·α·20°)（α = 1000 で約 200°/秒）まで上がります（実測の |ω| は最大でおよそ 90°/秒）。', box);
  })();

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
    // 動きの選択肢の速さを、いま選んでいる領域の値に書き換える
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
  // 0 の横線
  function zero(f) { el('line', { x1: f.m.l, x2: f.W - f.m.r, y1: f.y(0), y2: f.y(0), class: 'zero' }, f.plot); }
  // 縦軸の負の側（反転の範囲）を薄い赤で塗る
  function revZone(f) {
    if (f.yr[0] < 0) el('rect', { x: f.m.l, y: f.y(Math.min(0, f.yr[1])), width: f.W - f.m.l - f.m.r, height: f.y(f.yr[0]) - f.y(Math.min(0, f.yr[1])), class: 'revzone' }, f.plot);
  }
  // カーソルにいちばん近い点（12px より遠ければ null）
  function nearest(f, ev, pts) {
    const rect = f.svg.getBoundingClientRect(), px = ev.clientX - rect.left, py = ev.clientY - rect.top;
    let best = null, bd = 144;
    pts.forEach(p => { const dx = f.x(p.x) - px, dy = f.y(p.y) - py, dd = dx * dx + dy * dy; if (dd < bd) { bd = dd; best = p; } });
    return best;
  }

  // ---------- 反転したフレームの (Δr, Δv)（全部の計算）----------
  // 色と形は影響度 k（小さい順に 青●・橙■・緑▲）。色だけに頼らないように形も変える。
  const kList = [...new Set(DATA.conditions.filter(c => c.dynamic).map(c => c.k))].sort((a, b) => a - b);
  const kColor = ['var(--series-1)', 'var(--series-2)', 'var(--series-3)'];
  function marker(shape, cx, cy, color, parent) {
    if (shape === 0) return el('circle', { cx: cx, cy: cy, r: 4.5, fill: color, class: 'mk' }, parent);
    if (shape === 1) return el('rect', { x: cx - 4, y: cy - 4, width: 8, height: 8, rx: 1, fill: color, class: 'mk' }, parent);
    return el('path', { d: 'M' + cx + ' ' + (cy - 5.5) + 'L' + (cx + 5) + ' ' + (cy + 4) + 'L' + (cx - 5) + ' ' + (cy + 4) + 'Z', fill: color, class: 'mk' }, parent);
  }
  function buildAllLegend() {
    const legend = document.getElementById('legendAll');
    kList.forEach((k, ki) => {
      const item = html('span', null, null, legend);
      const g = el('svg', { width: 12, height: 12 }, item);
      marker(ki % 3, 6, 6.5, kColor[ki % 3], g);
      item.appendChild(document.createTextNode('k = ' + k));
    });
    // 点線（対角線 Δv = −|Δr|）の説明
    const item = html('span', null, null, legend);
    const g = el('svg', { width: 22, height: 12 }, item);
    el('line', { x1: 1, y1: 2, x2: 21, y2: 11, class: 'diag' }, g);
    item.appendChild(document.createTextNode('点線：Δv = −|Δr|（視界が頭と同じだけ逆に動く）'));
  }
  // 縦と横の倍率（1° あたりの画素数 scale）をそろえた散布図の枠を、parent の中に作る。
  // 縦横の倍率が同じなので、原点からの向き（−Δv/Δr）や距離が、見たままの角度・長さになる。
  function frameEq(parent, xr, yr, scale, xLabel, yLabel, title) {
    const m = { l: 64, r: 24, t: 26, b: 50 };
    const W = m.l + (xr[1] - xr[0]) * scale + m.r, H = m.t + (yr[1] - yr[0]) * scale + m.b;
    const svg = el('svg', { width: W, height: H, viewBox: '0 0 ' + W + ' ' + H, class: 'chart' }, parent);
    const x = v => m.l + (v - xr[0]) * scale;
    const y = v => m.t + (yr[1] - v) * scale;
    // 目盛りの間隔は縦横で同じにする（格子が正方形になり、倍率が同じことが見て分かる）
    const ys = ticks(yr[0], yr[1], 8), step = ys.length > 1 ? ys[1] - ys[0] : 1;
    let xs = [];
    for (let v = Math.ceil(xr[0] / step - 1e-9) * step; v <= xr[1] + 1e-9; v += step) xs.push(+v.toFixed(10));
    if (xs.length < 2) xs = ticks(xr[0], xr[1], 2);
    ys.forEach(v => {
      el('line', { x1: m.l, x2: W - m.r, y1: y(v), y2: y(v), class: 'gridline' }, svg);
      text('text', { x: m.l - 6, y: y(v) + 4, 'text-anchor': 'end' }, String(v), svg);
    });
    xs.forEach(v => {
      el('line', { x1: x(v), x2: x(v), y1: m.t, y2: H - m.b, class: 'gridline' }, svg);
      text('text', { x: x(v), y: H - m.b + 15, 'text-anchor': 'middle' }, String(v), svg);
    });
    el('line', { x1: m.l, x2: W - m.r, y1: H - m.b, y2: H - m.b, class: 'axis' }, svg);
    xLabel.forEach((s, i) => text('text', { x: W / 2 + 10, y: H - m.b + 31 + i * 13, 'text-anchor': 'middle' }, s, svg));
    text('text', { x: 12, y: (m.t + H - m.b) / 2, 'text-anchor': 'middle', transform: 'rotate(-90 12 ' + (m.t + H - m.b) / 2 + ')' }, yLabel, svg);
    text('text', { x: 4, y: 16, class: 'paneltitle' }, title, svg);
    const plot = el('g', {}, svg);
    return { svg, plot, x, y, W, H, m, xr, yr };
  }
  function buildAll() {
    // 反転したフレームを、v 固定・r 固定のそれぞれについて集める
    const allPts = [];
    DATA.runs.forEach(run => {
      const c = DATA.conditions[run.c];
      if (!c.dynamic || run.rev === 0) return;
      const sg = run.d === 0 ? 1 : -1, ki = kList.indexOf(c.k);
      for (let i = Math.max(1, run.e); i < run.dr.length; i++) {
        if (run.dr[i] !== 0 && run.dr[i] * run.dv[i] < 0) allPts.push({ run: run, i: i, ki: ki, w: c.width, x: sg * run.dr[i], y: sg * run.dv[i] });
      }
    });
    const box = document.getElementById('chartAll');
    box.textContent = '';
    if (!allPts.length) { box.textContent = '反転したフレームはありません。'; return; }
    // 軸の範囲は v 固定・r 固定の両方の点から決め、2つの図で同じにする
    const xr = [0, extent([[0], allPts.map(p => p.x)], 0.08)[1]];
    const yr0 = extent([[0], allPts.map(p => p.y)], 0.04);
    const yr = [yr0[0], Math.max(yr0[1], (yr0[1] - yr0[0]) * 0.03)];
    // 倍率：縦は高さ 520 画素まで、横は2つの図が横に並ぶ幅に収まるように決め、小さい方を縦横に共通で使う
    const gap = 16, side = 64 + 24, avail = (box.clientWidth - gap) / 2 - side;
    const scale = Math.max(20, Math.min(520 / (yr[1] - yr[0]), avail / (xr[1] - xr[0])));
    [['v', 'v で固定'], ['r', 'r で固定']].forEach(([w, title]) => {
      const pts = allPts.filter(p => p.w === w);
      const panel = html('div', 'eqpanel', null, box);
      const f = frameEq(panel, xr, yr, scale, ['|Δr|：頭が動いた角度', '[度/フレーム]'], 'Δv：視界が動いた角度 [度/フレーム]', title + '（' + pts.length + ' フレーム）');
      revZone(f); zero(f);
      // 対角線 Δv = −|Δr|：視界が頭と同じ大きさだけ逆に動く。これより下は、頭より大きく逆に動いている
      const t = Math.min(xr[1], -yr[0]);
      el('line', { x1: f.x(0), y1: f.y(0), x2: f.x(t), y2: f.y(-t), class: 'diag' }, f.plot);
      if (!pts.length) text('text', { x: (f.m.l + f.W - f.m.r) / 2, y: f.m.t + 24, 'text-anchor': 'middle', class: 'note' }, '反転なし', f.svg);
      pts.forEach(p => marker(p.ki % 3, f.x(p.x), f.y(p.y), kColor[p.ki % 3], f.plot));
      f.svg.addEventListener('pointermove', ev => {
        const p = nearest(f, ev, pts);
        if (!p) { hideTip(); f.svg.style.cursor = ''; return; }
        f.svg.style.cursor = 'pointer';
        const run = p.run, rg = DATA.regions[run.g];
        showTip(ev, condLabel(run.c), [
          ['領域・向き', rg.name + '・' + DATA.directions[run.d]], ['動き', motionLabel(run.m, run.g)], ['フレーム', String(p.i)],
          ['|Δr|（頭）', sig(p.x) + '°'], ['Δv（視界）', sig(p.y) + '°'], ['−Δv/|Δr|', sig(-p.y / p.x)], ['r', fmt(run.r[p.i], 3) + '°']]);
      });
      f.svg.addEventListener('pointerleave', hideTip);
      f.svg.addEventListener('click', ev => {
        const p = nearest(f, ev, pts);
        if (!p) return;
        Object.assign(state, { c: p.run.c, g: p.run.g, m: p.run.m, d: p.run.d });
        syncControls(); render();
        document.getElementById('runinfo').scrollIntoView({ behavior: 'smooth', block: 'start' });
      });
    });
  }

  // ---------- v で固定と r で固定の比べ（組ごとの表） ----------
  // 同じ k・領域・向き・動きで、幅の固定だけが違う2つの計算を1行に並べる。
  // どちらかで反転があった組だけを載せ、値が大きい（悪い）方を強調する。
  function buildCmp() {
    const box = document.getElementById('cmpTable');
    box.textContent = '';
    const rows = [];
    kList.forEach(k => {
      const vi = DATA.conditions.findIndex(c => c.dynamic && c.k === k && c.width === 'v');
      const ri = DATA.conditions.findIndex(c => c.dynamic && c.k === k && c.width === 'r');
      if (vi < 0 || ri < 0) return;
      DATA.regions.forEach((rg, g) => [0, 1].forEach(d => DATA.motions.forEach((mo, m) => {
        if (rg.inside) return; // 見どころの中では v 固定と r 固定が同じ式になるので、比べない
        const v = byKey.get(key(vi, g, m, d)), r = byKey.get(key(ri, g, m, d));
        if (v && r && v.rev + r.rev > 0) rows.push({ k, g, m, d, vi, ri, v, r });
      })));
    });
    if (!rows.length) { box.textContent = '反転した組はありません。'; return; }
    const table = html('table', 'cmp', null, box);
    const head = html('thead', null, null, table);
    const h1 = html('tr', null, null, head);
    [['k', 2], ['領域・向き', 2], ['動き', 2]].forEach(([s, rs]) => { const th = html('th', null, s, h1); th.rowSpan = rs; });
    [['反転したフレームの数', 2], ['逆向きの |Δv| の合計 [°]', 2], ['平均 [°/フレーム]', 2], ['最大 [°]', 3]].forEach(([s, cs]) => { const th = html('th', 'grp', s, h1); th.colSpan = cs; });
    const h2 = html('tr', null, null, head);
    ['v 固定', 'r 固定', 'v 固定', 'r 固定', 'v 固定', 'r 固定', 'v 固定', 'r 固定', '差（v − r）'].forEach(s => html('th', 'num', s, h2));
    const body = html('tbody', null, null, table);
    // 小さい値（僅かな加減速）が「0.00」にならないように、0.1 未満は小数4桁で表示する
    const num = x => fmt(x, x !== 0 && Math.abs(x) < 0.1 ? 4 : 2);
    // 2つの値の差がこれ以下なら「同じ」とみなす：0.005° か、大きい方の 1% の小さい方
    const tol = (a, b) => Math.min(0.005, 0.01 * Math.max(Math.abs(a), Math.abs(b)));
    // 2つの値を並べ、大きい方（悪い方）に worse を付ける（isCount は「フレームの数」の整数）
    function pair(tr, a, b, isCount) {
      const show = x => isCount ? String(x) : num(x);
      const ta = html('td', 'num', show(a), tr), tb = html('td', 'num', show(b), tr);
      if (a - b > tol(a, b)) ta.classList.add('worse'); else if (b - a > tol(a, b)) tb.classList.add('worse');
    }
    // 平均（合計 ÷ フレーム数）の2つを並べる。フレームが 0 の方は「—」にして比べない
    function meanPair(tr, sa, na, sb, nb) {
      if (na > 0 && nb > 0) { pair(tr, sa / na, sb / nb); return; }
      html('td', 'num', na > 0 ? num(sa / na) : '—', tr); html('td', 'num', nb > 0 ? num(sb / nb) : '—', tr);
    }
    const signed = x => (x > 0 ? '+' : '') + num(x);
    rows.forEach(row => {
      const tr = html('tr', null, null, body);
      html('td', null, String(row.k), tr);
      html('td', null, DATA.regions[row.g].name + '・' + DATA.directions[row.d], tr);
      html('td', null, motionLabel(row.m, row.g), tr);
      pair(tr, row.v.rev, row.r.rev, true);
      pair(tr, row.v.bsum, row.r.bsum);
      // 平均：反転したフレーム1つあたりの逆向きの |Δv|（合計 ÷ 反転したフレームの数）。反転が無い方は「—」
      meanPair(tr, row.v.bsum, row.v.rev, row.r.bsum, row.r.rev);
      pair(tr, row.v.bmax, row.r.bmax);
      html('td', 'num', signed(row.v.bmax - row.r.bmax), tr);
      // 行を押すと、v で固定の計算を下の4.に表示する
      tr.addEventListener('click', () => {
        Object.assign(state, { c: row.vi, g: row.g, m: row.m, d: row.d });
        syncControls(); render();
        document.getElementById('runinfo').scrollIntoView({ behavior: 'smooth', block: 'start' });
      });
    });
    // ---- いちばん下の集計 ----
    // 僅かな加減速と速い加減速は値の大きさが何百倍も違うので、混ぜずに分けて集計する
    const foot = html('tfoot', null, null, table);
    const avg = a => a.length ? a.reduce((s, x) => s + x, 0) / a.length : 0;
    const notes = [];
    [['僅かな加減速', row => DATA.motions[row.m].alpha <= S.slightMax], ['速い加減速', row => DATA.motions[row.m].alpha > S.slightMax]].forEach(([name, test]) => {
      const group = rows.filter(test);
      if (!group.length) return;
      const alphas = Array.from(new Set(group.map(row => Math.round(DATA.motions[row.m].alpha)))).sort((a, b) => a - b);
      const label = name + '（α = ' + alphas.join('・') + '）';
      const sum = f => group.reduce((s, row) => s + f(row), 0);
      const vn = sum(row => row.v.rev), rn = sum(row => row.r.rev), vs = sum(row => row.v.bsum), rs = sum(row => row.r.bsum);
      // 合計の行（「平均」の列は、全部の合計 ÷ 全部のフレーム数）
      const tf = html('tr', 'total', null, foot);
      const lab = html('td', null, label + 'の合計（' + group.length + ' 組）', tf); lab.colSpan = 3;
      pair(tf, vn, rn, true);
      pair(tf, vs, rs);
      meanPair(tf, vs, vn, rs, rn);
      html('td', null, '', tf).colSpan = 3;
      // 組ごとの値を平均した行。「平均」の列は、その側で反転があった組だけで平均する
      const ta = html('tr', 'avg', null, foot);
      const la = html('td', null, label + 'の組の平均', ta); la.colSpan = 3;
      pair(ta, avg(group.map(row => row.v.rev)), avg(group.map(row => row.r.rev)));
      pair(ta, avg(group.map(row => row.v.bsum)), avg(group.map(row => row.r.bsum)));
      pair(ta, avg(group.filter(row => row.v.rev > 0).map(row => row.v.bsum / row.v.rev)), avg(group.filter(row => row.r.rev > 0).map(row => row.r.bsum / row.r.rev)));
      pair(ta, avg(group.map(row => row.v.bmax)), avg(group.map(row => row.r.bmax)));
      html('td', 'num', signed(avg(group.map(row => row.v.bmax - row.r.bmax))), ta);
      // 組ごとに、どちらが大きかったかの数
      const count = list => {
        const c = { v: 0, r: 0, eq: 0 };
        list.forEach(([a, b]) => { if (a - b > tol(a, b)) c.v++; else if (b - a > tol(a, b)) c.r++; else c.eq++; });
        return 'v 固定 ' + c.v + ' 組・r 固定 ' + c.r + ' 組・同じ ' + c.eq + ' 組';
      };
      const both = group.filter(row => row.v.rev > 0 && row.r.rev > 0);
      notes.push(label + 'で大きい（悪い）方の組の数 ── 平均：' + count(both.map(row => [row.v.bsum / row.v.rev, row.r.bsum / row.r.rev])) +
        '（両方で反転があった組）／最大：' + count(group.map(row => [row.v.bmax, row.r.bmax])));
    });
    notes.forEach(s => html('p', 'note', s, box));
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
    // 反転したフレームに赤い点を打つ
    function revDots(f, ys) { ys.forEach((y, i) => { if (rev[i]) el('circle', { cx: f.x(t[i]), cy: f.y(y), r: 4, class: 'rev' }, f.plot); }); }

    // r と v
    const f1 = frame('chartRV', 240, xr, extent([run.r.slice(1), run.v.slice(1)], 0.06), '時刻 t [秒]', '角度 [度]');
    lead(f1);
    path(f1, t, run.r, 1, 'ln s1');
    path(f1, t, run.v, 1, 'ln s2');
    run.v.forEach((v, i) => { if (rev[i]) el('circle', { cx: f1.x(t[i]), cy: f1.y(v), r: 4, class: 'rev' }, f1.plot); });
    timeCharts.push(f1);

    // ω_r・ω_v・ω_r·ω_v（1フレームごとの角速度。Δr と Δv を Δt で割ったもの）
    const wR = run.dr.map(d => d / S.dt), wV = run.dv.map(d => d / S.dt);
    const wP = wR.map((a, i) => a * wV[i]);
    const wRange = extent([wR.slice(1), wV.slice(1)], 0.06, true); // ω_r と ω_v は同じ範囲にして比べやすくする
    const fR = frame('chartWR', 170, xr, wRange, '時刻 t [秒]', 'ω_r [度/秒]');
    lead(fR); zero(fR); path(fR, t, wR, 1, 'ln s1');
    timeCharts.push(fR);
    const fV = frame('chartWV', 170, xr, wRange, '時刻 t [秒]', 'ω_v [度/秒]');
    lead(fV); zero(fV); path(fV, t, wV, 1, 'ln s2'); revDots(fV, wV);
    timeCharts.push(fV);
    const fP = frame('chartWP', 170, xr, extent([wP.slice(1)], 0.08, true), '時刻 t [秒]', 'ω_r·ω_v [(度/秒)²]');
    lead(fP); zero(fP); path(fP, t, wP, 1, 'ln n'); revDots(fP, wP);
    timeCharts.push(fP);

    // |ω̄_r|（5フレーム平均。s の計算に使う値）
    const absW = run.w.map(Math.abs);
    const wr = extent([absW.slice(1), [0, S.omega0 * 1.1]], 0.05);
    const f3 = frame('chartW', 170, xr, wr, '時刻 t [秒]', '|ω̄_r| [度/秒]');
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
          ['ω_r', fmt(wR[i], 1) + '°/秒'], ['ω_v', fmt(wV[i], 1) + '°/秒'], ['ω_r·ω_v', fmt(wP[i], 0)],
          ['|ω̄_r|', fmt(absW[i], 2) + '°/秒'], ['s', fmt(run.s[i], 4)], ['s の式', regimeNames[regime[i]]]]);
      });
      f.svg.addEventListener('pointerleave', () => { hideTip(); timeCharts.forEach(g => g.cross.setAttribute('visibility', 'hidden')); });
    });

    // (Δr, Δv) の散布図：頭が回る向きを正にそろえる（左向きは符号を反対にする）
    const sg = state.d === 0 ? 1 : -1;
    const pts = [];
    for (let i = Math.max(1, run.e); i < n; i++) if (run.dr[i] !== 0) pts.push({ i: i, x: sg * run.dr[i], y: sg * run.dv[i], rev: rev[i] });
    // 軸の範囲は、同じ k・領域・動き・向きで幅の固定だけが違う計算（v 固定 ↔ r 固定）の点も含めて決める。
    // 条件を v 固定と r 固定で切り替えても軸がそろい、並べて比べられる
    const twin = DATA.conditions.findIndex(c2 => c2.dynamic && cond.dynamic && c2.k === cond.k && c2.width !== cond.width);
    const twinRun = twin >= 0 ? byKey.get(key(twin, state.g, state.m, state.d)) : null;
    const axisPts = pts.slice();
    if (twinRun) for (let i = Math.max(1, twinRun.e); i < twinRun.dr.length; i++) if (twinRun.dr[i] !== 0) axisPts.push({ x: sg * twinRun.dr[i], y: sg * twinRun.dv[i] });
    const f5 = frame('chartDR', 260, [0, extent([[0], axisPts.map(p => p.x)], 0.08)[1]], extent([[0], axisPts.map(p => p.y)], 0.08),
      'Δr（頭）[度/フレーム]', 'Δv（視界）[度/フレーム]');
    revZone(f5); zero(f5);
    // Δv = Δr の線（視界が頭と同じだけ動く）
    const dEnd = Math.min(f5.xr[1], f5.yr[1]);
    if (dEnd > 0) el('line', { x1: f5.x(0), y1: f5.y(0), x2: f5.x(dEnd), y2: f5.y(dEnd), class: 'ref' }, f5.plot);
    // フレームの順につなぐ細い線
    let trail = '';
    pts.forEach(p => { trail += (trail ? 'L' : 'M') + f5.x(p.x).toFixed(1) + ' ' + f5.y(p.y).toFixed(1); });
    if (trail) el('path', { d: trail, class: 'trail' }, f5.plot);
    pts.forEach(p => el('circle', { cx: f5.x(p.x), cy: f5.y(p.y), r: 4, class: p.rev ? 'pt neg' : 'pt' }, f5.plot));
    f5.svg.addEventListener('pointermove', ev => {
      const best = nearest(f5, ev, pts);
      if (!best) { hideTip(); return; }
      const i = best.i;
      showTip(ev, 'フレーム ' + i + (best.rev ? '　反転' : ''), [
        ['Δr（頭）', sig(best.x) + '°'], ['Δv（視界）', sig(best.y) + '°'],
        ['ω_r', fmt(wR[i], 1) + '°/秒'], ['ω_v', fmt(wV[i], 1) + '°/秒'],
        ['r', fmt(run.r[i], 3) + '°'], ['s', fmt(run.s[i], 4)], ['s の式', regimeNames[regime[i]]]]);
    });
    f5.svg.addEventListener('pointerleave', hideTip);
  }

/*REPLAY_JS*//*MODEL_JS*/  buildHeatToggle();
  buildHeat();
  buildAllLegend();
  buildAll();
  buildCmp();
  buildControls();
  // 最初は、動的制御で反転があった最初の計算を表示する（無ければ一番上）
  const first = DATA.runs.find(r => DATA.conditions[r.c].dynamic && r.rev > 0) || DATA.runs[0];
  Object.assign(state, { c: first.c, g: first.g, m: first.m, d: first.d });
  syncControls();
  render();
  buildReplay();
  buildModel();
  let timer = 0;
  window.addEventListener('resize', () => { clearTimeout(timer); timer = setTimeout(() => { buildAll(); render(); if (RP) buildReplay(); buildModel(); }, 150); });
})();
</script>
</body>
</html>
";
    }
}
