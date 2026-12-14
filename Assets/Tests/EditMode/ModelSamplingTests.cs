// =====================================================================
// ModelSamplingTests.cs
// ---------------------------------------------------------------------
// 鑑賞の動きのモデル（Core/ModelSampling.cs）のテストです。
// =====================================================================

using System.Collections.Generic;
using DynamicHighlights.Core;
using NUnit.Framework;

namespace DynamicHighlights.Tests
{
    public class ModelSamplingTests
    {
        private static ModelTrial Trial(bool left) => new ModelTrial
        {
            Placement = new ModelPlacement("見どころ", 45f, 45f), Left = left,
            Peak = 42, Rise = 0.6, Fall = 0.6, Dwell = 1, NoiseSeed = 1,
        };

        [Test]
        public void ブレが無ければ目的の角度まで回って正面に戻る()
        {
            ModelMotion motion = ModelSampling.Generate(new SamplingSettings(), new ModelSettings(), Trial(false), 0f);
            float max = 0f;
            foreach (float r in motion.Recording.R) max = System.Math.Max(max, r);
            Assert.AreEqual(45f, max, 0.5f);
            Assert.AreEqual(0f, motion.Recording.R[motion.Recording.R.Count - 1], 0.5f);
            Assert.AreEqual(45f, motion.Recording.Phi);
        }

        [Test]
        public void 左向きは右向きの鏡写し()
        {
            var settings = new SamplingSettings();
            var model = new ModelSettings();
            ModelMotion right = ModelSampling.Generate(settings, model, Trial(false), 0f);
            ModelMotion left = ModelSampling.Generate(settings, model, Trial(true), 0f);
            Assert.AreEqual(-45f, left.Recording.Phi);
            for (int i = 0; i < right.Recording.R.Count; i++) Assert.AreEqual(-right.Recording.R[i], left.Recording.R[i], 1e-4f);
        }

        [Test]
        public void 距離が短いときは最高速度を下げる()
        {
            double peak = 80;
            ModelSampling.Plan(30, ref peak, 0.6, 0.6, out double cruise);
            Assert.AreEqual(0, cruise, 1e-9);
            Assert.AreEqual(50, peak, 1e-9);
        }

        [Test]
        public void 同じ種なら同じ動きになりブレを大きくすると揺れが大きくなる()
        {
            var settings = new SamplingSettings();
            var model = new ModelSettings();
            var small = new List<HeadRecording>();
            var large = new List<HeadRecording>();
            foreach (ModelTrial trial in ModelSampling.CreateTrials(model, 2))
            {
                small.Add(ModelSampling.Generate(settings, model, trial, 1f).Recording);
                large.Add(ModelSampling.Generate(settings, model, trial, 4f).Recording);
            }
            ModelMotion again = ModelSampling.Generate(settings, model, ModelSampling.CreateTrials(model, 2)[0], 1f);
            CollectionAssert.AreEqual(small[0].R, again.Recording.R);

            ModelSampling.Ripple(settings, small, out double smallSd, out _);
            ModelSampling.Ripple(settings, large, out double largeSd, out _);
            Assert.Greater(largeSd, smallSd * 2);
        }
    }
}
