// =====================================================================
// ModelReport.cs
// ---------------------------------------------------------------------
// 【このファイルの役割】
//   report.html の章「6. 実測の傾向をもとにしたモデルによる鑑賞の模擬」を作ります。
//     1. ModelSampling で作った鑑賞の動きを、全部の条件に通す
//     2. 反転（Δr·Δv < 0）を、条件・ブレの大きさ・速さ・配置・区間ごとに集計する
//     3. 表とグラフ（JavaScript）にする
//
// 【他のファイルとの関係】
//   ModelSampling.cs … 鑑賞の動きを作る
//   ReplaySampling.cs … 動きを制御の計算に通す
//   ReplayReport.cs … 例のグラフの描き方と、実測との比べ（window.REPLAY）を使う
// =====================================================================

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace DynamicHighlights.Core
{
    /// <summary>反転の集計（いくつもの鑑賞を足し合わせたもの）</summary>
    public class ModelTally
    {
        public int Viewings;         // 鑑賞の回数
        public int Frames;           // 数えたフレーム（Δr ≠ 0）
        public int Reversed;         // 反転したフレーム
        public int Reversed01;       // そのうち逆向きの |Δv| が 0.1° 以上
        public int Reversed05;       // そのうち 0.5° 以上
        public double BackSum;       // 逆向きの |Δv| の合計 [度]
        public double BackMax;       // 逆向きの |Δv| の最大 [度]
        public double Time;          // 反転していた時間 [秒]
        public int MovingFrames;     // 回っている間（|ω| > 5°/秒）の数えたフレーム
        public int MovingReversed;
        public int MovingReversed01;
        public readonly int[] ByPhase = new int[4];   // 区間ごとの反転フレーム（ModelPhase の順）
        public readonly int[] ByPhase01 = new int[4]; // そのうち 0.1° 以上

        /// <summary>1回の鑑賞の結果を足します。</summary>
        public void Add(List<SamplingFrame> frames, List<ModelPhase> phases)
        {
            Viewings++;
            for (int n = 1; n < frames.Count; n++)
            {
                SamplingFrame f = frames[n];
                if (!f.Evaluated || f.DeltaR == 0f) continue;
                Frames++;
                bool moving = Math.Abs(f.Omega) > ModelReport.MovingSpeed;
                if (moving) MovingFrames++;
                if (f.DeltaR * f.DeltaV >= 0f) continue;

                double back = Math.Abs(f.DeltaV);
                int phase = (int)phases[n];
                Reversed++;
                ByPhase[phase]++;
                BackSum += back;
                BackMax = Math.Max(BackMax, back);
                Time += f.Time - frames[n - 1].Time;
                if (moving) MovingReversed++;
                if (back >= 0.1)
                {
                    Reversed01++;
                    ByPhase01[phase]++;
                    if (moving) MovingReversed01++;
                }
                if (back >= 0.5) Reversed05++;
            }
        }
    }

    /// <summary>
    /// 1セット（止まった状態から動き出し、また止まるまで）の反転の合計です。
    /// 1回の鑑賞には「行き（正面 → 見るために止まる）」と「戻り（→ 正面で止まる）」の2セットがあります。
    /// </summary>
    public class ModelSet
    {
        public int Level;      // ブレの大きさの番号
        public int Condition;  // 条件の番号
        public int Placement;  // 配置の番号
        public bool Left;      // 左向き
        public int Trial;      // 配置 × 左右の中で何回目か（1 から）
        public bool Return;    // 戻りなら true
        public int Reversed;   // 反転したフレーム
        public double BackSum; // 逆向きの |Δv| の合計 [度]
        public double BackMax; // 逆向きの |Δv| の最大 [度]
    }

    /// <summary>モデルの計算の結果</summary>
    public class ModelResult
    {
        public ModelSettings Model;
        public SamplingSettings Settings;
        public IList<SamplingCondition> Conditions;
        public ModelTally[][] ByNoise;     // [ブレの大きさ][条件]
        public ModelTally[][] ByPlacement; // [配置][条件]（ブレは標準）
        public ModelTally[][] BySpeed;     // [速さ][条件]（ブレは標準）
        public double RippleOmega, RippleAlpha; // 標準のブレのときの ω のゆらぎ
        public readonly List<ModelMotion> Examples = new List<ModelMotion>(); // 例のグラフに出す動き
        public readonly List<int> ExampleNoise = new List<int>();             // その動きのブレの番号
        public readonly List<ModelSet> Sets = new List<ModelSet>();           // 1セットごとの反転の合計
    }

    public static class ModelReport
    {
        /// <summary>「回っている」とみなす角速度 [度/秒]（実測と比べるときに、同じ基準を使う）</summary>
        public const float MovingSpeed = 5f;

        private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

        /// <summary>
        /// 1回の鑑賞を「動き出し → 止まる」のセットに分けて、セットごとに反転を足し合わせます（[0] が行き、[1] が戻り）。
        /// ω は 5 フレーム平均なので、頭が止まった直後もしばらく s が変わります。そのため止まってから settle フレームまでを含めます。
        /// </summary>
        public static List<ModelSet> SumSets(List<SamplingFrame> frames, List<ModelPhase> phases, int settle)
        {
            var sets = new List<ModelSet>();
            int n = 0;
            while (n < frames.Count)
            {
                if (phases[n] == ModelPhase.Look) { n++; continue; }

                int end = n; // 動いている区間の終わり（この番号は含まない）
                while (end < frames.Count && phases[end] != ModelPhase.Look) end++;

                var set = new ModelSet { Return = sets.Count > 0 };
                for (int i = Math.Max(1, n); i < Math.Min(frames.Count, end + settle); i++)
                {
                    SamplingFrame f = frames[i];
                    if (!f.Evaluated || f.DeltaR * f.DeltaV >= 0f) continue; // Δr = 0 もここで除かれる
                    double back = Math.Abs(f.DeltaV);
                    set.Reversed++;
                    set.BackSum += back;
                    set.BackMax = Math.Max(set.BackMax, back);
                }
                sets.Add(set);
                n = end;
            }
            return sets;
        }

        private static ModelTally[][] Tallies(int groups, int conditions)
        {
            var t = new ModelTally[groups][];
            for (int g = 0; g < groups; g++)
            {
                t[g] = new ModelTally[conditions];
                for (int c = 0; c < conditions; c++) t[g][c] = new ModelTally();
            }
            return t;
        }

        /// <summary>モデルの鑑賞を作り、全部の条件に通して集計します。</summary>
        public static ModelResult Run(SamplingSettings settings, ModelSettings model, IList<SamplingCondition> conditions)
        {
            int standard = Array.IndexOf(model.NoiseLevels, model.StandardNoise);
            var result = new ModelResult
            {
                Model = model,
                Settings = settings,
                Conditions = conditions,
                ByNoise = Tallies(model.NoiseLevels.Length, conditions.Count),
                ByPlacement = Tallies(model.Placements.Length, conditions.Count),
                BySpeed = Tallies(model.SweepSpeeds.Length, conditions.Count),
            };

            // ブレの大きさを変えて計算する（同じ鑑賞の形と、同じ揺れ方を使う）
            List<ModelTrial> trials = ModelSampling.CreateTrials(model, model.TrialsPerPlacement);
            var standardRecordings = new List<HeadRecording>();
            for (int level = 0; level < model.NoiseLevels.Length; level++)
            {
                for (int i = 0; i < trials.Count; i++)
                {
                    ModelTrial trial = trials[i];
                    ModelMotion motion = ModelSampling.Generate(settings, model, trial, model.NoiseLevels[level]);
                    int placement = Array.FindIndex(model.Placements, p => p.Name == trial.Placement.Name);
                    for (int c = 0; c < conditions.Count; c++)
                    {
                        List<SamplingFrame> frames = ReplaySampling.Replay(settings, conditions[c], motion.Recording);
                        result.ByNoise[level][c].Add(frames, motion.Phases);
                        foreach (ModelSet set in SumSets(frames, motion.Phases, settings.FrameCount))
                        {
                            set.Level = level;
                            set.Condition = c;
                            set.Placement = placement;
                            set.Left = trial.Left;
                            set.Trial = i % model.TrialsPerPlacement + 1;
                            result.Sets.Add(set);
                        }
                        if (level == standard) result.ByPlacement[placement][c].Add(frames, motion.Phases);
                    }
                    if (level == standard) standardRecordings.Add(motion.Recording);
                    // 配置 × 左右のそれぞれで、最初の1回を例のグラフに使う
                    if (i % model.TrialsPerPlacement == 0)
                    {
                        result.Examples.Add(motion);
                        result.ExampleNoise.Add(level);
                    }
                }
            }
            ModelSampling.Ripple(settings, standardRecordings, out result.RippleOmega, out result.RippleAlpha);

            // 速さだけを変えて計算する（ブレは標準、加速・減速の時間は固定）
            for (int s = 0; s < model.SweepSpeeds.Length; s++)
            {
                foreach (ModelTrial trial in ModelSampling.CreateTrials(model, model.SweepTrials))
                {
                    trial.Peak = model.SweepSpeeds[s];
                    trial.Rise = model.SweepRamp;
                    trial.Fall = model.SweepRamp;
                    ModelMotion motion = ModelSampling.Generate(settings, model, trial, model.StandardNoise);
                    for (int c = 0; c < conditions.Count; c++)
                    {
                        result.BySpeed[s][c].Add(ReplaySampling.Replay(settings, conditions[c], motion.Recording), motion.Phases);
                    }
                }
            }
            return result;
        }

        private static string N(double x) => x.ToString("0.#####", Inv);

        /// <summary>集計の表（model_summary.csv）を作ります。</summary>
        public static string BuildCsv(ModelResult result)
        {
            var b = new StringBuilder("group,value,condition,viewings,frames,reversed,reversed_ge_0.1,reversed_ge_0.5,back_sum_deg,back_max_deg,reversed_time_s\n");
            void Rows(string group, ModelTally[][] tallies, Func<int, string> value)
            {
                for (int g = 0; g < tallies.Length; g++)
                {
                    for (int c = 0; c < result.Conditions.Count; c++)
                    {
                        ModelTally t = tallies[g][c];
                        b.Append(group).Append(',').Append(value(g)).Append(",\"").Append(result.Conditions[c].Name).Append("\",")
                         .Append(t.Viewings).Append(',').Append(t.Frames).Append(',').Append(t.Reversed).Append(',')
                         .Append(t.Reversed01).Append(',').Append(t.Reversed05).Append(',')
                         .Append(N(t.BackSum)).Append(',').Append(N(t.BackMax)).Append(',').Append(N(t.Time)).Append('\n');
                    }
                }
            }
            Rows("noise_deg_per_s", result.ByNoise, g => N(result.Model.NoiseLevels[g]));
            Rows("placement", result.ByPlacement, g => result.Model.Placements[g].Name);
            Rows("peak_speed_deg_per_s", result.BySpeed, g => N(result.Model.SweepSpeeds[g]));
            return b.ToString();
        }

        /// <summary>1セットごとの表（model_sets.csv）を作ります。</summary>
        public static string BuildSetCsv(ModelResult result)
        {
            var b = new StringBuilder("noise_deg_per_s,condition,placement,side,trial,leg,reversed,back_sum_deg,back_max_deg\n");
            foreach (ModelSet s in result.Sets)
            {
                b.Append(N(result.Model.NoiseLevels[s.Level])).Append(",\"").Append(result.Conditions[s.Condition].Name).Append("\",")
                 .Append(result.Model.Placements[s.Placement].Name).Append(',').Append(s.Left ? "左" : "右").Append(',')
                 .Append(s.Trial).Append(',').Append(s.Return ? "戻り" : "行き").Append(',').Append(s.Reversed).Append(',')
                 .Append(N(s.BackSum)).Append(',').Append(N(s.BackMax)).Append('\n');
            }
            return b.ToString();
        }

        // JavaScript 用：[ブレの大きさ][条件] = [[配置, 合計の角度, 反転したフレーム, 戻りか], ...]
        private static void AppendSets(StringBuilder b, ModelResult result)
        {
            var groups = new StringBuilder[result.Model.NoiseLevels.Length, result.Conditions.Count];
            foreach (ModelSet s in result.Sets)
            {
                StringBuilder g = groups[s.Level, s.Condition] ?? (groups[s.Level, s.Condition] = new StringBuilder());
                if (g.Length > 0) g.Append(',');
                g.Append('[').Append(s.Placement).Append(',').Append(N(s.BackSum)).Append(',').Append(s.Reversed)
                 .Append(',').Append(s.Return ? 1 : 0).Append(']');
            }
            b.Append('[');
            for (int level = 0; level < groups.GetLength(0); level++)
            {
                b.Append(level > 0 ? ",\n[" : "[");
                for (int c = 0; c < groups.GetLength(1); c++)
                {
                    if (c > 0) b.Append(',');
                    b.Append('[').Append(groups[level, c]).Append(']');
                }
                b.Append(']');
            }
            b.Append(']');
        }

        private static void AppendTallies(StringBuilder b, ModelTally[][] tallies)
        {
            b.Append('[');
            for (int g = 0; g < tallies.Length; g++)
            {
                if (g > 0) b.Append(',');
                b.Append('[');
                for (int c = 0; c < tallies[g].Length; c++)
                {
                    ModelTally t = tallies[g][c];
                    if (c > 0) b.Append(',');
                    b.Append("{k:").Append(t.Viewings).Append(",n:").Append(t.Frames)
                     .Append(",rev:").Append(t.Reversed).Append(",r1:").Append(t.Reversed01).Append(",r5:").Append(t.Reversed05)
                     .Append(",sum:").Append(N(t.BackSum)).Append(",max:").Append(N(t.BackMax)).Append(",time:").Append(N(t.Time))
                     .Append(",mn:").Append(t.MovingFrames).Append(",mr:").Append(t.MovingReversed).Append(",m1:").Append(t.MovingReversed01)
                     .Append(",ph:[").Append(string.Join(",", t.ByPhase)).Append("],ph1:[").Append(string.Join(",", t.ByPhase01)).Append("]}");
                }
                b.Append(']');
            }
            b.Append(']');
        }

        /// <summary>report.html に差し込む JavaScript（計算結果 MD と、表とグラフを描く関数）を作ります。</summary>
        public static string BuildScript(ModelResult result)
        {
            ModelSettings m = result.Model;
            var b = new StringBuilder();
            b.Append("\n  // ========== 6. 実測の傾向をもとにしたモデルによる鑑賞の模擬 ==========\n");
            b.Append("  const MD = {");

            // モデルの値の表：[項目, 最小, いちばん出やすい値, 最大, 出どころ]
            string Row(string name, Triangle t, string source) =>
                "['" + name + "'," + N(t.Min) + "," + N(t.Mode) + "," + N(t.Max) + ",'" + source + "']";
            b.Append("params:[")
             .Append(Row("いちばん速いときの角速度 [°/秒]", m.PeakSpeed, "実測（回転 13 回）")).Append(',')
             .Append(Row("加速の時間 [秒]", m.RiseTime, "実測（回転 13 回）")).Append(',')
             .Append(Row("減速の時間 [秒]", m.FallTime, "実測（回転 13 回）")).Append(',')
             .Append(Row("止まって見ている時間 [秒]", m.DwellTime, "仮定")).Append("],");
            b.Append("levels:[").Append(string.Join(",", Array.ConvertAll(m.NoiseLevels, x => N(x)))).Append("],");
            b.Append("speeds:[").Append(string.Join(",", Array.ConvertAll(m.SweepSpeeds, x => N(x)))).Append("],");
            b.Append("standard:").Append(Array.IndexOf(m.NoiseLevels, m.StandardNoise));
            b.Append(",dwellScale:").Append(N(m.DwellNoiseScale)).Append(",ramp:").Append(N(m.SweepRamp)).Append(",seed:").Append(m.Seed);
            b.Append(",placements:[").Append(string.Join(",", Array.ConvertAll(m.Placements,
                p => "['" + p.Name + "'," + N(p.Phi) + "," + N(p.Target) + "]"))).Append(']');
            b.Append(",ripple:{omega:").Append(result.RippleOmega.ToString("0.###", Inv))
             .Append(",alpha:").Append(result.RippleAlpha.ToString("0.#", Inv)).Append('}');
            b.Append(",moving:").Append(N(MovingSpeed));
            b.Append(",noise:"); AppendTallies(b, result.ByNoise);
            b.Append(",place:"); AppendTallies(b, result.ByPlacement);
            b.Append(",speed:"); AppendTallies(b, result.BySpeed);
            b.Append(",sets:"); AppendSets(b, result);

            b.Append(",examples:[");
            for (int i = 0; i < result.Examples.Count; i++)
            {
                ModelMotion motion = result.Examples[i];
                if (i > 0) b.Append(',');
                b.Append("\n{level:").Append(result.ExampleNoise[i]);
                b.Append(",look:[").Append(string.Join(",", motion.Phases.ConvertAll(p => p == ModelPhase.Look ? "1" : "0"))).Append(']');
                b.Append(",rec:");
                ReplayReport.AppendRecording(b, result.Settings, result.Conditions, motion.Recording);
                b.Append('}');
            }
            b.Append("]};\n");
            b.Append(SectionScript);
            return b.ToString();
        }

        // =================================================================
        // report.html に差し込む部分
        // =================================================================

        public const string SectionHtml = @"<h2>6. 実測の傾向をもとにしたモデルによる鑑賞の模擬</h2>
<p class='note'>実測の頭の動きから、1回の鑑賞の動き方を<b>モデル</b>にして計算します。正面で静止 → 目的の角度まで回る（なめらかに加速 → 一定の速さ → なめらかに減速）→ 止まって見る → 同じ形で正面に戻る、です。
回る時間と速さは下の表の三角分布から乱数で選び、回っている間の角速度にはゆるやかなブレを足します。<b>実際の鑑賞を記録したものではありません。</b>値は、角加速度の計測で頭を振った1人分の動きから決めた暫定のものです。</p>
<h3>モデルの値</h3>
<div class='card'><div id='mdParams'></div><p class='note' id='mdSetup'></p></div>
<h3>モデルは実測に近いか</h3>
<p class='note'>ω のゆらぎ（5フレーム平均の ω から、ゆっくりした動きを引いた残り）と、回っている間（|ω| &gt; 5°/秒）の反転の割合を、5章の実測の再生と比べます。動きの中身（回る角度や回数）は同じではないので、おおよその目安です。実測のかっこ内は反転したフレームの数で、少ないほど割合は偶然で大きく変わります。</p>
<div class='card'><p class='stat' id='mdRipple'></p><div id='mdCheck'></div></div>
<h3>条件ごとのまとめ（ブレは標準）</h3>
<div class='card'><div id='mdSum'></div></div>
<h3>1セット（止まった状態から動き出して、見るために止まるまで）の逆向きの合計角度 [°]</h3>
<p class='note'>1セットの中で反転したフレーム（Δr·Δv &lt; 0）の |Δv| を全部足した値を、セットごとに求めて並べたものです。正面から目的の角度（30・45・60°）まで回って止まる<b>行き</b>が対象で、止まった直後の 5 フレームも含めます。頭が止まっていて視界だけが動くフレーム（Δr = 0）は数えません。参考に、正面へ戻って止まるまで（戻り）の平均も出します。</p>
<div class='card'><p class='note' id='mdSetCount'></p><div id='mdSet'></div></div>
<h3>1セットの合計角度 [°]：配置ごとの平均（かっこ内は最大）と、ブレの大きさごとの平均</h3>
<div class='card'><div id='mdSetPlace'></div></div>
<div class='card'><div id='mdSetNoise'></div></div>
<h3>ブレの大きさと速さの影響</h3>
<p class='note'>左の2つはブレの大きさだけを、右の2つは回る速さの最大だけを変えた結果です。上の段が v で固定、下の段が r で固定です。先行研究（s が一定）は反転しないので、線は描きません。</p>
<div class='controls'><label>縦軸 <select id='mdMetric'></select></label></div>
<div class='card'><div class='mdgrid'><div id='mdNv'></div><div id='mdSv'></div><div id='mdNr'></div><div id='mdSr'></div></div><div class='legend' id='mdLegend'></div></div>
<div class='card'><div id='mdSweep'></div></div>
<h3>どの区間で反転するか（1回の鑑賞あたりの反転フレーム数。かっこ内は |Δv| ≥ 0.1°）</h3>
<div class='card'><div id='mdPhase'></div></div>
<h3>配置ごと（1回の鑑賞あたりの反転フレーム数 / 逆向きの |Δv| の最大 [°]）</h3>
<div class='card'><div id='mdPlace'></div></div>
<h3>鑑賞の例のグラフ</h3>
<div class='controls'><label>配置 <select id='mdEx'></select></label><label>ブレ <select id='mdLevel'></select></label><label>条件 <select id='mdCond'></select></label></div>
<div class='card'>
  <p class='stat' id='mdInfo'></p>
  <h3>頭の向き r と視界の向き v</h3>
  <div id='mdRV'></div>
  <div class='legend'><span style='--c: var(--series-1)'>r（頭の向き）</span><span style='--c: var(--series-2)'>v（視界の向き）</span><span class='dot' style='--c: var(--critical)'>反転したフレーム</span><span class='box' style='--c: var(--lead)'>止まって見ている区間</span></div>
  <h3>頭の角速度 ω（5フレーム平均）</h3>
  <div id='mdW'></div>
  <div class='legend'><span style='--c: var(--series-1)'>ω</span><span class='dash' style='--c: var(--text-secondary)'>±ω₀（これより遅いと s が変わる）</span></div>
  <h3>1フレームで視界が動いた角度 Δv</h3>
  <div id='mdDV'></div>
  <div class='legend'><span style='--c: var(--series-2)'>Δv</span><span class='dot' style='--c: var(--critical)'>反転したフレーム</span></div>
</div>
<style>.mdgrid { display: grid; grid-template-columns: repeat(auto-fit, minmax(min(340px, 100%), 1fr)); gap: 12px; } .mdgrid > div { min-width: 0; } .mdgrid svg { max-width: 100%; height: auto; }</style>
";

        private const string SectionScript = @"
  const md = { metric: 1, ex: 0, level: MD.standard, cond: 2 };
  const mdMetrics = [
    ['反転したフレーム数 / 回', t => t.rev / t.k],
    ['|Δv| ≥ 0.1° の反転フレーム数 / 回', t => t.r1 / t.k],
    ['逆向きの |Δv| の合計 [°] / 回', t => t.sum / t.k],
    ['逆向きの |Δv| の最大 [°]', t => t.max]
  ];
  // 表を作る。head は見出し、rows は [先頭のセル, 数のセル...] の並び
  function mdTable(id, head, rows) {
    const box = document.getElementById(id);
    box.textContent = '';
    const table = html('table', 'cmp', null, box);
    const tr0 = html('tr', null, null, html('thead', null, null, table));
    head.forEach((s, i) => html('th', i ? 'num' : null, s, tr0));
    const body = html('tbody', null, null, table);
    rows.forEach(row => { const tr = html('tr', null, null, body); row.forEach((s, i) => html('td', i ? 'num' : null, String(s), tr)); });
  }

  function mdTables() {
    mdTable('mdParams', ['項目', '最小', 'いちばん出やすい値', '最大', '出どころ'], MD.params);
    const std = MD.noise[MD.standard];
    document.getElementById('mdSetup').textContent =
      '配置（見どころの方向 φ と顔を向ける角度）：' + MD.placements.map(p => p[0] + ' φ=' + p[1] + '°・' + p[2] + '°').join('、') +
      '（左右の両方）。ブレの標準は ' + MD.levels[MD.standard] + '°/秒。止まって見ている間のブレは ' + MD.dwellScale + ' 倍（仮定）。条件ごとの鑑賞は ' +
      std[0].k + ' 回。速さを変える計算では、加速と減速を ' + MD.ramp + ' 秒に固定しています。乱数の種 ' + MD.seed + '（同じ結果を再現できます）。';

    mdTable('mdSum', ['条件', '反転したフレーム / 回', '|Δv| ≥ 0.1° / 回', '≥ 0.5° / 回', '反転の割合 [%]', '反転していた時間 [秒] / 回', '逆向きの合計 [°] / 回', '平均 [°/フレーム]', '最大 [°]'],
      DATA.conditions.map((c, ci) => {
        const t = std[ci];
        return [c.name, fmt(t.rev / t.k, 1), fmt(t.r1 / t.k, 1), fmt(t.r5 / t.k, 2), fmt(100 * t.rev / t.n, 1), fmt(t.time / t.k, 3), rpNum(t.sum / t.k), rpNum(t.rev ? t.sum / t.rev : 0), rpNum(t.max)];
      }));

    // 実測の再生との比べ（実測のデータがあるときだけ）
    const real = RP && RP.ripple;
    document.getElementById('mdRipple').textContent = 'ω のゆらぎの標準偏差：モデル ' + MD.ripple.omega + '°/秒（1フレームごとの変化 ' + MD.ripple.alpha + '°/秒²）' +
      (real ? '、実測 ' + RP.ripple.omega + '°/秒（' + RP.ripple.alpha + '°/秒²）' : '。実測のデータ（replay_data.js）がないので比べられません。');
    const realTally = ci => {
      let n = 0, rev = 0, r1 = 0;
      RP.recordings.forEach(rec => {
        const moving = i => Math.abs(rec.w[i]) > MD.moving;
        for (let i = S.leadInFrames; i < rec.t.length; i++) {
          const late = rec.late.slice(Math.max(0, i - S.leadInFrames), i + 1).indexOf(1) >= 0;
          if (!late && moving(i) && rec.r[i] !== rec.r[i - 1]) n++;
        }
        rec.runs[ci].rev.forEach(x => {
          if (!moving(x[0])) return;
          rev++; if (Math.abs(x[2]) >= 0.1) r1++;
        });
      });
      return { n: n, rev: rev, r1: r1 };
    };
    mdTable('mdCheck', ['条件', '反転の割合 [%]：実測', 'モデル', '|Δv| ≥ 0.1° の割合 [%]：実測', 'モデル'],
      DATA.conditions.map((c, ci) => {
        const t = std[ci], r = real ? realTally(ci) : null;
        const pct = (a, b) => fmt(b ? 100 * a / b : 0, 2);
        return [c.name, r ? pct(r.rev, r.n) + '（' + r.rev + '）' : '—', pct(t.mr, t.mn), r ? pct(r.r1, r.n) + '（' + r.r1 + '）' : '—', pct(t.m1, t.mn)];
      }));

    mdSetTables();

    mdTable('mdPhase', ['条件', '加速', '一定の速さ', '減速', '止まって見ている間'],
      DATA.conditions.map((c, ci) => {
        const t = std[ci];
        return [c.name].concat(t.ph.map((v, i) => fmt(v / t.k, 1) + '（' + fmt(t.ph1[i] / t.k, 1) + '）'));
      }));
    mdTable('mdPlace', ['条件'].concat(MD.placements.map(p => p[0])),
      DATA.conditions.map((c, ci) => [c.name].concat(MD.place.map(g => fmt(g[ci].rev / g[ci].k, 1) + ' / ' + rpNum(g[ci].max)))));
  }

  // 1セット（動き出し → 止まる）ごとの逆向きの合計角度の表
  function mdSetTables() {
    const pick = (level, ci, leg) => MD.sets[level][ci].filter(x => x[3] === leg);
    const mean = a => a.reduce((s, x) => s + x, 0) / a.length;
    document.getElementById('mdSetCount').textContent = 'ブレは標準（' + MD.levels[MD.standard] + '°/秒）。行き・戻りのそれぞれで、条件ごとに ' +
      pick(MD.standard, 0, 0).length + ' セットです。';
    mdTable('mdSet', ['条件', '平均', '中央値', '95% のセットがこの値以下', '最大', '反転したフレーム（平均）', '戻りの平均'],
      DATA.conditions.map((c, ci) => {
        const go = pick(MD.standard, ci, 0), sums = go.map(x => x[1]).sort((a, b) => a - b), n = sums.length;
        const median = (sums[Math.floor((n - 1) / 2)] + sums[Math.floor(n / 2)]) / 2;
        return [c.name, rpNum(mean(sums)), rpNum(median), rpNum(sums[Math.ceil(0.95 * n) - 1]), rpNum(sums[n - 1]),
          fmt(mean(go.map(x => x[2])), 1), rpNum(mean(pick(MD.standard, ci, 1).map(x => x[1])))];
      }));
    mdTable('mdSetPlace', ['条件'].concat(MD.placements.map(p => p[0] + '（' + p[2] + '° 回る）')),
      DATA.conditions.map((c, ci) => [c.name].concat(MD.placements.map((p, pi) => {
        const sums = pick(MD.standard, ci, 0).filter(x => x[0] === pi).map(x => x[1]);
        return rpNum(mean(sums)) + '（' + rpNum(Math.max(...sums)) + '）';
      }))));
    mdTable('mdSetNoise', ['条件'].concat(MD.levels.map(l => 'ブレ ' + l + '°/秒')),
      DATA.conditions.map((c, ci) => [c.name].concat(MD.levels.map((l, li) => rpNum(mean(pick(li, ci, 0).map(x => x[1])))))));
  }

  // ブレの大きさ・速さを横軸にした折れ線。上の段が v で固定、下の段が r で固定
  function mdLines() {
    const get = mdMetrics[md.metric][1];
    const panels = [
      ['mdNv', MD.noise, MD.levels, 'ブレの大きさ [°/秒]', 'v'], ['mdSv', MD.speed, MD.speeds, '回る速さの最大 [°/秒]', 'v'],
      ['mdNr', MD.noise, MD.levels, 'ブレの大きさ [°/秒]', 'r'], ['mdSr', MD.speed, MD.speeds, '回る速さの最大 [°/秒]', 'r']
    ];
    panels.forEach(([id, groups, xs, label, width]) => {
      // 縦の範囲は、同じ横軸の2つ（v と r）でそろえる
      const all = [];
      groups.forEach(g => DATA.conditions.forEach((c, ci) => { if (c.dynamic) all.push(get(g[ci])); }));
      const top = Math.max(...all) * 1.15 || 1;
      const f = frame(id, 230, [xs[0], xs[xs.length - 1]], [0, top], label, mdMetrics[md.metric][0]);
      text('text', { x: f.m.l + 6, y: f.m.t + 8, class: 'paneltitle' }, width + ' で固定', f.svg);
      DATA.conditions.forEach((c, ci) => {
        if (!c.dynamic || c.width !== width) return;
        const ki = kList.indexOf(c.k), ys = groups.map(g => get(g[ci]));
        path(f, xs, ys, 0, 'ln s' + (ki % 3 + 1));
        ys.forEach((y, i) => {
          const mk = marker(ki % 3, f.x(xs[i]), f.y(y), kColor[ki % 3], f.plot);
          mk.addEventListener('pointermove', ev => showTip(ev, c.name, [[label, String(xs[i])], [mdMetrics[md.metric][0], rpNum(y)]]));
          mk.addEventListener('pointerleave', hideTip);
        });
      });
    });
    // グラフと同じ値の表
    mdTable('mdSweep', ['条件'].concat(MD.levels.map(l => 'ブレ ' + l), MD.speeds.map(s => '速さ ' + s)),
      DATA.conditions.map((c, ci) => [c.name].concat(MD.noise.map(g => rpNum(get(g[ci]))), MD.speed.map(g => rpNum(get(g[ci]))))));
  }

  function mdExample() {
    const ex = MD.examples.filter(e => e.level === md.level)[md.ex], rec = ex.rec, run = rec.runs[md.cond];
    const s = rpStats(run.rev);
    document.getElementById('mdInfo').textContent = DATA.conditions[md.cond].name + '／' + rec.pattern + '・' + rec.side + '／ブレ ' + MD.levels[md.level] +
      '°/秒／φ = ' + rec.phi + '°　反転したフレーム ' + s.count + ' / ' + run.n + '　逆向きの |Δv| の合計 ' + rpNum(s.sum) + '°・最大 ' + rpNum(s.max) + '°';
    rpCharts('md', rec, run, i => ex.look[i] === 1);
  }

  function buildModel() {
    const selMetric = document.getElementById('mdMetric'), selEx = document.getElementById('mdEx');
    const selLevel = document.getElementById('mdLevel'), selCond = document.getElementById('mdCond');
    if (!selMetric.options.length) {
      const fill = (sel, names) => names.forEach((s, i) => { const o = html('option', null, s, sel); o.value = String(i); });
      fill(selMetric, mdMetrics.map(m => m[0]));
      fill(selEx, MD.examples.filter(e => e.level === 0).map(e => e.rec.pattern + '・' + e.rec.side));
      fill(selLevel, MD.levels.map(l => l + '°/秒'));
      fill(selCond, DATA.conditions.map(c => c.name));
      selMetric.value = String(md.metric); selLevel.value = String(md.level); selCond.value = String(md.cond);
      selMetric.addEventListener('change', () => { md.metric = +selMetric.value; mdLines(); });
      [[selEx, 'ex'], [selLevel, 'level'], [selCond, 'cond']].forEach(([sel, key]) => sel.addEventListener('change', () => { md[key] = +sel.value; mdExample(); }));
      const legend = document.getElementById('mdLegend');
      kList.forEach((k, ki) => {
        const item = html('span', null, null, legend);
        marker(ki % 3, 6, 6.5, kColor[ki % 3], el('svg', { width: 12, height: 12 }, item));
        item.appendChild(document.createTextNode('k = ' + k));
      });
    }
    mdTables();
    mdLines();
    mdExample();
  }

";
    }
}
