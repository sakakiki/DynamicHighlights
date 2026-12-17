// =====================================================================
// OneEuroFilterTests.cs（自動テスト・EditMode）
// ---------------------------------------------------------------------
// 【このファイルの役割】
//   ω の揺れを取る One Euro フィルタ（Core/OneEuroFilter.cs）のふるまいを確かめます。
// =====================================================================

using System;
using DynamicHighlights.Core;
using NUnit.Framework;

namespace DynamicHighlights.Tests
{
    public class OneEuroFilterTests
    {
        private const double Frame = 1.0 / 72.0;

        [Test]
        public void 最初の値はそのまま_一定の値は変わらない()
        {
            var filter = new OneEuroFilter(1f, 0.01f);
            Assert.AreEqual(30f, filter.Step(30f, 0.0));
            for (int i = 1; i < 100; i++) Assert.AreEqual(30f, filter.Step(30f, i * Frame), 1e-4f);
        }

        [Test]
        public void 細かい揺れは小さくなる()
        {
            var filter = new OneEuroFilter(1f, 0.01f);
            float max = 0f;
            for (int i = 0; i < 300; i++)
            {
                float output = filter.Step(30f + (i % 2 == 0 ? 3f : -3f), i * Frame); // 30 ± 3 の揺れ
                if (i > 100) max = Math.Max(max, Math.Abs(output - 30f));
            }
            Assert.Less(max, 0.8f, "±3 の揺れが 1/4 以下になる");
        }

        [Test]
        public void βが大きいほど_急な変化に速く追いつく()
        {
            var slow = new OneEuroFilter(1f, 0f);
            var fast = new OneEuroFilter(1f, 0.01f);
            slow.Step(0f, 0.0);
            fast.Step(0f, 0.0);
            float a = 0f, b = 0f;
            for (int i = 1; i <= 7; i++) // 約 0.1 秒
            {
                a = slow.Step(100f, i * Frame);
                b = fast.Step(100f, i * Frame);
            }
            Assert.Greater(b, a + 20f);
            Assert.LessOrEqual(b, 100f, "行きすぎない");
        }

        [Test]
        public void 時刻が進まないときは前の値_Resetで始め直す()
        {
            var filter = new OneEuroFilter(1f, 0.01f);
            filter.Step(0f, 1.0);
            float output = filter.Step(50f, 1.0 + Frame);
            Assert.AreEqual(output, filter.Step(90f, 1.0 + Frame));
            filter.Reset();
            Assert.AreEqual(-40f, filter.Step(-40f, 2.0), "符号つきのまま扱う");
        }
    }
}
