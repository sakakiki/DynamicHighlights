// =====================================================================
// ReplaySamplingTests.cs
// ---------------------------------------------------------------------
// 実測の頭の動きを再生する計算（Core/ReplaySampling.cs）のテストです。
// =====================================================================

using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using DynamicHighlights.Core;
using NUnit.Framework;

namespace DynamicHighlights.Tests
{
    public class ReplaySamplingTests
    {
        private string _folder;

        [SetUp]
        public void SetUp()
        {
            _folder = Path.Combine(Path.GetTempPath(), "ReplaySamplingTests_" + System.Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_folder);
        }

        [TearDown]
        public void TearDown()
        {
            if (Directory.Exists(_folder)) Directory.Delete(_folder, true);
        }

        // 72Hz のフレームログを作る。lateFrame 番目の行だけ refresh_hz を 24 にする
        private string WriteLog(string name, IList<float> r, int lateFrame = -1)
        {
            var b = new StringBuilder("frame,trial_time_s,r_deg,omega_time_s,refresh_hz\n");
            for (int i = 0; i < r.Count; i++)
            {
                double t = 100.0 + i / 72.0;
                b.Append(i).Append(',').Append((i / 72.0).ToString("R", CultureInfo.InvariantCulture)).Append(',')
                 .Append(r[i].ToString("R", CultureInfo.InvariantCulture)).Append(',')
                 .Append(t.ToString("R", CultureInfo.InvariantCulture)).Append(',')
                 .Append(i == lateFrame ? "24.0000" : "72.0000").Append('\n');
            }
            string path = Path.Combine(_folder, name);
            File.WriteAllText(path, b.ToString(), new UTF8Encoding(true));
            return path;
        }

        private static List<float> Ramp(int count)
        {
            var r = new List<float>();
            for (int i = 0; i < count; i++) r.Add(10f + i * 0.5f);
            return r;
        }

        [Test]
        public void ファイル名からパターンと左右を読んでφを決める()
        {
            var angles = new ReplayAngles();
            HeadRecording before = ReplaySampling.Read(WriteLog("P01_S1_T1_Before_L_NoControl_x_frames.csv", Ramp(20)), angles);
            Assert.AreEqual(-60f, before.Phi);
            Assert.AreEqual("手前", before.Pattern);
            Assert.AreEqual("左", before.Side);

            HeadRecording beyond = ReplaySampling.Read(WriteLog("P01_S1_T2_Beyond_R_Practice_x_frames.csv", Ramp(20)), angles);
            Assert.AreEqual(30f, beyond.Phi);

            HeadRecording head = ReplaySampling.Read(WriteLog("P01_HeadMotion_x_frames.csv", Ramp(20)), angles);
            Assert.AreEqual(45f, head.Phi);
            Assert.AreEqual("—", head.Pattern);
        }

        [Test]
        public void 時刻は0から始まり遅れたフレームとその後ろNプラス1フレームは数えない()
        {
            var settings = new SamplingSettings();
            HeadRecording recording = ReplaySampling.Read(WriteLog("a_frames.csv", Ramp(30), 15), new ReplayAngles());
            Assert.AreEqual(0.0, recording.Time[0], 1e-9);
            Assert.AreEqual(1.0 / 72.0, recording.Time[1], 1e-6);
            Assert.IsTrue(recording.Late[15]);

            List<SamplingFrame> frames = ReplaySampling.Replay(settings, SamplingCondition.Fixed(), recording);
            Assert.IsFalse(frames[settings.LeadInFrames - 1].Evaluated);
            Assert.IsTrue(frames[settings.LeadInFrames].Evaluated);
            // N = 5：遅れた 15 番目から 21 番目までの 7 フレームは数えない
            Assert.IsTrue(frames[14].Evaluated);
            for (int i = 15; i <= 21; i++) Assert.IsFalse(frames[i].Evaluated, i.ToString());
            Assert.IsTrue(frames[22].Evaluated);
        }

        [Test]
        public void 同じ動きを再生すると機械的なサンプリングと同じ視界になる()
        {
            var settings = new SamplingSettings();
            SamplingCondition condition = SamplingCondition.DynamicControl(0.02f, WidthReference.Real);
            SamplingRegion region = ReversalSampling.DefaultRegions(settings.Phi)[0];
            SamplingMotion motion = SamplingMotion.FromAlpha(MotionKind.Decelerate, 500f, region, TurnDirection.Right);
            List<SamplingFrame> simulated = ReversalSampling.Simulate(settings, condition, motion);

            var recording = new HeadRecording { Phi = settings.Phi };
            foreach (SamplingFrame f in simulated)
            {
                recording.Time.Add(f.Time);
                recording.R.Add(f.R);
                recording.Late.Add(false);
            }
            List<SamplingFrame> replayed = ReplaySampling.Replay(settings, condition, recording);
            for (int i = 0; i < simulated.Count; i++) Assert.AreEqual(simulated[i].V, replayed[i].V, 1e-5f);
        }

        [Test]
        public void 制御なしの鑑賞のログがあればそれを使い無ければ計測のログを仮の入力にする()
        {
            string headMotion = Path.Combine(_folder, "HeadMotion");
            Directory.CreateDirectory(headMotion);
            File.WriteAllText(Path.Combine(headMotion, "h_frames.csv"), "x");
            File.WriteAllText(Path.Combine(_folder, "P01_S1_T1_Highlight_R_Fixed_x_frames.csv"), "x"); // 制御ありは使わない

            string[] files = ReplaySampling.SelectInputFiles(_folder, out bool placeholder);
            Assert.IsTrue(placeholder);
            Assert.AreEqual(1, files.Length);

            File.WriteAllText(Path.Combine(_folder, "CandidateEval_P01_S1_T1_Highlight_R_NoControl_x_frames.csv"), "x");
            files = ReplaySampling.SelectInputFiles(_folder, out placeholder);
            Assert.IsFalse(placeholder);
            Assert.AreEqual(1, files.Length);
            StringAssert.Contains("NoControl", files[0]);
        }
    }
}
