// =====================================================================
// ModelSampling.cs
// ---------------------------------------------------------------------
// 【このファイルの役割】
//   実測の傾向をもとにした「鑑賞の動きのモデル」を作り、制御の計算に通します。
//   実測の再生（ReplaySampling）は頭の動きを選べませんが、モデルなら「速さだけ」「ブレだけ」を変えて調べられます。
//
// 【1回の鑑賞の形】
//   正面 → 目的の角度まで回る（なめらかに加速 → ほぼ一定の速さ → なめらかに減速）→ 見る → 同じ形で正面に戻る
//
// 【ブレの作り方】
//   フレームごとの角速度に、ゆるやかに揺れる乱数（1次の自己回帰）を足します。
//   大きさは「5フレーム平均の角速度のゆらぎの標準偏差 [度/秒]」で指定します。
//   角加速度を毎フレーム独立の乱数にすると、実際の頭とは違う震え方になるので使いません。
//
// 【値の出どころ（暫定）】
//   2026-12-11 に角加速度の計測で記録した動き（回転 13 回、1人）。鑑賞のデータが届いたら入れ替えます。
//   「見る時間」と「見ている間のブレ」は実測から決められないので仮定です。
//
// 【他のファイルとの関係】
//   ReplaySampling.Replay … 作った動きを制御の計算に通す（実測の再生と同じ処理）
//   ModelReport.cs        … 結果を report.html の 6 章に出す
// =====================================================================

using System;
using System.Collections.Generic;

namespace DynamicHighlights.Core
{
    /// <summary>三角分布（最小・いちばん出やすい値・最大）</summary>
    public struct Triangle
    {
        public double Min, Mode, Max;

        public Triangle(double min, double mode, double max)
        {
            Min = min;
            Mode = mode;
            Max = max;
        }

        /// <summary>0〜1 の一様な乱数 u から値を作ります。</summary>
        public double Sample(double u)
        {
            double cut = (Mode - Min) / (Max - Min);
            return u < cut
                ? Min + Math.Sqrt(u * (Max - Min) * (Mode - Min))
                : Max - Math.Sqrt((1 - u) * (Max - Min) * (Max - Mode));
        }
    }

    /// <summary>見てもらう配置（パターン）。見どころの方向と、目的（顔を向ける先）の角度 [度]。</summary>
    public struct ModelPlacement
    {
        public string Name;
        public float Phi;    // 見どころの方向
        public float Target; // 顔を向ける角度

        public ModelPlacement(string name, float phi, float target)
        {
            Name = name;
            Phi = phi;
            Target = target;
        }
    }

    public class ModelSettings
    {
        public Triangle PeakSpeed = new Triangle(32, 42, 83);   // いちばん速いときの角速度 [度/秒]
        public Triangle RiseTime = new Triangle(0.3, 0.6, 1.0); // 加速の時間 [秒]
        public Triangle FallTime = new Triangle(0.2, 0.6, 1.7); // 減速の時間 [秒]
        public Triangle DwellTime = new Triangle(1.0, 2.0, 3.0); // 見ている時間 [秒]（仮定）
        public float[] NoiseLevels = { 0f, 1f, 2f, 4f };        // ブレの大きさ [度/秒]
        public float StandardNoise = 2f;                        // 実測に合う大きさ（比べるときに使う）
        public double NoiseTau = 0.0125;                        // ブレの揺れの速さ（自己相関の時定数 [秒]）
        public double DwellNoiseScale = 0.25;                   // 見ている間のブレは、回っているときのこの倍（仮定）
        public int TrialsPerPlacement = 17;                     // 配置（3）× 左右（2）のそれぞれで何回作るか
        public float[] SweepSpeeds = { 20f, 30f, 40f, 50f, 60f }; // 速さだけを変えて調べるときの速さ
        public double SweepRamp = 0.5;                          // そのときの加速・減速の時間 [秒]（30° の回転でも 60°/秒に届く長さ）
        public int SweepTrials = 5;                             // そのときの配置・左右ごとの回数
        public int Seed = 20261214;                             // 乱数の種（同じ種なら同じ結果になる）
        public ModelPlacement[] Placements =
        {
            new ModelPlacement("見どころ", 45f, 45f),
            new ModelPlacement("手前", 60f, 30f),
            new ModelPlacement("奥", 30f, 60f),
        };
    }

    /// <summary>鑑賞の中の区間</summary>
    public enum ModelPhase
    {
        Accelerate, // 加速
        Cruise,     // ほぼ一定
        Decelerate, // 減速
        Look,       // 見ている
    }

    /// <summary>1回の鑑賞の形を決める値</summary>
    public class ModelTrial
    {
        public ModelPlacement Placement;
        public bool Left;
        public double Peak, Rise, Fall, Dwell;
        public int NoiseSeed; // ブレの乱数の種（ブレの大きさを変えても、同じ揺れ方を使う）
    }

    /// <summary>作った動き1つ分</summary>
    public class ModelMotion
    {
        public HeadRecording Recording;
        public readonly List<ModelPhase> Phases = new List<ModelPhase>(); // フレームごとの区間
    }

    public static class ModelSampling
    {
        // なめらかな S 字（0 → 1。はじめと終わりの加速度が 0）。積分すると 0.5
        private static double SmoothStep(double x)
        {
            x = Math.Max(0, Math.Min(1, x));
            return x * x * x * (10 - 15 * x + 6 * x * x);
        }

        /// <summary>
        /// 回る距離と時間から、一定の速さで回る時間を決めます。距離が短くて最高速度まで届かないときは、速さを下げます。
        /// </summary>
        public static void Plan(double distance, ref double peak, double rise, double fall, out double cruise)
        {
            cruise = distance / peak - (rise + fall) / 2;
            if (cruise < 0)
            {
                cruise = 0;
                peak = distance / ((rise + fall) / 2);
            }
        }

        /// <summary>配置 × 左右のそれぞれで count 回分の、鑑賞の形を作ります。</summary>
        public static List<ModelTrial> CreateTrials(ModelSettings model, int count)
        {
            var random = new Random(model.Seed);
            var trials = new List<ModelTrial>();
            foreach (ModelPlacement placement in model.Placements)
            {
                foreach (bool left in new[] { false, true })
                {
                    for (int i = 0; i < count; i++)
                    {
                        trials.Add(new ModelTrial
                        {
                            Placement = placement,
                            Left = left,
                            Peak = model.PeakSpeed.Sample(random.NextDouble()),
                            Rise = model.RiseTime.Sample(random.NextDouble()),
                            Fall = model.FallTime.Sample(random.NextDouble()),
                            Dwell = model.DwellTime.Sample(random.NextDouble()),
                            NoiseSeed = random.Next(),
                        });
                    }
                }
            }
            return trials;
        }

        /// <summary>
        /// 1回の鑑賞の動き（r のフレーム列）を作ります。noise はブレの大きさ [度/秒] です。
        /// </summary>
        public static ModelMotion Generate(SamplingSettings settings, ModelSettings model, ModelTrial trial, float noise)
        {
            double dt = settings.TimeStep;
            double peak = trial.Peak;
            Plan(trial.Placement.Target, ref peak, trial.Rise, trial.Fall, out double cruise);

            double move = trial.Rise + cruise + trial.Fall; // 片道の時間
            double start = settings.LeadIn;                  // 回り始めるまで（正面で静止）
            double total = start + move + trial.Dwell + move + start;

            // フレームごとの角速度のブレ（自己回帰）。5フレーム平均にしたときの標準偏差が noise になる大きさにする
            double rho = Math.Exp(-dt / model.NoiseTau);
            double sum = 0;
            for (int i = 0; i < settings.FrameCount; i++)
                for (int j = 0; j < settings.FrameCount; j++) sum += Math.Pow(rho, Math.Abs(i - j));
            double rawSd = noise * settings.FrameCount / Math.Sqrt(sum);

            var random = new Random(trial.NoiseSeed);
            double state = Gaussian(random); // 分散 1 の自己回帰
            double sign = trial.Left ? -1 : 1;
            double r = 0;

            var motion = new ModelMotion
            {
                Recording = new HeadRecording
                {
                    Name = "model",
                    Pattern = trial.Placement.Name,
                    Side = trial.Left ? "左" : "右",
                    Phi = trial.Left ? -trial.Placement.Phi : trial.Placement.Phi,
                },
            };

            int last = (int)Math.Floor(total / dt + 1e-9);
            for (int n = 0; n <= last; n++)
            {
                double t = n * dt;
                double speed = 0;
                ModelPhase phase = ModelPhase.Look;
                bool moving = false;

                double go = t - start, back = go - move - trial.Dwell; // 行き・戻りの中の時刻
                if (go > 0 && go <= move) speed = sign * Profile(go, peak, trial.Rise, cruise, trial.Fall, out phase);
                else if (back > 0 && back <= move) speed = -sign * Profile(back, peak, trial.Rise, cruise, trial.Fall, out phase);
                if (phase != ModelPhase.Look) moving = true;

                state = rho * state + Math.Sqrt(1 - rho * rho) * Gaussian(random);
                if (n > 0) r += (speed + rawSd * (moving ? 1 : model.DwellNoiseScale) * state) * dt;

                motion.Recording.Time.Add(t);
                motion.Recording.R.Add((float)r);
                motion.Recording.Late.Add(false);
                motion.Phases.Add(phase);
            }
            return motion;
        }

        // 片道の中の時刻 t での速さと区間
        private static double Profile(double t, double peak, double rise, double cruise, double fall, out ModelPhase phase)
        {
            if (t <= rise)
            {
                phase = ModelPhase.Accelerate;
                return peak * SmoothStep(t / rise);
            }
            if (t <= rise + cruise)
            {
                phase = ModelPhase.Cruise;
                return peak;
            }
            phase = ModelPhase.Decelerate;
            return peak * SmoothStep((rise + cruise + fall - t) / fall);
        }

        // 平均 0・分散 1 の正規分布の乱数（ボックス＝ミュラー法）
        private static double Gaussian(Random random)
        {
            double u1 = 1.0 - random.NextDouble(), u2 = random.NextDouble();
            return Math.Sqrt(-2 * Math.Log(u1)) * Math.Cos(2 * Math.PI * u2);
        }

        /// <summary>
        /// 回っている間の角速度のブレの大きさを調べます（実測とモデルを同じ方法で比べるため）。
        /// 5フレーム平均の ω から、前後 9 フレームの移動平均を引いた残りの、標準偏差 [度/秒] と、
        /// その1フレームごとの変化の標準偏差 [度/秒²] です。
        /// </summary>
        public static void Ripple(SamplingSettings settings, IList<HeadRecording> recordings, out double omegaSd, out double alphaSd)
        {
            double sumW = 0, sumW2 = 0, sumA = 0, sumA2 = 0;
            int countW = 0;
            foreach (HeadRecording rec in recordings)
            {
                int n = rec.Time.Count;
                var estimator = new AngularVelocityEstimator(settings.FrameCount);
                var w = new double[n];
                for (int i = 0; i < n; i++)
                {
                    estimator.AddSample(rec.Time[i], rec.R[i]);
                    w[i] = estimator.Omega;
                }
                var smooth = new double[n];
                for (int i = 0; i < n; i++)
                {
                    double s = 0;
                    int c = 0;
                    for (int j = Math.Max(0, i - 9); j <= Math.Min(n - 1, i + 9); j++) { s += w[j]; c++; }
                    smooth[i] = s / c;
                }

                // 回っている区間（移動平均の速さが 5°/秒より速い、同じ向きの並び）を順に調べる
                int from = 0;
                while (from < n)
                {
                    if (Math.Abs(smooth[from]) <= 5) { from++; continue; }
                    int sign = Math.Sign(smooth[from]), to = from;
                    while (to < n && smooth[to] * sign > 5) to++;
                    for (int k = from + 10; k < to - 10; k++)
                    {
                        bool late = false;
                        for (int j = Math.Max(0, k - settings.FrameCount - 2); j <= k; j++) late |= rec.Late[j];
                        if (late) continue;
                        double residual = w[k] - smooth[k];
                        double change = (residual - (w[k - 1] - smooth[k - 1])) / (rec.Time[k] - rec.Time[k - 1]);
                        sumW += residual; sumW2 += residual * residual;
                        sumA += change; sumA2 += change * change;
                        countW++;
                    }
                    from = to + 1;
                }
            }
            omegaSd = countW > 0 ? Math.Sqrt(Math.Max(0, sumW2 / countW - (sumW / countW) * (sumW / countW))) : 0;
            alphaSd = countW > 0 ? Math.Sqrt(Math.Max(0, sumA2 / countW - (sumA / countW) * (sumA / countW))) : 0;
        }
    }
}
