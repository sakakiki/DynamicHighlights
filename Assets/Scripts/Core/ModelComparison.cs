// =====================================================================
// ModelComparison.cs
// ---------------------------------------------------------------------
// 【このファイルの役割】
//   動的制御の3つの式（直線型・反比例型・2次型）を、同じ条件で計算して比べるためのクラスです。
//   Unity のシーンは使わず、計算だけをします。エディタのウィンドウ「式の型を比較」がこの結果を表示します。
//
// 【比べるもの】
//   ① 傾き s：角速度 ω ごとの値、下限 s_min に届く角速度
//   ② 画面の向き v がどれだけ動くか（傾きが変わると、頭が同じ向きでも v が変わる）
//        ・止まっている付近の揺れ     … ω が 0 ⇔ 10°/秒 で変わったとき
//        ・標準角速度付近の揺れ       … ω が ω_std ∓ 10°/秒 で変わったとき
//        ・急停止の戻り               … ω が 150°/秒 から 0 になったとき
//      どれも「すべての向き r の中で一番大きく動く量 [度]」です。
//   ③ 同じ頭の動きを与えたときの v の時間変化（シミュレーション）
//
// 【シミュレーション】
//   本番と同じように、1フレーム（90Hz）ごとに r を進め、直近 N フレームの単純平均で ω を求め、
//   それぞれの式の s と v を計算します。HMD も Play も不要で、何度でも同じ結果になります。
// =====================================================================

using System;
using System.Collections.Generic;
using UnityEngine;

namespace DynamicHighlights.Core
{
    /// <summary>比べるときの共通の条件</summary>
    public struct ComparisonSettings
    {
        public float Phi;            // 見どころ方向 φ [度]
        public float Width;          // 見どころ範囲 w [度]
        public WidthReference WidthReference; // 幅の固定のしかた
        public float ReferenceSlope; // 基準の傾き s_ref
        public float LowerLimit;     // 傾きの下限 s_min
        public float StandardOmega;  // 標準角速度 ω_std [度/秒]
        public float BezierLength;   // L
        public float Influence;      // 影響度 k

        /// <summary>角速度 ω のときの、指定した式の傾き s</summary>
        public float Slope(DynamicModel model, float omega)
        {
            return HighlightMapping.DynamicSlope(model, omega, StandardOmega, ReferenceSlope, Influence, LowerLimit);
        }

        /// <summary>傾き s のときの、実視線方向 r に対する仮想視線方向 v</summary>
        public float View(float r, float s)
        {
            float width = HighlightMapping.EffectiveWidth(WidthReference, Width, ReferenceSlope, s);
            return HighlightMapping.MapAbsolute(r, Phi, width, s, BezierLength);
        }
    }

    /// <summary>1つの式についての比較の数値</summary>
    public struct ModelMetrics
    {
        public DynamicModel Model;
        public float SlopeAtZero;      // 止まっているときの傾き s
        public float SlopeAtDouble;    // ω = 2ω_std のときの傾き s
        public float SaturationOmega;  // 下限 s_min に届く角速度 [度/秒]（届かなければ NaN）
        public float StillJitter;      // 止まっている付近の揺れで v が動く最大 [度]
        public float StandardJitter;   // 標準角速度付近の揺れで v が動く最大 [度]
        public float StopDrift;        // 急停止で v が戻る最大 [度]
    }

    /// <summary>頭の動きの1区切り（「〇度まで、〇度/秒で回して、〇秒止まる」）</summary>
    public struct HeadMove
    {
        public float TargetYaw;
        public float Speed;
        public float HoldSeconds;

        public HeadMove(float targetYaw, float speed, float holdSeconds)
        {
            TargetYaw = targetYaw;
            Speed = speed;
            HoldSeconds = holdSeconds;
        }
    }

    /// <summary>シミュレーションの1フレーム分</summary>
    public class SimulationFrame
    {
        public float Time;     // 時刻 [秒]
        public float R;        // 実視線方向 r [度]
        public float Omega;    // 角速度 ω [度/秒]
        public float FixedV;   // 先行研究（s = s_ref で一定）の v
        public float[] S;      // 式ごとの傾き（AllModels と同じ順）
        public float[] V;      // 式ごとの v（AllModels と同じ順）
    }

    /// <summary>
    /// 式の型を比べる static クラスです。
    /// </summary>
    public static class ModelComparison
    {
        /// <summary>比べるすべての式</summary>
        public static readonly DynamicModel[] AllModels =
            { DynamicModel.Linear, DynamicModel.Hyperbolic, DynamicModel.Quadratic };

        public const float StillJitterOmega = 10f;     // 止まっている付近の揺れの角速度 [度/秒]
        public const float StandardJitterRange = 10f;  // 標準角速度付近の揺れの幅 [度/秒]
        public const float StopFromOmega = 150f;       // 急停止する前の角速度 [度/秒]

        /// <summary>
        /// 傾きが sA と sB で変わるときに、画面の向き v が動く量の最大値 [度] を返します。
        /// 見どころ側の 0°〜90° を 0.1° 刻みで調べます。
        /// </summary>
        public static float MaxViewDifference(ComparisonSettings settings, float sA, float sB)
        {
            float sign = settings.Phi >= 0f ? 1f : -1f;
            float max = 0f;
            for (int i = 0; i <= 900; i++)
            {
                float r = sign * i * 0.1f;
                max = Mathf.Max(max, Mathf.Abs(settings.View(r, sA) - settings.View(r, sB)));
            }
            return max;
        }

        /// <summary>
        /// 傾きが下限 s_min に届く最初の角速度を返します。1000°/秒 まで調べて届かなければ NaN です。
        /// </summary>
        public static float SaturationOmega(ComparisonSettings settings, DynamicModel model)
        {
            for (int i = 0; i <= 10000; i++)
            {
                float omega = i * 0.1f;
                if (settings.Slope(model, omega) <= settings.LowerLimit + 1e-5f) return omega;
            }
            return float.NaN;
        }

        /// <summary>1つの式について、比較の数値をまとめて計算します。</summary>
        public static ModelMetrics Measure(ComparisonSettings settings, DynamicModel model)
        {
            return new ModelMetrics
            {
                Model = model,
                SlopeAtZero = settings.Slope(model, 0f),
                SlopeAtDouble = settings.Slope(model, 2f * settings.StandardOmega),
                SaturationOmega = SaturationOmega(settings, model),
                StillJitter = MaxViewDifference(settings,
                    settings.Slope(model, 0f), settings.Slope(model, StillJitterOmega)),
                StandardJitter = MaxViewDifference(settings,
                    settings.Slope(model, settings.StandardOmega - StandardJitterRange),
                    settings.Slope(model, settings.StandardOmega + StandardJitterRange)),
                StopDrift = MaxViewDifference(settings,
                    settings.Slope(model, StopFromOmega), settings.Slope(model, 0f)),
            };
        }

        /// <summary>
        /// 同じ頭の動きを与えて、式ごとの s と v の時間変化を計算します。正面（0°）から始めます。
        /// </summary>
        /// <param name="settings">比べる条件</param>
        /// <param name="moves">頭の動き</param>
        /// <param name="velocityFrames">角速度の平均に使うフレーム数 N</param>
        /// <param name="frameRate">1秒あたりのフレーム数（Quest は 90）</param>
        public static List<SimulationFrame> Simulate(ComparisonSettings settings, IReadOnlyList<HeadMove> moves,
            int velocityFrames, float frameRate = 90f)
        {
            if (frameRate <= 0f) throw new ArgumentOutOfRangeException(nameof(frameRate));

            var estimator = new AngularVelocityEstimator(velocityFrames);
            var frames = new List<SimulationFrame>();
            float deltaTime = 1f / frameRate;
            float yaw = 0f;
            int frameNumber = 0;

            // 1フレーム分を計算して記録する（関数の中の関数：ローカル関数）
            void Record()
            {
                float time = frameNumber * deltaTime;
                frameNumber++;
                estimator.AddSample(time, yaw);
                float omega = estimator.Omega;

                var frame = new SimulationFrame
                {
                    Time = time,
                    R = yaw,
                    Omega = omega,
                    FixedV = settings.View(yaw, settings.ReferenceSlope),
                    S = new float[AllModels.Length],
                    V = new float[AllModels.Length],
                };
                for (int i = 0; i < AllModels.Length; i++)
                {
                    frame.S[i] = settings.Slope(AllModels[i], omega);
                    frame.V[i] = settings.View(yaw, frame.S[i]);
                }
                frames.Add(frame);
            }

            Record(); // 最初の姿勢
            foreach (HeadMove move in moves)
            {
                // 目標の角度まで回す（速さが 0 以下の動きは飛ばす）
                while (move.Speed > 0f && !Mathf.Approximately(yaw, move.TargetYaw))
                {
                    yaw = Mathf.MoveTowards(yaw, move.TargetYaw, move.Speed * deltaTime);
                    Record();
                }
                // 止まっている
                int holdFrames = Mathf.RoundToInt(move.HoldSeconds * frameRate);
                for (int i = 0; i < holdFrames; i++) Record();
            }
            return frames;
        }
    }
}
