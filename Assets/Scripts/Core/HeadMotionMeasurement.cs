// =====================================================================
// HeadMotionMeasurement.cs
// ---------------------------------------------------------------------
// 【このファイルの役割】
//   HMD で記録したフレームログ（ExperimentLogger が書く *_frames.csv）から、
//   頭の角加速度 α の大きさの分布を求めるクラスです。
//   機械的サンプリング（ReversalSampling）で試す α を「適当に決めず、実測して決める」ために使います
//   （2026-12 の教授の指摘）。
//
// 【α の求め方】
//   ① 角速度 ω̄ は、本番と同じ AngularVelocityEstimator（直近 N フレームの平均）で求めます。
//   ② 角加速度は、N フレーム離れた ω̄ の差を時間で割ります：
//        α_n = (ω̄_n − ω̄_{n−N}) / (t_n − t_{n−N})
//      隣のフレームどうしの差にしないのは、HMD の小さな揺れで値が大きく振れるのを抑えるためです。
//   ③ 頭がほぼ止まっているフレーム（|ω̄| < MinOmega）は、揺れだけなので使いません。
//   ④ 速さが増えているフレーム（α と ω̄ が同じ符号）を「加速」、減っているフレームを「減速」に分け、
//      それぞれの |α| の百分位（初期値は 50・90・99 パーセント）を求めます。
//      この値を、サンプリングで試す α にします。
//
// 【他のファイルとの関係】
//   ExperimentLogger.cs … フレームログを書く（列 trial_time_s と r_deg を使う）
//   ReversalSampling.cs … SamplingSettings.UseMeasurement で、ここの結果を α として使う
//   Editor/ReversalSamplingMenu.cs … ExperimentData/AlphaMeasurement/ のフレームログを集めて、ここを呼ぶ
//   Modes/AlphaMeasurementMode.cs … そのフレームログを記録する「角加速度（α）計測モード」
// =====================================================================

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;

namespace DynamicHighlights.Core
{
    /// <summary>フレームログから求めた、頭の動きの実測値です。</summary>
    public class MeasuredHeadMotion
    {
        public int Files;                  // 使ったフレームログの数
        public int Frames;                 // 使ったフレームの数（加速 + 減速）
        public float MinOmega;             // これより遅いフレームは使わなかった [度/秒]
        public float[] Percentiles;        // 求めた百分位 [%]（例：50, 90, 99）
        public float[] AccelerationAlphas; // 加速のフレームの |α| の百分位 [度/秒²]（Percentiles と同じ順）
        public float[] DecelerationAlphas; // 減速のフレームの |α| の百分位 [度/秒²]
        public int AccelerationFrames;     // 加速のフレームの数
        public int DecelerationFrames;     // 減速のフレームの数
        public float AccelerationMax;      // 加速の |α| の最大 [度/秒²]
        public float DecelerationMax;      // 減速の |α| の最大 [度/秒²]
    }

    /// <summary>
    /// HMD のフレームログから、頭の角加速度の分布を求めます。
    /// </summary>
    public static class HeadMotionMeasurement
    {
        /// <summary>初期値の百分位 [%]</summary>
        public static readonly float[] DefaultPercentiles = { 50f, 90f, 99f };

        /// <summary>初期値の「止まっているとみなす速さ」[度/秒]</summary>
        public const float DefaultMinOmega = 5f;

        /// <summary>
        /// フレームログ（CSV）を読み、時刻 t [秒] と頭の向き r [度] の列を返します。
        /// 列は見出しの名前（trial_time_s と r_deg）で探します。読めない行は飛ばします。
        /// </summary>
        public static void ReadFrameLog(string path, List<double> times, List<float> yaws)
        {
            times.Clear();
            yaws.Clear();
            string[] lines = File.ReadAllLines(path);
            if (lines.Length == 0) return;
            string[] header = lines[0].Trim('﻿').Split(',');
            int timeColumn = Array.IndexOf(header, "trial_time_s");
            int yawColumn = Array.IndexOf(header, "r_deg");
            if (timeColumn < 0 || yawColumn < 0) return;

            for (int i = 1; i < lines.Length; i++)
            {
                string[] cells = lines[i].Split(',');
                if (cells.Length <= Math.Max(timeColumn, yawColumn)) continue;
                if (!double.TryParse(cells[timeColumn], NumberStyles.Float, CultureInfo.InvariantCulture, out double t)) continue;
                if (!float.TryParse(cells[yawColumn], NumberStyles.Float, CultureInfo.InvariantCulture, out float r)) continue;
                times.Add(t);
                yaws.Add(r);
            }
        }

        /// <summary>
        /// 1本のログ（t と r の列）から角加速度を求め、加速・減速に分けて |α| を追加します。
        /// </summary>
        public static void CollectAlphas(IList<double> times, IList<float> yaws, int frameCount, float minOmega,
                                         List<float> accelerations, List<float> decelerations)
        {
            var estimator = new AngularVelocityEstimator(frameCount);
            var omegas = new List<float>(times.Count);
            for (int i = 0; i < times.Count; i++)
            {
                estimator.AddSample(times[i], yaws[i]);
                omegas.Add(estimator.Omega);
            }

            // ω̄ がそろうのは N + 1 フレーム目（番号 N）から。そこから N フレーム離れた差を使う
            for (int n = 2 * frameCount; n < times.Count; n++)
            {
                double dt = times[n] - times[n - frameCount];
                if (dt <= 1e-6) continue;
                float omega = omegas[n];
                if (Math.Abs(omega) < minOmega) continue; // ほぼ止まっている（揺れだけ）
                float alpha = (float)((omegas[n] - omegas[n - frameCount]) / dt);
                if (alpha == 0f) continue;
                if (Math.Sign(alpha) == Math.Sign(omega)) accelerations.Add(Math.Abs(alpha));
                else decelerations.Add(Math.Abs(alpha));
            }
        }

        /// <summary>
        /// 並べ替え済みの列の百分位 p [%] を、線形補間で返します（列が空なら 0）。
        /// </summary>
        public static float Percentile(List<float> sorted, float p)
        {
            if (sorted.Count == 0) return 0f;
            double position = (sorted.Count - 1) * Math.Max(0f, Math.Min(100f, p)) / 100.0;
            int lower = (int)Math.Floor(position);
            int upper = Math.Min(sorted.Count - 1, lower + 1);
            double fraction = position - lower;
            return (float)(sorted[lower] + (sorted[upper] - sorted[lower]) * fraction);
        }

        /// <summary>
        /// 複数のフレームログから、加速・減速の |α| の百分位を求めます。
        /// 使えるフレームが1つも無ければ null を返します。
        /// </summary>
        public static MeasuredHeadMotion Measure(IEnumerable<string> paths, int frameCount,
                                                 float[] percentiles = null, float minOmega = DefaultMinOmega)
        {
            percentiles = percentiles ?? DefaultPercentiles;
            var accelerations = new List<float>();
            var decelerations = new List<float>();
            var times = new List<double>();
            var yaws = new List<float>();
            int files = 0;
            foreach (string path in paths)
            {
                ReadFrameLog(path, times, yaws);
                if (times.Count == 0) continue;
                files++;
                CollectAlphas(times, yaws, frameCount, minOmega, accelerations, decelerations);
            }
            return Summarize(accelerations, decelerations, files, percentiles, minOmega);
        }

        /// <summary>
        /// 集めた |α| の列から、百分位などをまとめます（加速・減速のどちらかが空なら null）。
        /// </summary>
        public static MeasuredHeadMotion Summarize(List<float> accelerations, List<float> decelerations, int files,
                                                   float[] percentiles, float minOmega)
        {
            if (accelerations.Count == 0 || decelerations.Count == 0) return null;
            accelerations.Sort();
            decelerations.Sort();
            var result = new MeasuredHeadMotion
            {
                Files = files,
                Frames = accelerations.Count + decelerations.Count,
                MinOmega = minOmega,
                Percentiles = (float[])percentiles.Clone(),
                AccelerationAlphas = new float[percentiles.Length],
                DecelerationAlphas = new float[percentiles.Length],
                AccelerationFrames = accelerations.Count,
                DecelerationFrames = decelerations.Count,
                AccelerationMax = accelerations[accelerations.Count - 1],
                DecelerationMax = decelerations[decelerations.Count - 1],
            };
            for (int i = 0; i < percentiles.Length; i++)
            {
                result.AccelerationAlphas[i] = Percentile(accelerations, percentiles[i]);
                result.DecelerationAlphas[i] = Percentile(decelerations, percentiles[i]);
            }
            return result;
        }
    }
}
