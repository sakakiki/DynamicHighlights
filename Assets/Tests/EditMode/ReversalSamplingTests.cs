// =====================================================================
// ReversalSamplingTests.cs（自動テスト）
// ---------------------------------------------------------------------
// 【このファイルの役割】
//   ReversalSampling.cs（仮想の頭の動きで、頭と視界が逆向きに動くフレームを調べる計算）が正しいかをチェックします。
//
// 【確認していること】
//   ・反転の数え方（数・逆向きの |Δv| の合計と最大・連続の最長、Δr = 0 を数えないこと）
//   ・動きの作り方（Δt が 1/90 秒、領域の端から端まで動く、左向きは右向きの逆）
//   ・1フレームの計算が本番と同じ順番（ω → s → 幅 → v）になっていること
//   ・s が一定（先行研究）の定速では反転しないこと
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
            Assert.AreEqual(1.0 / 90.0, settings.TimeStep, 1e-12);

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
            Assert.AreEqual(6.0 / 90.0, settings.LeadIn, 1e-12);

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
            Assert.AreEqual(7 * 3 * 2 * 11, runs.Count);
        }
    }
}
