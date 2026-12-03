// =====================================================================
// ExperimentPlanTests.cs（自動テスト）
// ---------------------------------------------------------------------
// 【このファイルの役割】
//   ExperimentPlan.cs（試行の並び）と、ExperimentConfig の設定チェックが正しく動くかを確かめます。
//
// 【確認していること】
//   ・練習3試行 ＋ 本番（3パターン × (n+1)条件 × 6試行）ができる
//   ・セットの中では右左交互で、右と左が同じ回数
//   ・パターンごとに全条件（先行研究 ＋ 動的 × n）が1回ずつ続けて入る
//   ・本番に「通常（制御なし）」が入らず、影響度 k は動的制御の試行にだけある
//   ・パターンの角度が設定どおりで、向き（右/左）と符号がそろっている
//   ・ラテン方格（Williams 法）の表が釣り合っている
//   ・被験者を表の行数ぶん集めると、条件の順番が偏らない
//   ・同じ被験者ID なら毎回同じ並びになる（再現性）
//   ・おかしな設定（鑑賞対象が見どころ範囲の中、影響度の重複など）を見つけられる
//
// 【ScriptableObject.CreateInstance について】
//   設定ファイル（ExperimentConfig）は ScriptableObject なので、new ではなく
//   ScriptableObject.CreateInstance で作ります。値はスクリプトに書いた初期値になります。
// =====================================================================

using System.Collections.Generic;
using System.Linq;
using DynamicHighlights.Core;
using NUnit.Framework;
using UnityEngine;

namespace DynamicHighlights.Tests
{
    /// <summary>ラテン方格の表だけを確かめるテスト（設定ファイルを使わない）</summary>
    public class LatinSquareTests
    {
        [Test]
        public void ラテン方格の行数は偶数ならn奇数なら2n()
        {
            Assert.AreEqual(4, ExperimentPlan.BalancedLatinSquare(4).Length);
            Assert.AreEqual(6, ExperimentPlan.BalancedLatinSquare(3).Length);
        }

        [Test]
        public void ラテン方格はどの順番にも各条件が同じ回数現れる()
        {
            for (int n = 2; n <= 7; n++)
            {
                int[][] square = ExperimentPlan.BalancedLatinSquare(n);
                for (int position = 0; position < n; position++)
                {
                    for (int condition = 0; condition < n; condition++)
                    {
                        int count = square.Count(row => row[position] == condition);
                        Assert.AreEqual(square.Length / n, count, $"n={n} 順番{position} 条件{condition}");
                    }
                }
            }
        }

        [Test]
        public void ラテン方格は直後に来る組が同じ回数現れる()
        {
            for (int n = 2; n <= 7; n++)
            {
                int[][] square = ExperimentPlan.BalancedLatinSquare(n);
                var pairs = new Dictionary<(int, int), int>();
                foreach (int[] row in square)
                {
                    for (int i = 0; i + 1 < n; i++)
                    {
                        var key = (row[i], row[i + 1]);
                        pairs[key] = pairs.TryGetValue(key, out int c) ? c + 1 : 1;
                    }
                }
                Assert.AreEqual(n * (n - 1), pairs.Count, $"n={n} すべての組が現れる");
                Assert.AreEqual(1, pairs.Values.Distinct().Count(), $"n={n} どの組も同じ回数");
            }
        }

        [Test]
        public void 条件の名前にk値が入る()
        {
            Assert.AreEqual("Fixed", ExperimentPlan.ConditionCode(ViewingCondition.FixedControl, null));
            Assert.AreEqual("Dynamic_k0.5", ExperimentPlan.ConditionCode(ViewingCondition.DynamicControl, 0.5f));
            Assert.AreEqual("NoControl", ExperimentPlan.ConditionCode(ViewingCondition.NoControl, null));
            Assert.AreEqual("Hyperbolic_k0.7",
                ExperimentPlan.ConditionCode(ViewingCondition.DynamicControl, 0.7f, DynamicModel.Hyperbolic));
            Assert.AreEqual("Fixed",
                ExperimentPlan.ConditionCode(ViewingCondition.FixedControl, null, DynamicModel.Hyperbolic));
        }
    }

    public class ExperimentPlanTests
    {
        private ExperimentConfig _config;

        [SetUp]
        public void SetUp()
        {
            _config = ScriptableObject.CreateInstance<ExperimentConfig>();
        }

        [TearDown]
        public void TearDown()
        {
            Object.DestroyImmediate(_config);
        }

        /// <summary>条件の数（先行研究 1 ＋ 動的 × n）。初期値は n = 3 なので 4。</summary>
        private int ConditionCount => 1 + _config.experimentInfluences.Length;

        [Test]
        public void 練習3試行と本番の全セットができる()
        {
            List<PlannedTrial> trials = ExperimentPlan.Build("P01", _config);
            Assert.AreEqual(3 + 3 * ConditionCount * 6, trials.Count);

            // 練習：通常のVR視聴で、3パターンを1回ずつ
            List<PlannedTrial> practice = trials.Where(t => t.IsPractice).ToList();
            Assert.AreEqual(3, practice.Count);
            Assert.IsTrue(practice.All(t => t.Condition == ViewingCondition.NoControl));
            CollectionAssert.AreEquivalent(ExperimentPlan.AllPatterns, practice.Select(t => t.Pattern).ToArray());

            // 通し番号は 1 から順に並ぶ
            for (int i = 0; i < trials.Count; i++) Assert.AreEqual(i + 1, trials[i].Number);
        }

        [Test]
        public void 本番に通常条件は入らず影響度は動的制御だけにある()
        {
            foreach (PlannedTrial t in ExperimentPlan.Build("P04", _config).Where(t => !t.IsPractice))
            {
                Assert.AreNotEqual(ViewingCondition.NoControl, t.Condition);
                Assert.AreEqual(t.Condition == ViewingCondition.DynamicControl, t.Influence.HasValue);
            }
        }

        [Test]
        public void セットの中では右左交互で同じ回数になる()
        {
            List<PlannedTrial> trials = ExperimentPlan.Build("P03", _config);
            foreach (IGrouping<int, PlannedTrial> set in trials.Where(t => !t.IsPractice).GroupBy(t => t.SetNumber))
            {
                List<PlannedTrial> list = set.OrderBy(t => t.TrialInSet).ToList();
                Assert.AreEqual(6, list.Count, $"セット {set.Key}");
                for (int i = 1; i < list.Count; i++)
                {
                    Assert.AreEqual(-list[i - 1].Side, list[i].Side, $"セット {set.Key} の {i + 1} 試行目は前と逆向き");
                }
                Assert.AreEqual(3, list.Count(t => t.Side > 0), "右が3回");
                Assert.AreEqual(1, list.Select(t => ExperimentPlan.ConditionCode(t.Condition, t.Influence)).Distinct().Count(),
                    "セットの中は同じ条件");
                Assert.AreEqual(1, list.Select(t => t.Pattern).Distinct().Count(), "セットの中は同じパターン");
            }
        }

        [Test]
        public void パターンごとに全条件が1回ずつ続けて行われる()
        {
            List<PlannedTrial> trials = ExperimentPlan.Build("P02", _config);
            List<PlannedTrial> firstOfSets = trials.Where(t => !t.IsPractice && t.TrialInSet == 1).ToList();
            Assert.AreEqual(3 * ConditionCount, firstOfSets.Count);

            string[] expected = ExperimentPlan.ExperimentConditions(_config)
                .Select(c => ExperimentPlan.ConditionCode(c.Condition, c.Influence)).ToArray();
            for (int p = 0; p < 3; p++)
            {
                List<PlannedTrial> block = firstOfSets.Skip(p * ConditionCount).Take(ConditionCount).ToList();
                Assert.AreEqual(1, block.Select(t => t.Pattern).Distinct().Count(), "続けて同じパターン");
                CollectionAssert.AreEquivalent(expected,
                    block.Select(t => ExperimentPlan.ConditionCode(t.Condition, t.Influence)).ToArray(), "全条件が1回ずつ");
            }
        }

        [Test]
        public void パターンの角度が設定どおりで向きと符号がそろう()
        {
            foreach (PlannedTrial t in ExperimentPlan.Build("P05", _config))
            {
                Assert.AreEqual(t.Side, (int)Mathf.Sign(t.HighlightYaw), "見どころは試行の向きの側にある");
                switch (t.Pattern)
                {
                    case ViewingPattern.Highlight:
                        Assert.AreEqual(45f, Mathf.Abs(t.HighlightYaw), 1e-4f);
                        Assert.IsFalse(t.HasObject, "見どころの鑑賞では青い箱を置かない");
                        Assert.AreEqual(ExperimentPlan.HighlightTargetId, t.IntendedTargetId);
                        break;
                    case ViewingPattern.BeforeHighlight:
                        Assert.AreEqual(60f, Mathf.Abs(t.HighlightYaw), 1e-4f);
                        Assert.AreEqual(t.Side * 30f, t.ObjectYaw, 1e-4f);
                        Assert.AreEqual(ExperimentPlan.ObjectTargetId, t.IntendedTargetId);
                        break;
                    case ViewingPattern.BeyondHighlight:
                        Assert.AreEqual(30f, Mathf.Abs(t.HighlightYaw), 1e-4f);
                        Assert.AreEqual(t.Side * 60f, t.ObjectYaw, 1e-4f);
                        Assert.AreEqual(ExperimentPlan.ObjectTargetId, t.IntendedTargetId);
                        break;
                }
            }
        }

        [Test]
        public void 被験者を表の行数ぶん集めると条件の順番が偏らない()
        {
            // 条件が4個なら表は4行。被験者 P01〜P04 で、どのパターンの位置でも各条件が各順番に1回ずつ来る
            int rows = ExperimentPlan.BalancedLatinSquare(ConditionCount).Length;
            for (int p = 0; p < 3; p++)
            {
                var count = new Dictionary<(string, int), int>();
                for (int n = 1; n <= rows; n++)
                {
                    ConditionSpec[] order = ExperimentPlan.GetConditionOrder($"P{n:00}", p, _config);
                    for (int k = 0; k < order.Length; k++)
                    {
                        var key = (ExperimentPlan.ConditionCode(order[k].Condition, order[k].Influence), k);
                        count[key] = count.TryGetValue(key, out int c) ? c + 1 : 1;
                    }
                }
                Assert.AreEqual(ConditionCount * ConditionCount, count.Count, $"パターン位置 {p}");
                Assert.IsTrue(count.Values.All(v => v == rows / ConditionCount), $"パターン位置 {p}");
            }

            // パターンの順番は6人で6通り
            var patternOrders = Enumerable.Range(1, 6)
                .Select(n => string.Join(",", ExperimentPlan.GetPatternOrder($"P{n:00}"))).Distinct();
            Assert.AreEqual(6, patternOrders.Count());
        }

        [Test]
        public void 同じ被験者IDなら同じ並びになる()
        {
            List<PlannedTrial> a = ExperimentPlan.Build("P07", _config);
            List<PlannedTrial> b = ExperimentPlan.Build("P07", _config);
            Assert.AreEqual(a.Count, b.Count);
            for (int i = 0; i < a.Count; i++)
            {
                Assert.AreEqual(a[i].Condition, b[i].Condition);
                Assert.AreEqual(a[i].Influence, b[i].Influence);
                Assert.AreEqual(a[i].Pattern, b[i].Pattern);
                Assert.AreEqual(a[i].Side, b[i].Side);
            }
        }

        [Test]
        public void 試行回数と練習の有無を設定で変えられる()
        {
            _config.trialsPerSide = 1;
            _config.includePracticeTrial = false;
            List<PlannedTrial> trials = ExperimentPlan.Build("P01", _config);
            Assert.AreEqual(3 * ConditionCount * 2, trials.Count, "練習なし・1セット2試行");
            Assert.IsFalse(trials.Any(t => t.IsPractice));
        }

        [Test]
        public void 影響度の数を変えると条件の数も変わる()
        {
            _config.experimentInfluences = new[] { 1f, 2f };
            Assert.AreEqual(3, ExperimentPlan.ExperimentConditions(_config).Count, "先行研究 ＋ 動的 × 2");
        }

        [Test]
        public void 初期値の設定は正しい()
        {
            Assert.IsTrue(_config.IsValid(out string message), message);
        }

        [Test]
        public void 反比例型を選ぶと条件の影響度は反比例型の一覧になる()
        {
            _config.dynamicModel = DynamicModel.Hyperbolic;
            Assert.IsTrue(_config.IsValid(out string message), message);

            float[] influences = ExperimentPlan.ExperimentConditions(_config)
                .Where(c => c.Condition == ViewingCondition.DynamicControl)
                .Select(c => c.Influence.Value).ToArray();
            CollectionAssert.AreEqual(_config.hyperbolicExperimentInfluences, influences);

            // 本番の試行には、使う式が記録される
            Assert.IsTrue(ExperimentPlan.Build("P01", _config).All(t => t.Model == DynamicModel.Hyperbolic));
        }

        [Test]
        public void 反比例型のおかしな設定を見つけられる()
        {
            _config.dynamicModel = DynamicModel.Hyperbolic;
            _config.hyperbolicExperimentInfluences = new[] { 1.5f };
            Assert.IsFalse(_config.IsValid(out _), "反比例型の影響度は 1 まで");

            _config.hyperbolicExperimentInfluences = new[] { 1f };
            _config.slopeLowerLimit = _config.referenceSlope;
            Assert.IsFalse(_config.IsValid(out _), "反比例型は下限が基準より小さい必要がある");
        }

        [Test]
        public void 二次型を選ぶと条件の影響度は2次型の一覧になる()
        {
            _config.dynamicModel = DynamicModel.Quadratic;
            Assert.IsTrue(_config.IsValid(out string message), message);

            float[] influences = ExperimentPlan.ExperimentConditions(_config)
                .Where(c => c.Condition == ViewingCondition.DynamicControl)
                .Select(c => c.Influence.Value).ToArray();
            CollectionAssert.AreEqual(_config.quadraticExperimentInfluences, influences);
            Assert.AreEqual("Quadratic_k1",
                ExperimentPlan.ConditionCode(ViewingCondition.DynamicControl, 1f, DynamicModel.Quadratic));

            _config.quadraticExperimentInfluences = new[] { 1.5f };
            Assert.IsFalse(_config.IsValid(out _), "2次型の影響度は 1 まで");
        }

        [Test]
        public void 幅をrで固定する設定が使えて試行に記録される()
        {
            Assert.IsTrue(ExperimentPlan.Build("P01", _config).All(t => t.WidthReference == WidthReference.Virtual),
                "初期値は v で固定（元研究と同じ）");

            _config.widthReference = WidthReference.Real;
            Assert.IsTrue(_config.IsValid(out string message), message);
            Assert.AreEqual(36.3636f, _config.RealW, 1e-3f);
            Assert.IsTrue(ExperimentPlan.Build("P01", _config).All(t => t.WidthReference == WidthReference.Real));
        }

        [Test]
        public void 幅をrで固定すると広い見どころ範囲に入る鑑賞対象を見つけられる()
        {
            _config.beforePatternObjectAngle = 45f; // 見どころ 60° との差は 15°
            Assert.IsTrue(_config.IsValid(out string message), message); // v 固定（幅 20°）なら範囲の外

            _config.widthReference = WidthReference.Real; // r 上の幅 約36.4°（半分で約18.2°）なら範囲の中
            Assert.IsFalse(_config.IsValid(out _));
        }

        [Test]
        public void パターンのおかしな設定を見つけられる()
        {
            _config.beforePatternObjectAngle = 55f; // 見どころ 60° の見どころ範囲（50〜70°）の中
            Assert.IsFalse(_config.IsValid(out _), "鑑賞対象が見どころ範囲の中");

            _config.beforePatternObjectAngle = 75f; // 見どころより奥にある
            Assert.IsFalse(_config.IsValid(out _), "「手前の鑑賞」なのに鑑賞対象が奥");

            _config.beforePatternObjectAngle = 30f;
            _config.beyondPatternHighlightAngle = 10f; // w/2 = 10 なので見どころ範囲が 0° を越える
            Assert.IsFalse(_config.IsValid(out _), "見どころの角度が正面に近すぎる");
        }

        [Test]
        public void 影響度と傾きのおかしな設定を見つけられる()
        {
            _config.experimentInfluences = new[] { 1f, 1f };
            Assert.IsFalse(_config.IsValid(out _), "影響度が重複");

            _config.experimentInfluences = new[] { -1f };
            Assert.IsFalse(_config.IsValid(out _), "影響度が負");

            _config.experimentInfluences = new float[0];
            Assert.IsFalse(_config.IsValid(out _), "影響度が空");

            _config.experimentInfluences = new[] { 1f };
            _config.slopeLowerLimit = 0.7f; // 基準の傾き 0.55 より大きい
            Assert.IsFalse(_config.IsValid(out _), "下限が基準より大きい");
        }
    }
}
