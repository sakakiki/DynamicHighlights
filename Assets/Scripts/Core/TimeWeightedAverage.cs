// =====================================================================
// TimeWeightedAverage.cs
// ---------------------------------------------------------------------
// 【このファイルの役割】
//   「時間で重みを付けた平均」を、少しずつ足し込みながら計算する小さなクラスです。
//   標準角速度の測定で、トリガーを引いている間の |ω| の平均を出すのに使います。
//
// 【式】
//       平均 = Σ(値 × そのフレームの時間 Δt) / Σ Δt
//
//   フレームの長さはいつも同じとは限らないので、長いフレームの値ほど重く数えます。
//   （たとえば 0.01 秒の間 100°/秒、0.03 秒の間 20°/秒なら、平均は (1 + 0.6) / 0.04 = 40°/秒）
//
// 【他のファイルとの関係】
//   HeadMotionMeasurementMode.cs（頭の動きの計測モード）が使います。計算だけなので EditMode テストで確かめられます。
// =====================================================================

namespace DynamicHighlights.Core
{
    /// <summary>
    /// 時間で重みを付けた平均を計算するクラスです。
    /// </summary>
    public class TimeWeightedAverage
    {
        private double _weightedSum; // Σ(値 × Δt)
        private double _duration;    // Σ Δt

        /// <summary>これまでに足し込んだ時間の合計 [秒]</summary>
        public float Duration => (float)_duration;

        /// <summary>平均値（まだ何も足していなければ 0）</summary>
        public float Average => _duration > 0.0 ? (float)(_weightedSum / _duration) : 0f;

        /// <summary>値を1つ足し込みます。</summary>
        /// <param name="value">値（例：|ω|）</param>
        /// <param name="deltaTime">その値が続いた時間 [秒]（0 以下は無視）</param>
        public void Add(float value, float deltaTime)
        {
            if (deltaTime <= 0f) return;
            _weightedSum += value * (double)deltaTime;
            _duration += deltaTime;
        }

        /// <summary>最初からやり直します。</summary>
        public void Reset()
        {
            _weightedSum = 0.0;
            _duration = 0.0;
        }
    }
}
