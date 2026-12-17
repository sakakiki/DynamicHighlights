// =====================================================================
// OneEuroFilter.cs
// ---------------------------------------------------------------------
// 【このファイルの役割】
//   角速度 ω の細かい揺れを取る「One Euro フィルタ」です（2026-12-17 の追加）。
//   One Euro フィルタは、VR やタッチ操作の手ぶれ取りによく使われる方法です。
//     Casiez, Roussel, Vogel, "1€ Filter: A Simple Speed-based Low-pass Filter
//     for Noisy Input in Interactive Systems", CHI 2012.
//
// 【なぜこれを使うか】
//   揺れを取るために平均の時間を長くすると、いつでも反応が遅れます。
//   One Euro フィルタは「値があまり変わらないときは強くならし、速く変わるときは弱くならす」ので、
//   ゆっくり見回すときの揺れを取りながら、速く回したときの遅れを増やさないようにできます。
//
// 【式】（Δt はフレームの時間、x は入力、y は出力）
//   一次のローパスフィルタ：  y_n = y_{n−1} + a (x_n − y_{n−1})
//   混ぜる割合：              a(f) = 1 / (1 + 1 / (2π f Δt))     f はカットオフ周波数 [Hz]（小さいほど強くならす）
//   ① 値の変化の速さ d を、(x_n − y_{n−1}) / Δt を 1 Hz でならして求める
//   ② カットオフ周波数を  f = f_min + β |d|  にする（変化が速いほど大きくする）
//   ③ x を f でならす
//
// 【2つの調整値】
//   f_min（Min Cutoff）… 変化が無いときのカットオフ。小さいほど揺れが減るが、ゆっくりの動きで遅れる。
//   β（Beta）          … 変化の速さに応じてカットオフを上げる割合。大きいほど速い動きで遅れない。
//                        ここでは x が ω [°/秒] なので、d は角加速度 [°/秒²] です。
//
// 【他のファイルとの関係】
//   GazeDirectionController が、N フレーム平均の ω̄ にこのフィルタをかけてから s を決めます（設定でオンのとき）。
// =====================================================================

using System;

namespace DynamicHighlights.Core
{
    /// <summary>One Euro フィルタ（変化が遅いときは強く、速いときは弱くならすローパスフィルタ）です。</summary>
    public class OneEuroFilter
    {
        /// <summary>変化の速さ d をならすカットオフ周波数 [Hz]（提案した論文の推奨値）</summary>
        private const double DerivativeCutoff = 1.0;

        private double _current;    // 出力 y
        private double _derivative; // ならした変化の速さ d
        private double _lastTime;
        private bool _started;

        /// <summary>変化が無いときのカットオフ周波数 f_min [Hz]</summary>
        public float MinCutoff { get; }

        /// <summary>変化の速さに応じてカットオフを上げる割合 β</summary>
        public float Beta { get; }

        /// <summary>いまの出力</summary>
        public float Current => (float)_current;

        public OneEuroFilter(float minCutoff, float beta)
        {
            MinCutoff = Math.Max(0.001f, minCutoff);
            Beta = Math.Max(0f, beta);
        }

        /// <summary>最初からやり直します（次の値をそのまま出力します）。</summary>
        public void Reset()
        {
            _started = false;
        }

        /// <summary>1フレーム分の値を入れて、ならした値を返します。</summary>
        /// <param name="value">入力 x（このシステムでは ω [°/秒]、符号つき）</param>
        /// <param name="time">その値の時刻 [秒]</param>
        public float Step(float value, double time)
        {
            if (!_started)
            {
                _current = value;
                _derivative = 0.0;
                _lastTime = time;
                _started = true;
                return Current;
            }

            double dt = time - _lastTime;
            if (dt <= 0.0) return Current; // 時刻が進んでいないので、そのまま

            _derivative += ((value - _current) / dt - _derivative) * Ratio(DerivativeCutoff, dt);
            double cutoff = MinCutoff + Beta * Math.Abs(_derivative);
            _current += (value - _current) * Ratio(cutoff, dt);
            _lastTime = time;
            return Current;
        }

        // 混ぜる割合 a(f)
        private static double Ratio(double cutoff, double dt) => 1.0 / (1.0 + 1.0 / (2.0 * Math.PI * cutoff * dt));
    }
}
