// =====================================================================
// SlopeSmoother.cs
// ---------------------------------------------------------------------
// 【このファイルの役割】
//   傾き s の変化を滑らかにする小さなクラスです（動的制御の「かくかく」を確かめるための実験用）。
//
// 【なぜ必要か】
//   視界の向き v は、頭の向き r と傾き s から v = F(r; s) で決まります。
//   s は角速度 ω（直近 N フレームの平均）から決まるので、頭を急に動かしたり止めたりすると
//   s が 1 フレームで 0.3〜0.45 も変わることがあります。このとき r がほとんど動いていなくても
//   v が 4〜6° ぐらい一気にずれます（2026-12-15 の予備実験の記録）。参加者はこれを
//   「視界が飛ぶ」「かくかくする」と答えました。
//   s の変化だけを滑らかにして、かくかくが消えるかを調べるために使います。
//
// 【式】
//   目標の傾き s* に向かって、時間 Δt の間に次の割合だけ近づきます（一次の遅れ＝指数平滑）。
//
//       s ← s + (s* − s) × (1 − e^(−Δt / τ))
//
//   τ は「時定数」で、目標が急に変わったとき、τ 秒後に変化の約 63% まで追いつきます。
//   τ = 0 のときは平滑化なし（s = s*）で、いままでの動的制御と同じです。
//   s の平均的な大きさは変わらず、ω が変わってから s が追いつくまでが遅れるだけです。
//
// 【他のファイルとの関係】
//   GazeDirectionController.cs … 本番の制御で、動的制御のときだけ使う
//   ReversalSampling.cs        … 機械的なサンプリングと、記録した頭の動きの再生で同じ計算をする
// =====================================================================

using System;

namespace DynamicHighlights.Core
{
    /// <summary>
    /// 傾き s の変化を、時定数 τ の指数平滑で滑らかにするクラスです。
    /// </summary>
    public class SlopeSmoother
    {
        private float _current;
        private double _lastTime;
        private bool _started;

        /// <summary>時定数 τ [秒]。0 以下なら平滑化しません。</summary>
        public float TimeConstant { get; }

        /// <summary>いまの（平滑化した）傾き s。まだ一度も計算していないときは 0。</summary>
        public float Current => _current;

        public SlopeSmoother(float timeConstantSeconds)
        {
            TimeConstant = Math.Max(0f, timeConstantSeconds);
        }

        /// <summary>最初の状態に戻します。次の Step では、目標の傾きにそのまま合わせます。</summary>
        public void Reset()
        {
            _started = false;
        }

        /// <summary>
        /// 目標の傾き s* を受け取り、平滑化した s を返します。
        /// <para>
        /// 最初の呼び出し（Reset の直後）は、目標にそのまま合わせます（始めの急な変化を避けるため）。
        /// 時刻が進んでいないとき（一時停止中など）は、前の値のままです。
        /// </para>
        /// </summary>
        /// <param name="target">目標の傾き s*</param>
        /// <param name="time">いまの時刻 [秒]（ω を求めたときと同じ時計を使う）</param>
        public float Step(float target, double time)
        {
            if (TimeConstant <= 0f || !_started)
            {
                _current = target;
                _lastTime = time;
                _started = true;
                return _current;
            }

            double dt = time - _lastTime;
            if (dt <= 0.0) return _current; // 時刻が進んでいないので、そのまま

            // 1 − e^(−Δt/τ)：Δt が τ に比べて小さいほど、1 フレームで近づく割合は小さい
            float rate = 1f - (float)Math.Exp(-dt / TimeConstant);
            _current += (target - _current) * rate;
            _lastTime = time;
            return _current;
        }

        /// <summary>
        /// 目標が一気に変わったとき（段差）の最初の 1 フレームで、変化のどれだけの割合が現れるかを返します。
        /// 例：τ = 0.1 秒、Δt = 1/72 秒 → 約 0.13（今の約 1/7）。説明とテスト用です。
        /// </summary>
        public static float FirstFrameRatio(float timeConstantSeconds, double dt)
        {
            if (timeConstantSeconds <= 0f) return 1f;
            return 1f - (float)Math.Exp(-dt / timeConstantSeconds);
        }
    }
}
