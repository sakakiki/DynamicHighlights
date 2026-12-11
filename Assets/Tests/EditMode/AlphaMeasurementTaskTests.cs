// =====================================================================
// AlphaMeasurementTaskTests.cs（自動テスト）
// ---------------------------------------------------------------------
// 【このファイルの役割】
//   AlphaMeasurementTask.cs（角加速度（α）計測モードの課題の計算）が正しいかをチェックします。
//
// 【確認していること】
//   ・目標の方向の順番：数が合う、候補の中から選ぶ、ひとつ前から minStep 度以上離れる、同じ種なら同じ順番
//   ・「見た」の判定：ずれが許容以内の時間が続いたら true、途中で外れたらやり直し
// =====================================================================

using System;
using System.Collections.Generic;
using DynamicHighlights.Core;
using NUnit.Framework;

namespace DynamicHighlights.Tests
{
    public class AlphaMeasurementTaskTests
    {
        private static readonly float[] Angles = { -90f, -60f, -45f, -30f, -15f, 0f, 15f, 30f, 45f, 60f, 90f };

        [Test]
        public void 目標の順番は候補から選びひとつ前から離れる()
        {
            List<float> sequence = AlphaMeasurementTask.MakeTargetSequence(200, Angles, 30f, 1);
            Assert.AreEqual(200, sequence.Count);
            float previous = 0f; // 最初は正面からの距離
            foreach (float yaw in sequence)
            {
                CollectionAssert.Contains(Angles, yaw);
                Assert.GreaterOrEqual(Math.Abs(yaw - previous), 30f);
                previous = yaw;
            }
        }

        [Test]
        public void 同じ種なら同じ順番()
        {
            CollectionAssert.AreEqual(
                AlphaMeasurementTask.MakeTargetSequence(20, Angles, 30f, 7),
                AlphaMeasurementTask.MakeTargetSequence(20, Angles, 30f, 7));
        }

        [Test]
        public void 見続けたら見たと判定し外れたらやり直す()
        {
            var hold = new GazeHold();
            const float dt = 0.1f;
            Assert.IsFalse(hold.Update(3f, dt, 10f, 0.5f));   // 0.1 秒
            Assert.IsFalse(hold.Update(-5f, dt, 10f, 0.5f));  // 0.2 秒（符号は問わない）
            Assert.IsFalse(hold.Update(20f, dt, 10f, 0.5f));  // 外れた → 0 に戻る
            Assert.AreEqual(0f, hold.HeldTime);
            for (int i = 0; i < 4; i++) Assert.IsFalse(hold.Update(0f, dt, 10f, 0.5f));
            Assert.IsTrue(hold.Update(0f, dt, 10f, 0.5f));    // 0.5 秒続いた
        }
    }
}
