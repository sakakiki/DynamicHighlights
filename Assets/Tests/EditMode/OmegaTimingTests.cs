// =====================================================================
// OmegaTimingTests.cs（自動テスト）
// ---------------------------------------------------------------------
// 【このファイルの役割】
//   ω の時刻を表示時刻にする修正（2026-12-11）に関わる計算を確かめます。
//   ・DisplayClock … 表示時刻を、画面の更新の速さ（refresh_hz）を足して組み立てる
//   ・OmegaTimingCheck … フレームログから、修正が正しく効いているかを確かめる
//
// 【HMD のふるまいをまねたログ】
//   頭は一定の速さ 40°/秒で回っているとします。HMD の r は「表示時刻」の頭の向きなので、
//   描画が遅れて画面の更新を3回分待つフレームでは、r が3フレーム分進みます（refresh_hz = 24）。
//   一方 Unity の時刻は CPU の刻みなので、遅れたフレームの前に長く、そのあと短くなります。
//   このとき、表示時刻で求めた ω は 40 のまま、Unity の時刻で求めた ω は跳ねるはずです。
// =====================================================================

using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using DynamicHighlights.Core;
using NUnit.Framework;

namespace DynamicHighlights.Tests
{
    public class OmegaTimingTests
    {
        [Test]
        public void 表示時刻は画面の更新の速さの逆数ずつ進む()
        {
            var clock = new DisplayClock();
            clock.Start(10.0);
            Assert.AreEqual(10.0 + 1.0 / 72.0, clock.Advance(72f, 0.02), 1e-9);
            Assert.IsTrue(clock.LastStepUsedRefresh);
            Assert.AreEqual(10.0 + 1.0 / 72.0 + 1.0 / 24.0, clock.Advance(24f, 0.02), 1e-9); // 3回分待ったフレーム
        }

        [Test]
        public void 報告が無いときはフレーム時間で進む()
        {
            var clock = new DisplayClock();
            clock.Start(0.0);
            Assert.AreEqual(0.02, clock.Advance(null, 0.02), 1e-9);
            Assert.IsFalse(clock.LastStepUsedRefresh);
            Assert.AreEqual(0.03, clock.Advance(0f, 0.01), 1e-9);             // 0 Hz も「報告なし」と同じ
            Assert.AreEqual(0.03 + DisplayClock.MaxStep, clock.Advance(null, 5.0), 1e-9); // 長すぎる時間は上限で止める
        }

        [Test]
        public void 小数1桁に丸めたrefresh_hzは丸める前の値で確かめる()
        {
            // 72 ÷ 7 = 10.2857… は以前のログで 10.3 と書かれていた。進むはずの時間は 7/72 秒
            Assert.AreEqual(7.0 / 72.0, OmegaTimingCheck.ExpectedStep(10.3, 72.0), 1e-9);
            Assert.AreEqual(3.0 / 72.0, OmegaTimingCheck.ExpectedStep(24.0, 72.0), 1e-9);
            Assert.AreEqual(1.0 / 72.0, OmegaTimingCheck.ExpectedStep(72.0, 72.0), 1e-9);
            Assert.AreEqual(1.0 / 50.0, OmegaTimingCheck.ExpectedStep(50.0, 72.0), 1e-9); // 72 ÷ 整数 でなければそのまま
        }

        [Test]
        public void 遅れたフレームがあっても表示時刻ならωは跳ねない()
        {
            string path = WriteSimulatedLog();
            try
            {
                OmegaTimingResult result = OmegaTimingCheck.Analyze(path);
                Assert.IsNull(result.Problem);
                Assert.IsTrue(result.AllDisplay);
                Assert.IsTrue(result.ClockOk, $"時計の誤差 {result.ClockStepError}");
                Assert.IsTrue(result.OmegaOk, $"ω の誤差 {result.RecomputeError}");
                Assert.AreEqual(3, result.LateFrames);
                Assert.AreEqual(72f, result.NominalRefresh, 1e-3f);
                // 一定の速さなので、表示時刻で求めた ω はほぼ跳ねず、α もほぼ 0。Unity の時刻で求めた ω は跳ねる
                Assert.Less(result.JitterNewMax, 0.1);
                Assert.Greater(result.JitterOldMax, 10.0);
                Assert.Less(result.AlphaPeakNew, 20.0);
                Assert.Greater(result.AlphaPeakOld, 500.0);
                Assert.IsTrue(result.ImprovedOrEqual);
            }
            finally
            {
                File.Delete(path);
            }
        }

        [Test]
        public void 修正前のログは確かめられないと報告する()
        {
            string path = Path.GetTempFileName();
            try
            {
                File.WriteAllText(path, "frame,trial_time_s,r_deg,omega_deg_per_s\n0,0.0,0.0,0.0\n");
                OmegaTimingResult result = OmegaTimingCheck.Analyze(path);
                Assert.IsNotNull(result.Problem);
                StringAssert.Contains("修正前", OmegaTimingCheck.ToMarkdown(new[] { result }, "確認"));
            }
            finally
            {
                File.Delete(path);
            }
        }

        /// <summary>HMD のふるまいをまねたフレームログ（頭は 40°/秒で一定、3回だけ描画が遅れる）を書きます。</summary>
        private static string WriteSimulatedLog()
        {
            const int frames = 200, n = 5;
            const double speed = 40.0, period = 1.0 / 72.0;
            var lateFrames = new HashSet<int> { 50, 110, 160 };
            var newEstimator = new AngularVelocityEstimator(n);
            var oldEstimator = new AngularVelocityEstimator(n);
            var clock = new DisplayClock();
            clock.Start(100.0);
            double unityTime = 0.0;
            var sb = new StringBuilder("frame,trial_time_s,r_deg,omega_deg_per_s,time_base,omega_time_s,omega_unity_time_deg_per_s,refresh_hz\n");
            for (int i = 0; i < frames; i++)
            {
                float refresh = lateFrames.Contains(i) ? 24f : 72f;
                double display = i == 0 ? clock.Time : clock.Advance(refresh, period);
                // Unity の時刻：遅れたフレームの1つ前が長く（2.1倍）、遅れたフレームは短い（0.6倍）。ほかは 1/72
                double cpuStep = lateFrames.Contains(i + 1) ? 2.1 * period : lateFrames.Contains(i) ? 0.6 * period : period;
                if (i > 0) unityTime += cpuStep;
                double r = speed * (display - 100.0);   // r は表示時刻の頭の向き
                newEstimator.AddSample(display, (float)r);
                oldEstimator.AddSample(unityTime, (float)r);
                sb.AppendLine(string.Format(CultureInfo.InvariantCulture, "{0},{1:F4},{2:F3},{3:F3},display,{4:F5},{5:F3},{6:F1}",
                    i, unityTime, r, newEstimator.Omega, display, oldEstimator.Omega, refresh));
            }
            string path = Path.GetTempFileName();
            File.WriteAllText(path, sb.ToString());
            return path;
        }
    }
}
