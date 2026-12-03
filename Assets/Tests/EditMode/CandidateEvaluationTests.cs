// =====================================================================
// CandidateEvaluationTests.cs（自動テスト）
// ---------------------------------------------------------------------
// 【このファイルの役割】
//   影響度候補値評価モードの順番（CandidateEvaluationPlan）と、採点の集計（CandidateScores）を確かめます。
//
// 【確認していること】
//   ・1周の中に同じ候補が重ならず、周の数 × 候補の数の採点になる
//   ・周の境目で同じ候補が続かない
//   ・同じ評価者ID なら同じ順番になる
//   ・基準の行や見出し行を除いて、影響度ごとの回数・平均・標準偏差が計算できる
//   ・動的制御の式（直線型 / 反比例型）が違えば、別々に集計する
// =====================================================================

using System.Collections.Generic;
using System.Linq;
using DynamicHighlights.Core;
using NUnit.Framework;

namespace DynamicHighlights.Tests
{
    public class CandidateEvaluationTests
    {
        private static readonly float[] Candidates = { 0.25f, 0.5f, 0.75f, 1f, 1.25f, 1.5f, 1.75f, 2f, 2.25f };

        [Test]
        public void 周の数と候補の数だけの採点になり1周の中は重ならない()
        {
            List<CandidateItem> order = CandidateEvaluationPlan.BuildOrder("P01", Candidates, 3);
            Assert.AreEqual(3 * Candidates.Length, order.Count);

            for (int round = 1; round <= 3; round++)
            {
                float[] inRound = order.Where(i => i.Round == round).Select(i => i.Influence).ToArray();
                CollectionAssert.AreEquivalent(Candidates, inRound, $"{round} 周目");
            }
            for (int i = 0; i < order.Count; i++) Assert.AreEqual(i + 1, order[i].Order);
        }

        [Test]
        public void 周の境目で同じ候補が続かない()
        {
            for (int n = 1; n <= 30; n++)
            {
                List<CandidateItem> order = CandidateEvaluationPlan.BuildOrder($"P{n}", new[] { 1f, 2f, 3f }, 4);
                for (int i = 1; i < order.Count; i++)
                {
                    Assert.AreNotEqual(order[i - 1].Influence, order[i].Influence, $"P{n} の {i} 番目");
                }
            }
        }

        [Test]
        public void 同じ評価者IDなら同じ順番になる()
        {
            float[] a = CandidateEvaluationPlan.BuildOrder("P07", Candidates, 2).Select(i => i.Influence).ToArray();
            float[] b = CandidateEvaluationPlan.BuildOrder("P07", Candidates, 2).Select(i => i.Influence).ToArray();
            CollectionAssert.AreEqual(a, b);
        }

        [Test]
        public void 基準と見出しを除いて影響度ごとに集計できる()
        {
            var lines = new[]
            {
                CandidateScores.Header,
                "P01,0,0,none,5,t,t",
                "P01,1,1,0.5,6,t,t",
                "P01,2,5,0.5,8,t,t",
                "P01,1,2,1,4,t,t",
                "こわれた行",
            };
            List<ScoreSummary> summaries = CandidateScores.Summarize(CandidateScores.ParseLines(lines));

            Assert.AreEqual(2, summaries.Count);
            Assert.AreEqual(0.5f, summaries[0].Influence, 1e-4f);
            Assert.AreEqual(2, summaries[0].Count);
            Assert.AreEqual(7f, summaries[0].Mean, 1e-4f);
            Assert.AreEqual(1.41421f, summaries[0].StandardDeviation, 1e-4f); // (6, 8) の標準偏差
            Assert.AreEqual(0f, summaries[1].StandardDeviation, 1e-4f, "1回だけなら 0");

            List<string> csv = CandidateScores.ToCsvLines(summaries);
            Assert.AreEqual("Linear,0.5,2,7.000,1.414,6,8", csv[1], "式の列が無い行は直線型とみなす");
        }

        [Test]
        public void 式が違えば同じ影響度でも別々に集計する()
        {
            var lines = new[]
            {
                CandidateScores.Header,
                "P01,0,0,none,5,t,t,Hyperbolic",
                "P01,1,1,0.5,9,t,t,Hyperbolic",
                "P02,1,1,0.5,3,t,t,Linear",
                "P03,1,1,0.5,7,t,t,Hyperbolic",
            };
            List<ScoreSummary> summaries = CandidateScores.Summarize(CandidateScores.ParseLines(lines));

            Assert.AreEqual(2, summaries.Count);
            Assert.AreEqual(DynamicModel.Linear, summaries[0].Model);
            Assert.AreEqual(3f, summaries[0].Mean, 1e-4f);
            Assert.AreEqual(DynamicModel.Hyperbolic, summaries[1].Model);
            Assert.AreEqual(2, summaries[1].Count);
            Assert.AreEqual(8f, summaries[1].Mean, 1e-4f);
        }
    }
}
