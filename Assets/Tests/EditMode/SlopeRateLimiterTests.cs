// =====================================================================
// SlopeRateLimiterTests.cs（自動テスト）
// ---------------------------------------------------------------------
// 傾き s の変化の速さの上限 L（Core/SlopeRateLimiter.cs）と、L の比較の設定を確かめます。
// =====================================================================

using DynamicHighlights.Core;
using NUnit.Framework;
using UnityEngine;

namespace DynamicHighlights.Tests
{
    public class SlopeRateLimiterTests
    {
        private const double Dt = 1.0 / 72.0;

        [Test]
        public void 負の値と0は上限なしで目標のまま()
        {
            foreach (float rate in new[] { -1f, 0f })
            {
                var limiter = new SlopeRateLimiter(rate);
                Assert.IsFalse(limiter.IsLimited);
                Assert.AreEqual(1f, limiter.Step(1f, 0.0));
                Assert.AreEqual(0.55f, limiter.Step(0.55f, Dt), "一気に変わる");
            }
        }

        [Test]
        public void 一フレームの変化はLかけるΔtまでで目標に着いたら止まる()
        {
            var limiter = new SlopeRateLimiter(3f);
            Assert.AreEqual(1f, limiter.Step(1f, 0.0), "最初は目標に合わせる");

            float previous = 1f;
            int frames = 0;
            for (int i = 1; i <= 30; i++)
            {
                float s = limiter.Step(0.55f, i * Dt);
                Assert.LessOrEqual(previous - s, 3f * (float)Dt + 1e-6f);
                Assert.GreaterOrEqual(s, 0.55f, "行きすぎない");
                if (s > 0.55f) frames++;
                previous = s;
            }
            Assert.AreEqual(0.55f, previous, "目標にぴったり着く");
            Assert.AreEqual(10, frames, "0.45 / 3 = 0.15 秒 ≈ 10.8 フレーム");
        }

        [Test]
        public void 上がるときも同じ上限()
        {
            var limiter = new SlopeRateLimiter(1.5f);
            limiter.Step(0.55f, 0.0);
            Assert.AreEqual(0.55f + 1.5f * (float)Dt, limiter.Step(1f, Dt), 1e-5f);
        }

        [Test]
        public void 時刻が進まなければ変わらずResetで目標に合わせ直す()
        {
            var limiter = new SlopeRateLimiter(3f);
            limiter.Step(1f, 1.0);
            Assert.AreEqual(1f, limiter.Step(0.55f, 1.0));
            limiter.Reset();
            Assert.AreEqual(0.55f, limiter.Step(0.55f, 2.0));
        }

        [Test]
        public void 設定のLの候補は0と負の値2つをはじく()
        {
            var config = ScriptableObject.CreateInstance<ExperimentConfig>();
            Assert.IsTrue(config.IsValid(out string message), message);

            config.candidateRateLimits = new[] { 3f, -1f };
            Assert.IsTrue(config.IsValid(out message), message);
            config.candidateRateLimits = new[] { 3f, 0f };
            Assert.IsFalse(config.IsValid(out _), "0 は使えない");
            config.candidateRateLimits = new[] { -1f, -5f };
            Assert.IsFalse(config.IsValid(out _), "無制限が2つ");
            config.candidateRateLimits = new float[0];
            Assert.IsFalse(config.IsValid(out _), "空");
            Object.DestroyImmediate(config);
        }

        [Test]
        public void 実験者向けの呼び方()
        {
            var trial = new PlannedTrial { Pattern = ViewingPattern.Highlight, Side = 1 };
            Assert.AreEqual("右の円柱", ExperimentPlan.DescribeSpokenTarget(trial));
            trial.Pattern = ViewingPattern.BeforeHighlight;
            trial.Side = -1;
            Assert.AreEqual("左の青い箱", ExperimentPlan.DescribeSpokenTarget(trial));
        }
    }
}
