// =====================================================================
// SlopeSmootherTests.cs
// ---------------------------------------------------------------------
// 傾き s の変化を滑らかにする計算（Core/SlopeSmoother.cs）と、
// それを機械的なサンプリング・記録の再生に組み込んだところのテストです。
// =====================================================================

using System;
using System.Collections.Generic;
using DynamicHighlights.Core;
using NUnit.Framework;

namespace DynamicHighlights.Tests
{
    public class SlopeSmootherTests
    {
        private const double Dt = 1.0 / 72.0;

        [Test]
        public void 時定数0なら平滑化せず目標をそのまま返す()
        {
            var smoother = new SlopeSmoother(0f);
            Assert.AreEqual(0.55f, smoother.Step(0.55f, 0.0), 1e-6f);
            Assert.AreEqual(1.0f, smoother.Step(1.0f, Dt), 1e-6f);
            Assert.AreEqual(0.7f, smoother.Step(0.7f, 2 * Dt), 1e-6f);
        }

        [Test]
        public void 最初の呼び出しは目標にそのまま合わせる()
        {
            var smoother = new SlopeSmoother(0.1f);
            Assert.AreEqual(0.55f, smoother.Step(0.55f, 10.0), 1e-6f);
        }

        [Test]
        public void 段差の最初の1フレームでは変化の一部だけが現れる()
        {
            var smoother = new SlopeSmoother(0.1f);
            smoother.Step(0.55f, 0.0);
            float s = smoother.Step(1.0f, Dt);
            float expected = 0.55f + 0.45f * SlopeSmoother.FirstFrameRatio(0.1f, Dt);
            Assert.AreEqual(expected, s, 1e-5f);
            // τ = 0.1 秒・72Hz なら、1 フレームの変化は元の約 1/7（0.45 → 約 0.06）
            Assert.AreEqual(0.130f, SlopeSmoother.FirstFrameRatio(0.1f, Dt), 0.002f);
            Assert.Less(s - 0.55f, 0.07f);
        }

        [Test]
        public void τ秒後には変化の約63パーセントに追いつき最後は目標に近づく()
        {
            var smoother = new SlopeSmoother(0.1f);
            smoother.Step(0.55f, 0.0);
            float s = 0f;
            // 0.1 秒＝ 7.2 フレーム。ちょうど 72Hz の 0.1 秒後（時刻 0.1）を直接指定する
            s = smoother.Step(1.0f, 0.1);
            Assert.AreEqual(0.55f + 0.45f * (1f - (float)Math.Exp(-1.0)), s, 1e-5f);
            for (int i = 1; i <= 200; i++) s = smoother.Step(1.0f, 0.1 + i * Dt);
            Assert.AreEqual(1.0f, s, 1e-3f);
        }

        [Test]
        public void 時刻が進まないときは前の値のまま()
        {
            var smoother = new SlopeSmoother(0.1f);
            smoother.Step(0.55f, 1.0);
            smoother.Step(1.0f, 1.0 + Dt);
            float before = smoother.Current;
            Assert.AreEqual(before, smoother.Step(0.55f, 1.0 + Dt), 1e-6f); // 同じ時刻
            Assert.AreEqual(before, smoother.Step(0.55f, 0.5), 1e-6f);      // 時刻が戻った
        }

        [Test]
        public void Resetすると次の呼び出しは目標にそのまま合わせる()
        {
            var smoother = new SlopeSmoother(0.1f);
            smoother.Step(0.55f, 0.0);
            smoother.Reset();
            Assert.AreEqual(1.0f, smoother.Step(1.0f, Dt), 1e-6f);
        }

        // ---- 機械的なサンプリング・記録の再生に組み込んだところ ----

        private static List<SamplingFrame> Run(float tau)
        {
            var settings = new SamplingSettings();
            SamplingCondition condition = SamplingCondition.DynamicControl(0.04f, WidthReference.Virtual).WithSmoothing(tau);
            SamplingRegion region = ReversalSampling.DefaultRegions(settings.Phi)[0];
            SamplingMotion motion = SamplingMotion.FromAlpha(MotionKind.Decelerate, 500f, region, TurnDirection.Right);
            return ReversalSampling.Simulate(settings, condition, motion);
        }

        [Test]
        public void サンプリングで時定数0は平滑化なしと同じ結果になる()
        {
            List<SamplingFrame> plain = Run(0f);
            var settings = new SamplingSettings();
            SamplingRegion region = ReversalSampling.DefaultRegions(settings.Phi)[0];
            SamplingMotion motion = SamplingMotion.FromAlpha(MotionKind.Decelerate, 500f, region, TurnDirection.Right);
            List<SamplingFrame> reference = ReversalSampling.Simulate(
                settings, SamplingCondition.DynamicControl(0.04f, WidthReference.Virtual), motion);
            Assert.AreEqual(reference.Count, plain.Count);
            for (int i = 0; i < plain.Count; i++) Assert.AreEqual(reference[i].V, plain[i].V, 1e-6f);
        }

        [Test]
        public void サンプリングで平滑化すると傾きの1フレームの変化が小さくなる()
        {
            float MaxDs(List<SamplingFrame> f)
            {
                float m = 0f;
                for (int i = 1; i < f.Count; i++) m = Math.Max(m, Math.Abs(f[i].S - f[i - 1].S));
                return m;
            }
            float raw = MaxDs(Run(0f));
            float smooth = MaxDs(Run(0.1f));
            Assert.Greater(raw, 0.05f);          // k = 0.04 の減速では、s は 1 フレームで大きく変わる
            Assert.Less(smooth, raw * 0.5f);     // τ = 0.1 秒では、その半分以下になる
        }

        [Test]
        public void 静的な先行研究の条件では平滑化の指定は効かない()
        {
            Assert.IsNull(ReversalSampling.MakeSmoother(SamplingCondition.Fixed().WithSmoothing(0.1f)));
            Assert.IsNull(ReversalSampling.MakeSmoother(SamplingCondition.DynamicControl(0.02f, WidthReference.Virtual)));
            Assert.IsNotNull(ReversalSampling.MakeSmoother(
                SamplingCondition.DynamicControl(0.02f, WidthReference.Virtual).WithSmoothing(0.1f)));
        }
    }
}
