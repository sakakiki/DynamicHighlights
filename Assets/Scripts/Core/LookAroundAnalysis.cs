// =====================================================================
// LookAroundAnalysis.cs
// ---------------------------------------------------------------------
// 【このファイルの役割】
//   記録した頭の向き r と時刻から、角速度 ω と角加速度 α を計算して CSV にまとめます。
//   記録（raw フォルダ）は書き換えないので、計算のしかたを変えて何度でも集計し直せます。
//
// 【ω と α を3通りで求める】
//   「大きな α が、人の動きそのものなのか、入力が離散的で細かく揺れるせいなのか」を分けて見るためです。
//
//   ① raw    … 1フレームごとの差そのまま
//                ω_n = (r_n − r_{n−1}) / Δt、α_n = (ω_n − ω_{n−1}) / Δt
//                HMD の細かい揺れがそのまま入ります。
//   ② model  … 本番の制御が使っている値
//                ω̄ = 直近 5 フレーム（設定の N）の平均、α = ω̄ の1フレームごとの差 / Δt
//   ③ smooth … 揺れを除いた「人の動き」の推定値
//                前後 0.1 秒（設定で変更）の r に2次曲線 r ≈ a + bτ + cτ² を当てはめ、
//                ω = b（傾き）、α = 2c（曲がり具合の2倍）とします。
//                前後を同じだけ使うので、時間の遅れはありません（後から計算するのでできる方法です）。
//
//   raw や model の α が smooth より大きい分は、主に揺れ（離散的な入力）によるものと考えられます。
//   smooth でも α が大きければ、人の動きそのものが大きいと考えられます。
//
// 【どのフレームを使うか】
//   3通りとも値があるフレームだけを使います（最初の数フレームと、両端の 0.1 秒は除かれます）。
//   α は正（右向きに加速）と負があるので、大きさ |α| を平均します。
//   そのまま平均すると、加速と減速が打ち消し合ってほぼ 0 になってしまいます。
//
// 【区間の分け方】（動きはじめ・止まり際と、速さがほぼ一定の部分を分けて見るため）
//   smooth の ω で、フレームごとに次の4つに分けます（3通りの求め方で同じ区間を使う）。
//     still  停止     … |ω| が 5°/秒より遅い
//     steady 速度維持 … 前後 0.1 秒（0.2 秒間）の速さの変化が、いまの速さの 20%（設定で変更）以内
//     accel  加速中   … 上のどちらでもなく、速くなっている
//     decel  減速中   … 上のどちらでもなく、遅くなっている
//   速度維持は「速さがあまり変わらないフレーム」を選んでいるので、その |α| が小さいのは当然です。
//   速度維持で見るのは、|α| の値より「どれくらいの時間あるか」（time_ratio）です。
//
// 【出力（計測フォルダの中）】
//   analysis/…_analysis.csv … 1回の計測の全フレームの ω と α（3通り）。グラフを作り直すとき用
//   summary_trials.csv      … 1回の計測 × 求め方 で1行
//   summary_patterns.csv    … 被験者 × パターン × 求め方 の平均。participant = ALL は全員の平均
//   summary_phases_trials.csv … 1回の計測 × 区間 × 求め方 で1行
//   summary_phases.csv        … 被験者 × パターン × 区間 × 求め方 の平均（ALL は全員の平均）
//
// 【他のファイルとの関係】
//   Modes/LookAroundMeasurementMode.cs が、1回計測するたびに Aggregate を呼びます。
//   UnityEditor に依存しないので、テストや Unity の外からも呼べます。
// =====================================================================

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;

namespace DynamicHighlights.Core
{
    /// <summary>ω と α の求め方です（上の①②③）。</summary>
    public enum MotionSource
    {
        Raw,    // 1フレームの差
        Model,  // 制御が使う値（N フレーム平均）
        Smooth, // 前後 0.1 秒に2次曲線を当てはめた値
    }

    /// <summary>フレームがどの区間か（上の「区間の分け方」）。</summary>
    public enum MotionPhase
    {
        None,   // 分けられない（両端で、前後がそろわない）
        Still,  // 停止
        Accel,  // 加速中
        Steady, // 速度維持
        Decel,  // 減速中
    }

    /// <summary>1回の計測の ω と α（フレームごと）です。値が無いフレームは NaN。</summary>
    public class MotionSeries
    {
        public double[] Time;     // 時刻 [秒]（最初のフレームを 0 とする）
        public double[] Yaw;      // 頭の向き r [度]（±180 で折り返さず、つなげた値）
        public double[][] Omega;  // Omega[(int)求め方][フレーム] [度/秒]
        public double[][] Alpha;  // Alpha[(int)求め方][フレーム] [度/秒²]
        public bool[] Used;       // 3通りとも値があり、集計に使うフレーム
        public MotionPhase[] Phase; // 区間（停止・加速中・速度維持・減速中）

        public int Count => Time.Length;
    }

    /// <summary>1回の計測を、ある求め方で集計した値です。</summary>
    public class MotionStats
    {
        public int FramesUsed;             // 集計に使ったフレーム数
        public double MovingRatio;         // 動いていた（smooth の |ω| が 5°/秒以上の）フレームの割合
        public double MeanAbsOmega;        // |ω| の平均 [度/秒]
        public double MeanAbsAlpha;        // |α| の平均 [度/秒²]
        public double MeanAbsAlphaMoving;  // 動いていたフレームだけの |α| の平均
        public double MedianAbsAlpha;      // |α| の中央値
        public double P95AbsAlpha;         // |α| の95パーセント点（大きい方から 5% の境目）
        public double MaxAbsAlpha;         // |α| の最大
        public double RmsAlpha;            // α の二乗平均平方根
        public double TimeRatio;           // 区間ごとの集計で、その区間だった時間の割合
    }

    /// <summary>記録ファイル1つ（= 1回の計測）の中身です。</summary>
    public class LookRecording
    {
        public string FileName;
        public string Participant;
        public LookPattern Pattern;
        public int Trial;      // そのパターンの何回目か
        public int Order;      // 全体の何回目か
        public int LateFrames; // 遅れたフレームの数（-1 = 分からない）
        public readonly List<double> Times = new List<double>();
        public readonly List<float> Yaws = new List<float>();
    }

    /// <summary>集計表の1行のもとになる値です。</summary>
    public class LookTrialSummary
    {
        public LookRecording Recording;
        public MotionSource Source;
        public double Duration;
        public MotionStats Stats;
    }

    /// <summary>区間ごとの集計の1行のもとになる値です。</summary>
    public class LookPhaseSummary
    {
        public LookRecording Recording;
        public MotionPhase Phase;
        public MotionSource Source;
        public MotionStats Stats;
    }

    /// <summary>見回し方3パターンの計測の、計算と集計です。</summary>
    public static class LookAroundAnalysis
    {
        public const string RawFolder = "raw";
        public const string AnalysisFolder = "analysis";
        public const string TrialsFile = "summary_trials.csv";
        public const string PatternsFile = "summary_patterns.csv";
        public const string PhaseTrialsFile = "summary_phases_trials.csv";
        public const string PhasesFile = "summary_phases.csv";

        /// <summary>区間を分けるとき、速さの変化を見る時間（前後の半分ずつ）[秒]</summary>
        public const double PhaseHalfWindow = 0.1;

        /// <summary>速度維持とみなす「速さの変化 ÷ いまの速さ」の初期値</summary>
        public const double DefaultSteadyTolerance = 0.2;

        private static readonly MotionPhase[] Phases = { MotionPhase.Accel, MotionPhase.Steady, MotionPhase.Decel, MotionPhase.Still };

        /// <summary>これより遅いフレームは「止まっている」とみなす [度/秒]</summary>
        public const double MinOmega = HeadMotionMeasurement.DefaultMinOmega;

        /// <summary>記録ファイルの1行目（列の名前）</summary>
        public const string RawHeader =
            "participant,pattern,trial,order,frame,trial_time_s,omega_time_s,time_base,r_deg,pitch_deg," +
            "qx,qy,qz,qw,omega_control_deg_per_s,delta_time_s,refresh_hz,late_frame,dropped_frames";

        private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;
        private static readonly MotionSource[] Sources = { MotionSource.Raw, MotionSource.Model, MotionSource.Smooth };

        /// <summary>CSV に書く求め方の名前</summary>
        public static string Key(MotionSource source) => source.ToString().ToLowerInvariant();

        // =================================================================
        // ω と α の計算
        // =================================================================

        /// <summary>
        /// 時刻と頭の向き r の列から、3通りの ω と α を求めます。
        /// 時刻が進んでいないフレームは、呼ぶ前に除いておいてください。
        /// </summary>
        /// <param name="frameCount">model の ω̄ の平均フレーム数 N</param>
        /// <param name="halfWindow">smooth で前後に使う時間 [秒]</param>
        /// <param name="steadyTolerance">速度維持とみなす「速さの変化 ÷ いまの速さ」</param>
        public static MotionSeries Compute(IList<double> times, IList<float> yaws, int frameCount, double halfWindow,
                                           double steadyTolerance = DefaultSteadyTolerance)
        {
            int n = Math.Min(times.Count, yaws.Count);
            var series = new MotionSeries
            {
                Time = new double[n],
                Yaw = new double[n],
                Omega = Sources.Select(_ => NaNs(n)).ToArray(),
                Alpha = Sources.Select(_ => NaNs(n)).ToArray(),
                Used = new bool[n],
            };

            // 時刻は最初を 0 に。r は ±180 の折り返しをつないで、なめらかな列にする
            for (int i = 0; i < n; i++)
            {
                series.Time[i] = times[i] - times[0];
                series.Yaw[i] = i == 0 ? yaws[0] : series.Yaw[i - 1] + Wrap(yaws[i] - yaws[i - 1]);
            }

            ComputeRaw(series);
            ComputeModel(series, times, yaws, Math.Max(1, frameCount));
            ComputeSmooth(series, halfWindow);

            for (int i = 0; i < n; i++)
            {
                series.Used[i] = Sources.All(s => !double.IsNaN(series.Alpha[(int)s][i]));
            }
            ComputePhases(series, steadyTolerance);
            return series;
        }

        // 区間（停止・加速中・速度維持・減速中）を、smooth の ω と α から決める
        private static void ComputePhases(MotionSeries s, double tolerance)
        {
            s.Phase = new MotionPhase[s.Count];
            double[] omega = s.Omega[(int)MotionSource.Smooth];
            double[] alpha = s.Alpha[(int)MotionSource.Smooth];
            const double Margin = 1e-4; // 時刻は小数5けたで記録しているので、その分の誤差を見込む

            for (int i = 0; i < s.Count; i++)
            {
                if (double.IsNaN(omega[i])) continue;
                double speed = Math.Abs(omega[i]);
                if (speed < MinOmega)
                {
                    s.Phase[i] = MotionPhase.Still;
                    continue;
                }

                // 前後 0.1 秒の速さ（いまの向きをプラスとする）の、いちばん小さい値と大きい値
                double t = s.Time[i], direction = Math.Sign(omega[i]);
                double min = speed, max = speed;
                bool before = false, after = false; // 前後の端まで値があるか
                for (int j = i; j >= 0 && !double.IsNaN(omega[j]); j--)
                {
                    if (t - s.Time[j] > PhaseHalfWindow + Margin) { before = true; break; }
                    min = Math.Min(min, omega[j] * direction);
                    max = Math.Max(max, omega[j] * direction);
                    if (t - s.Time[j] >= PhaseHalfWindow - Margin) { before = true; break; }
                }
                for (int j = i; j < s.Count && !double.IsNaN(omega[j]); j++)
                {
                    if (s.Time[j] - t > PhaseHalfWindow + Margin) { after = true; break; }
                    min = Math.Min(min, omega[j] * direction);
                    max = Math.Max(max, omega[j] * direction);
                    if (s.Time[j] - t >= PhaseHalfWindow - Margin) { after = true; break; }
                }
                if (!before || !after) continue; // 両端は分けない

                if (max - min <= tolerance * speed) s.Phase[i] = MotionPhase.Steady;
                else s.Phase[i] = alpha[i] * direction > 0 ? MotionPhase.Accel : MotionPhase.Decel;
            }
        }

        // ① 1フレームごとの差
        private static void ComputeRaw(MotionSeries s)
        {
            double[] omega = s.Omega[(int)MotionSource.Raw];
            double[] alpha = s.Alpha[(int)MotionSource.Raw];
            for (int i = 1; i < s.Count; i++)
            {
                omega[i] = (s.Yaw[i] - s.Yaw[i - 1]) / (s.Time[i] - s.Time[i - 1]);
                // ω_i は「i−1 と i の間」の値なので、ω どうしの時間の間隔は (t_i − t_{i−2}) / 2
                if (i >= 2) alpha[i] = (omega[i] - omega[i - 1]) / ((s.Time[i] - s.Time[i - 2]) / 2.0);
            }
        }

        // ② 本番の制御と同じ計算（N フレーム平均の ω̄ と、その1フレームごとの差）
        private static void ComputeModel(MotionSeries s, IList<double> times, IList<float> yaws, int frameCount)
        {
            double[] omega = s.Omega[(int)MotionSource.Model];
            double[] alpha = s.Alpha[(int)MotionSource.Model];
            var estimator = new AngularVelocityEstimator(frameCount);
            for (int i = 0; i < s.Count; i++)
            {
                estimator.AddSample(times[i], yaws[i]);
                if (i < frameCount) continue; // ω̄ の平均が N 個そろうまでは使わない
                omega[i] = estimator.Omega;
                if (i > frameCount) alpha[i] = (omega[i] - omega[i - 1]) / (s.Time[i] - s.Time[i - 1]);
            }
        }

        // ③ 前後 halfWindow 秒に2次曲線を当てはめる（最小二乗法）
        private static void ComputeSmooth(MotionSeries s, double halfWindow)
        {
            double[] omega = s.Omega[(int)MotionSource.Smooth];
            double[] alpha = s.Alpha[(int)MotionSource.Smooth];
            if (s.Count == 0) return;
            double last = s.Time[s.Count - 1];
            const double Margin = 1e-9; // 小数の誤差で端の1フレームが抜けないようにする

            for (int i = 0; i < s.Count; i++)
            {
                double t = s.Time[i];
                if (t - halfWindow < -Margin || t + halfWindow > last + Margin) continue; // 前後がそろわない端は使わない

                int from = i, to = i;
                while (from > 0 && t - s.Time[from - 1] <= halfWindow + Margin) from--;
                while (to < s.Count - 1 && s.Time[to + 1] - t <= halfWindow + Margin) to++;
                if (to - from + 1 < 5) continue; // 点が少なすぎる（フレームが大きく抜けた場所）

                // x = 中心からの時間、y = 中心からの角度。y ≈ a + b x + c x² の a, b, c を求める
                double s0 = 0, s1 = 0, s2 = 0, s3 = 0, s4 = 0, t0 = 0, t1 = 0, t2 = 0;
                for (int j = from; j <= to; j++)
                {
                    double x = s.Time[j] - t;
                    double y = s.Yaw[j] - s.Yaw[i];
                    double x2 = x * x;
                    s0 += 1; s1 += x; s2 += x2; s3 += x2 * x; s4 += x2 * x2;
                    t0 += y; t1 += x * y; t2 += x2 * y;
                }

                // 3元1次の連立方程式をクラメルの公式で解く
                double det = Determinant(s0, s1, s2, s1, s2, s3, s2, s3, s4);
                if (Math.Abs(det) < 1e-18) continue;
                omega[i] = Determinant(s0, t0, s2, s1, t1, s3, s2, t2, s4) / det;          // b
                alpha[i] = 2.0 * Determinant(s0, s1, t0, s1, s2, t1, s2, s3, t2) / det;    // 2c
            }
        }

        private static double Determinant(double a, double b, double c, double d, double e, double f, double g, double h, double i) =>
            a * (e * i - f * h) - b * (d * i - f * g) + c * (d * h - e * g);

        // 角度の差を −180〜180 に収める
        private static double Wrap(double degrees)
        {
            double d = degrees % 360.0;
            if (d > 180.0) d -= 360.0;
            if (d < -180.0) d += 360.0;
            return d;
        }

        private static double[] NaNs(int n)
        {
            var array = new double[n];
            for (int i = 0; i < n; i++) array[i] = double.NaN;
            return array;
        }

        // =================================================================
        // 集計
        // =================================================================

        /// <summary>1回分の ω と α を、ある求め方で集計します。</summary>
        public static MotionStats Summarize(MotionSeries series, MotionSource source, MotionPhase? phase = null)
        {
            var stats = new MotionStats();
            double[] omega = series.Omega[(int)source];
            double[] alpha = series.Alpha[(int)source];
            double[] smoothOmega = series.Omega[(int)MotionSource.Smooth]; // 「動いていたか」は3通りで同じ基準にする

            var values = new List<float>(); // |α| の一覧（中央値などを求める用）
            double sumOmega = 0, sumAlpha = 0, sumMoving = 0, sumSquare = 0;
            int moving = 0;
            int divided = 0; // 区間が決まったフレーム数（割合の分母）
            for (int i = 0; i < series.Count; i++)
            {
                if (!series.Used[i]) continue;
                if (phase.HasValue)
                {
                    if (series.Phase[i] != MotionPhase.None) divided++;
                    if (series.Phase[i] != phase.Value) continue;
                }
                double a = Math.Abs(alpha[i]);
                values.Add((float)a);
                sumOmega += Math.Abs(omega[i]);
                sumAlpha += a;
                sumSquare += a * a;
                if (Math.Abs(smoothOmega[i]) >= MinOmega)
                {
                    moving++;
                    sumMoving += a;
                }
            }

            stats.FramesUsed = values.Count;
            stats.TimeRatio = divided > 0 ? (double)values.Count / divided : 0;
            if (values.Count == 0) return stats;
            values.Sort();
            stats.MovingRatio = (double)moving / values.Count;
            stats.MeanAbsOmega = sumOmega / values.Count;
            stats.MeanAbsAlpha = sumAlpha / values.Count;
            stats.MeanAbsAlphaMoving = moving > 0 ? sumMoving / moving : 0;
            stats.MedianAbsAlpha = HeadMotionMeasurement.Percentile(values, 50f);
            stats.P95AbsAlpha = HeadMotionMeasurement.Percentile(values, 95f);
            stats.MaxAbsAlpha = values[values.Count - 1];
            stats.RmsAlpha = Math.Sqrt(sumSquare / values.Count);
            return stats;
        }

        // =================================================================
        // ファイルの読み書き
        // =================================================================

        /// <summary>記録ファイルを1つ読みます。中身が無い・形式が違うときは null。</summary>
        public static LookRecording Read(string path)
        {
            string[] lines = File.ReadAllLines(path);
            if (lines.Length < 2) return null;
            string[] header = lines[0].Trim('﻿').Split(',');
            int Column(string name) => Array.IndexOf(header, name);
            int participant = Column("participant"), pattern = Column("pattern"), trial = Column("trial"),
                order = Column("order"), time = Column("omega_time_s"), yaw = Column("r_deg"), late = Column("late_frame");
            if (participant < 0 || pattern < 0 || trial < 0 || order < 0 || time < 0 || yaw < 0) return null;

            LookRecording recording = null;
            int lateCount = 0;
            bool lateKnown = false;
            for (int i = 1; i < lines.Length; i++)
            {
                string[] cells = lines[i].Split(',');
                if (cells.Length < header.Length) continue;
                if (!double.TryParse(cells[time], NumberStyles.Float, Invariant, out double t)) continue;
                if (!float.TryParse(cells[yaw], NumberStyles.Float, Invariant, out float r)) continue;

                if (recording == null)
                {
                    if (!LookAroundPlan.TryParseKey(cells[pattern], out LookPattern p)) return null;
                    recording = new LookRecording
                    {
                        FileName = Path.GetFileName(path),
                        Participant = cells[participant],
                        Pattern = p,
                        Trial = int.Parse(cells[trial], Invariant),
                        Order = int.Parse(cells[order], Invariant),
                    };
                }

                if (late >= 0 && int.TryParse(cells[late], out int isLate))
                {
                    lateKnown = true;
                    lateCount += isLate;
                }

                // 時刻が進んでいないフレームは、速さが計算できないので除く
                if (recording.Times.Count > 0 && t - recording.Times[recording.Times.Count - 1] <= 1e-6) continue;
                recording.Times.Add(t);
                recording.Yaws.Add(r);
            }

            if (recording != null) recording.LateFrames = lateKnown ? lateCount : -1;
            return recording;
        }

        /// <summary>計測フォルダの raw にある記録を、すべて読みます（被験者 → 順番の順）。</summary>
        public static List<LookRecording> ReadAll(string folder)
        {
            string raw = Path.Combine(folder, RawFolder);
            if (!Directory.Exists(raw)) return new List<LookRecording>();
            return Directory.GetFiles(raw, "*_frames.csv")
                .Select(Read)
                .Where(r => r != null)
                .OrderBy(r => r.Participant, StringComparer.Ordinal)
                .ThenBy(r => r.Order)
                .ThenBy(r => r.FileName, StringComparer.Ordinal)
                .ToList();
        }

        /// <summary>
        /// 計測フォルダの記録をすべて集計し直して、analysis と2つの summary を書きます。
        /// summary を Excel で開いたままだと書けないので、そのときは IOException になります。
        /// </summary>
        public static List<LookTrialSummary> Aggregate(string folder, int frameCount, double halfWindow,
                                                       double steadyTolerance = DefaultSteadyTolerance)
        {
            List<LookRecording> recordings = ReadAll(folder);
            var summaries = new List<LookTrialSummary>();
            var phases = new List<LookPhaseSummary>();
            if (recordings.Count == 0) return summaries;

            string analysisFolder = Path.Combine(folder, AnalysisFolder);
            Directory.CreateDirectory(analysisFolder);
            // 取り直して使わなくなった記録の analysis が残らないように、いったん消して作り直す
            foreach (string old in Directory.GetFiles(analysisFolder, "*_analysis.csv")) File.Delete(old);

            foreach (LookRecording recording in recordings)
            {
                MotionSeries series = Compute(recording.Times, recording.Yaws, frameCount, halfWindow, steadyTolerance);
                string name = recording.FileName.Replace("_frames.csv", "_analysis.csv");
                Write(Path.Combine(analysisFolder, name), AnalysisLines(recording, series));

                double duration = series.Count > 0 ? series.Time[series.Count - 1] : 0;
                foreach (MotionSource source in Sources)
                {
                    summaries.Add(new LookTrialSummary
                    {
                        Recording = recording,
                        Source = source,
                        Duration = duration,
                        Stats = Summarize(series, source),
                    });
                }
                foreach (MotionPhase phase in Phases)
                {
                    foreach (MotionSource source in Sources)
                    {
                        phases.Add(new LookPhaseSummary
                        {
                            Recording = recording,
                            Phase = phase,
                            Source = source,
                            Stats = Summarize(series, source, phase),
                        });
                    }
                }
            }

            Write(Path.Combine(folder, TrialsFile), TrialLines(summaries, halfWindow));
            Write(Path.Combine(folder, PatternsFile), PatternLines(summaries));
            Write(Path.Combine(folder, PhaseTrialsFile), PhaseTrialLines(phases, halfWindow, steadyTolerance));
            Write(Path.Combine(folder, PhasesFile), PhaseLines(phases));
            return summaries;
        }

        private static IEnumerable<string> AnalysisLines(LookRecording recording, MotionSeries series)
        {
            yield return "participant,pattern,trial,frame,time_s,r_deg," +
                         "omega_raw,alpha_raw,omega_model,alpha_model,omega_smooth,alpha_smooth,used,phase";
            for (int i = 0; i < series.Count; i++)
            {
                var cells = new List<string>
                {
                    recording.Participant, LookAroundPlan.Key(recording.Pattern), Int(recording.Trial), Int(i),
                    Number(series.Time[i], "F5"), Number(series.Yaw[i], "F3"),
                };
                foreach (MotionSource source in Sources)
                {
                    cells.Add(Number(series.Omega[(int)source][i], "F3"));
                    cells.Add(Number(series.Alpha[(int)source][i], "F1"));
                }
                cells.Add(series.Used[i] ? "1" : "0");
                cells.Add(series.Phase[i] == MotionPhase.None ? "" : Key(series.Phase[i]));
                yield return string.Join(",", cells);
            }
        }

        // 集計値の列（2つの summary で同じ並び）
        private const string MetricHeader =
            "duration_s,frames_used,late_frames,moving_ratio,mean_abs_omega,mean_abs_alpha,mean_abs_alpha_moving," +
            "median_abs_alpha,p95_abs_alpha,max_abs_alpha,rms_alpha";

        private static readonly string[] MetricFormats = { "F2", "F0", "F0", "F3", "F2", "F1", "F1", "F1", "F1", "F1", "F1" };

        private static double[] Metrics(LookTrialSummary s) => new[]
        {
            s.Duration, s.Stats.FramesUsed, s.Recording.LateFrames < 0 ? double.NaN : s.Recording.LateFrames,
            s.Stats.MovingRatio, s.Stats.MeanAbsOmega, s.Stats.MeanAbsAlpha, s.Stats.MeanAbsAlphaMoving,
            s.Stats.MedianAbsAlpha, s.Stats.P95AbsAlpha, s.Stats.MaxAbsAlpha, s.Stats.RmsAlpha,
        };

        private static IEnumerable<string> TrialLines(List<LookTrialSummary> summaries, double halfWindow)
        {
            yield return "participant,pattern,pattern_ja,trial,order,source,smooth_half_window_s," + MetricHeader + ",file";
            foreach (LookTrialSummary s in summaries)
            {
                LookRecording r = s.Recording;
                yield return string.Join(",", r.Participant, LookAroundPlan.Key(r.Pattern), LookAroundPlan.Name(r.Pattern),
                    Int(r.Trial), Int(r.Order), Key(s.Source), Number(halfWindow, "0.###"),
                    Cells(Metrics(s)), r.FileName);
            }
        }

        private static IEnumerable<string> PatternLines(List<LookTrialSummary> summaries)
        {
            yield return "participant,pattern,pattern_ja,source,participants,trials," + MetricHeader;
            var rows = new List<(string Participant, LookPattern Pattern, MotionSource Source, int Trials, double[] Values)>();
            foreach (var group in summaries.GroupBy(s => (s.Recording.Participant, s.Recording.Pattern, s.Source)))
            {
                rows.Add((group.Key.Participant, group.Key.Pattern, group.Key.Source, group.Count(),
                          Mean(group.Select(Metrics).ToList())));
            }

            foreach (var row in rows.OrderBy(r => r.Participant, StringComparer.Ordinal).ThenBy(r => r.Pattern).ThenBy(r => r.Source))
            {
                yield return PatternLine(row.Participant, row.Pattern, row.Source, 1, row.Trials, row.Values);
            }

            // 全員の平均：被験者ごとの平均を、さらに平均する（回数が違っても、1人の重みは同じ）
            foreach (var group in rows.GroupBy(r => (r.Pattern, r.Source)).OrderBy(g => g.Key.Pattern).ThenBy(g => g.Key.Source))
            {
                yield return PatternLine("ALL", group.Key.Pattern, group.Key.Source, group.Count(),
                                         group.Sum(r => r.Trials), Mean(group.Select(r => r.Values).ToList()));
            }
        }

        private static string PatternLine(string participant, LookPattern pattern, MotionSource source,
                                          int participants, int trials, double[] values) =>
            string.Join(",", participant, LookAroundPlan.Key(pattern), LookAroundPlan.Name(pattern), Key(source),
                        Int(participants), Int(trials), Cells(values));

        // ---- 区間ごとの集計表 ----

        /// <summary>CSV に書く区間の名前</summary>
        public static string Key(MotionPhase phase) => phase.ToString().ToLowerInvariant();

        /// <summary>区間の日本語の名前</summary>
        public static string Name(MotionPhase phase)
        {
            switch (phase)
            {
                case MotionPhase.Still: return "停止";
                case MotionPhase.Accel: return "加速中";
                case MotionPhase.Steady: return "速度維持";
                case MotionPhase.Decel: return "減速中";
                default: return "";
            }
        }

        private const string PhaseMetricHeader =
            "time_ratio,frames,mean_abs_omega,mean_abs_alpha,median_abs_alpha,p95_abs_alpha";

        private static readonly string[] PhaseFormats = { "F3", "F0", "F2", "F1", "F1", "F1" };

        // その区間のフレームが無い回は、ω と α を空欄にする（平均に入れない）
        private static double[] PhaseMetrics(LookPhaseSummary s)
        {
            bool any = s.Stats.FramesUsed > 0;
            return new[]
            {
                s.Stats.TimeRatio, s.Stats.FramesUsed,
                any ? s.Stats.MeanAbsOmega : double.NaN, any ? s.Stats.MeanAbsAlpha : double.NaN,
                any ? s.Stats.MedianAbsAlpha : double.NaN, any ? s.Stats.P95AbsAlpha : double.NaN,
            };
        }

        private static IEnumerable<string> PhaseTrialLines(List<LookPhaseSummary> phases, double halfWindow, double tolerance)
        {
            yield return "participant,pattern,pattern_ja,trial,order,phase,phase_ja,source,smooth_half_window_s,steady_tolerance," +
                         PhaseMetricHeader + ",file";
            foreach (LookPhaseSummary s in phases)
            {
                LookRecording r = s.Recording;
                yield return string.Join(",", r.Participant, LookAroundPlan.Key(r.Pattern), LookAroundPlan.Name(r.Pattern),
                    Int(r.Trial), Int(r.Order), Key(s.Phase), Name(s.Phase), Key(s.Source),
                    Number(halfWindow, "0.###"), Number(tolerance, "0.###"),
                    Cells(PhaseMetrics(s), PhaseFormats), r.FileName);
            }
        }

        private static IEnumerable<string> PhaseLines(List<LookPhaseSummary> phases)
        {
            yield return "participant,pattern,pattern_ja,phase,phase_ja,source,participants,trials," + PhaseMetricHeader;
            var rows = new List<(string Participant, LookPattern Pattern, MotionPhase Phase, MotionSource Source, int Trials, double[] Values)>();
            foreach (var group in phases.GroupBy(s => (s.Recording.Participant, s.Recording.Pattern, s.Phase, s.Source)))
            {
                rows.Add((group.Key.Participant, group.Key.Pattern, group.Key.Phase, group.Key.Source, group.Count(),
                          Mean(group.Select(PhaseMetrics).ToList())));
            }

            foreach (var row in rows.OrderBy(r => r.Participant, StringComparer.Ordinal)
                                    .ThenBy(r => r.Pattern).ThenBy(r => Array.IndexOf(Phases, r.Phase)).ThenBy(r => r.Source))
            {
                yield return string.Join(",", row.Participant, LookAroundPlan.Key(row.Pattern), LookAroundPlan.Name(row.Pattern),
                    Key(row.Phase), Name(row.Phase), Key(row.Source), "1", Int(row.Trials), Cells(row.Values, PhaseFormats));
            }

            foreach (var group in rows.GroupBy(r => (r.Pattern, r.Phase, r.Source))
                                      .OrderBy(g => g.Key.Pattern).ThenBy(g => Array.IndexOf(Phases, g.Key.Phase)).ThenBy(g => g.Key.Source))
            {
                yield return string.Join(",", "ALL", LookAroundPlan.Key(group.Key.Pattern), LookAroundPlan.Name(group.Key.Pattern),
                    Key(group.Key.Phase), Name(group.Key.Phase), Key(group.Key.Source), Int(group.Count()),
                    Int(group.Sum(r => r.Trials)), Cells(Mean(group.Select(r => r.Values).ToList()), PhaseFormats));
            }
        }

        // 列ごとの平均（値が無い NaN は除く）
        private static double[] Mean(IList<double[]> rows)
        {
            var result = new double[rows[0].Length];
            for (int c = 0; c < result.Length; c++)
            {
                var values = rows.Select(r => r[c]).Where(v => !double.IsNaN(v)).ToList();
                result[c] = values.Count > 0 ? values.Average() : double.NaN;
            }
            return result;
        }

        private static string Cells(double[] values, string[] formats = null) =>
            string.Join(",", values.Select((v, i) => Number(v, (formats ?? MetricFormats)[i])));

        private static string Number(double value, string format) => double.IsNaN(value) ? "" : value.ToString(format, Invariant);

        private static string Int(int value) => value.ToString(Invariant);

        // UTF-8（BOM付き）：Excel で開いても日本語が文字化けしない
        private static void Write(string path, IEnumerable<string> lines) =>
            File.WriteAllLines(path, lines, new UTF8Encoding(true));
    }
}
