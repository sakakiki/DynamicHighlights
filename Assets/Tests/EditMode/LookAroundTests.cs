// =====================================================================
// LookAroundTests.cs（自動テスト・EditMode）
// ---------------------------------------------------------------------
// 【このファイルの役割】
//   見回し方3パターンの計測の、順番（LookAroundPlan）と ω・α の計算・集計（LookAroundAnalysis）を確かめます。
//   角度の式が分かっている動きを作り、計算した α が式のとおりになるかを調べます。
// =====================================================================

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DynamicHighlights.Core;
using NUnit.Framework;

namespace DynamicHighlights.Tests
{
    public class LookAroundTests
    {
        private const double Frame = 1.0 / 72.0;

        // r(t) の式から、seconds 秒分の時刻と r の列を作る
        private static (List<double> times, List<float> yaws) Make(Func<double, double> yawOf, double seconds)
        {
            var times = new List<double>();
            var yaws = new List<float>();
            for (int i = 0; i * Frame <= seconds; i++)
            {
                times.Add(100.0 + i * Frame); // 時刻は 0 から始まらなくてもよい
                double yaw = yawOf(i * Frame) % 360.0;
                if (yaw > 180.0) yaw -= 360.0;
                if (yaw < -180.0) yaw += 360.0;
                yaws.Add((float)yaw);
            }
            return (times, yaws);
        }

        [Test]
        public void 順番は指定なしが最初で_残りは番号の奇数偶数で入れ替わる()
        {
            CollectionAssert.AreEqual(new[] { LookPattern.Free, LookPattern.Gentle, LookPattern.Fast }, LookAroundPlan.PatternOrder(1, false));
            CollectionAssert.AreEqual(new[] { LookPattern.Free, LookPattern.Fast, LookPattern.Gentle }, LookAroundPlan.PatternOrder(2, false));
            CollectionAssert.AreEqual(new[] { LookPattern.Free, LookPattern.Fast, LookPattern.Gentle }, LookAroundPlan.PatternOrder(1, true));

            List<LookTrial> plan = LookAroundPlan.Build(1, false, 2);
            Assert.AreEqual("free,free,gentle,gentle,fast,fast", string.Join(",", plan.Select(t => LookAroundPlan.Key(t.Pattern))));
            CollectionAssert.AreEqual(new[] { 1, 2, 1, 2, 1, 2 }, plan.Select(t => t.Trial));
            CollectionAssert.AreEqual(new[] { 1, 2, 3, 4, 5, 6 }, plan.Select(t => t.Order));
        }

        [Test]
        public void 一定の角加速度なら_3通りともその値になる()
        {
            // r = 100 t²/2 → α = 100（±180 の折り返しをまたぐように、始まりを 170° にする）
            (List<double> times, List<float> yaws) = Make(t => 170.0 + 50.0 * t * t, 2.0);
            MotionSeries series = LookAroundAnalysis.Compute(times, yaws, 5, 0.1);

            foreach (MotionSource source in new[] { MotionSource.Raw, MotionSource.Model, MotionSource.Smooth })
            {
                MotionStats stats = LookAroundAnalysis.Summarize(series, source);
                Assert.Greater(stats.FramesUsed, 100, source.ToString());
                Assert.AreEqual(100.0, stats.MeanAbsAlpha, 2.0, source.ToString()); // r は float なので少し誤差がある
                Assert.AreEqual(100.0, stats.MedianAbsAlpha, 2.0, source.ToString());
            }
        }

        [Test]
        public void 一定の速さなら_αはほぼ0で_ωはその値()
        {
            (List<double> times, List<float> yaws) = Make(t => 30.0 * t, 2.0);
            MotionStats stats = LookAroundAnalysis.Summarize(LookAroundAnalysis.Compute(times, yaws, 5, 0.1), MotionSource.Smooth);
            Assert.AreEqual(30.0, stats.MeanAbsOmega, 0.1);
            Assert.AreEqual(0.0, stats.MeanAbsAlpha, 1.0);
            Assert.AreEqual(1.0, stats.MovingRatio, 1e-9);
        }

        [Test]
        public void 細かい揺れがあると_rawのαはsmoothよりずっと大きくなる()
        {
            // ゆっくり往復する動きに、1フレームごとに ±0.01° の揺れを足す
            int i = 0;
            (List<double> times, List<float> yaws) = Make(t => 30.0 * Math.Sin(2.0 * t) + (i++ % 2 == 0 ? 0.01 : -0.01), 4.0);
            MotionSeries series = LookAroundAnalysis.Compute(times, yaws, 5, 0.1);

            double raw = LookAroundAnalysis.Summarize(series, MotionSource.Raw).MeanAbsAlpha;
            double model = LookAroundAnalysis.Summarize(series, MotionSource.Model).MeanAbsAlpha;
            double smooth = LookAroundAnalysis.Summarize(series, MotionSource.Smooth).MeanAbsAlpha;
            // 揺れが無いときの |α| の平均は 30 × 4 × 2/π ≈ 76
            Assert.AreEqual(76.0, smooth, 10.0);
            Assert.Greater(raw, smooth * 2);
            Assert.Greater(raw, model);
        }

        [Test]
        public void 加速して一定になって減速する動きは_3つの区間に分かれる()
        {
            // 1秒停止 → 1秒で 0→60°/秒 → 2秒一定 → 1秒で減速 → 1秒停止
            Func<double, double> yaw = t =>
                t < 1 ? 0 :
                t < 2 ? 30 * (t - 1) * (t - 1) :
                t < 4 ? 30 + 60 * (t - 2) :
                t < 5 ? 150 + 60 * (t - 4) - 30 * (t - 4) * (t - 4) : 180;
            (List<double> times, List<float> yaws) = Make(yaw, 6.0);
            MotionSeries series = LookAroundAnalysis.Compute(times, yaws, 5, 0.1);

            MotionPhase At(double seconds) => series.Phase[(int)Math.Round(seconds / Frame)];
            Assert.AreEqual(MotionPhase.Still, At(0.5));
            Assert.AreEqual(MotionPhase.Accel, At(1.5));
            Assert.AreEqual(MotionPhase.Steady, At(3.0));
            Assert.AreEqual(MotionPhase.Decel, At(4.5));
            Assert.AreEqual(MotionPhase.Still, At(5.5));

            // 4つの区間の時間の割合を足すと 1 になる
            double total = new[] { MotionPhase.Still, MotionPhase.Accel, MotionPhase.Steady, MotionPhase.Decel }
                .Sum(p => LookAroundAnalysis.Summarize(series, MotionSource.Smooth, p).TimeRatio);
            Assert.AreEqual(1.0, total, 1e-9);
            Assert.AreEqual(60.0, LookAroundAnalysis.Summarize(series, MotionSource.Smooth, MotionPhase.Accel).MeanAbsAlpha, 6.0);
            Assert.Less(LookAroundAnalysis.Summarize(series, MotionSource.Smooth, MotionPhase.Steady).MeanAbsAlpha, 10.0); // 境目の加減速が少し入る
        }

        [Test]
        public void 記録ファイルを集計すると_summaryができる()
        {
            string folder = Path.Combine(Path.GetTempPath(), "LookAroundTest_" + Guid.NewGuid().ToString("N"));
            try
            {
                string raw = Path.Combine(folder, LookAroundAnalysis.RawFolder);
                Directory.CreateDirectory(raw);
                // 2人分。α の大きさは P01 が 100、P02 が 300
                WriteRecording(raw, "P01", 100.0);
                WriteRecording(raw, "P02", 300.0);
                File.WriteAllText(Path.Combine(raw, "P03_free_1_x_frames.csv.partial"), "途中の記録は読まない");

                List<LookTrialSummary> summaries = LookAroundAnalysis.Aggregate(folder, 5, 0.1);
                Assert.AreEqual(2 * 3, summaries.Count, "2回 × 求め方3通り");

                string[] trials = File.ReadAllLines(Path.Combine(folder, LookAroundAnalysis.TrialsFile));
                Assert.AreEqual(1 + 6, trials.Length);
                string[] patterns = File.ReadAllLines(Path.Combine(folder, LookAroundAnalysis.PatternsFile));
                Assert.AreEqual(1 + 6 + 3, patterns.Length, "2人 × 3通り + 全員の3通り");

                string[] header = patterns[0].Split(',');
                string[] all = patterns.First(l => l.StartsWith("ALL,free,指定なし,smooth")).Split(',');
                Assert.AreEqual(header.Length, all.Length, "列の数が見出しと同じ");
                Assert.AreEqual("2", all[Array.IndexOf(header, "participants")]);
                Assert.AreEqual(200.0, double.Parse(all[Array.IndexOf(header, "mean_abs_alpha")],
                                                    System.Globalization.CultureInfo.InvariantCulture), 3.0);
                Assert.AreEqual(2, Directory.GetFiles(Path.Combine(folder, LookAroundAnalysis.AnalysisFolder)).Length);

                // 区間ごとの表：2回 × 4区間 × 3通り、平均は（2人 + 全員）× 4区間 × 3通り
                string[] phaseTrials = File.ReadAllLines(Path.Combine(folder, LookAroundAnalysis.PhaseTrialsFile));
                string[] phases = File.ReadAllLines(Path.Combine(folder, LookAroundAnalysis.PhasesFile));
                Assert.AreEqual(1 + 2 * 4 * 3, phaseTrials.Length);
                Assert.AreEqual(1 + 3 * 4 * 3, phases.Length);
                foreach (string line in phaseTrials) Assert.AreEqual(phaseTrials[0].Split(',').Length, line.Split(',').Length);
                foreach (string line in phases) Assert.AreEqual(phases[0].Split(',').Length, line.Split(',').Length);
            }
            finally
            {
                if (Directory.Exists(folder)) Directory.Delete(folder, true);
            }
        }

        private static void WriteRecording(string rawFolder, string participant, double alpha)
        {
            (List<double> times, List<float> yaws) = Make(t => 0.5 * alpha * t * t, 1.0);
            var lines = new List<string> { LookAroundAnalysis.RawHeader };
            for (int i = 0; i < times.Count; i++)
            {
                FormattableString row = $"{participant},free,1,1,{i},{i * Frame:F4},{times[i]:F5},unity,{yaws[i]:F4},0,0,0,0,1,0,{Frame:F5},72,0,";
                lines.Add(FormattableString.Invariant(row));
            }
            File.WriteAllLines(Path.Combine(rawFolder, $"{participant}_free_1_20261216_000000_frames.csv"), lines);
        }
    }
}
