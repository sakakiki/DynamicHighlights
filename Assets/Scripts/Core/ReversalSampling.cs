// =====================================================================
// ReversalSampling.cs
// ---------------------------------------------------------------------
// 【このファイルの役割】
//   「頭と視界が逆向きに動くフレーム（Δr·Δv < 0）」がないかを、
//   仮想の頭の動きを使って機械的に調べるための計算をまとめたクラスです。
//   実機（HMD）は使いません。仮想の時刻 t = 0, Δt, 2Δt, … で仮想の頭の向き r を作り、
//   本番と同じ計算（5フレーム平均の ω → 傾き s → 幅 → ベジェ込みの写像 v）に通します。
//
// 【なぜ必要か】
//   反転が起きないことを式で示すのはやめ、実際の値をサンプリングして確かめる方針になりました
//   （2026-12 の教授の提案）。方法は「HMD での実測」と「機械的なサンプリング点での計測」の2つで、
//   このファイルは後者です。ただし反転を数える関数（CountReversals）は、HMD の実測ログにも使えます。
//
// 【1フレームの計算の順番】（GazeDirectionController.Step と同じ）
//   ① 角速度：AngularVelocityEstimator.AddSample(t, r) → ω（直近 N フレームの単純平均）
//   ② 傾き　：s = SlopeFromOmega(ω, ω₀, s₀, k)　　　（先行研究の条件では s = s₀）
//   ③ 幅　　：EffectiveWidth(幅の固定, w, s₀, s)　　（先行研究の条件では w のまま）
//   ④ 視界　：v = MapAbsolute(r, φ, 幅, s, L)
//
// 【反転の数え方】
//   隣り合うフレームの差 Δr = rₙ − rₙ₋₁、Δv = vₙ − vₙ₋₁ を求め、Δr·Δv < 0 のフレームを数えます。
//   Δr = 0（頭が止まっている）のフレームは数えません。
//
// 【他のファイルとの関係】
//   ReversalSamplingReport.cs … この計算を全部の条件で行い、CSV と HTML のレポートに書き出す
//   Editor/ReversalSamplingMenu.cs … Unity のメニューから上を呼ぶ
// =====================================================================

using System;
using System.Collections.Generic;

namespace DynamicHighlights.Core
{
    /// <summary>動きの種類です。</summary>
    public enum MotionKind
    {
        /// <summary>定速：同じ速さのまま領域を通り抜ける</summary>
        Constant,
        /// <summary>加速：止まった状態から一定の角加速度で速くなりながら領域を通り抜ける</summary>
        Accelerate,
        /// <summary>減速：速い状態から一定の角加速度で遅くなり、領域の端でちょうど止まる</summary>
        Decelerate,
    }

    /// <summary>頭を回す向きです。</summary>
    public enum TurnDirection
    {
        /// <summary>右向き（r が増える向き。0° → 90°）</summary>
        Right,
        /// <summary>左向き（r が減る向き。90° → 0°）</summary>
        Left,
    }

    /// <summary>調べる角度の範囲（領域）です。</summary>
    public struct SamplingRegion
    {
        public string Name;  // 表示名（例：「見どころの手前」）
        public float Start;  // 小さい側の端 [度]
        public float End;    // 大きい側の端 [度]

        public SamplingRegion(string name, float start, float end)
        {
            Name = name;
            Start = start;
            End = end;
        }

        /// <summary>領域の長さ [度]</summary>
        public float Length => End - Start;
    }

    /// <summary>制御の条件です（先行研究 or 動的制御の k と幅の固定）。</summary>
    public struct SamplingCondition
    {
        public string Name;              // 表示名（例：「動的 k=0.02（v で固定）」）
        public bool Dynamic;             // true：動的制御（s が ω で変わる）、false：先行研究（s = s₀ で一定）
        public float Influence;          // 影響度 k（動的制御のときだけ使う）
        public WidthReference Width;     // 幅を v と r のどちらで固定するか（動的制御のときだけ使う）
        /// <summary>傾き s の変化を滑らかにする時定数 τ [秒]（動的制御のときだけ使う。0 なら滑らかにしない）</summary>
        public float SlopeSmoothingSeconds;

        /// <summary>同じ条件で、s の変化を時定数 τ で滑らかにしたものを返します（τ = 0 なら元と同じ）。</summary>
        public SamplingCondition WithSmoothing(float seconds)
        {
            SamplingCondition copy = this;
            copy.SlopeSmoothingSeconds = Math.Max(0f, seconds);
            if (copy.SlopeSmoothingSeconds > 0f && Dynamic) copy.Name = Name + $"＋s 平滑 τ={seconds:0.###}s";
            return copy;
        }

        /// <summary>先行研究の条件（s = s₀ で一定、幅 = w）を作ります。</summary>
        public static SamplingCondition Fixed()
        {
            return new SamplingCondition { Name = "先行研究", Dynamic = false, Influence = 0f, Width = WidthReference.Virtual };
        }

        /// <summary>動的制御の条件を作ります。</summary>
        public static SamplingCondition DynamicControl(float influence, WidthReference width)
        {
            string widthName = width == WidthReference.Real ? "r" : "v";
            return new SamplingCondition
            {
                Name = $"動的 k={influence:0.###}（{widthName} で固定）",
                Dynamic = true,
                Influence = influence,
                Width = width,
            };
        }
    }

    /// <summary>計算に使う定数（初期値は Settings/ExperimentConfig.asset と同じ）です。</summary>
    public class SamplingSettings
    {
        public float Phi = 45f;            // 見どころの方向 φ [度]
        public float Width = 20f;          // 見どころの幅 w [度]
        public float BezierLength = 5f;    // ベジェ曲線の長さ L [度]
        public float ReferenceSlope = 0.55f; // 基準の傾き s₀
        public float StandardOmega = 45f;  // 標準角速度 ω₀ [度/秒]
        public int FrameCount = 5;         // ω の平均に使うフレーム数 N
        public double TimeStep = 1.0 / 72.0; // 時刻ステップ Δt [秒]（72Hz。2026-12-11 の HMD の実測）
        /// <summary>
        /// 領域に入る前の助走のフレーム数（N + 1）。
        /// <para>
        /// ω は直近 N フレームの速さの平均なので、計算を始めた最初のフレームは ω = 0（過去のデータが無い）になります。
        /// いきなり領域の中から始めると、動きと関係なく s と v が急に変わってしまうので、領域に入る前から同じ動きを計算しておきます。
        /// 1フレーム目（位置を記録するだけ）＋ 速さ N 個分 ＝ N + 1 フレームあれば、領域に入る時点で平均がそろいます。
        /// </para>
        /// </summary>
        public int LeadInFrames => FrameCount + 1;

        /// <summary>助走の時間 [秒]（助走のフレーム数 × Δt）</summary>
        public double LeadIn => LeadInFrames * TimeStep;

        /// <summary>
        /// 加速の動きで試す角加速度 α [度/秒²]。
        /// <para>
        /// α は実測して決めます（2026-12 の教授の指摘）。2026-12-11 に HMD で計測した「制御が受ける α」の
        /// 計測ごとのピーク（ω の時刻を表示時刻に直した後、6回）をもとに、500・750・1000 に決めました（ReversalSampling.ChosenAlphas）。
        /// これに、僅かな加減速 5・10（ReversalSampling.SlightAlphas）を加えた 5 通りを試します。
        /// メニューは、いまのログのピークの最小・中央値・最大も参考としてレポートに載せます（AttachMeasurement）。
        /// </para>
        /// </summary>
        public float[] AccelerationAlphas = ReversalSampling.DefaultAlphas();

        /// <summary>減速の動きで試す角加速度 α [度/秒²]（加速と同じ値）</summary>
        public float[] DecelerationAlphas = ReversalSampling.DefaultAlphas();

        /// <summary>α の出どころの説明（レポートに表示する）</summary>
        public string AlphaSource = ReversalSampling.ChosenAlphasSource;

        /// <summary>参考：いまのログから求めた、計測ごとのピークの最小・中央値・最大（無ければ null）</summary>
        public MeasuredHeadMotion Measurement;

        /// <summary>
        /// 参考として、いまのログの実測の結果をレポートに載せます（試す α は変えません）。
        /// </summary>
        public void AttachMeasurement(MeasuredHeadMotion measurement)
        {
            Measurement = measurement;
        }

        /// <summary>
        /// 実測の結果を、そのまま試す α にします（加速・減速それぞれ、計測ごとのピークの最小・中央値・最大）。
        /// いまのメニューは使っていません（最大に HMD の先読みの行きすぎが入るため。ChosenAlphas の説明を参照）。
        /// </summary>
        public void UseMeasurement(MeasuredHeadMotion measurement)
        {
            Measurement = measurement;
            AccelerationAlphas = (float[])measurement.AccelerationAlphas.Clone();
            DecelerationAlphas = (float[])measurement.DecelerationAlphas.Clone();
            AlphaSource = $"実測（頭の動きの計測 {measurement.Files} 回）のピークの最小・中央値・最大";
        }
    }

    /// <summary>1回の計算で使う、頭の動きです。</summary>
    public struct SamplingMotion
    {
        public MotionKind Kind;
        public TurnDirection Direction;
        public SamplingRegion Region;
        public float Speed;  // 定速：ω [度/秒]。加速・減速：いちばん速いときの ω_max [度/秒]

        public SamplingMotion(MotionKind kind, float speed, SamplingRegion region, TurnDirection direction)
        {
            Kind = kind;
            Speed = speed;
            Region = region;
            Direction = direction;
        }

        /// <summary>
        /// 角加速度 α を指定して、加速・減速の動きを作ります（α は実測した値を使う）。
        /// <para>
        /// 加速は領域の端で止まった状態から α で速くなり、減速は α で遅くなって反対の端でちょうど止まります。
        /// いちばん速いときの速さは、等加速度運動の式 ω_max² = 2αD より ω_max = √(2αD) です（D は領域の長さ）。
        /// </para>
        /// </summary>
        public static SamplingMotion FromAlpha(MotionKind kind, float alpha, SamplingRegion region, TurnDirection direction)
        {
            if (kind == MotionKind.Constant) throw new ArgumentException("定速には α がありません。コンストラクタで速さを指定してください。");
            float peak = (float)Math.Sqrt(2.0 * alpha * region.Length);
            return new SamplingMotion(kind, peak, region, direction);
        }

        /// <summary>
        /// 角加速度の大きさ α [度/秒²]。領域の長さ D を、0 ↔ ω_max の加速・減速でちょうど動くように決めます。
        /// <para>等加速度運動の式 ω_max² = 2αD より、α = ω_max² / (2D)。定速では 0。</para>
        /// </summary>
        public float Alpha => Kind == MotionKind.Constant ? 0f : Speed * Speed / (2f * Region.Length);

        /// <summary>
        /// 領域の端から端まで動くのにかかる時間 T [秒]。
        /// 定速は D/ω、加速・減速は 2D/ω_max（平均の速さが ω_max/2 なので）。
        /// </summary>
        public double Duration => Kind == MotionKind.Constant ? Region.Length / (double)Speed : 2.0 * Region.Length / Speed;

        /// <summary>
        /// 領域に入った時刻を 0 とした時刻 τ [秒] での頭の向き r [度] を返します。
        /// τ が負のときは助走（領域に入る前）です。
        /// </summary>
        public float PositionAt(double tau)
        {
            // まず「領域の始まりからどれだけ進んだか」（距離 d）を、右向きとして計算する
            double d;
            double a = Alpha;
            switch (Kind)
            {
                case MotionKind.Constant:
                    d = Speed * tau; // 助走中（τ < 0）は領域の手前にいる
                    break;
                case MotionKind.Accelerate:
                    d = tau <= 0 ? 0.0 : 0.5 * a * tau * tau; // 助走中は止まっている
                    break;
                default: // Decelerate
                    d = tau <= 0 ? Speed * tau : Speed * tau - 0.5 * a * tau * tau; // 助走中は ω_max で近づく
                    break;
            }

            // 右向きは小さい端から、左向きは大きい端から進む
            return Direction == TurnDirection.Right
                ? (float)(Region.Start + d)
                : (float)(Region.End - d);
        }
    }

    /// <summary>1フレーム分の記録です。</summary>
    public struct SamplingFrame
    {
        public double Time;    // 時刻 t [秒]（助走の始まりが 0）
        public float R;        // 頭の向き r [度]
        public float Omega;    // 5フレーム平均の角速度 ω [度/秒]
        public float S;        // 傾き s
        public float V;        // 視界の向き v [度]
        public float DeltaR;   // Δr = rₙ − rₙ₋₁（最初のフレームは 0）
        public float DeltaV;   // Δv = vₙ − vₙ₋₁（最初のフレームは 0）
        public bool Evaluated; // 数える対象か（領域の中を動いているフレーム。助走は false）

        /// <summary>Δr·Δv（負なら頭と視界が逆向きに動いた）</summary>
        public float Product => DeltaR * DeltaV;
    }

    /// <summary>反転の数え上げの結果です。</summary>
    public struct ReversalStats
    {
        public int Frames;         // 数えたフレームの数（Δr ≠ 0 のフレーム）
        public int Reversed;       // Δr·Δv < 0 のフレームの数
        public float BackwardSum;  // 逆向きに動いた |Δv| の合計 [度]
        public float BackwardMax;  // 逆向きに動いた |Δv| の最大 [度]
        public int LongestRun;     // 連続して逆向きだったフレーム数の最長
    }

    /// <summary>
    /// 機械的なサンプリングで、頭と視界が逆向きに動くフレームを調べる計算です。
    /// </summary>
    public static class ReversalSampling
    {
        /// <summary>
        /// r と v の列から、Δr·Δv &lt; 0 のフレームを数えます。HMD の実測ログにも使えます。
        /// </summary>
        /// <param name="r">各フレームの頭の向き r [度]</param>
        /// <param name="v">各フレームの視界の向き v [度]（r と同じ長さ）</param>
        /// <param name="evaluated">各フレームを数えるかどうか（null ならすべて数える）。i 番目は「i−1 → i」の変化を表す</param>
        public static ReversalStats CountReversals(IList<float> r, IList<float> v, IList<bool> evaluated = null)
        {
            if (r == null || v == null) throw new ArgumentNullException(r == null ? nameof(r) : nameof(v));
            if (r.Count != v.Count) throw new ArgumentException("r と v の長さが違います。");

            var stats = new ReversalStats();
            int run = 0; // いま続いている逆向きのフレーム数
            for (int i = 1; i < r.Count; i++)
            {
                if (evaluated != null && !evaluated[i]) { run = 0; continue; }

                float dr = r[i] - r[i - 1];
                float dv = v[i] - v[i - 1];
                if (dr == 0f) { run = 0; continue; } // 頭が止まっているフレームは数えない

                stats.Frames++;
                if (dr * dv < 0f)
                {
                    stats.Reversed++;
                    float back = Math.Abs(dv);
                    stats.BackwardSum += back;
                    if (back > stats.BackwardMax) stats.BackwardMax = back;
                    run++;
                    if (run > stats.LongestRun) stats.LongestRun = run;
                }
                else
                {
                    run = 0;
                }
            }
            return stats;
        }

        /// <summary>フレームの記録から反転を数えます（数える対象のフレームだけ）。</summary>
        public static ReversalStats CountReversals(IList<SamplingFrame> frames)
        {
            var r = new float[frames.Count];
            var v = new float[frames.Count];
            var e = new bool[frames.Count];
            for (int i = 0; i < frames.Count; i++)
            {
                r[i] = frames[i].R;
                v[i] = frames[i].V;
                e[i] = frames[i].Evaluated;
            }
            return CountReversals(r, v, e);
        }

        /// <summary>
        /// 1フレーム分の計算（角速度 → 傾き → 幅 → 視界の向き）。GazeDirectionController.Step と同じ順番です。
        /// 機械的なサンプリング（Simulate）と、実測の頭の動きの再生（ReplaySampling）の両方がこれを使います。
        /// </summary>
        public static SamplingFrame ComputeFrame(SamplingSettings settings, SamplingCondition condition,
            AngularVelocityEstimator estimator, double time, float r, float phi, SlopeSmoother smoother = null)
        {
            // ① 角速度（直近 N フレームの単純平均）
            estimator.AddSample(time, r);
            float omega = estimator.Omega;

            // ② 傾き ③ 幅
            float s, width;
            if (condition.Dynamic)
            {
                s = HighlightMapping.SlopeFromOmega(omega, settings.StandardOmega, settings.ReferenceSlope, condition.Influence);
                // s の変化を滑らかにする条件のとき（本番の GazeDirectionController.SmoothSlope と同じ）
                if (smoother != null) s = smoother.Step(s, time);
                width =HighlightMapping.EffectiveWidth(condition.Width, settings.Width, settings.ReferenceSlope, s);
            }
            else
            {
                s = settings.ReferenceSlope;
                width = settings.Width;
            }

            // ④ 視界の向き
            float v = HighlightMapping.MapAbsolute(r, phi, width, s, settings.BezierLength);
            return new SamplingFrame { Time = time, R = r, Omega = omega, S = s, V = v };
        }

        /// <summary>条件が「動的制御で s を滑らかにする」ときだけ、平滑化の計算機を作ります（それ以外は null）。</summary>
        public static SlopeSmoother MakeSmoother(SamplingCondition condition)
        {
            return condition.Dynamic && condition.SlopeSmoothingSeconds > 0f
                ? new SlopeSmoother(condition.SlopeSmoothingSeconds)
                : null;
        }

        /// <summary>
        /// 仮想の頭の動きを、本番と同じ計算に通して、フレームごとの記録を返します。
        /// <para>
        /// 時刻は助走の始まりを 0 として、0, Δt, 2Δt, … と進めます。
        /// 領域に入る時刻は t = 助走の時間（N + 1 フレーム。N = 5、72Hz なら 6 フレーム ≈ 0.083 秒）です。動きが終わる時刻（領域の反対の端に着く時刻）を
        /// 超えない最後のフレームまで計算します。
        /// </para>
        /// </summary>
        public static List<SamplingFrame> Simulate(SamplingSettings settings, SamplingCondition condition, SamplingMotion motion)
        {
            var frames = new List<SamplingFrame>();
            var estimator = new AngularVelocityEstimator(settings.FrameCount);
            SlopeSmoother smoother = MakeSmoother(condition);
            double dt = settings.TimeStep;
            double end = settings.LeadIn + motion.Duration;

            // 小数の誤差で最後のフレームが落ちないように、少しだけ余裕を持たせる
            int lastIndex = (int)Math.Floor(end / dt + 1e-9);
            for (int n = 0; n <= lastIndex; n++)
            {
                double t = n * dt;
                double tau = t - settings.LeadIn; // 領域に入った時刻を 0 とした時刻
                float r = motion.PositionAt(tau);

                SamplingFrame frame = ComputeFrame(settings, condition, estimator, t, r, settings.Phi, smoother);
                // 領域に入った後のフレームだけ数える（入った瞬間のフレームの変化は助走の続きなので数えない）
                frame.Evaluated = tau > 1e-9;
                if (n > 0)
                {
                    frame.DeltaR = r - frames[n - 1].R;
                    frame.DeltaV = frame.V - frames[n - 1].V;
                }
                frames.Add(frame);
            }
            return frames;
        }

        /// <summary>
        /// 領域（見どころの手前・見どころ内の手前／奥・見どころ・見どころの奥）を返します。
        /// <para>
        /// どの傾き s（s₀〜1）でも、またどちらの幅の固定でも、区間が入れ替わらない範囲にしています。
        /// φ = 45、w = 20、s₀ = 0.55 のとき、見どころの区間は s によって 35〜55°（s = 1）から
        /// 26.8〜63.2°（s = 0.55）まで変わるので、手前 5〜25°、見どころ 37〜53°、奥 65〜85° にします。
        /// 一般の φ でも、φ を基準にして同じ距離をとります。
        /// </para>
        /// </summary>
        public static SamplingRegion[] DefaultRegions(float phi)
        {
            return new[]
            {
                new SamplingRegion("見どころの手前", phi - 40f, phi - 20f),
                // 見どころの中で、中心 φ より手前だけ／奥だけを動く（中心をまたがないので、回し始め・回し終わりの反転が見える）
                new SamplingRegion("見どころ内・中心の手前", phi - 10f, phi - 5f),
                new SamplingRegion("見どころ", phi - 8f, phi + 8f),
                new SamplingRegion("見どころ内・中心の奥", phi + 5f, phi + 10f),
                new SamplingRegion("見どころの奥", phi + 20f, phi + 40f),
            };
        }

        /// <summary>定速で試す角速度 [度/秒]</summary>
        public static readonly float[] DefaultConstantSpeeds = { 15f, 30f, 45f, 60f, 90f };

        /// <summary>
        /// 試す角加速度 α [度/秒²]（加速・減速とも）。2026-12-11 の HMD の実測をもとに決めた値です。
        /// <para>
        /// 頭の動きの計測（6回）で、制御が受ける α（ω̄ の1フレームごとの差。ω の時刻は表示時刻）の計測ごとのピークは
        /// 加速 494〜714（1回だけ 1524）、減速 471〜812（1回だけ 1917）で、最小 ≈ 500、中央値 ≈ 750 でした。
        /// 1500〜1900 の1回は、描画が5回分遅れたフレームで HMD の先読みが行きすぎ、次のフレームで r が戻ったためなので除き、
        /// 上は 1000 にしました。
        /// </para>
        /// </summary>
        public static readonly float[] ChosenAlphas = { 500f, 750f, 1000f };

        /// <summary>
        /// 僅かな加減速の角加速度 α [度/秒²]（加速・減速とも）。
        /// <para>
        /// 実測のピークから決めた ChosenAlphas は、振り始めや止まり際の速い変化です。
        /// これに対して、ほぼ定速で少しずつ速さが変わる動きも調べるために加えています。
        /// 領域の 20° を一様に加減速するので、速さは最大でも √(2·α·20°) ≈ 14・20°/秒で、ω₀（45°/秒）より遅い動きです。
        /// </para>
        /// </summary>
        public static readonly float[] SlightAlphas = { 5f, 10f };

        /// <summary>試す α の初期値：僅かな加減速（SlightAlphas）＋ 実測から決めた値（ChosenAlphas）</summary>
        public static float[] DefaultAlphas()
        {
            var list = new List<float>(SlightAlphas);
            list.AddRange(ChosenAlphas);
            return list.ToArray();
        }

        /// <summary>ChosenAlphas の出どころの説明（レポートに表示する）</summary>
        public const string ChosenAlphasSource =
            "5・10 は僅かな加減速として加えた値。500・750・1000 は2026-12-11 の HMD の実測（頭の動きの計測 6 回、制御が受ける α の計測ごとのピーク）をもとに決めた値。" +
            "ピークは加速 494〜714・減速 471〜812（最小 ≈ 500、中央値 ≈ 750）。1回だけあった 1500〜1900 は HMD の先読みの行きすぎによるものなので除き、上を 1000 とした";

        /// <summary>
        /// 1つの領域と向きについて、調べる動きの一覧を返します。
        /// 定速（DefaultConstantSpeeds）、加速（settings.AccelerationAlphas）、減速（settings.DecelerationAlphas）の順です。
        /// </summary>
        public static List<SamplingMotion> DefaultMotions(SamplingRegion region, TurnDirection direction, SamplingSettings settings)
        {
            var list = new List<SamplingMotion>();
            foreach (float speed in DefaultConstantSpeeds) list.Add(new SamplingMotion(MotionKind.Constant, speed, region, direction));
            foreach (float alpha in settings.AccelerationAlphas) list.Add(SamplingMotion.FromAlpha(MotionKind.Accelerate, alpha, region, direction));
            foreach (float alpha in settings.DecelerationAlphas) list.Add(SamplingMotion.FromAlpha(MotionKind.Decelerate, alpha, region, direction));
            return list;
        }

        /// <summary>
        /// 条件の一覧を返します：先行研究 ＋ 動的制御（k の一覧 × 幅の固定 v・r）。
        /// </summary>
        public static List<SamplingCondition> DefaultConditions(IEnumerable<float> influences)
        {
            var list = new List<SamplingCondition> { SamplingCondition.Fixed() };
            foreach (WidthReference width in new[] { WidthReference.Virtual, WidthReference.Real })
            {
                foreach (float k in influences) list.Add(SamplingCondition.DynamicControl(k, width));
            }
            return list;
        }
    }
}
