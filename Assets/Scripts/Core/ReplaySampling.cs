// =====================================================================
// ReplaySampling.cs
// ---------------------------------------------------------------------
// 【このファイルの役割】
//   実際に記録した頭の動き r(t) を読み込み、そのまま制御の計算に通して、
//   「もしこの頭の動きで、各条件の制御をかけていたら視界はどう動いたか」を計算します。
//   （機械的なサンプリング ReversalSampling は、人工的な定速・加速・減速の動きを使います。こちらは実測の動きです。）
//
// 【注意】
//   記録した動きをあとから当てはめる計算です。制御をかけると人の頭の動かし方が変わるかもしれませんが、
//   その影響は入りません。
//
// 【使うログ】（SelectInputFiles）
//   ① ExperimentData/ の、制御なしで鑑賞したフレームログ（ファイル名に _NoControl_ か _Practice_ を含むもの）
//   ② ① が無いときは、仮の入力として ExperimentData/HeadMotion/ の頭の動きの計測のログ
//
// 【描画が遅れたフレーム】
//   ログの refresh_hz が、ふだんの値より小さいフレームは、HMD の先読みで r が飛ぶことがあります。
//   ω は直近 N フレームの平均なので、r の飛びはしばらく s に影響します。
//   そこで、そのフレームから後ろ N + 1 フレーム（N = 5 なら合わせて 7 フレーム）は、反転の数に入れません。
//
// 【他のファイルとの関係】
//   ReplayReport.cs … この計算の結果を、report.html のいちばん下の章に出す
//   ReversalSampling.cs … 1フレームの計算（ComputeFrame）と、反転の数え方を共有する
// =====================================================================

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;

namespace DynamicHighlights.Core
{
    /// <summary>見てもらうパターンごとの、見どころの方向 φ の大きさ [度]（ExperimentConfig と同じ値を入れる）</summary>
    public class ReplayAngles
    {
        public float Highlight = 45f; // 見どころの鑑賞
        public float Before = 60f;    // 見どころより手前の鑑賞
        public float Beyond = 30f;    // 見どころより奥の鑑賞
    }

    /// <summary>記録した頭の動き1つ分（フレームログ1ファイル）</summary>
    public class HeadRecording
    {
        public string Name;      // ファイル名（拡張子なし）
        public string Pattern;   // 表示用：見どころ・手前・奥（分からないときは「—」）
        public string Side;      // 表示用：右・左
        public float Phi;        // この記録の計算に使う φ（左側なら負）
        public readonly List<double> Time = new List<double>(); // 時刻 [秒]（最初のフレームが 0）
        public readonly List<float> R = new List<float>();      // 頭の向き r [度]
        public readonly List<bool> Late = new List<bool>();     // 描画が遅れたフレーム
    }

    public static class ReplaySampling
    {
        /// <summary>
        /// 使うログを選びます。制御なしの鑑賞のログがあればそれを、無ければ頭の動きの計測のログ（仮の入力）を返します。
        /// </summary>
        /// <param name="experimentFolder">ExperimentData フォルダ</param>
        /// <param name="placeholder">仮の入力（頭の動きの計測のログ）を返したときは true</param>
        public static string[] SelectInputFiles(string experimentFolder, out bool placeholder)
        {
            placeholder = false;
            var viewing = new List<string>();
            if (Directory.Exists(experimentFolder))
            {
                foreach (string path in Directory.GetFiles(experimentFolder, "*_frames.csv"))
                {
                    string name = Path.GetFileName(path);
                    if (name.Contains("_NoControl_") || name.Contains("_Practice_")) viewing.Add(path);
                }
            }
            if (viewing.Count == 0)
            {
                string headMotion = Path.Combine(experimentFolder, "HeadMotion");
                if (Directory.Exists(headMotion)) viewing.AddRange(Directory.GetFiles(headMotion, "*_frames.csv"));
                placeholder = viewing.Count > 0;
            }
            viewing.Sort(StringComparer.Ordinal);
            return viewing.ToArray();
        }

        /// <summary>
        /// フレームログを1つ読みます。r_deg と時刻の列が無い、または行が少なすぎるときは null を返します。
        /// </summary>
        public static HeadRecording Read(string path, ReplayAngles angles)
        {
            string[] lines = File.ReadAllLines(path);
            if (lines.Length < 3) return null;

            string[] header = lines[0].TrimStart('﻿').Split(',');
            int rColumn = Array.IndexOf(header, "r_deg");
            // 時刻は、ω を求めた時刻（omega_time_s）があればそれを使う。古いログには無いので、そのときは試行の経過時間
            int timeColumn = Array.IndexOf(header, "omega_time_s");
            if (timeColumn < 0) timeColumn = Array.IndexOf(header, "trial_time_s");
            int refreshColumn = Array.IndexOf(header, "refresh_hz");
            if (rColumn < 0 || timeColumn < 0) return null;

            var recording = new HeadRecording { Name = Path.GetFileNameWithoutExtension(path) };
            var refresh = new List<float>();
            double start = 0;
            for (int i = 1; i < lines.Length; i++)
            {
                string[] cells = lines[i].Split(',');
                if (cells.Length <= Math.Max(rColumn, timeColumn)) continue;
                if (!double.TryParse(cells[timeColumn], NumberStyles.Float, CultureInfo.InvariantCulture, out double time)) continue;
                if (!float.TryParse(cells[rColumn], NumberStyles.Float, CultureInfo.InvariantCulture, out float r)) continue;

                float hz = 0f;
                if (refreshColumn >= 0 && refreshColumn < cells.Length)
                {
                    float.TryParse(cells[refreshColumn], NumberStyles.Float, CultureInfo.InvariantCulture, out hz);
                }

                if (recording.Time.Count == 0) start = time;
                else if (time - start <= recording.Time[recording.Time.Count - 1]) continue; // 時刻が進んでいない行は使わない
                recording.Time.Add(time - start);
                recording.R.Add(r);
                refresh.Add(hz);
            }
            if (recording.Time.Count < 3) return null;

            // ふだんの更新の速さ（中央値）より 1 割以上小さいフレームを「遅れたフレーム」とする
            var sorted = new List<float>(refresh);
            sorted.Sort();
            float usual = sorted[sorted.Count / 2];
            foreach (float hz in refresh) recording.Late.Add(hz > 0f && hz < usual * 0.9f);

            ApplyFileName(recording, angles);
            return recording;
        }

        /// <summary>
        /// ファイル名の「_パターン_向き_」から φ を決めます（例：…_Before_L_NoControl_…）。
        /// 頭の動きの計測のログのように書かれていないときは、右の見どころの鑑賞とみなします。
        /// </summary>
        public static void ApplyFileName(HeadRecording recording, ReplayAngles angles)
        {
            Match m = Regex.Match(recording.Name, "_(Highlight|Before|Beyond)_([RL])_");
            if (!m.Success)
            {
                recording.Pattern = "—";
                recording.Side = "右";
                recording.Phi = angles.Highlight;
                return;
            }
            float angle;
            switch (m.Groups[1].Value)
            {
                case "Before": recording.Pattern = "手前"; angle = angles.Before; break;
                case "Beyond": recording.Pattern = "奥"; angle = angles.Beyond; break;
                default: recording.Pattern = "見どころ"; angle = angles.Highlight; break;
            }
            bool left = m.Groups[2].Value == "L";
            recording.Side = left ? "左" : "右";
            recording.Phi = left ? -angle : angle;
        }

        /// <summary>
        /// n 番目のフレームが、描画が遅れたフレームの影響を受けるか（自分か、直前 N + 1 フレームのどれかが遅れた）。
        /// </summary>
        private static bool AffectedByLateFrame(HeadRecording recording, int n, int frameCount)
        {
            for (int i = n; i >= 0 && i >= n - frameCount - 1; i--)
            {
                if (recording.Late[i]) return true;
            }
            return false;
        }

        /// <summary>
        /// 記録した頭の動きを、1つの条件の制御に通します。
        /// 最初の N + 1 フレーム（ω の平均がそろうまで）と、描画が遅れたフレーム・その後ろ N + 1 フレームは数えません。
        /// </summary>
        public static List<SamplingFrame> Replay(SamplingSettings settings, SamplingCondition condition, HeadRecording recording)
        {
            var frames = new List<SamplingFrame>(recording.Time.Count);
            var estimator = new AngularVelocityEstimator(settings.FrameCount);
            SlopeSmoother smoother = ReversalSampling.MakeSmoother(condition);
            for (int n = 0; n < recording.Time.Count; n++)
            {
                SamplingFrame frame = ReversalSampling.ComputeFrame(
                    settings, condition, estimator, recording.Time[n], recording.R[n], recording.Phi, smoother);
                frame.Evaluated = n >= settings.LeadInFrames && !AffectedByLateFrame(recording, n, settings.FrameCount);
                if (n > 0)
                {
                    frame.DeltaR = frame.R - frames[n - 1].R;
                    frame.DeltaV = frame.V - frames[n - 1].V;
                }
                frames.Add(frame);
            }
            return frames;
        }
    }
}
