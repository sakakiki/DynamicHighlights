// =====================================================================
// ReversalSamplingTests.cs（自動テスト）
// ---------------------------------------------------------------------
// 【このファイルの役割】
//   ReversalSampling.cs（仮想の頭の動きで、頭と視界が逆向きに動くフレームを調べる計算）が正しいかをチェックします。
//
// 【確認していること】
//   ・反転の数え方（数・逆向きの |Δv| の合計と最大・連続の最長、Δr = 0 を数えないこと）
//   ・動きの作り方（Δt が 1/72 秒、領域の端から端まで動く、左向きは右向きの逆）
//   ・1フレームの計算が本番と同じ順番（ω → s → 幅 → v）になっていること
//   ・s が一定（先行研究）の定速では反転しないこと
//   ・α を指定した動き（ω_max = √(2αD)）と、実測から α を求める計算（HeadMotionMeasurement：いまの α、計測ごとのピーク、その最小・中央値・最大）
// =====================================================================

using System.Collections.Generic;
using DynamicHighlights.Core;
using NUnit.Framework;

namespace DynamicHighlights.Tests
{
    public class ReversalSamplingTests
    {
        private static readonly SamplingRegion Near = new SamplingRegion("手前", 5f, 25f);

        [Test]
        public void 反転を数える()
        {
            // Δr はずっと +1。Δv は +1, −0.5, −0.25, +1, −2 → 反転は3フレーム、連続の最長は2
            var r = new List<float> { 0f, 1f, 2f, 3f, 4f, 5f };
            var v = new List<float> { 0f, 1f, 0.5f, 0.25f, 1.25f, -0.75f };
            ReversalStats stats = ReversalSampling.CountReversals(r, v);
            Assert.AreEqual(5, stats.Frames);
            Assert.AreEqual(3, stats.Reversed);
            Assert.AreEqual(2.75f, stats.BackwardSum, 1e-5f);
            Assert.AreEqual(2f, stats.BackwardMax, 1e-5f);
            Assert.AreEqual(2, stats.LongestRun);
        }

        [Test]
        public void 頭が止まっているフレームは数えない()
        {
            var r = new List<float> { 0f, 0f, 0f, 1f };
            var v = new List<float> { 0f, 0.1f, -0.1f, 1f };
            ReversalStats stats = ReversalSampling.CountReversals(r, v);
            Assert.AreEqual(1, stats.Frames);
            Assert.AreEqual(0, stats.Reversed);
        }

        [Test]
        public void 数えないフレームを指定できる()
        {
            var r = new List<float> { 0f, 1f, 2f };
            var v = new List<float> { 0f, -1f, -2f };
            var evaluated = new List<bool> { false, false, true };
            ReversalStats stats = ReversalSampling.CountReversals(r, v, evaluated);
            Assert.AreEqual(1, stats.Frames);
            Assert.AreEqual(1, stats.Reversed);
        }

        [Test]
        public void 時刻ステップと動きの範囲()
        {
            var settings = new SamplingSettings();
            Assert.AreEqual(1.0 / 72.0, settings.TimeStep, 1e-12);
            CollectionAssert.AreEqual(new[] { 5f, 10f, 500f, 750f, 1000f }, settings.AccelerationAlphas); // 僅かな加減速 ＋ 2026-12-11 の実測から決めた値
            CollectionAssert.AreEqual(new[] { 5f, 10f, 500f, 750f, 1000f }, settings.DecelerationAlphas);

            foreach (MotionKind kind in new[] { MotionKind.Constant, MotionKind.Accelerate, MotionKind.Decelerate })
            {
                var motion = new SamplingMotion(kind, 90f, Near, TurnDirection.Right);
                List<SamplingFrame> frames = ReversalSampling.Simulate(settings, SamplingCondition.Fixed(), motion);

                // 隣り合うフレームの時刻の差は Δt
                Assert.AreEqual(settings.TimeStep, frames[1].Time - frames[0].Time, 1e-9);
                // 領域に入る時刻（助走の終わり）で r は領域の始まり
                Assert.AreEqual(Near.Start, motion.PositionAt(0.0), 1e-4f);
                // 動きの終わりで r は領域の終わり
                Assert.AreEqual(Near.End, motion.PositionAt(motion.Duration), 1e-3f);
                // 最後のフレームは、終わりの手前 1 フレーム以内
                SamplingFrame last = frames[frames.Count - 1];
                Assert.LessOrEqual(last.R, Near.End + 1e-3f);
                Assert.Greater(last.Time, settings.LeadIn + motion.Duration - settings.TimeStep - 1e-9);
                // 数えるフレームは領域に入った後だけ
                foreach (SamplingFrame f in frames)
                {
                    if (f.Evaluated) Assert.GreaterOrEqual(f.R, Near.Start - 1e-4f);
                }
            }
        }

        [Test]
        public void 助走はNプラス1フレームで領域に入る時点で平均がそろう()
        {
            var settings = new SamplingSettings();
            Assert.AreEqual(settings.FrameCount + 1, settings.LeadInFrames);
            Assert.AreEqual(6.0 / 72.0, settings.LeadIn, 1e-12);

            // 定速 30°/秒：領域に入るフレーム（番号 N+1）で ω はちょうど 30°/秒、s も本来の値になっている
            var condition = SamplingCondition.DynamicControl(0.02f, WidthReference.Virtual);
            var motion = new SamplingMotion(MotionKind.Constant, 30f, Near, TurnDirection.Right);
            List<SamplingFrame> frames = ReversalSampling.Simulate(settings, condition, motion);
            SamplingFrame entry = frames[settings.LeadInFrames];
            Assert.IsFalse(entry.Evaluated);          // 入った瞬間の変化は数えない
            Assert.IsTrue(frames[settings.LeadInFrames + 1].Evaluated);
            Assert.AreEqual(Near.Start, entry.R, 1e-4f);
            Assert.AreEqual(30f, entry.Omega, 1e-3f);
            Assert.AreEqual(HighlightMapping.SlopeFromOmega(30f, settings.StandardOmega, settings.ReferenceSlope, 0.02f), entry.S, 1e-4f);
        }

        [Test]
        public void 減速は領域の終わりで止まる()
        {
            var motion = new SamplingMotion(MotionKind.Decelerate, 90f, Near, TurnDirection.Right);
            Assert.AreEqual(90f * 90f / (2f * 20f), motion.Alpha, 1e-3f); // α = ω_max²/(2D)
            double h = 1e-4;
            float speedAtEnd = (float)((motion.PositionAt(motion.Duration) - motion.PositionAt(motion.Duration - h)) / h);
            Assert.AreEqual(0f, speedAtEnd, 0.05f);
        }

        [Test]
        public void 左向きは右向きの逆()
        {
            foreach (MotionKind kind in new[] { MotionKind.Constant, MotionKind.Accelerate, MotionKind.Decelerate })
            {
                var right = new SamplingMotion(kind, 45f, Near, TurnDirection.Right);
                var left = new SamplingMotion(kind, 45f, Near, TurnDirection.Left);
                for (double tau = -0.3; tau < right.Duration; tau += 0.05)
                {
                    // 右向きで始まりから進んだ距離 ＝ 左向きで終わりから戻った距離
                    Assert.AreEqual(right.PositionAt(tau) - Near.Start, Near.End - left.PositionAt(tau), 1e-4f);
                }
            }
        }

        [Test]
        public void 一フレームの計算は本番と同じ順番()
        {
            var settings = new SamplingSettings();
            var condition = SamplingCondition.DynamicControl(0.02f, WidthReference.Real);
            var motion = new SamplingMotion(MotionKind.Accelerate, 90f, new SamplingRegion("見どころ", 37f, 53f), TurnDirection.Right);
            List<SamplingFrame> frames = ReversalSampling.Simulate(settings, condition, motion);

            // 同じ r の列を、本番と同じ部品で計算し直して比べる
            var estimator = new AngularVelocityEstimator(settings.FrameCount);
            for (int i = 0; i < frames.Count; i++)
            {
                estimator.AddSample(frames[i].Time, frames[i].R);
                float s = HighlightMapping.SlopeFromOmega(estimator.Omega, settings.StandardOmega, settings.ReferenceSlope, 0.02f);
                float width = HighlightMapping.EffectiveWidth(WidthReference.Real, settings.Width, settings.ReferenceSlope, s);
                float v = HighlightMapping.MapAbsolute(frames[i].R, settings.Phi, width, s, settings.BezierLength);
                Assert.AreEqual(estimator.Omega, frames[i].Omega, 1e-5f);
                Assert.AreEqual(s, frames[i].S, 1e-6f);
                Assert.AreEqual(v, frames[i].V, 1e-5f);
            }
        }

        [Test]
        public void 先行研究の定速では反転しない()
        {
            var settings = new SamplingSettings();
            foreach (SamplingRegion region in ReversalSampling.DefaultRegions(settings.Phi))
            {
                foreach (TurnDirection direction in new[] { TurnDirection.Right, TurnDirection.Left })
                {
                    foreach (float speed in ReversalSampling.DefaultConstantSpeeds)
                    {
                        var motion = new SamplingMotion(MotionKind.Constant, speed, region, direction);
                        List<SamplingFrame> frames = ReversalSampling.Simulate(settings, SamplingCondition.Fixed(), motion);
                        Assert.AreEqual(0, ReversalSampling.CountReversals(frames).Reversed, $"{region.Name} {direction} {speed}");
                    }
                }
            }
        }

        [Test]
        public void 全部の計算の数()
        {
            var settings = new SamplingSettings();
            List<SamplingRun> runs = ReversalSamplingReport.RunAll(settings, new[] { 0.01f, 0.02f, 0.04f });
            // 条件 7 × 領域 3 × 向き 2 × 動き 11
            Assert.AreEqual(7 * 5 * 2 * 15, runs.Count);
        }
        [Test]
        public void αを指定した減速は領域の端で止まり速さはルート2αD()
        {
            var motion = SamplingMotion.FromAlpha(MotionKind.Decelerate, 200f, Near, TurnDirection.Right);
            Assert.AreEqual(200f, motion.Alpha, 1e-2f);
            Assert.AreEqual((float)System.Math.Sqrt(2.0 * 200.0 * 20.0), motion.Speed, 1e-3f); // ω_max = √(2αD)
            Assert.AreEqual(Near.End, motion.PositionAt(motion.Duration), 1e-3f);
        }

        [Test]
        public void 動きの一覧は設定のαを使う()
        {
            var settings = new SamplingSettings
            {
                AccelerationAlphas = new[] { 100f, 300f },
                DecelerationAlphas = new[] { 150f },
            };
            List<SamplingMotion> motions = ReversalSampling.DefaultMotions(Near, TurnDirection.Right, settings);
            Assert.AreEqual(ReversalSampling.DefaultConstantSpeeds.Length + 3, motions.Count);
            int first = ReversalSampling.DefaultConstantSpeeds.Length;
            Assert.AreEqual(MotionKind.Accelerate, motions[first].Kind);
            Assert.AreEqual(100f, motions[first].Alpha, 1e-2f);
            Assert.AreEqual(300f, motions[first + 1].Alpha, 1e-2f);
            Assert.AreEqual(MotionKind.Decelerate, motions[first + 2].Kind);
            Assert.AreEqual(150f, motions[first + 2].Alpha, 1e-2f);
        }

        [Test]
        public void 見どころの中でも中心を過ぎて回し始めるか手前で止めると反転する()
        {
            var settings = new SamplingSettings();
            SamplingCondition condition = SamplingCondition.DynamicControl(0.02f, WidthReference.Virtual);
            var before = new SamplingRegion("中心の手前", 35f, 40f); // 見どころ（35〜55°）の中で、中心 45° より手前
            var after = new SamplingRegion("中心の奥", 50f, 55f);
            int Reversed(MotionKind kind, SamplingRegion region)
            {
                SamplingMotion motion = SamplingMotion.FromAlpha(kind, 500f, region, TurnDirection.Right);
                return ReversalSampling.CountReversals(ReversalSampling.Simulate(settings, condition, motion)).Reversed;
            }

            Assert.Greater(Reversed(MotionKind.Accelerate, after), 0);  // 中心から遠ざかる向きに回し始める
            Assert.Greater(Reversed(MotionKind.Decelerate, before), 0); // 中心へ向かう途中で止める
            Assert.AreEqual(0, Reversed(MotionKind.Accelerate, before));
            Assert.AreEqual(0, Reversed(MotionKind.Decelerate, after));
        }

        [Test]
        public void 百分位は線形補間()
        {
            var sorted = new List<float> { 10f, 20f, 30f, 40f, 50f };
            Assert.AreEqual(30f, HeadMotionMeasurement.Percentile(sorted, 50f), 1e-4f);
            Assert.AreEqual(46f, HeadMotionMeasurement.Percentile(sorted, 90f), 1e-4f);
            Assert.AreEqual(50f, HeadMotionMeasurement.Percentile(sorted, 100f), 1e-4f);
            Assert.AreEqual(0f, HeadMotionMeasurement.Percentile(new List<float>(), 50f));
        }

        [Test]
        public void 一定の加速と減速のログから加速と減速のピークが求まる()
        {
            // 90Hz のログ：0.5 秒止まる → α = 300 で 0.5 秒加速 → α = 300 で 0.5 秒減速 → 0.5 秒止まる
            var times = new List<double>();
            var yaws = new List<float>();
            ConstantAccelerationYaw(times, yaws);
            AlphaPeaks peaks = HeadMotionMeasurement.PeaksFromYaw(times, yaws, 5);
            AlphaPeaks smooth = HeadMotionMeasurement.PeaksFromYaw(times, yaws, 5, AlphaDefinition.Smoothed);
            // 加速・減速の途中では、どちらの求め方でもちょうど α = 300 になる（切り替わりの前後は平均で小さくなるだけ）
            Assert.AreEqual(300f, peaks.Acceleration, 1f);
            Assert.AreEqual(300f, peaks.Deceleration, 1f);
            Assert.AreEqual(300f, smooth.Acceleration, 1f);
            Assert.AreEqual(300f, smooth.Deceleration, 1f);
        }

        /// <summary>一定の加速と減速をする頭の向き r の列（α = 300°/秒²、90Hz）</summary>
        private static void ConstantAccelerationYaw(List<double> times, List<float> yaws)
        {
            const double dt = 1.0 / 90.0, a = 300.0;
            for (int n = 0; n <= 180; n++)
            {
                double t = n * dt, r;
                if (t <= 0.5) r = 0.0;
                else if (t <= 1.0) r = 0.5 * a * (t - 0.5) * (t - 0.5);
                else if (t <= 1.5) r = 37.5 + 150.0 * (t - 1.0) - 0.5 * a * (t - 1.0) * (t - 1.0);
                else r = 75.0;
                times.Add(t);
                yaws.Add((float)r);
            }
        }

        [Test]
        public void 角加速度は離れたフレームのωの差()
        {
            // なめらかにした α：5フレーム離れた差
            var smooth = AngularAccelerationEstimator.Create(AlphaDefinition.Smoothed, 5);
            for (int n = 0; n < 5; n++)
            {
                smooth.AddSample(n * 0.01, 10f + 2f * n); // ω が 1 フレーム（0.01 秒）に 2 ずつ増える → α = 200
                Assert.IsFalse(smooth.HasValue);          // 6 個たまるまでは出ない
            }
            smooth.AddSample(0.05, 20f);
            Assert.IsTrue(smooth.HasValue);
            Assert.AreEqual(200f, smooth.Alpha, 1e-2f);

            // 制御が受ける α：1フレームごとの差（2個で出る）
            var perFrame = AngularAccelerationEstimator.Create(AlphaDefinition.PerFrame, 5);
            perFrame.AddSample(0.00, 10f);
            Assert.IsFalse(perFrame.HasValue);
            perFrame.AddSample(0.01, 12f);
            Assert.IsTrue(perFrame.HasValue);
            Assert.AreEqual(200f, perFrame.Alpha, 1e-2f);

            // 左向き（ω が負）で速さが増える → α も負で、「加速」と判定する
            Assert.AreEqual(1, AngularAccelerationEstimator.Classify(-30f, -200f, 5f));
            Assert.AreEqual(-1, AngularAccelerationEstimator.Classify(-30f, 200f, 5f));
            Assert.AreEqual(0, AngularAccelerationEstimator.Classify(2f, 200f, 5f)); // ほぼ止まっている
        }

        [Test]
        public void 短く鋭い変化はなめらかにしたαでは小さく出る()
        {
            // ω̄ が1フレームだけで 30 増える（0.01 秒）：制御が受ける α は 3000、なめらかにした α は 1/5 の 600
            var perFrame = new AlphaPeaks();
            var smoothPeaks = new AlphaPeaks();
            var a1 = AngularAccelerationEstimator.Create(AlphaDefinition.PerFrame, 5);
            var a5 = AngularAccelerationEstimator.Create(AlphaDefinition.Smoothed, 5);
            for (int n = 0; n < 15; n++)
            {
                float omega = n < 8 ? 10f : 40f;
                a1.AddSample(n * 0.01, omega);
                a5.AddSample(n * 0.01, omega);
                if (a1.HasValue) perFrame.Add(omega, a1.Alpha, 5f);
                if (a5.HasValue) smoothPeaks.Add(omega, a5.Alpha, 5f);
            }
            Assert.AreEqual(3000f, perFrame.Acceleration, 1f);
            Assert.AreEqual(600f, smoothPeaks.Acceleration, 1f);
        }

        [Test]
        public void 計測ごとのピークの最小と中央値と最大をまとめる()
        {
            AlphaPeaks Run(float acceleration, float deceleration)
            {
                var p = new AlphaPeaks();
                p.Add(30f, acceleration, 5f);     // 右向きで速くなる → 加速
                p.Add(30f, -deceleration, 5f);    // 右向きで遅くなる → 減速
                return p;
            }
            var runs = new List<AlphaPeaks> { Run(100f, 400f), Run(300f, 200f), Run(200f, 600f), new AlphaPeaks() };
            MeasuredHeadMotion m = HeadMotionMeasurement.Summarize(runs);
            Assert.IsNotNull(m);
            Assert.AreEqual(4, m.Files);
            Assert.AreEqual(3, m.AccelerationPeaks); // ピークの無い計測は除く
            CollectionAssert.AreEqual(new[] { 100f, 200f, 300f }, m.AccelerationAlphas);
            CollectionAssert.AreEqual(new[] { 200f, 400f, 600f }, m.DecelerationAlphas);
            Assert.IsNull(HeadMotionMeasurement.Summarize(new List<AlphaPeaks> { new AlphaPeaks() }));
        }

        [Test]
        public void フレームログからピークを読む()
        {
            string path = System.IO.Path.GetTempFileName();
            try
            {
                System.IO.File.WriteAllText(path,
                    "frame,trial_time_s,r_deg,omega_deg_per_s,alpha_deg_per_s2,alpha_smooth_deg_per_s2\n" +
                    "0,0.0000,0.000,0.000,,\n" +                // α がまだ無い行は飛ばす
                    "1,0.0111,0.100,20.000,350.0,\n" +
                    "2,0.0222,0.300,40.000,500.0,300.0\n" +
                    "3,0.0333,0.600,30.000,-800.0,-450.0\n" +
                    "4,0.0444,0.700,3.000,-900.0,-900.0\n");    // ほぼ止まっている行は数えない
                AlphaPeaks peaks = HeadMotionMeasurement.ReadPeaks(path);
                Assert.AreEqual(500f, peaks.Acceleration, 1e-3f);
                Assert.AreEqual(800f, peaks.Deceleration, 1e-3f);
                AlphaPeaks smooth = HeadMotionMeasurement.ReadPeaks(path, AlphaDefinition.Smoothed);
                Assert.AreEqual(300f, smooth.Acceleration, 1e-3f);
                Assert.AreEqual(450f, smooth.Deceleration, 1e-3f);
            }
            finally
            {
                System.IO.File.Delete(path);
            }
        }

        [Test]
        public void 古い形式のログはrから計算し直す()
        {
            // なめらかにした α の列が無い古いログ：alpha_deg_per_s2 の意味が違うので使わず、r から求め直す
            var times = new List<double>();
            var yaws = new List<float>();
            ConstantAccelerationYaw(times, yaws);
            var text = new System.Text.StringBuilder("frame,trial_time_s,r_deg,omega_deg_per_s,alpha_deg_per_s2\n");
            for (int i = 0; i < times.Count; i++)
                text.AppendLine(string.Format(System.Globalization.CultureInfo.InvariantCulture,
                    "{0},{1:F6},{2:F4},0,9999", i, times[i], yaws[i]));
            string path = System.IO.Path.GetTempFileName();
            try
            {
                System.IO.File.WriteAllText(path, text.ToString());
                AlphaPeaks peaks = HeadMotionMeasurement.ReadPeaks(path);
                Assert.AreEqual(300f, peaks.Acceleration, 2f);
                Assert.AreEqual(300f, peaks.Deceleration, 2f);
            }
            finally
            {
                System.IO.File.Delete(path);
            }
        }

        [Test]
        public void 実測を使うと設定のαが置き換わる()
        {
            var settings = new SamplingSettings();
            var measured = new MeasuredHeadMotion
            {
                Files = 2, Labels = new[] { "最小", "最大" },
                AccelerationAlphas = new[] { 120f, 400f }, DecelerationAlphas = new[] { 90f, 350f },
            };
            settings.UseMeasurement(measured);
            CollectionAssert.AreEqual(new[] { 120f, 400f }, settings.AccelerationAlphas);
            CollectionAssert.AreEqual(new[] { 90f, 350f }, settings.DecelerationAlphas);
            StringAssert.Contains("実測", settings.AlphaSource);
        }
    }
}
