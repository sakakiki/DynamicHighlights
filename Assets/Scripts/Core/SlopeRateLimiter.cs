// =====================================================================
// SlopeRateLimiter.cs
// ---------------------------------------------------------------------
// 【このファイルの役割】
//   傾き s の「変化の速さ」に上限をつける小さなクラスです（線形モデル。2026-12-16）。
//   動的制御の「かくかく」（頭を急に動かす・止めると視界が飛ぶ）を抑えられるか、体験して比べるためのものです。
//
// 【式】
//   目標の傾き s*（ω から決めた値）に向かって、1 秒あたり L までの速さで近づきます。
//
//       s ← s + clamp(s* − s, −L·Δt, +L·Δt)
//
//   clamp(x, 下限, 上限) は「x を下限〜上限の範囲に収める」という意味です。
//   例：L = 3、72Hz（Δt ≈ 0.0139 秒）なら、1 フレームの s の変化は最大 0.042。
//       s の差 0.45（制御なし 1 ⇔ 先行研究と同じ 0.55）は、0.45 / 3 = 0.15 秒で追いつきます。
//   目標との差が L·Δt より小さいフレームでは、目標にぴったり一致します。
//
// 【L の指定】
//   L > 0 … 上限あり。小さいほど、ゆっくり変わる（飛びは小さく、遅れは大きい）
//   L ≤ 0 … 上限なし（s = s*）。いままでの動的制御と同じです。
//           設定の候補値では「負の値 = 無制限」として使います。
//
// 【SlopeSmoother（τ の指数平滑）との違い】
//   τ は「目標との差に比例して」近づくので、最初の 1 フレームが一番大きく動きます。
//   こちらは、差が大きくても 1 フレームの動きが L·Δt を超えません。
//
// 【他のファイルとの関係】
//   GazeDirectionController.cs … 「線形の上限 L 候補値評価モード」の試行で使う
// =====================================================================

using System;

namespace DynamicHighlights.Core
{
    /// <summary>
    /// 傾き s の変化の速さに、1 秒あたりの上限 L をつけるクラスです。
    /// </summary>
    public class SlopeRateLimiter
    {
        private float _current;
        private double _lastTime;
        private bool _started;

        /// <summary>1 秒あたりの s の変化の上限 L。0 以下なら上限なしです。</summary>
        public float RatePerSecond { get; }

        /// <summary>上限をかけるか（L が正のとき true）</summary>
        public bool IsLimited => RatePerSecond > 0f;

        /// <summary>いまの（上限をかけた）傾き s。まだ一度も計算していないときは 0。</summary>
        public float Current => _current;

        public SlopeRateLimiter(float ratePerSecond)
        {
            RatePerSecond = ratePerSecond;
        }

        /// <summary>最初の状態に戻します。次の Step では、目標の傾きにそのまま合わせます。</summary>
        public void Reset()
        {
            _started = false;
        }

        /// <summary>
        /// 目標の傾き s* を受け取り、上限をかけた s を返します。
        /// <para>
        /// 最初の呼び出し（Reset の直後）は、目標にそのまま合わせます。
        /// 時刻が進んでいないとき（一時停止中など）は、前の値のままです。
        /// </para>
        /// </summary>
        /// <param name="target">目標の傾き s*</param>
        /// <param name="time">いまの時刻 [秒]（ω を求めたときと同じ時計を使う）</param>
        public float Step(float target, double time)
        {
            if (!IsLimited || !_started)
            {
                _current = target;
                _lastTime = time;
                _started = true;
                return _current;
            }

            double dt = time - _lastTime;
            if (dt <= 0.0) return _current; // 時刻が進んでいないので、そのまま

            float step = (float)(RatePerSecond * dt); // このフレームで動ける最大の量 L·Δt
            float difference = target - _current;
            _current = Math.Abs(difference) <= step ? target : _current + Math.Sign(difference) * step;
            _lastTime = time;
            return _current;
        }
    }
}
