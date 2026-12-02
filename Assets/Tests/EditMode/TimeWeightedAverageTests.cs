// =====================================================================
// TimeWeightedAverageTests.cs（自動テスト）
// ---------------------------------------------------------------------
// 【このファイルの役割】
//   標準角速度の測定で使う「時間で重みを付けた平均」（TimeWeightedAverage）が正しいかを確かめます。
// =====================================================================

using DynamicHighlights.Core;
using NUnit.Framework;

namespace DynamicHighlights.Tests
{
    public class TimeWeightedAverageTests
    {
        private const float Tolerance = 1e-3f;

        [Test]
        public void 何も足していなければ0()
        {
            var average = new TimeWeightedAverage();
            Assert.AreEqual(0f, average.Average, Tolerance);
            Assert.AreEqual(0f, average.Duration, Tolerance);
        }

        [Test]
        public void 長いフレームの値ほど重く数える()
        {
            var average = new TimeWeightedAverage();
            average.Add(100f, 0.01f);
            average.Add(20f, 0.03f);
            Assert.AreEqual(40f, average.Average, Tolerance); // (1.0 + 0.6) / 0.04
            Assert.AreEqual(0.04f, average.Duration, Tolerance);
        }

        [Test]
        public void 時間が0以下のデータは無視してリセットできる()
        {
            var average = new TimeWeightedAverage();
            average.Add(50f, 1f);
            average.Add(999f, 0f);
            average.Add(999f, -1f);
            Assert.AreEqual(50f, average.Average, Tolerance);

            average.Reset();
            Assert.AreEqual(0f, average.Average, Tolerance);
        }
    }
}
