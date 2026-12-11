// =====================================================================
// HeadMotionMeasurement.cs
// ---------------------------------------------------------------------
// 【このファイルの役割】
//   頭の角加速度 α を「実測」するための計算をまとめたファイルです。
//   機械的サンプリング（ReversalSampling）で試す α を、適当に決めず実測で決めるために使います
//   （2026-12-11 の教授の指摘）。
//
//   ・AngularAccelerationEstimator … いまの α を毎フレーム求める（頭の動きの計測モードが画面に出す）
//   ・AlphaPeaks                    … ある時間のあいだの、加速と減速のいちばん大きい α（ピーク）を覚える
//   ・HeadMotionMeasurement         … 記録したフレームログ（1回の計測 = 1ファイル）からピークを読み、
//                                      全部の記録のピークの最小・中央値・最大をまとめる
//
// 【α の求め方（2種類を記録する）】
//   角速度 ω̄ は、本番と同じ AngularVelocityEstimator（直近 N フレームの平均）の値を使います。
//   ① 制御が受ける α（主に使う値。AlphaDefinition.PerFrame）
//        α_n = (ω̄_n − ω̄_{n−1}) / (t_n − t_{n−1})
//      制御は ω̄ から s を決めるので、反転の式の −kα の α は「ω̄ が1フレームでどれだけ変わったか」です。
//      これは、1フレームごとの α の直近 N フレームの平均と同じです。
//   ② なめらかにした α（比べるための値。AlphaDefinition.Smoothed）
//        α_n = (ω̄_n − ω̄_{n−N}) / (t_n − t_{n−N})
//      ① をさらに N フレーム平均したものと同じです。HMD の小さな揺れは消えますが、短く鋭いピークは小さく出ます。
//   どちらも、一定の α の動きなら同じ値になります。2つを並べて記録し、揺れの影響を見比べられるようにしています。
//   速さが増えているとき（α と ω̄ が同じ符号）を「加速」、減っているときを「減速」と呼びます。
//   頭がほぼ止まっているとき（|ω̄| < MinOmega）は揺れだけなので、どちらにも数えません。
//
// 【なぜピークを使うか】
//   全フレームの α の平均や中央値は、回している途中の「ほぼ一定の速さ」のフレームに引っ張られ、
//   振り始めや止まる瞬間の大きな α を表しません。反転が大きくなるのは α が大きいときなので、
//   トリガーを引いていた間（1回の計測）ごとのピークを集め、その最小・中央値・最大を試す α にします。
//
// 【他のファイルとの関係】
//   Modes/HeadMotionMeasurementMode.cs … 計測モード（いまの α を出し、ピークを測り、フレームログを書く）
//   ReversalSampling.cs … SamplingSettings.UseMeasurement で、ここの結果を α として使う
//   Editor/ReversalSamplingMenu.cs … ExperimentData/HeadMotion/ のフレームログを集めて、ここを呼ぶ
// =====================================================================

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;

namespace DynamicHighlights.Core
{
    /// <summary>α の求め方の種類です。</summary>
    public enum AlphaDefinition
    {
        /// <summary>制御が受ける α：ω̄ の1フレームごとの差（主に使う値）</summary>
        PerFrame,
        /// <summary>なめらかにした α：N フレーム離れた ω̄ の差（比べるための値）</summary>
        Smoothed,
    }

    /// <summary>
    /// 5フレーム平均の角速度 ω̄ の列から、いまの角加速度 α を求めます。
    /// <para>使い方：毎フレーム AddSample(時刻, ω̄) を呼び、HasValue が true なら Alpha を読む。</para>
    /// <para>lag フレーム離れた ω̄ の差を時間で割ります（lag = 1 なら制御が受ける α、lag = N ならなめらかにした α）。</para>
    /// </summary>
    public class AngularAccelerationEstimator
    {
        private readonly double[] _times;
        private readonly float[] _omegas;
        private int _count;   // これまでに入れた数（lag + 1 個たまるまでは α が出ない）
        private int _next;    // 次に書き込む場所（リングバッファ）

        /// <summary>何フレーム離れた ω̄ の差をとるか</summary>
        public int Lag { get; }

        /// <summary>α が求まっているか（lag + 1 フレーム分たまったら true）</summary>
        public bool HasValue { get; private set; }

        /// <summary>いまの角加速度 α [度/秒²]（符号付き。右向きに速くなると正）</summary>
        public float Alpha { get; private set; }

        public AngularAccelerationEstimator(int lag)
        {
            Lag = Math.Max(1, lag);
            _times = new double[Lag + 1];
            _omegas = new float[Lag + 1];
        }

        /// <summary>求め方の種類から作ります（frameCount は ω̄ の平均のフレーム数 N）。</summary>
        public static AngularAccelerationEstimator Create(AlphaDefinition definition, int frameCount)
        {
            return new AngularAccelerationEstimator(definition == AlphaDefinition.PerFrame ? 1 : frameCount);
        }

        public void Reset()
        {
            _count = 0;
            _next = 0;
            HasValue = false;
            Alpha = 0f;
        }

        /// <summary>1フレーム分の時刻と ω̄ を入れます。</summary>
        public void AddSample(double time, float omega)
        {
            _times[_next] = time;
            _omegas[_next] = omega;
            int newest = _next;
            _next = (_next + 1) % _times.Length;
            if (_count < _times.Length) _count++;
            if (_count < _times.Length) return; // まだ lag フレーム前の値が無い

            int oldest = _next; // 次に上書きする場所 = いちばん古い値（lag フレーム前）
            double dt = _times[newest] - _times[oldest];
            if (dt <= 1e-6) return;
            Alpha = (float)((_omegas[newest] - _omegas[oldest]) / dt);
            HasValue = true;
        }

        /// <summary>
        /// 加速なら +1、減速なら −1、どちらでもない（ほぼ止まっている、α = 0）なら 0 を返します。
        /// </summary>
        public static int Classify(float omega, float alpha, float minOmega)
        {
            if (Math.Abs(omega) < minOmega || alpha == 0f) return 0;
            return Math.Sign(alpha) == Math.Sign(omega) ? 1 : -1;
        }
    }

    /// <summary>
    /// ある時間のあいだの、加速と減速のピーク（いちばん大きい |α|）を覚えます。
    /// </summary>
    public class AlphaPeaks
    {
        /// <summary>加速のピーク [度/秒²]（まだ無ければ 0）</summary>
        public float Acceleration { get; private set; }

        /// <summary>減速のピーク [度/秒²]（まだ無ければ 0）</summary>
        public float Deceleration { get; private set; }

        public void Reset()
        {
            Acceleration = 0f;
            Deceleration = 0f;
        }

        /// <summary>1フレーム分の ω̄ と α を入れます（ほぼ止まっているフレームは数えない）。</summary>
        public void Add(float omega, float alpha, float minOmega)
        {
            int kind = AngularAccelerationEstimator.Classify(omega, alpha, minOmega);
            if (kind > 0) Acceleration = Math.Max(Acceleration, Math.Abs(alpha));
            else if (kind < 0) Deceleration = Math.Max(Deceleration, Math.Abs(alpha));
        }
    }

    /// <summary>記録したフレームログから求めた、頭の動きの実測値です。</summary>
    public class MeasuredHeadMotion
    {
        public int Files;                  // 使ったフレームログ（1回の計測）の数
        public float MinOmega;             // これより遅いフレームは数えなかった [度/秒]
        public string[] Labels;            // 値の名前（例：最小・中央値・最大）
        public float[] AccelerationAlphas; // 加速のピークの最小・中央値・最大 [度/秒²]（Labels と同じ順）
        public float[] DecelerationAlphas; // 減速のピークの最小・中央値・最大 [度/秒²]
        public int AccelerationPeaks;      // 加速のピークがあった計測の数
        public int DecelerationPeaks;      // 減速のピークがあった計測の数
        public AlphaDefinition Definition; // どちらの α か（制御が受ける α / なめらかにした α）
    }

    /// <summary>
    /// 記録したフレームログから、加速・減速のピークをまとめます。
    /// </summary>
    public static class HeadMotionMeasurement
    {
        /// <summary>「止まっているとみなす速さ」[度/秒]。これより遅いフレームは α を数えない</summary>
        public const float DefaultMinOmega = 5f;

        /// <summary>まとめる値の名前（ピークの最小・中央値・最大）</summary>
        public static readonly string[] SummaryLabels = { "最小", "中央値", "最大" };

        /// <summary>フレームログの α の列の名前（制御が受ける α）</summary>
        public const string PerFrameColumn = "alpha_deg_per_s2";

        /// <summary>フレームログの α の列の名前（なめらかにした α）</summary>
        public const string SmoothedColumn = "alpha_smooth_deg_per_s2";

        /// <summary>
        /// フレームログ（CSV）を1つ読み、その中の加速・減速のピークを返します。
        /// <para>
        /// α の列（制御が受ける α は alpha_deg_per_s2、なめらかにした α は alpha_smooth_deg_per_s2）があれば、その値を使います。
        /// α が空欄の行（まだ求まっていない）は飛ばします。
        /// 列が無い古いログ（2026-12-11 の最初の版は、alpha_deg_per_s2 に「なめらかにした α」を書いていた）は、
        /// 頭の向き r の列から同じ計算をし直します（なめらかにした α の列があるかどうかで見分ける）。
        /// </para>
        /// </summary>
        public static AlphaPeaks ReadPeaks(string path, AlphaDefinition definition = AlphaDefinition.PerFrame,
                                           int frameCount = 5, float minOmega = DefaultMinOmega)
        {
            string[] lines = File.ReadAllLines(path);
            if (lines.Length == 0) return new AlphaPeaks();
            string[] header = lines[0].Trim('\uFEFF').Split(',');
            int omegaColumn = Array.IndexOf(header, "omega_deg_per_s");
            // 新しいログには、なめらかにした α の列もある。それが無いログでは alpha_deg_per_s2 の意味が違うので使わない
            bool newFormat = Array.IndexOf(header, SmoothedColumn) >= 0;
            int alphaColumn = newFormat ? Array.IndexOf(header, definition == AlphaDefinition.PerFrame ? PerFrameColumn : SmoothedColumn) : -1;

            if (omegaColumn >= 0 && alphaColumn >= 0)
            {
                var peaks = new AlphaPeaks();
                for (int i = 1; i < lines.Length; i++)
                {
                    string[] cells = lines[i].Split(',');
                    if (cells.Length <= Math.Max(omegaColumn, alphaColumn)) continue;
                    if (!float.TryParse(cells[omegaColumn], NumberStyles.Float, CultureInfo.InvariantCulture, out float omega)) continue;
                    if (!float.TryParse(cells[alphaColumn], NumberStyles.Float, CultureInfo.InvariantCulture, out float alpha)) continue;
                    peaks.Add(omega, alpha, minOmega);
                }
                return peaks;
            }

            // α の列が使えない → 時刻と r から計算し直す
            int timeColumn = Array.IndexOf(header, "trial_time_s");
            int yawColumn = Array.IndexOf(header, "r_deg");
            if (timeColumn < 0 || yawColumn < 0) return new AlphaPeaks();
            var times = new List<double>();
            var yaws = new List<float>();
            for (int i = 1; i < lines.Length; i++)
            {
                string[] cells = lines[i].Split(',');
                if (cells.Length <= Math.Max(timeColumn, yawColumn)) continue;
                if (!double.TryParse(cells[timeColumn], NumberStyles.Float, CultureInfo.InvariantCulture, out double t)) continue;
                if (!float.TryParse(cells[yawColumn], NumberStyles.Float, CultureInfo.InvariantCulture, out float r)) continue;
                times.Add(t);
                yaws.Add(r);
            }
            return PeaksFromYaw(times, yaws, frameCount, definition, minOmega);
        }

        /// <summary>
        /// 頭の向き r の列から、本番と同じ計算（5フレーム平均の ω̄ → α）でピークを求めます。
        /// </summary>
        public static AlphaPeaks PeaksFromYaw(IList<double> times, IList<float> yaws, int frameCount,
                                              AlphaDefinition definition = AlphaDefinition.PerFrame, float minOmega = DefaultMinOmega)
        {
            var velocity = new AngularVelocityEstimator(frameCount);
            AngularAccelerationEstimator acceleration = AngularAccelerationEstimator.Create(definition, frameCount);
            var peaks = new AlphaPeaks();
            for (int i = 0; i < times.Count; i++)
            {
                velocity.AddSample(times[i], yaws[i]);
                if (i < frameCount) continue; // ω̄ がそろうまで（最初の N フレーム）は使わない
                acceleration.AddSample(times[i], velocity.Omega);
                if (acceleration.HasValue) peaks.Add(velocity.Omega, acceleration.Alpha, minOmega);
            }
            return peaks;
        }

        /// <summary>
        /// 並べ替え済みの列の百分位 p [%] を、線形補間で返します（列が空なら 0）。
        /// 0 なら最小、50 なら中央値、100 なら最大です。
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
        /// 複数のフレームログ（1つ = 1回の計測）からピークを読み、まとめます。
        /// 加速・減速のどちらかのピークが1つも無ければ null を返します。
        /// </summary>
        public static MeasuredHeadMotion Measure(IEnumerable<string> paths, AlphaDefinition definition = AlphaDefinition.PerFrame,
                                                 int frameCount = 5, float minOmega = DefaultMinOmega)
        {
            var list = new List<AlphaPeaks>();
            foreach (string path in paths) list.Add(ReadPeaks(path, definition, frameCount, minOmega));
            MeasuredHeadMotion result = Summarize(list, minOmega);
            if (result != null) result.Definition = definition;
            return result;
        }

        /// <summary>
        /// 計測ごとのピークの一覧から、加速・減速それぞれのピークの最小・中央値・最大をまとめます。
        /// ピークが 0（その計測では加速・減速が無かった）の計測は除きます。
        /// </summary>
        public static MeasuredHeadMotion Summarize(IList<AlphaPeaks> runs, float minOmega = DefaultMinOmega)
        {
            var accelerations = new List<float>();
            var decelerations = new List<float>();
            foreach (AlphaPeaks run in runs)
            {
                if (run.Acceleration > 0f) accelerations.Add(run.Acceleration);
                if (run.Deceleration > 0f) decelerations.Add(run.Deceleration);
            }
            if (accelerations.Count == 0 || decelerations.Count == 0) return null;
            accelerations.Sort();
            decelerations.Sort();

            float[] percentiles = { 0f, 50f, 100f }; // 最小・中央値・最大
            var result = new MeasuredHeadMotion
            {
                Files = runs.Count,
                MinOmega = minOmega,
                Labels = (string[])SummaryLabels.Clone(),
                AccelerationAlphas = new float[percentiles.Length],
                DecelerationAlphas = new float[percentiles.Length],
                AccelerationPeaks = accelerations.Count,
                DecelerationPeaks = decelerations.Count,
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
