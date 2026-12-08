// =====================================================================
// ModelComparisonTests.cs（自動テスト）
// ---------------------------------------------------------------------
// 【このファイルの役割】
//   3つの式を比べる計算（Core/ModelComparison.cs）を確かめます。
//
// 【確認していること】
//   ・k = 0 なら、どの式も先行研究と同じ動きになる
//   ・下限 s_min に届く角速度（直線型 80、2次型 約69.3、反比例型は届かない）
//   ・静止付近の揺れと急停止の戻りの、式どうしの大小関係
//   ・標準角速度で回している間は、どの式も先行研究と同じになる
// =====================================================================

using System.Collections.Generic;
using System.Linq;
using DynamicHighlights.Core;
using NUnit.Framework;

namespace DynamicHighlights.Tests
{
    public class ModelComparisonTests
    {
        private static ComparisonSettings Settings(float influence, WidthReference width = WidthReference.Virtual)
        {
            return new ComparisonSettings
            {
                Phi = 45f,
                Width = 20f,
                WidthReference = width,
                ReferenceSlope = 0.55f,
                LowerLimit = 0.4f,
                StandardOmega = 60f,
                BezierLength = 5f,
                Influence = influence,
            };
        }

        // 右へ 90°/秒で 90° まで回して 1秒止まる
        private static readonly HeadMove[] Moves = { new HeadMove(90f, 90f, 1f) };

        [Test]
        public void 影響度0ならどの式も先行研究と同じ動きになる()
        {
            foreach (WidthReference width in new[] { WidthReference.Virtual, WidthReference.Real })
            {
                foreach (SimulationFrame frame in ModelComparison.Simulate(Settings(0f, width), Moves, 5))
                {
                    for (int i = 0; i < ModelComparison.AllModels.Length; i++)
                    {
                        Assert.AreEqual(frame.FixedV, frame.V[i], 1e-3f, $"{width} {ModelComparison.AllModels[i]} t = {frame.Time}");
                    }
                }
            }
        }

        [Test]
        public void 下限に届く角速度が式ごとに決まる()
        {
            ComparisonSettings settings = Settings(1f);
            Assert.AreEqual(80f, ModelComparison.SaturationOmega(settings, DynamicModel.Linear), 0.2f);
            Assert.AreEqual(69.3f, ModelComparison.SaturationOmega(settings, DynamicModel.Quadratic), 0.2f);
            Assert.IsTrue(float.IsNaN(ModelComparison.SaturationOmega(settings, DynamicModel.Hyperbolic)));
        }

        [Test]
        public void 静止付近の揺れは2次型が小さく反比例型が大きい()
        {
            ComparisonSettings settings = Settings(1f);
            ModelMetrics linear = ModelComparison.Measure(settings, DynamicModel.Linear);
            ModelMetrics hyperbolic = ModelComparison.Measure(settings, DynamicModel.Hyperbolic);
            ModelMetrics quadratic = ModelComparison.Measure(settings, DynamicModel.Quadratic);

            Assert.Less(quadratic.StillJitter, linear.StillJitter);
            Assert.Greater(hyperbolic.StillJitter, linear.StillJitter);
        }

        [Test]
        public void 急停止の戻りは反比例型が小さく2次型は直線型と同じになる()
        {
            ComparisonSettings settings = Settings(1f);
            ModelMetrics linear = ModelComparison.Measure(settings, DynamicModel.Linear);
            ModelMetrics hyperbolic = ModelComparison.Measure(settings, DynamicModel.Hyperbolic);
            ModelMetrics quadratic = ModelComparison.Measure(settings, DynamicModel.Quadratic);

            Assert.Less(hyperbolic.StopDrift, linear.StopDrift);
            // 150°/秒では直線型も2次型も下限、0°/秒ではどちらも 1 なので、戻る量は同じ
            Assert.AreEqual(linear.StopDrift, quadratic.StopDrift, 1e-3f);
        }

        [Test]
        public void 標準角速度で回している間はどの式も先行研究と同じになる()
        {
            var moves = new[] { new HeadMove(90f, 60f, 0f) };
            List<SimulationFrame> frames = ModelComparison.Simulate(Settings(1f), moves, 5);

            // 平均に使うフレームが、すべて「回っている間」になるところから後を調べる
            foreach (SimulationFrame frame in frames.Skip(6).Take(frames.Count - 7))
            {
                for (int i = 0; i < ModelComparison.AllModels.Length; i++)
                {
                    Assert.AreEqual(frame.FixedV, frame.V[i], 0.05f, $"{ModelComparison.AllModels[i]} t = {frame.Time}");
                }
            }
        }

        [Test]
        public void シミュレーションは指定した角度まで回って止まる()
        {
            List<SimulationFrame> frames = ModelComparison.Simulate(Settings(1f), Moves, 5);

            Assert.AreEqual(0f, frames[0].R, 1e-4f);
            Assert.AreEqual(90f, frames[frames.Count - 1].R, 1e-4f);
            Assert.AreEqual(0f, frames[frames.Count - 1].Omega, 1e-3f);
            Assert.AreEqual(2f, frames[frames.Count - 1].Time, 0.05f, "回転 1 秒 ＋ 停止 1 秒");
        }
    }
}
