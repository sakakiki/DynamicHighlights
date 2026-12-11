// =====================================================================
// DisplayClock.cs
// ---------------------------------------------------------------------
// 【このファイルの役割】
//   HMD の「画面に表示される予定の時刻」（表示時刻）を、1フレームずつ組み立てる時計です。
//   角速度 ω の計算で、頭の向き r と同じ基準の時刻を使うためのものです。
//
// 【なぜ必要か（2026-12-11 の調査）】
//   HMD が返す頭の向き r は「その絵が画面に表示される予定の時刻」の向きです。
//   ところが ω の時刻には Unity の Time.timeAsDouble（CPU がフレームの処理を始めた時刻）を使っていました。
//   描画が間に合わないフレームでは、表示が画面の更新の数回分先になるので r はその分先へ進みますが、
//   Unity の時刻はそれに合わせて進まないため、ω̄ が跳ねていました（5フレーム平均でも消えない）。
//
// 【組み立て方】
//   HMD は毎フレーム「画面の更新の速さ」refresh_hz を報告します。これは
//   「このフレームが、前のフレームから何秒後に表示されるか」の逆数でした
//   （ふだんは 72、更新を3回分待つと 24 = 72 ÷ 3）。そこで
//        Tₙ = Tₙ₋₁ + 1 / refresh_hzₙ
//   と足していきます。報告が無い（0 や負、HMD が無い）ときは、代わりに Unity のフレーム時間で進めます。
//
// 【他のファイルとの関係】
//   GazeDirectionController.cs … HMD を使っているとき、この時計の時刻で ω を求める
//   Util/XRFrameStats.cs       … refresh_hz を読む
// =====================================================================

namespace DynamicHighlights.Core
{
    /// <summary>
    /// HMD の表示時刻を、画面の更新の速さ（refresh_hz）を足し合わせて組み立てる時計です。
    /// </summary>
    public class DisplayClock
    {
        /// <summary>1回に進める時間の上限 [秒]。これより長い報告（読み間違いなど）は上限で止める</summary>
        public const double MaxStep = 0.25;

        /// <summary>いまの表示時刻 [秒]（Start で決めた時刻からの続き）</summary>
        public double Time { get; private set; }

        /// <summary>Start を呼んで、時刻が決まっているか</summary>
        public bool Started { get; private set; }

        /// <summary>直前の Advance で、refresh_hz の報告を使ったか（false なら代わりのフレーム時間を使った）</summary>
        public bool LastStepUsedRefresh { get; private set; }

        /// <summary>時計を start [秒] から始めます。</summary>
        public void Start(double start)
        {
            Time = start;
            Started = true;
            LastStepUsedRefresh = false;
        }

        /// <summary>止めます（次に使うときは Start からやり直す）。</summary>
        public void Stop()
        {
            Started = false;
        }

        /// <summary>
        /// 1フレーム分、時計を進めます。
        /// </summary>
        /// <param name="refreshHz">このフレームに HMD が報告した画面の更新の速さ [Hz]（無ければ null）</param>
        /// <param name="fallbackDelta">報告が使えないときに代わりに進める時間 [秒]（Unity のフレーム時間）</param>
        /// <returns>進めたあとの時刻 [秒]</returns>
        public double Advance(float? refreshHz, double fallbackDelta)
        {
            double step;
            if (refreshHz.HasValue && refreshHz.Value > 1f)
            {
                step = 1.0 / refreshHz.Value;
                LastStepUsedRefresh = true;
            }
            else
            {
                step = fallbackDelta;
                LastStepUsedRefresh = false;
            }
            if (step < 0.0) step = 0.0;
            if (step > MaxStep) step = MaxStep;
            Time += step;
            return Time;
        }
    }
}
